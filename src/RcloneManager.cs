using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace SunDrive;

public enum MountState { Unmounted, Mounting, Mounted, Error }

/// <summary>Owns the rclone mount processes, one per drive.</summary>
public sealed class RcloneManager
{
    private readonly Dictionary<string, Process> _processes = new();
    private readonly Dictionary<string, MountState> _states = new();

    public event Action<string> Log;
    public event Action StateChanged;

    public string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SunDrive");
    public string ConfigPath => Path.Combine(AppDataDir, "drives.json");
    public string RcloneConfPath => Path.Combine(AppDataDir, "rclone.conf");

    public MountState StateOf(DriveConfig d) =>
        _states.TryGetValue(d.Id, out var s) ? s : MountState.Unmounted;

    public bool AnyMounted => _processes.Count > 0;

    /// <summary>Find rclone.exe: next to SunDrive.exe first, then PATH.</summary>
    public static string FindRclone()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "rclone.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir.Trim(), "rclone.exe");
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
        return key != null;
    }

    public void WriteRcloneConf(AppConfig config)
    {
        Directory.CreateDirectory(AppDataDir);
        File.WriteAllText(RcloneConfPath, Core.BuildRcloneConf(config.Drives));
    }

    public bool Mount(DriveConfig drive, AppConfig config, out string error)
    {
        error = null;
        if (_processes.ContainsKey(drive.Id)) return true;

        var rclone = FindRclone();
        if (rclone == null) { error = "找不到 rclone.exe"; return false; }
        if (!IsWinFspInstalled()) { error = "未检测到 WinFsp"; return false; }
        if (Directory.Exists(drive.DriveLetter + ":\\"))
        {
            error = $"盘符 {drive.DriveLetter}: 已被占用，请换一个盘符";
            return false;
        }

        WriteRcloneConf(config);
        var args = Core.BuildMountArgs(drive, RcloneConfPath);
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
            // If we still track it, rclone died on its own -> error state.
            if (_processes.Remove(drive.Id))
            {
                _states[drive.Id] = MountState.Error;
                Log?.Invoke($"[{drive.Name}] rclone 进程已退出（代码 {SafeExitCode(proc)}），挂载失败或已断开");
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
            return false;
        }

        _processes[drive.Id] = proc;
        _states[drive.Id] = MountState.Mounting;
        Log?.Invoke($"[{drive.Name}] 正在挂载到 {drive.DriveLetter}: ...");
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>Called periodically by the UI: Mounting -> Mounted once the
    /// drive letter actually appears.</summary>
    public void RefreshStates(IEnumerable<DriveConfig> drives)
    {
        bool changed = false;
        foreach (var d in drives)
        {
            if (StateOf(d) == MountState.Mounting && Directory.Exists(d.DriveLetter + ":\\"))
            {
                _states[d.Id] = MountState.Mounted;
                Log?.Invoke($"[{d.Name}] 已挂载到 {d.DriveLetter}:");
                changed = true;
            }
        }
        if (changed) StateChanged?.Invoke();
    }

    public void Unmount(DriveConfig drive)
    {
        if (!_processes.TryGetValue(drive.Id, out var proc))
        {
            _states[drive.Id] = MountState.Unmounted;
            StateChanged?.Invoke();
            return;
        }
        _processes.Remove(drive.Id); // so Exited handler doesn't flag an error
        try
        {
            if (!proc.HasExited)
            {
                // rclone mount has no graceful shutdown API; closing its main
                // window (none, hidden) then terminating is the standard way.
                // --vfs-cache-mode full flushes dirty files on a timer, and
                // rclone handles SIGTERM-style termination by unmounting.
                proc.CloseMainWindow();
                if (!proc.WaitForExit(3000))
                    proc.Kill(entireProcessTree: true);
                proc.WaitForExit(5000);
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke($"[{drive.Name}] 卸载时出错：{ex.Message}");
        }
        _states[drive.Id] = MountState.Unmounted;
        Log?.Invoke($"[{drive.Name}] 已卸载");
        StateChanged?.Invoke();
    }

    public void UnmountAll(IEnumerable<DriveConfig> drives)
    {
        foreach (var d in drives) Unmount(d);
    }

    private static string SafeExitCode(Process p)
    {
        try { return p.ExitCode.ToString(); } catch { return "?"; }
    }
}
