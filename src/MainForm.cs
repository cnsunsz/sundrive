using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SunDrive;

public sealed class MainForm : Form
{
    private readonly RcloneManager _manager = new();
    private AppConfig _config = new();
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false };
    private readonly Label _detail = new() { AutoSize = false, Dock = DockStyle.Top, Height = 130, Padding = new Padding(10) };
    private readonly TextBox _log = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Bottom, Height = 150, Font = new Font("Consolas", 8.5f),
    };
    private readonly Button _mountBtn = new() { Text = "挂载", Width = 110, Height = 36 };
    private readonly Button _unmountBtn = new() { Text = "卸载", Width = 110, Height = 36 };
    private readonly Button _openBtn = new() { Text = "打开资源管理器", Width = 150, Height = 36 };
    private readonly CheckBox _autostartBox = new() { Text = "开机自启 SunDrive", AutoSize = true };
    private readonly NotifyIcon _tray = new();
    private readonly Timer _timer = new() { Interval = 1500 };
    private bool _reallyExit;

    private DriveConfig Selected =>
        _list.SelectedItems.Count > 0 ? (DriveConfig)_list.SelectedItems[0].Tag : null;

    public MainForm()
    {
        Text = "SunDrive - 云存储挂载";
        Width = 920;
        Height = 640;
        MinimumSize = new Size(760, 500);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        try { Icon = SystemIcons.Application; } catch { /* default icon */ }

        LoadConfig();
        BuildLayout();
        BuildTray();

        _manager.Log += msg => BeginInvoke(() => AppendLog(msg));
        _manager.StateChanged += () => BeginInvoke(RefreshList);
        _timer.Tick += (_, _) => _manager.RefreshStates(_config.Drives);
        _timer.Start();

        Shown += (_, _) =>
        {
            CheckDependencies();
            foreach (var d in _config.Drives.Where(d => d.AutoMount))
                MountDrive(d);
            RefreshList();
        };
    }

    // ---------- layout ----------
    private void BuildLayout()
    {
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(8) };
        var add = new Button { Text = "＋ 添加存储", Width = 120, Height = 34 };
        var edit = new Button { Text = "编辑", Width = 80, Height = 34 };
        var delete = new Button { Text = "删除", Width = 80, Height = 34 };
        var mountAll = new Button { Text = "全部挂载", Width = 100, Height = 34 };
        var unmountAll = new Button { Text = "全部卸载", Width = 100, Height = 34 };
        add.Click += (_, _) => AddDrive();
        edit.Click += (_, _) => EditDrive();
        delete.Click += (_, _) => DeleteDrive();
        mountAll.Click += (_, _) => { foreach (var d in _config.Drives) MountDrive(d); };
        unmountAll.Click += (_, _) => _manager.UnmountAll(_config.Drives);
        _autostartBox.Checked = _config.StartWithWindows;
        _autostartBox.Padding = new Padding(16, 8, 0, 0);
        _autostartBox.CheckedChanged += (_, _) =>
        {
            _config.StartWithWindows = _autostartBox.Checked;
            SetAutostart(_autostartBox.Checked);
            SaveConfig();
        };
        toolbar.Controls.AddRange(new Control[] { add, edit, delete, mountAll, unmountAll, _autostartBox });

        _list.Columns.Add("名称", 180);
        _list.Columns.Add("类型", 140);
        _list.Columns.Add("盘符", 60);
        _list.Columns.Add("状态", 110);
        _list.Dock = DockStyle.Fill;
        _list.SelectedIndexChanged += (_, _) => RefreshDetail();
        _list.DoubleClick += (_, _) => EditDrive();

        var left = new Panel { Dock = DockStyle.Left, Width = 500, Padding = new Padding(8, 0, 4, 8) };
        left.Controls.Add(_list);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, Padding = new Padding(10, 6, 0, 0) };
        _mountBtn.Click += (_, _) => { if (Selected != null) MountDrive(Selected); };
        _unmountBtn.Click += (_, _) => { if (Selected != null) _manager.Unmount(Selected); };
        _openBtn.Click += (_, _) => OpenExplorer();
        actions.Controls.AddRange(new Control[] { _mountBtn, _unmountBtn, _openBtn });

        var hint = new Label
        {
            Dock = DockStyle.Top, Height = 70, Padding = new Padding(10),
            ForeColor = Color.Gray,
            Text = "读写不限盘数、无广告。挂载盘里删除文件等于删除云端文件，没有回收站，请谨慎。\n" +
                   "关闭窗口会最小化到系统托盘；右键托盘图标可退出。",
        };

        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(hint);
        right.Controls.Add(actions);
        right.Controls.Add(_detail);

        Controls.Add(right);
        Controls.Add(left);
        Controls.Add(_log);
        Controls.Add(toolbar);
    }

    private void BuildTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开主窗口", null, (_, _) => ShowWindow());
        menu.Items.Add("全部挂载", null, (_, _) => { foreach (var d in _config.Drives) MountDrive(d); });
        menu.Items.Add("全部卸载", null, (_, _) => _manager.UnmountAll(_config.Drives));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());
        _tray.Icon = SystemIcons.Application;
        _tray.Text = "SunDrive";
        _tray.ContextMenuStrip = menu;
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => ShowWindow();
    }

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    // ---------- config ----------
    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_manager.ConfigPath))
                _config = Core.DeserializeConfig(File.ReadAllText(_manager.ConfigPath), SecretProtector.Unprotect);
        }
        catch (Exception ex)
        {
            MessageBox.Show("读取配置失败，将使用空配置：\n" + ex.Message, "SunDrive",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _config = new AppConfig();
        }
    }

    private void SaveConfig()
    {
        Directory.CreateDirectory(_manager.AppDataDir);
        File.WriteAllText(_manager.ConfigPath, Core.SerializeConfig(_config, SecretProtector.Protect));
        _manager.WriteRcloneConf(_config);
    }

    private static void SetAutostart(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        if (key == null) return;
        if (enabled) key.SetValue("SunDrive", "\"" + Application.ExecutablePath + "\"");
        else key.DeleteValue("SunDrive", throwOnMissingValue: false);
    }

    // ---------- drives ----------
    private void AddDrive()
    {
        var drive = new DriveConfig { DriveLetter = NextFreeLetter() };
        using var form = new EditDriveForm(drive, _config.Drives.Select(d => d.DriveLetter));
        if (form.ShowDialog(this) != DialogResult.OK) return;
        _config.Drives.Add(drive);
        SaveConfig();
        RefreshList();
        SelectDrive(drive);
    }

    private void EditDrive()
    {
        var drive = Selected;
        if (drive == null) return;
        if (_manager.StateOf(drive) is MountState.Mounted or MountState.Mounting)
        {
            MessageBox.Show(this, "请先卸载再编辑这个存储。", "SunDrive",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var copy = drive.Clone();
        using var form = new EditDriveForm(copy, _config.Drives.Select(d => d.DriveLetter));
        if (form.ShowDialog(this) != DialogResult.OK) return;
        var index = _config.Drives.IndexOf(drive);
        _config.Drives[index] = copy;
        SaveConfig();
        RefreshList();
        SelectDrive(copy);
    }

    private void DeleteDrive()
    {
        var drive = Selected;
        if (drive == null) return;
        if (MessageBox.Show(this, $"删除存储「{drive.Name}」？云端文件不会被删除。", "SunDrive",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _manager.Unmount(drive);
        _config.Drives.Remove(drive);
        SaveConfig();
        RefreshList();
    }

    private string NextFreeLetter()
    {
        var used = new HashSet<string>(_config.Drives.Select(d => d.DriveLetter), StringComparer.OrdinalIgnoreCase);
        for (char c = 'R'; c <= 'Z'; c++)
            if (!used.Contains(c.ToString()) && !Directory.Exists(c + ":\\")) return c.ToString();
        for (char c = 'C'; c < 'R'; c++)
            if (!used.Contains(c.ToString()) && !Directory.Exists(c + ":\\")) return c.ToString();
        return "R";
    }

    private void MountDrive(DriveConfig drive)
    {
        if (!_manager.Mount(drive, _config, out var error))
        {
            AppendLog($"[{drive.Name}] {error}");
            if (error.Contains("rclone.exe")) OfferDownload("rclone", "https://rclone.org/downloads/");
            else if (error.Contains("WinFsp")) OfferDownload("WinFsp", "https://winfsp.dev/rel/");
            else MessageBox.Show(this, error, "SunDrive", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        RefreshList();
    }

    private void OpenExplorer()
    {
        var drive = Selected;
        if (drive == null) return;
        if (_manager.StateOf(drive) != MountState.Mounted)
        {
            MessageBox.Show(this, "这个存储还没有挂载成功。", "SunDrive",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", drive.DriveLetter + ":\\") { UseShellExecute = true });
    }

    // ---------- dependencies ----------
    private void CheckDependencies()
    {
        if (RcloneManager.FindRclone() == null)
            OfferDownload("rclone", "https://rclone.org/downloads/");
        else if (!RcloneManager.IsWinFspInstalled())
            OfferDownload("WinFsp", "https://winfsp.dev/rel/");
    }

    private void OfferDownload(string name, string url)
    {
        var result = MessageBox.Show(this,
            $"未检测到 {name}，SunDrive 需要它才能挂载。\n现在打开下载页面吗？\n{url}",
            "SunDrive", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (result == DialogResult.Yes)
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    // ---------- refresh ----------
    private void RefreshList()
    {
        var selectedId = Selected?.Id;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var d in _config.Drives)
        {
            var item = new ListViewItem(new[]
            {
                d.Name,
                StorageTypeNames.Display(d.Type),
                d.DriveLetter + ":",
                StateText(_manager.StateOf(d)),
            }) { Tag = d };
            if (_manager.StateOf(d) == MountState.Mounted) item.ForeColor = Color.DarkGreen;
            if (_manager.StateOf(d) == MountState.Error) item.ForeColor = Color.DarkRed;
            _list.Items.Add(item);
            if (d.Id == selectedId) item.Selected = true;
        }
        _list.EndUpdate();
        RefreshDetail();
    }

    private void SelectDrive(DriveConfig drive)
    {
        foreach (ListViewItem item in _list.Items)
            item.Selected = ((DriveConfig)item.Tag).Id == drive.Id;
    }

    private void RefreshDetail()
    {
        var d = Selected;
        if (d == null)
        {
            _detail.Text = _config.Drives.Count == 0
                ? "还没有存储。点左上角「添加存储」，填好 R2 / S3 / WebDAV / SFTP / FTP 信息即可挂载为本地盘符，读写都可以。"
                : "在左侧选择一个存储。";
            _mountBtn.Enabled = _unmountBtn.Enabled = _openBtn.Enabled = false;
            return;
        }
        var state = _manager.StateOf(d);
        _detail.Text =
            $"{d.Name}\n" +
            $"类型：{StorageTypeNames.Display(d.Type)}    盘符：{d.DriveLetter}:    状态：{StateText(state)}\n" +
            $"远程路径：{Core.RemoteTarget(d)}\n" +
            $"模式：{(d.ReadOnly ? "只读" : "可读写")}    缓存上限：{d.CacheMaxSize}    " +
            $"开机自动挂载：{(d.AutoMount ? "是" : "否")}";
        _mountBtn.Enabled = state is MountState.Unmounted or MountState.Error;
        _unmountBtn.Enabled = state is MountState.Mounted or MountState.Mounting;
        _openBtn.Enabled = state == MountState.Mounted;
    }

    private static string StateText(MountState s) => s switch
    {
        MountState.Mounted => "● 已挂载",
        MountState.Mounting => "◐ 挂载中",
        MountState.Error => "✕ 出错",
        _ => "○ 未挂载",
    };

    private void AppendLog(string msg)
    {
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
    }

    // ---------- close / exit ----------
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(2000, "SunDrive", "已最小化到托盘，挂载保持运行。右键托盘图标退出。",
                ToolTipIcon.Info);
            return;
        }
        base.OnFormClosing(e);
    }

    private void ExitApp()
    {
        if (_manager.AnyMounted)
        {
            var result = MessageBox.Show(this, "还有存储正在挂载，退出前全部卸载吗？",
                "SunDrive", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (result == DialogResult.Cancel) return;
            if (result == DialogResult.Yes) _manager.UnmountAll(_config.Drives);
        }
        _reallyExit = true;
        _tray.Visible = false;
        Close();
    }
}
