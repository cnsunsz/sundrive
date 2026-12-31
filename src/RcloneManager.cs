using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SunDrive;

public enum MountState { Unmounted, Mounting, Mounted, Error }

/// <summary>Owns the rclone mount processes, one per drive.
///
/// Mounting is only reported as Mounted once the drive letter actually
/// appears; if it does not appear within the timeout the process is
/// cleaned up and the state becomes Error (rclone can hang retrying bad
/// credentials, which used to leave the UI in "挂载中" forever).
///
/// Unmount asks rclone's local RC API (127.0.0.1, random port + password)
/// to unmount gracefully so the VFS write cache flushes, and only kills
/// the process if that fails. All waiting is async: the UI never freezes.</summary>
public sealed class RcloneManager
{
    private static readonly TimeSpan MountTimeout = TimeSpan.FromSeconds(45);

    private readonly Dictionary<string, Process> _processes = new();
    private readonly Dictionary<string, MountState> _states = new();
    private readonly Dictionary<string, DateTime> _mountStarted = new();
    private readonly Dictionary<string, (int Port, string Pass)> _rc = new();
    private readonly object _gate = new();

    public event Action<string> Log;
    public event Action StateChanged;

    public string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SunDrive");
    public string ConfigPath => Path.Combine(AppDataDir, "drives.json");
    public string RcloneConfPath => Path.Combine(AppDataDir, "rclone.conf");

    public MountState StateOf(DriveConfig d)
    {
        lock (_gate) return _states.TryGetValue(d.Id, out var s) ? s : MountState.Unmounted;
    }

    public bool AnyMounted { get { lock (_gate) return _processes.Count > 0; } }

    /// <summary>Find rclone.exe: next to SunDrive.exe first, then PATH.</summary>
    public static string FindRclone()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "rclone.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir.Trim().Trim('"'), "rclone.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static bool IsWinFspInstalled()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (Directory.Exists(Path.Combine(pf, "WinFsp"))) return true;
        if (!string.IsNullOrEmpty(pf86) && Directory.Exists(Path.Combine(pf86, "WinFsp"))) return true;
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WinFsp");
        if (key != null) return true;
        using var key32 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\WinFsp");
        return key32 != null;
    }

    /// <summary>True if the drive letter exists right now. Uses drive
    /// enumeration (fast, never blocks on a hung network drive).</summary>
    public static bool DriveLetterExists(string letter)
    {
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
        // Write-then-replace so a crash mid-write cannot corrupt the conf
        // that running mounts / the next start rely on.
        var tmp = RcloneConfPath + ".tmp";
        File.WriteAllText(tmp, Core.BuildRcloneConf(config.Drives));
        File.Move(tmp, RcloneConfPath, overwrite: true);
    }

    public bool Mount(DriveConfig drive, AppConfig config, out string error)
    {
        error = null;
        lock (_gate)
        {
            if (_processes.ContainsKey(drive.Id)) return true; // already mounting/mounted
        }

        var rclone = FindRclone();
        if (rclone == null) { error = "找不到 rclone.exe"; return false; }
        if (!IsWinFspInstalled()) { error = "未检测到 WinFsp"; return false; }

        // Another configured drive already using this letter?
        var clash = config.Drives.FirstOrDefault(d => d.Id != drive.Id &&
            string.Equals(d.DriveLetter, drive.DriveLetter, StringComparison.OrdinalIgnoreCase) &&
            StateOf(d) is MountState.Mounted or MountState.Mounting);
        if (clash != null)
        {
            error = $"盘符 {drive.DriveLetter}: 正被存储「{clash.Name}」使用";
            return false;
        }
        if (DriveLetterExists(drive.DriveLetter))
        {
            error = $"盘符 {drive.DriveLetter}: 已被占用，请换一个盘符";
            return false;
        }

        WriteRcloneConf(config);
        int rcPort = FreeLoopbackPort();
        string rcPass = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var args = Core.BuildMountArgs(drive, RcloneConfPath, rcPort, rcPass);
        var psi = new ProcessStartInfo
        {
            FileName = rclone,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) Log?.Invoke($"[{drive.Name}] {e.Data}"); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Log?.Invoke($"[{drive.Name}] {e.Data}"); };
        proc.Exited += (_, _) =>
        {
            bool tracked;
            lock (_gate)
            {
                tracked = _processes.Remove(drive.Id);
                _rc.Remove(drive.Id);
                _mountStarted.Remove(drive.Id);
                if (tracked) _states[drive.Id] = MountState.Error;
            }
            if (tracked)
            {
                Log?.Invoke($"[{drive.Name}] rclone 进程已退出（代码 {SafeExitCode(proc)}），挂载失败或已断开。上面日志里有具体原因。");
                StateChanged?.Invoke();
            }
        };

        try
        {
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            error = "启动 rclone 失败：" + ex.Message;
            proc.Dispose();
            return false;
        }

        lock (_gate)
        {
            _processes[drive.Id] = proc;
            _rc[drive.Id] = (rcPort, rcPass);
            _mountStarted[drive.Id] = DateTime.UtcNow;
            _states[drive.Id] = MountState.Mounting;
        }
        Log?.Invoke($"[{drive.Name}] 正在挂载到 {drive.DriveLetter}: ...");
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>Called periodically by the UI.
    /// Mounting -> Mounted once the letter appears; Mounting past the
    /// timeout -> kill + Error; Mounted but letter gone -> Error
    /// (never show a fake green dot).</summary>
    public void RefreshStates(IEnumerable<DriveConfig> drives)
    {
        bool changed = false;
        foreach (var d in drives)
        {
            var state = StateOf(d);
            if (state == MountState.Mounting)
            {
                if (DriveLetterExists(d.DriveLetter))
                {
                    lock (_gate) { _states[d.Id] = MountState.Mounted; _mountStarted.Remove(d.Id); }
                    Log?.Invoke($"[{d.Name}] 已挂载到 {d.DriveLetter}:");
                    changed = true;
                }
                else if (_mountStarted.TryGetValue(d.Id, out var started) &&
                         DateTime.UtcNow - started > MountTimeout)
                {
                    Log?.Invoke($"[{d.Name}] 挂载超时（{MountTimeout.TotalSeconds:0} 秒盘符未出现），已停止 rclone。请看上面日志检查账号/网络。");
                    _ = UnmountAsync(d, markError: true);
                    changed = true;
                }
            }
            else if (state == MountState.Mounted && !DriveLetterExists(d.DriveLetter))
            {
                lock (_gate) _states[d.Id] = MountState.Error;
                Log?.Invoke($"[{d.Name}] 盘符 {d.DriveLetter}: 已消失，挂载可能已断开");
                changed = true;
            }
        }
        if (changed) StateChanged?.Invoke();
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
                StateChanged?.Invoke();
                return;
            }
            _processes.Remove(drive.Id); // Exited handler must not flag an error
            _rc.TryGetValue(drive.Id, out rc);
            _rc.Remove(drive.Id);
            _mountStarted.Remove(drive.Id);
        }

        try
        {
            if (!proc.HasExited)
            {
                bool graceful = rc.Port > 0 && await TryRcUnmountAsync(drive, rc.Port, rc.Pass);
                if (!graceful || !await WaitExitAsync(proc, 10000))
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
        finally { proc.Dispose(); }

        lock (_gate) _states[drive.Id] = markError ? MountState.Error : MountState.Unmounted;
        if (!markError) Log?.Invoke($"[{drive.Name}] 已卸载");
        StateChanged?.Invoke();
    }

    /// <summary>Ask rclone (local RC API) to unmount, which flushes the
    /// VFS write cache before exiting. True if the request was accepted.</summary>
    private async Task<bool> TryRcUnmountAsync(DriveConfig drive, int port, string pass)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes("sundrive:" + pass));
            http.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", auth);
            var body = new StringContent(
                $"{{\"mountPoint\":\"{drive.DriveLetter}:\"}}", Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync($"http://127.0.0.1:{port}/mount/unmount", body);
            if (resp.IsSuccessStatusCode) return true;
            Log?.Invoke($"[{drive.Name}] 优雅卸载请求被拒绝（{(int)resp.StatusCode}），将直接停止 rclone");
            return false;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"[{drive.Name}] 优雅卸载失败（{ex.Message}），将直接停止 rclone");
            return false;
        }
    }

    private static async Task<bool> WaitExitAsync(Process proc, int timeoutMs)
    {
        try
        {
            using var cts = new System.Threading.CancellationTokenSource(timeoutMs);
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
}
