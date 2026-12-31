using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SunDrive;

public enum MountState { Unmounted, Mounting, Mounted, Unmounting, Error }

public readonly record struct DriveStats(double SpeedBytesPerSec, long TotalBytes, int ActiveTransfers, DateTime UpdatedUtc);

public readonly record struct RemoteEntry(string Name, long Size, bool IsDir, DateTime ModTime);

/// <summary>Owns the rclone mount processes, one per drive.
///
/// Thread-safe state tracking:
/// - Mounting transitions to Mounted once the drive letter appears; times out
///   and cleans up cleanly if rclone hangs.
/// - Process startup race is eliminated by verifying HasExited and identity under _gate.
/// - Unmount uses rclone's local RC API (/mount/unmount + /core/quit fallback) to
///   flush VFS cache gracefully before resorting to process termination.
/// - UTF-8 encoding is forced on rclone stdout/stderr to prevent CJK mojibake.</summary>
public sealed class RcloneManager : IDisposable
{
    private static readonly TimeSpan MountTimeout = TimeSpan.FromSeconds(45);
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        UseProxy = false, // RC API is strictly 127.0.0.1; never route via system proxy
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private static readonly object ExtractGate = new();
    private static string _extractedRclonePath;

    private readonly ProcessJobObject _job = new();
    private readonly Dictionary<string, Process> _processes = new();
    private readonly Dictionary<string, MountState> _states = new();
    private readonly Dictionary<string, DateTime> _mountStarted = new();
    private readonly Dictionary<string, (int Port, string Pass)> _rc = new();
    private readonly Dictionary<string, DriveStats> _stats = new();
    private readonly HashSet<string> _usedCacheDirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private int _statsPolling;

    public bool UseSystemProxy { get; set; } = true;

    public event Action<string> Log;
    public event Action StateChanged;
    public event Action StatsUpdated;

    public string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SunDrive");
    public string LocalDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SunDrive");
    public string ConfigPath => Path.Combine(AppDataDir, "drives.json");
    public string RcloneConfPath => Path.Combine(AppDataDir, "rclone.conf");
    public string CacheDir => Path.Combine(LocalDataDir, "cache");
    private static string RuntimeRootDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SunDrive", "runtime");
    private static string SessionRuntimeDir => Path.Combine(RuntimeRootDir, $"session-{Environment.ProcessId}");

    public RcloneManager()
    {
        SweepStaleRuntimeFiles();
        CleanAllStaleSunDriveMappings();
    }

    public MountState StateOf(DriveConfig d)
    {
        if (d == null) return MountState.Unmounted;
        lock (_gate) return _states.TryGetValue(d.Id, out var s) ? s : MountState.Unmounted;
    }

    public DriveStats? StatsOf(DriveConfig d)
    {
        if (d == null) return null;
        lock (_gate) return _stats.TryGetValue(d.Id, out var s) ? s : null;
    }

    public bool AnyMounted
    {
        get
        {
            lock (_gate)
            {
                return _processes.Count > 0;
            }
        }
    }

    public int MountedCount
    {
        get
        {
            lock (_gate)
            {
                return _states.Values.Count(s => s == MountState.Mounted);
            }
        }
    }

    public bool AnyTransitioning
    {
        get
        {
            lock (_gate)
            {
                return _states.Values.Any(s => s is MountState.Mounting or MountState.Unmounting);
            }
        }
    }

    /// <summary>True if rclone.exe is embedded inside this single-file executable.</summary>
    public static bool HasEmbeddedRclone()
    {
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetManifestResourceNames()
            .Any(n => n.EndsWith("rclone.exe.gz", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Check if rclone is available WITHOUT extracting embedded binary to disk yet.</summary>
    public static bool IsRcloneAvailable(out bool isEmbedded)
    {
        isEmbedded = false;
        var local = Path.Combine(AppContext.BaseDirectory, "rclone.exe");
        if (File.Exists(local)) return true;
        if (HasEmbeddedRclone()) { isEmbedded = true; return true; }
        return FindRcloneInPath() != null;
    }

    /// <summary>Locate rclone.exe:
    /// 1. Adjacent rclone.exe (manual override)
    /// 2. Embedded rclone.exe.gz lazily extracted to per-session runtime dir (auto-deleted on exit)
    /// 3. rclone.exe on PATH</summary>
    public static string FindRclone()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "rclone.exe");
        if (File.Exists(local)) return local;

        var embedded = EnsureEmbeddedRcloneExtracted();
        if (embedded != null) return embedded;

        return FindRcloneInPath();
    }

    private static string FindRcloneInPath()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "rclone.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* malformed PATH entry */ }
        }
        return null;
    }

    private static string EnsureEmbeddedRcloneExtracted()
    {
        lock (ExtractGate)
        {
            if (!string.IsNullOrEmpty(_extractedRclonePath) && File.Exists(_extractedRclonePath))
                return _extractedRclonePath;

            var asm = Assembly.GetExecutingAssembly();
            var resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("rclone.exe.gz", StringComparison.OrdinalIgnoreCase));
            if (resName == null) return null;

            try
            {
                Directory.CreateDirectory(SessionRuntimeDir);
                var target = Path.Combine(SessionRuntimeDir, "rclone.exe");
                var tmp = target + ".tmp";
                using (var raw = asm.GetManifestResourceStream(resName))
                using (var gz = new GZipStream(raw, CompressionMode.Decompress))
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    gz.CopyTo(fs);
                }
                File.Move(tmp, target, overwrite: true);
                _extractedRclonePath = target;
                return target;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Remove stale session folders left by previously killed processes
    /// and any stray .probe-*.conf files.</summary>
    private void SweepStaleRuntimeFiles()
    {
        try
        {
            if (Directory.Exists(RuntimeRootDir))
            {
                foreach (var dir in Directory.GetDirectories(RuntimeRootDir, "session-*"))
                {
                    var name = Path.GetFileName(dir);
                    if (name.Length > 8 && int.TryParse(name[8..], out int pid) && pid != Environment.ProcessId)
                    {
                        bool alive = false;
                        try
                        {
                            using var p = Process.GetProcessById(pid);
                            alive = !p.HasExited;
                        }
                        catch { alive = false; }

                        if (!alive)
                        {
                            try { Directory.Delete(dir, recursive: true); } catch { /* locked */ }
                        }
                    }
                }
                TryDeleteEmptyDir(RuntimeRootDir);
            }
        }
        catch { /* best effort */ }

        try
        {
            if (Directory.Exists(AppDataDir))
            {
                foreach (var f in Directory.GetFiles(AppDataDir, ".probe-*.conf"))
                    try { File.Delete(f); } catch { /* ignore */ }
            }
        }
        catch { /* best effort */ }
    }

    /// <summary>Delete temporary runtime files (extracted rclone.exe, rclone.conf,
    /// probe configs, and optionally the managed VFS cache) when no mounts are active.</summary>
    public bool CleanupRuntime(bool cleanCache)
    {
        if (AnyMounted) return false;
        bool allClean = true;

        // 1. Delete plaintext/obscured rclone.conf (drives.json is the DPAPI source of truth)
        try { if (File.Exists(RcloneConfPath)) File.Delete(RcloneConfPath); } catch { allClean = false; }
        try { if (File.Exists(RcloneConfPath + ".tmp")) File.Delete(RcloneConfPath + ".tmp"); } catch { /* ignore */ }

        // 2. Delete extracted embedded rclone.exe for this session (retry briefly in case
        // Windows Defender or OS kernel still holds the file handle for ~100ms after exit)
        lock (ExtractGate)
        {
            _extractedRclonePath = null;
            if (!TryDeleteDirWithRetry(SessionRuntimeDir)) allClean = false;
            TryDeleteEmptyDir(RuntimeRootDir);
        }

        // 3. Clean managed VFS cache directories if requested (only our isolated cache / sundrive-vfs folders!)
        if (cleanCache)
        {
            List<string> dirs;
            lock (_gate) dirs = _usedCacheDirs.ToList();
            dirs.Add(CacheDir);
            foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!TryDeleteDirWithRetry(dir)) allClean = false;
            }
        }

        TryDeleteEmptyDir(LocalDataDir);
        return allClean;
    }

    private static bool TryDeleteDirWithRetry(string dir, int attempts = 5)
    {
        if (!Directory.Exists(dir)) return true;
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i == attempts - 1) return false;
                Thread.Sleep(100);
            }
            catch { return false; }
        }
        return !Directory.Exists(dir);
    }

    public bool ClearCacheOnly(string extraCustomRoot = null)
    {
        if (AnyMounted) return false;
        bool ok = true;
        List<string> dirs;
        lock (_gate) dirs = _usedCacheDirs.ToList();
        dirs.Add(CacheDir);
        if (!string.IsNullOrWhiteSpace(extraCustomRoot))
            dirs.Add(Path.Combine(extraCustomRoot.Trim(), "sundrive-vfs"));
        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!TryDeleteDirWithRetry(dir)) ok = false;
        }
        TryDeleteEmptyDir(LocalDataDir);
        return ok;
    }

    private static void TryDeleteEmptyDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir, false);
        }
        catch { /* ignore */ }
    }

    public void Dispose()
    {
        // Fast graceful /core/quit attempt for any still-mounted drives (e.g. Windows shutdown)
        List<(Process Proc, int Port, string Pass, string Letter)> running;
        lock (_gate)
        {
            running = _processes.Select(kv =>
            {
                _rc.TryGetValue(kv.Key, out var rc);
                return (kv.Value, rc.Port, rc.Pass, kv.Key);
            }).ToList();
        }

        if (running.Count > 0)
        {
            try
            {
                var quitTasks = running
                    .Where(r => r.Port > 0 && !r.Proc.HasExited)
                    .Select(r => TryRcPostAsync(null, r.Port, r.Pass, "/core/quit", "{}"))
                    .ToArray();
                if (quitTasks.Length > 0)
                    Task.WhenAll(quitTasks).Wait(1500);
                foreach (var r in running)
                {
                    try { if (!r.Proc.HasExited) r.Proc.WaitForExit(500); } catch { /* ignore */ }
                }
            }
            catch { /* best effort on shutdown */ }
        }

        _job.Dispose();
        if (running.Count > 0) Thread.Sleep(150);
        CleanAllStaleSunDriveMappings();
        CleanupRuntime(cleanCache: true);
    }

    public static bool IsWinFspInstalled()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(pf) && Directory.Exists(Path.Combine(pf, "WinFsp"))) return true;
        if (!string.IsNullOrEmpty(pf86) && Directory.Exists(Path.Combine(pf86, "WinFsp"))) return true;
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WinFsp");
        if (key != null) return true;
        using var key32 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\WinFsp");
        return key32 != null;
    }

    /// <summary>Read active Windows WinINET system proxy (e.g. 127.0.0.1:10808).</summary>
    public static (string HttpProxy, string HttpsProxy) GetWindowsSystemProxy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key == null) return (null, null);
            var enabled = key.GetValue("ProxyEnable");
            if (enabled == null || Convert.ToInt32(enabled) != 1) return (null, null);
            var server = key.GetValue("ProxyServer")?.ToString();
            return Core.ParseWindowsProxy(server);
        }
        catch { return (null, null); }
    }

    private string ApplyProxyEnvironment(ProcessStartInfo psi, bool useSystemProxy)
    {
        // Always bypass proxy for loopback and private LAN ranges (NAS / MinIO / WebDAV on LAN)
        const string noProxy = "127.0.0.1,localhost,::1,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,.local";
        psi.Environment["NO_PROXY"] = noProxy;
        psi.Environment["no_proxy"] = noProxy;
        if (!useSystemProxy)
        {
            psi.Environment.Remove("HTTP_PROXY");
            psi.Environment.Remove("HTTPS_PROXY");
            psi.Environment.Remove("http_proxy");
            psi.Environment.Remove("https_proxy");
            return null;
        }
        // Respect explicit env var if already set; otherwise inherit Windows system proxy
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HTTPS_PROXY")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HTTP_PROXY")))
            return Environment.GetEnvironmentVariable("HTTPS_PROXY") ?? Environment.GetEnvironmentVariable("HTTP_PROXY");

        var (http, https) = GetWindowsSystemProxy();
        if (!string.IsNullOrEmpty(http))
        {
            psi.Environment["HTTP_PROXY"] = http;
            psi.Environment["http_proxy"] = http;
        }
        if (!string.IsNullOrEmpty(https))
        {
            psi.Environment["HTTPS_PROXY"] = https;
            psi.Environment["https_proxy"] = https;
        }
        return https ?? http;
    }

    /// <summary>True if the drive letter exists right now. Uses drive
    /// enumeration (fast, never blocks on a hung network drive).</summary>
    public static bool DriveLetterExists(string letter)
    {
        if (string.IsNullOrWhiteSpace(letter)) return false;
        try
        {
            return DriveInfo.GetDrives().Any(d =>
                string.Equals(d.Name, letter + ":\\", StringComparison.OrdinalIgnoreCase));
        }
        catch { return Directory.Exists(letter + ":\\"); }
    }

    public void WriteRcloneConf(AppConfig config)
    {
        Directory.CreateDirectory(AppDataDir);
        var tmp = RcloneConfPath + ".tmp";
        File.WriteAllText(tmp, Core.BuildRcloneConf(config.Drives), new UTF8Encoding(false));
        File.Move(tmp, RcloneConfPath, overwrite: true);
    }

    public bool Mount(DriveConfig drive, AppConfig config, out string error)
    {
        error = null;
        lock (_gate)
        {
            if (_processes.ContainsKey(drive.Id)) return true;
            if (_states.TryGetValue(drive.Id, out var st) && st == MountState.Unmounting)
            {
                error = "正在卸载中，请稍候再挂载";
                return false;
            }
        }

        var rclone = FindRclone();
        if (rclone == null) { error = "找不到 rclone.exe"; return false; }
        if (!IsWinFspInstalled()) { error = "未检测到 WinFsp"; return false; }

        // Another configured drive already using this letter?
        var clash = config.Drives.FirstOrDefault(d => d.Id != drive.Id &&
            string.Equals(d.DriveLetter, drive.DriveLetter, StringComparison.OrdinalIgnoreCase) &&
            StateOf(d) is MountState.Mounted or MountState.Mounting or MountState.Unmounting);
        if (clash != null)
        {
            error = $"盘符 {drive.DriveLetter}: 正被存储「{clash.Name}」使用";
            return false;
        }
        if (DriveLetterExists(drive.DriveLetter))
        {
            // If a previous crashed/killed run left a disconnected red-X SunDrive mapping, clean it automatically
            if (IsStaleSunDriveMapping(drive.DriveLetter))
                DetachDriveLetter(drive.DriveLetter);

            if (DriveLetterExists(drive.DriveLetter))
            {
                error = $"盘符 {drive.DriveLetter}: 已被占用，请换一个盘符";
                return false;
            }
        }

        try
        {
            WriteRcloneConf(config);
        }
        catch (Exception ex)
        {
            error = "写入 rclone.conf 失败：" + ex.Message;
            return false;
        }

        int rcPort = FreeLoopbackPort();
        string rcPass = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        string effectiveCacheDir = Core.ResolveCacheDir(drive, config, LocalDataDir);
        Directory.CreateDirectory(effectiveCacheDir);
        lock (_gate) _usedCacheDirs.Add(effectiveCacheDir);
        var args = Core.BuildMountArgs(drive, RcloneConfPath, rcPort, rcPass, effectiveCacheDir);
        var psi = new ProcessStartInfo
        {
            FileName = rclone,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        string activeProxy = ApplyProxyEnvironment(psi, config.UseSystemProxy);

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) Log?.Invoke($"[{drive.Name}] {e.Data}"); };
        proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) Log?.Invoke($"[{drive.Name}] {e.Data}"); };
        proc.Exited += (_, _) =>
        {
            bool tracked = false;
            lock (_gate)
            {
                if (_processes.TryGetValue(drive.Id, out var current) && ReferenceEquals(current, proc))
                {
                    _processes.Remove(drive.Id);
                    _rc.Remove(drive.Id);
                    _mountStarted.Remove(drive.Id);
                    _stats.Remove(drive.Id);
                    _states[drive.Id] = MountState.Error;
                    tracked = true;
                }
            }
            if (tracked)
            {
                Log?.Invoke($"[{drive.Name}] rclone 进程已退出（代码 {SafeExitCode(proc)}），挂载失败或已断开。请查看上方日志。");
                try { proc.Dispose(); } catch { /* ignore */ }
                DetachDriveLetter(drive.DriveLetter);
                StateChanged?.Invoke();
            }
        };

        try
        {
            proc.Start();
            _job.Assign(proc);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            error = "启动 rclone 失败：" + ex.Message;
            proc.Dispose();
            return false;
        }

        // Register under lock and guard against instant-exit race.
        bool exitedImmediately = false;
        lock (_gate)
        {
            if (proc.HasExited)
            {
                exitedImmediately = true;
                _states[drive.Id] = MountState.Error;
            }
            else
            {
                _processes[drive.Id] = proc;
                _rc[drive.Id] = (rcPort, rcPass);
                _mountStarted[drive.Id] = DateTime.UtcNow;
                _states[drive.Id] = MountState.Mounting;
            }
        }

        if (exitedImmediately)
        {
            Log?.Invoke($"[{drive.Name}] rclone 启动后立即退出（代码 {SafeExitCode(proc)}），请检查上方日志。");
            try { proc.Dispose(); } catch { /* ignore */ }
            StateChanged?.Invoke();
            return true;
        }

        if (!string.IsNullOrEmpty(activeProxy))
            Log?.Invoke($"[{drive.Name}] 正在挂载到 {drive.DriveLetter}:（网络盘模式，已使用系统代理 {activeProxy}）...");
        else
            Log?.Invoke($"[{drive.Name}] 正在挂载到 {drive.DriveLetter}:（网络盘模式）...");
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>Called periodically by the UI.
    /// Mounting -> Mounted once the letter appears; Mounting past timeout ->
    /// stop + Error; Mounted but letter gone -> Error.</summary>
    public void RefreshStates(IEnumerable<DriveConfig> drives)
    {
        bool changed = false;
        var timedOut = new List<DriveConfig>();
        var activeRc = new List<(string Id, int Port, string Pass)>();

        foreach (var d in drives)
        {
            MountState state;
            DateTime started = default;
            bool hasStarted = false;

            lock (_gate)
            {
                state = _states.TryGetValue(d.Id, out var s) ? s : MountState.Unmounted;
                hasStarted = _mountStarted.TryGetValue(d.Id, out started);
                if (state == MountState.Mounted && _rc.TryGetValue(d.Id, out var rc))
                    activeRc.Add((d.Id, rc.Port, rc.Pass));
            }

            if (state == MountState.Mounting)
            {
                if (DriveLetterExists(d.DriveLetter))
                {
                    lock (_gate)
                    {
                        if (_states.TryGetValue(d.Id, out var cur) && cur == MountState.Mounting)
                        {
                            _states[d.Id] = MountState.Mounted;
                            _mountStarted.Remove(d.Id);
                            changed = true;
                        }
                    }
                    if (changed) Log?.Invoke($"[{d.Name}] 已挂载到 {d.DriveLetter}:");
                }
                else if (hasStarted && DateTime.UtcNow - started > MountTimeout)
                {
                    bool shouldStop = false;
                    lock (_gate)
                    {
                        if (_states.TryGetValue(d.Id, out var cur) && cur == MountState.Mounting)
                        {
                            _states[d.Id] = MountState.Unmounting;
                            _mountStarted.Remove(d.Id);
                            shouldStop = true;
                        }
                    }
                    if (shouldStop)
                    {
                        Log?.Invoke($"[{d.Name}] 挂载超时（{MountTimeout.TotalSeconds:0} 秒盘符未出现），正在停止 rclone。请检查账号与网络。");
                        timedOut.Add(d);
                        changed = true;
                    }
                }
            }
            else if (state == MountState.Mounted && !DriveLetterExists(d.DriveLetter))
            {
                lock (_gate)
                {
                    if (_states.TryGetValue(d.Id, out var cur) && cur == MountState.Mounted)
                    {
                        _states[d.Id] = MountState.Error;
                        _stats.Remove(d.Id);
                        changed = true;
                    }
                }
                if (changed) Log?.Invoke($"[{d.Name}] 盘符 {d.DriveLetter}: 已消失，挂载可能已断开");
            }
        }

        foreach (var d in timedOut)
            _ = UnmountAsync(d, markError: true);

        if (activeRc.Count > 0)
            _ = PollStatsAsync(activeRc);

        if (changed) StateChanged?.Invoke();
    }

    private async Task PollStatsAsync(List<(string Id, int Port, string Pass)> targets)
    {
        if (Interlocked.Exchange(ref _statsPolling, 1) == 1) return;
        try
        {
            bool any = false;
            foreach (var (id, port, pass) in targets)
            {
                try
                {
                    using var cts = new CancellationTokenSource(1200);
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/core/stats");
                    var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes("sundrive:" + pass));
                    req.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);
                    req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (!resp.IsSuccessStatusCode) continue;
                    var json = await resp.Content.ReadAsStringAsync(cts.Token);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    double speed = root.TryGetProperty("speed", out var sp) && sp.TryGetDouble(out var sv) ? sv : 0;
                    long bytes = root.TryGetProperty("bytes", out var bt) && bt.TryGetInt64(out var bv) ? bv : 0;
                    int transfers = root.TryGetProperty("transferring", out var tr) && tr.ValueKind == JsonValueKind.Array
                        ? tr.GetArrayLength() : 0;
                    lock (_gate)
                    {
                        if (_states.TryGetValue(id, out var st) && st == MountState.Mounted)
                        {
                            _stats[id] = new DriveStats(speed, bytes, transfers, DateTime.UtcNow);
                            any = true;
                        }
                    }
                }
                catch { /* transient RC read error; ignore */ }
            }
            if (any) StatsUpdated?.Invoke();
        }
        finally
        {
            Interlocked.Exchange(ref _statsPolling, 0);
        }
    }

    public async Task UnmountAsync(DriveConfig drive, bool markError = false)
    {
        Process proc;
        (int Port, string Pass) rc = default;
        lock (_gate)
        {
            if (!_processes.TryGetValue(drive.Id, out proc))
            {
                _states[drive.Id] = markError ? MountState.Error : MountState.Unmounted;
                _stats.Remove(drive.Id);
                if (IsStaleSunDriveMapping(drive.DriveLetter))
                    DetachDriveLetter(drive.DriveLetter);
                StateChanged?.Invoke();
                return;
            }
            _processes.Remove(drive.Id); // Exited handler must not flag an error
            _rc.TryGetValue(drive.Id, out rc);
            _rc.Remove(drive.Id);
            _mountStarted.Remove(drive.Id);
            _stats.Remove(drive.Id);
            _states[drive.Id] = MountState.Unmounting;
        }
        StateChanged?.Invoke();

        try
        {
            if (!proc.HasExited)
            {
                bool graceful = false;
                if (rc.Port > 0)
                {
                    // For CLI `rclone mount --rc`, `/core/quit` triggers clean VFS flush +
                    // WinFsp unmount; try `/mount/unmount` first, and ALWAYS fall back to `/core/quit`.
                    graceful = await TryRcPostAsync(drive, rc.Port, rc.Pass, "/mount/unmount",
                        $"{{\"mountPoint\":\"{drive.DriveLetter}:\"}}");
                    if (!graceful || (!await WaitExitAsync(proc, 2500) && !proc.HasExited))
                    {
                        graceful = await TryRcPostAsync(drive, rc.Port, rc.Pass, "/core/quit", "{}") || graceful;
                    }
                }

                if (!graceful || !await WaitExitAsync(proc, 6000))
                {
                    if (!proc.HasExited)
                    {
                        try { proc.CloseMainWindow(); } catch { /* hidden window */ }
                        if (!await WaitExitAsync(proc, 2000))
                        {
                            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
                            await WaitExitAsync(proc, 5000);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke($"[{drive.Name}] 卸载时出错：{ex.Message}");
        }
        finally
        {
            try { proc.Dispose(); } catch { /* ignore */ }
            // Ensure Windows MPR/Explorer removes any lingering network drive mapping (red-X ghost)
            DetachDriveLetter(drive.DriveLetter);
        }

        lock (_gate)
        {
            // Only overwrite if user hasn't started a new mount in the meantime
            if (!_processes.ContainsKey(drive.Id))
                _states[drive.Id] = markError ? MountState.Error : MountState.Unmounted;
        }
        if (!AnyMounted)
        {
            try { if (File.Exists(RcloneConfPath)) File.Delete(RcloneConfPath); } catch { /* ignore */ }
        }
        if (!markError) Log?.Invoke($"[{drive.Name}] 已卸载");
        StateChanged?.Invoke();
    }

    private async Task<bool> TryRcPostAsync(DriveConfig drive, int port, string pass, string endpoint, string jsonBody)
    {
        try
        {
            using var cts = new CancellationTokenSource(5000);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}{endpoint}");
            var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes("sundrive:" + pass));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            using var resp = await SharedHttp.SendAsync(req, cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Run `rclone authorize <backend>` to launch the user's browser for
    /// OAuth login (Google Drive, OneDrive, Dropbox, pCloud, Yandex) and return
    /// the captured OAuth JSON token (+ OneDrive drive_id when applicable).</summary>
    public async Task<(bool Ok, string TokenJson, string DriveId, string DriveType, string Message)> AuthorizeOAuthAsync(
        StorageType type, CancellationToken ct = default)
    {
        var backend = StorageTypeNames.RcloneAuthBackend(type);
        if (string.IsNullOrEmpty(backend))
            return (false, null, null, null, "该存储类型不支持浏览器 OAuth 授权");

        var rclone = FindRclone();
        if (rclone == null)
            return (false, null, null, null, "找不到 rclone.exe");

        try
        {
            var (exitCode, stdout, stderr) = await RunRcloneOnceAsync(
                rclone, new[] { "authorize", backend }, timeoutMs: 180000, UseSystemProxy, ct);
            var token = Core.ParseRcloneAuthToken(stdout + "\n" + stderr);
            if (exitCode != 0 || string.IsNullOrEmpty(token))
                return (false, null, null, null, ShortenRcloneError(stderr, stdout, exitCode));

            string driveId = "", driveType = "personal";
            if (type == StorageType.OneDrive)
            {
                (driveId, driveType) = await FetchOneDriveInfoAsync(token, ct);
            }
            return (true, token, driveId, driveType, "授权成功");
        }
        catch (TimeoutException)
        {
            return (false, null, null, null, "授权超时（3 分钟未完成浏览器登录）");
        }
        catch (OperationCanceledException)
        {
            return (false, null, null, null, "已取消授权");
        }
        catch (Exception ex)
        {
            return (false, null, null, null, Truncate(ex.Message, 140));
        }
    }

    private async Task<(string DriveId, string DriveType)> FetchOneDriveInfoAsync(string tokenJson, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(tokenJson);
            if (!doc.RootElement.TryGetProperty("access_token", out var at)) return ("", "personal");
            var accessToken = at.GetString();
            if (string.IsNullOrEmpty(accessToken)) return ("", "personal");

            var handler = new SocketsHttpHandler();
            if (UseSystemProxy)
            {
                var (_, httpsProxy) = GetWindowsSystemProxy();
                if (!string.IsNullOrEmpty(httpsProxy))
                    handler.Proxy = new WebProxy(httpsProxy);
            }
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/me/drive");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return ("", "personal");
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var gdoc = JsonDocument.Parse(body);
            string id = gdoc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            string dt = gdoc.RootElement.TryGetProperty("driveType", out var dtEl) ? dtEl.GetString() ?? "personal" : "personal";
            return (id, dt);
        }
        catch
        {
            return ("", "personal");
        }
    }

    /// <summary>Probe a storage configuration via `rclone lsd` (UTF-8, clean temp file in AppData).
    /// Works for both bucket listing (R2/S3) and connection testing (all storage types).</summary>
    public async Task<(bool Ok, string Message, List<string> Buckets)> ProbeAsync(
        DriveConfig drive, bool listBucketsOnly = false, CancellationToken ct = default)
    {
        var rclone = FindRclone();
        if (rclone == null)
            return (false, "找不到 rclone.exe，请先把 rclone.exe 放到程序同目录", new List<string>());

        var probe = drive.Clone();
        probe.Id = "probe";
        if (string.IsNullOrWhiteSpace(probe.Name)) probe.Name = "probe";

        Directory.CreateDirectory(AppDataDir);
        string tmpConf = Path.Combine(AppDataDir, $".probe-{Guid.NewGuid():N}.conf");
        try
        {
            File.WriteAllText(tmpConf, Core.BuildRcloneConf(new[] { probe }), new UTF8Encoding(false));
            string target = listBucketsOnly || (StorageTypeNames.IsObjectStorage(probe.Type) && string.IsNullOrWhiteSpace(probe.Bucket))
                ? $"{probe.RemoteName}:"
                : Core.RemoteTarget(probe);

            var cmdArgs = new List<string>
            {
                "lsd", target, "--config", tmpConf,
                "--contimeout", "10s", "--timeout", "18s", "--retries", "1",
            };
            if (probe.SkipTlsVerify) cmdArgs.Add("--no-check-certificate");

            var (exitCode, stdout, stderr) = await RunRcloneOnceAsync(rclone,
                cmdArgs.ToArray(), timeoutMs: 20000, UseSystemProxy, ct);

            if (exitCode != 0)
                return (false, ShortenRcloneError(stderr, stdout, exitCode), new List<string>());

            var buckets = Core.ParseBucketList(stdout);
            return (true, $"连接成功（发现 {buckets.Count} 个目录/桶）", buckets);
        }
        catch (TimeoutException ex)
        {
            return (false, ex.Message, new List<string>());
        }
        catch (OperationCanceledException)
        {
            return (false, "已取消", new List<string>());
        }
        catch (Exception ex)
        {
            return (false, Truncate(ex.Message, 140), new List<string>());
        }
        finally
        {
            try { if (File.Exists(tmpConf)) File.Delete(tmpConf); } catch { /* ignore */ }
        }
    }

    /// <summary>Ask a mounted rclone instance (via local RC) to refresh its VFS
    /// directory cache so Windows Explorer immediately reflects cloud-side changes.</summary>
    public async Task RefreshVfsCacheAsync(DriveConfig drive)
    {
        if (drive == null) return;
        (int Port, string Pass) rc;
        lock (_gate)
        {
            if (!_states.TryGetValue(drive.Id, out var st) || st != MountState.Mounted) return;
            if (!_rc.TryGetValue(drive.Id, out rc) || rc.Port <= 0) return;
        }
        await TryRcPostAsync(drive, rc.Port, rc.Pass, "/vfs/refresh", "{\"recursive\":\"true\"}");
    }

    /// <summary>List entries in a remote directory using `rclone lsjson`.</summary>
    public async Task<(bool Ok, string Error, List<RemoteEntry> Entries)> ListRemoteEntriesAsync(
        DriveConfig drive, string relDir, CancellationToken ct = default)
    {
        var rclone = FindRclone();
        if (rclone == null) return (false, "找不到 rclone.exe", new List<RemoteEntry>());

        var tmpConf = WriteTempDriveConf(drive);
        try
        {
            var target = Core.JoinRemoteTarget(drive, relDir);
            var args = new List<string>
            {
                "lsjson", target, "--config", tmpConf,
                "--contimeout", "12s", "--timeout", "25s", "--retries", "1",
            };
            if (StorageTypeNames.IsObjectStorage(drive.Type)) args.Add("--no-modtime");
            if (drive.SkipTlsVerify) args.Add("--no-check-certificate");

            var (exitCode, stdout, stderr) = await RunRcloneOnceAsync(rclone, args.ToArray(), 30000, UseSystemProxy, ct);
            if (exitCode != 0)
                return (false, ShortenRcloneError(stderr, stdout, exitCode), new List<RemoteEntry>());

            var entries = new List<RemoteEntry>();
            if (!string.IsNullOrWhiteSpace(stdout))
            {
                using var doc = JsonDocument.Parse(stdout);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        string name = el.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";
                        if (name.Length == 0) continue;
                        long size = el.TryGetProperty("Size", out var s) && s.TryGetInt64(out var sv) ? sv : 0;
                        bool isDir = el.TryGetProperty("IsDir", out var d) && d.ValueKind == JsonValueKind.True;
                        DateTime mt = el.TryGetProperty("ModTime", out var m) && m.TryGetDateTime(out var mv) ? mv.ToLocalTime() : DateTime.MinValue;
                        entries.Add(new RemoteEntry(name, size, isDir, mt));
                    }
                }
            }
            entries.Sort((a, b) =>
            {
                int dc = b.IsDir.CompareTo(a.IsDir);
                return dc != 0 ? dc : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            });
            return (true, null, entries);
        }
        catch (Exception ex)
        {
            return (false, Truncate(ex.Message, 140), new List<RemoteEntry>());
        }
        finally
        {
            try { if (File.Exists(tmpConf)) File.Delete(tmpConf); } catch { /* ignore */ }
        }
    }

    /// <summary>Execute a pure server-side move (`moveto`) or copy (`copyto`) directly
    /// on the remote backend (zero local bandwidth), streaming progress lines and
    /// refreshing the mounted VFS cache upon completion.</summary>
    public async Task<(bool Ok, string Message)> ServerSideTransferAsync(
        DriveConfig drive, bool isMove, string srcRelPath, string dstRelPath,
        Action<string> onProgress = null, CancellationToken ct = default)
    {
        var rclone = FindRclone();
        if (rclone == null) return (false, "找不到 rclone.exe");

        var tmpConf = WriteTempDriveConf(drive);
        try
        {
            var args = Core.BuildServerSideOpArgs(drive, isMove, srcRelPath, dstRelPath, tmpConf);
            var (exitCode, stderr) = await RunRcloneStreamingAsync(rclone, args, onProgress, ct);
            if (exitCode != 0)
                return (false, ShortenRcloneError(stderr, "", exitCode));

            await RefreshVfsCacheAsync(drive);
            Log?.Invoke($"[{drive.Name}] 云端{(isMove ? "移动" : "复制")}完成：{srcRelPath} -> {dstRelPath}");
            return (true, "完成");
        }
        catch (OperationCanceledException)
        {
            return (false, "操作已取消");
        }
        catch (Exception ex)
        {
            return (false, Truncate(ex.Message, 140));
        }
        finally
        {
            try { if (File.Exists(tmpConf)) File.Delete(tmpConf); } catch { /* ignore */ }
        }
    }

    public async Task<(bool Ok, string Message)> MakeRemoteDirAsync(
        DriveConfig drive, string relPath, CancellationToken ct = default)
    {
        var rclone = FindRclone();
        if (rclone == null) return (false, "找不到 rclone.exe");
        var tmpConf = WriteTempDriveConf(drive);
        try
        {
            var args = new List<string> { "mkdir", Core.JoinRemoteTarget(drive, relPath), "--config", tmpConf, "--contimeout", "12s", "--timeout", "20s" };
            if (drive.SkipTlsVerify) args.Add("--no-check-certificate");
            var (exitCode, stdout, stderr) = await RunRcloneOnceAsync(rclone, args.ToArray(), 25000, UseSystemProxy, ct);
            if (exitCode != 0) return (false, ShortenRcloneError(stderr, stdout, exitCode));
            await RefreshVfsCacheAsync(drive);
            return (true, "目录已创建");
        }
        catch (Exception ex) { return (false, Truncate(ex.Message, 140)); }
        finally { try { if (File.Exists(tmpConf)) File.Delete(tmpConf); } catch { /* ignore */ } }
    }

    public async Task<(bool Ok, string Message)> DeleteRemoteEntryAsync(
        DriveConfig drive, string relPath, bool isDir, CancellationToken ct = default)
    {
        var rclone = FindRclone();
        if (rclone == null) return (false, "找不到 rclone.exe");
        var tmpConf = WriteTempDriveConf(drive);
        try
        {
            var cmd = isDir ? "purge" : "deletefile";
            var args = new List<string> { cmd, Core.JoinRemoteTarget(drive, relPath), "--config", tmpConf, "--contimeout", "12s", "--timeout", "45s" };
            if (drive.SkipTlsVerify) args.Add("--no-check-certificate");
            var (exitCode, stdout, stderr) = await RunRcloneOnceAsync(rclone, args.ToArray(), 60000, UseSystemProxy, ct);
            if (exitCode != 0) return (false, ShortenRcloneError(stderr, stdout, exitCode));
            await RefreshVfsCacheAsync(drive);
            Log?.Invoke($"[{drive.Name}] 云端删除完成：{relPath}");
            return (true, "已删除");
        }
        catch (Exception ex) { return (false, Truncate(ex.Message, 140)); }
        finally { try { if (File.Exists(tmpConf)) File.Delete(tmpConf); } catch { /* ignore */ } }
    }

    private string WriteTempDriveConf(DriveConfig drive)
    {
        Directory.CreateDirectory(AppDataDir);
        var tmpConf = Path.Combine(AppDataDir, $".probe-{Guid.NewGuid():N}.conf");
        File.WriteAllText(tmpConf, Core.BuildRcloneConf(new[] { drive }), new UTF8Encoding(false));
        return tmpConf;
    }

    private async Task<(int ExitCode, string Stderr)> RunRcloneStreamingAsync(
        string rclone, List<string> args, Action<string> onProgress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = rclone,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        ApplyProxyEnvironment(psi, UseSystemProxy);

        var errBuf = new StringBuilder();
        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) onProgress?.Invoke(e.Data.Trim()); };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            var line = e.Data.Trim();
            if (errBuf.Length < 4096) errBuf.AppendLine(line);
            onProgress?.Invoke(line);
        };
        proc.Start();
        _job.Assign(proc);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        try
        {
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw;
        }
        return (proc.ExitCode, errBuf.ToString());
    }

    public async Task<(int ExitCode, string Stdout, string Stderr)> RunRcloneOnceAsync(
        string rclone, string[] args, int timeoutMs, bool useSystemProxy = true, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = rclone,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        ApplyProxyEnvironment(psi, useSystemProxy);
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        _job.Assign(proc);
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeoutMs);
        try
        {
            await proc.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException("连接超时（20 秒），请检查网络、代理或 Endpoint");
        }
        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }

    public static string ShortenRcloneError(string stderr, string stdout, int exitCode)
    {
        var text = (stderr ?? "") + "\n" + (stdout ?? "");
        string hint =
            text.Contains("SignatureDoesNotMatch", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("InvalidAccessKeyId", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("403") ? "密钥错误或无权限（403）" :
            text.Contains("401") || text.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) ? "账号或密码错误（401）" :
            text.Contains("NoSuchBucket", StringComparison.OrdinalIgnoreCase) ? "桶不存在" :
            text.Contains("no such host", StringComparison.OrdinalIgnoreCase) ? "域名无法解析，请检查地址或网络" :
            text.Contains("dial", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("connection refused", StringComparison.OrdinalIgnoreCase) ? "网络连接失败，请检查网络、端口或代理" : "";
        var line = text.Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("20")) ?? "";
        var detail = Truncate(line, 120);
        if (hint.Length > 0 && detail.Length > 0) return hint + "：" + detail;
        if (hint.Length > 0) return hint;
        return detail.Length > 0 ? detail : $"rclone 退出代码 {exitCode}";
    }

    private static string Truncate(string s, int max) =>
        s == null ? "" : s.Length <= max ? s : s[..max] + "…";

    private static async Task<bool> WaitExitAsync(Process proc, int timeoutMs)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            await proc.WaitForExitAsync(cts.Token);
            return true;
        }
        catch { return proc.HasExited; }
    }

    public async Task UnmountAllAsync(IEnumerable<DriveConfig> drives)
    {
        await Task.WhenAll(drives.Select(d => UnmountAsync(d)));
    }

    private static int FreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string SafeExitCode(Process p)
    {
        try { return p.ExitCode.ToString(); } catch { return "?"; }
    }

    // ---------- Win32 Network Drive Ghost Cleanup ----------
    private const uint CONNECT_UPDATE_PROFILE = 0x00000001;
    private const uint DDD_REMOVE_DEFINITION = 0x00000002;
    private const int SHCNE_DRIVEREMOVED = 0x00000080;
    private const uint SHCNF_PATHW = 0x0005;

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2W(string lpName, uint dwFlags, bool fForce);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnectionW(string lpLocalName, StringBuilder lpRemoteName, ref int lpnLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DefineDosDeviceW(uint dwFlags, string lpDeviceName, string lpTargetPath);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, string dwItem1, IntPtr dwItem2);

    /// <summary>True if the drive letter is a disconnected SunDrive/WinFsp network mapping.</summary>
    public static bool IsStaleSunDriveMapping(string letter)
    {
        if (string.IsNullOrWhiteSpace(letter)) return false;
        try
        {
            var sb = new StringBuilder(512);
            int len = sb.Capacity;
            int rc = WNetGetConnectionW(letter.ToUpperInvariant() + ":", sb, ref len);
            if (rc is 0 or 1201)
            {
                var remote = sb.ToString();
                if (remote.Contains("SunDrive", StringComparison.OrdinalIgnoreCase))
                {
                    // 1201 = ERROR_CONNECTION_UNAVAIL (red-X disconnected): no need to touch Directory.Exists
                    if (rc == 1201) return true;
                    return !Directory.Exists(letter + ":\\");
                }
            }
        }
        catch { /* ignore */ }
        return false;
    }

    /// <summary>Force-remove any lingering WinFsp/MPR network drive mapping and notify
    /// Windows Explorer immediately so no red-X ghost drive remains in This PC.</summary>
    public static void DetachDriveLetter(string letter)
    {
        if (string.IsNullOrWhiteSpace(letter)) return;
        string dev = letter.Trim().ToUpperInvariant() + ":";
        try { WNetCancelConnection2W(dev, CONNECT_UPDATE_PROFILE, fForce: true); } catch { /* ignore */ }
        try { DefineDosDeviceW(DDD_REMOVE_DEFINITION, dev, null); } catch { /* ignore */ }
        try { SHChangeNotify(SHCNE_DRIVEREMOVED, SHCNF_PATHW, dev + "\\", IntPtr.Zero); } catch { /* ignore */ }
    }

    /// <summary>Clean any stale red-X SunDrive network drive mappings left by prior crashes.</summary>
    public static void CleanAllStaleSunDriveMappings()
    {
        for (char c = 'C'; c <= 'Z'; c++)
        {
            var letter = c.ToString();
            if (IsStaleSunDriveMapping(letter))
                DetachDriveLetter(letter);
        }
    }
}
