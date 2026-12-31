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
    private readonly FlowLayoutPanel _cards = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
        WrapContents = false, AutoScroll = true, BackColor = Theme.Background,
        Padding = new Padding(0, 0, 6, 0),
    };
    private readonly Label _detailTitle = new() { Font = Theme.Title, ForeColor = Theme.TextPrimary, AutoSize = true };
    private readonly Label _detailBody = new()
    {
        Font = Theme.Body, ForeColor = Theme.TextSecondary, AutoSize = false,
        Dock = DockStyle.Fill, Padding = new Padding(0, 10, 0, 0),
    };
    private readonly TextBox _log = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill, Font = Theme.Mono, BorderStyle = BorderStyle.None,
        BackColor = Theme.Card, ForeColor = Theme.TextPrimary,
    };
    private readonly PillButton _mountBtn = new() { Text = "挂载", Width = 128, Height = 42, Primary = true };
    private readonly PillButton _unmountBtn = new() { Text = "卸载", Width = 128, Height = 42 };
    private readonly PillButton _openBtn = new() { Text = "打开资源管理器", Width = 184, Height = 42 };
    private readonly IosToggle _autostartToggle = new() { Text = "开机自启", Width = 150 };
    private readonly NotifyIcon _tray = new();
    private readonly Timer _timer = new() { Interval = 1500 };
    private string _selectedId;
    private bool _reallyExit;

    private DriveConfig Selected =>
        _config.Drives.FirstOrDefault(d => d.Id == _selectedId);

    public MainForm()
    {
        Text = "SunDrive - 云存储挂载";
        Width = 980;
        Height = 720;
        MinimumSize = new Size(820, 560);
        StartPosition = FormStartPosition.CenterScreen;
        Theme.ApplyForm(this);
        Icon = Theme.LoadAppIcon();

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
                MountDrive(d, silent: true);
            RefreshList();
        };
    }

    // ---------- layout ----------
    private void BuildLayout()
    {
        // Header: large title + subtitle + version
        var header = new Panel { Dock = DockStyle.Top, Height = 96, BackColor = Theme.Background };
        var title = new Label
        {
            Text = "SunDrive", Font = Theme.LargeTitle, ForeColor = Theme.TextPrimary,
            AutoSize = true, Location = new Point(20, 14),
        };
        var subtitle = new Label
        {
            Text = "云存储挂载 · 读写不限盘数 · 无广告", Font = Theme.Body,
            ForeColor = Theme.TextSecondary, AutoSize = true, Location = new Point(22, 62),
        };
        var version = new Label
        {
            Text = "v0.2.1", Font = Theme.Caption, ForeColor = Theme.TextSecondary,
            AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        header.Controls.AddRange(new Control[] { title, subtitle, version });
        header.Resize += (_, _) =>
            version.Location = new Point(header.ClientSize.Width - version.PreferredWidth - 24, 24);

        // Toolbar
        var toolbar = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Theme.Background };
        var add = new PillButton { Text = "＋ 添加存储", Width = 144, Height = 42, Primary = true, Location = new Point(20, 7) };
        var edit = new PillButton { Text = "编辑", Width = 92, Height = 42, Location = new Point(172, 7) };
        var delete = new PillButton { Text = "删除", Width = 92, Height = 42, Danger = true, Location = new Point(274, 7) };
        var mountAll = new PillButton { Text = "全部挂载", Width = 124, Height = 42, Location = new Point(376, 7) };
        var unmountAll = new PillButton { Text = "全部卸载", Width = 124, Height = 42, Location = new Point(508, 7) };
        add.Click += (_, _) => AddDrive();
        edit.Click += (_, _) => EditDrive();
        delete.Click += (_, _) => DeleteDrive();
        mountAll.Click += (_, _) => { foreach (var d in _config.Drives) MountDrive(d); };
        unmountAll.Click += async (_, _) => await _manager.UnmountAllAsync(_config.Drives);
        _autostartToggle.Checked = _config.StartWithWindows;
        _autostartToggle.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        toolbar.Resize += (_, _) =>
            _autostartToggle.Location = new Point(
                toolbar.ClientSize.Width - _autostartToggle.Width - 20, 12);
        _autostartToggle.CheckedChanged += (_, _) =>
        {
            _config.StartWithWindows = _autostartToggle.Checked;
            SetAutostart(_autostartToggle.Checked);
            SaveConfig();
        };
        toolbar.Controls.AddRange(new Control[] { add, edit, delete, mountAll, unmountAll, _autostartToggle });

        // Left: drive cards
        var left = new Panel
        {
            Dock = DockStyle.Left, Width = 440, BackColor = Theme.Background,
            Padding = new Padding(20, 0, 10, 0),
        };
        var listLabel = new SectionLabel("我的存储") { Dock = DockStyle.Top };
        left.Controls.Add(_cards);
        left.Controls.Add(listLabel);
        _cards.Resize += (_, _) => LayoutCards();

        // Right: detail card + actions + hint
        var detailCard = new CardPanel { Dock = DockStyle.Top, Height = 210, Padding = new Padding(18) };
        detailCard.Controls.Add(_detailBody);
        detailCard.Controls.Add(_detailTitle);
        _detailTitle.Dock = DockStyle.Top;

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, Height = 58, BackColor = Theme.Background,
            Padding = new Padding(0, 14, 0, 0),
        };
        _mountBtn.Margin = new Padding(0, 0, 12, 0);
        _unmountBtn.Margin = new Padding(0, 0, 12, 0);
        _mountBtn.Click += (_, _) => { if (Selected != null) MountDrive(Selected); };
        _unmountBtn.Click += async (_, _) => { if (Selected != null) await _manager.UnmountAsync(Selected); };
        _openBtn.Click += (_, _) => OpenExplorer();
        actions.Controls.AddRange(new Control[] { _mountBtn, _unmountBtn, _openBtn });

        var hint = new Label
        {
            Dock = DockStyle.Top, Height = 64, Font = Theme.Caption,
            ForeColor = Theme.TextSecondary, Padding = new Padding(2, 10, 0, 0),
            Text = "挂载盘里删除文件等于删除云端文件，没有回收站，请谨慎。\n" +
                   "关闭窗口会最小化到系统托盘；右键托盘图标可退出。",
        };

        var right = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Theme.Background,
            Padding = new Padding(10, 26, 20, 0),
        };
        right.Controls.Add(hint);
        right.Controls.Add(actions);
        right.Controls.Add(detailCard);

        // Bottom: log card
        var logCard = new CardPanel
        {
            Dock = DockStyle.Bottom, Height = 168, Padding = new Padding(16, 10, 16, 12),
        };
        var logOuter = new Panel
        {
            Dock = DockStyle.Bottom, Height = 188, BackColor = Theme.Background,
            Padding = new Padding(20, 8, 20, 16),
        };
        var logLabel = new SectionLabel("日志") { Dock = DockStyle.Top, Margin = new Padding(0) };
        logCard.Controls.Add(_log);
        logCard.Controls.Add(logLabel);
        logOuter.Controls.Add(logCard);

        Controls.Add(right);
        Controls.Add(left);
        Controls.Add(logOuter);
        Controls.Add(toolbar);
        Controls.Add(header);
    }

    private void LayoutCards()
    {
        int width = Math.Max(280, _cards.ClientSize.Width - 8);
        foreach (Control c in _cards.Controls) c.Width = width;
    }

    private void BuildTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开主窗口", null, (_, _) => ShowWindow());
        menu.Items.Add("全部挂载", null, (_, _) => { foreach (var d in _config.Drives) MountDrive(d); });
        menu.Items.Add("全部卸载", null, async (_, _) => await _manager.UnmountAllAsync(_config.Drives));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());
        _tray.Icon = Icon;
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
                _config = Core.DeserializeConfig(File.ReadAllText(_manager.ConfigPath),
                    SecretProtector.Unprotect,
                    _ => AppendLog("有密钥无法解密（配置可能来自其他 Windows 账号），已清空该密钥，请重新填写"));
        }
        catch (Exception ex)
        {
            try // keep the broken file for recovery instead of overwriting it
            {
                if (File.Exists(_manager.ConfigPath))
                    File.Copy(_manager.ConfigPath, _manager.ConfigPath + ".bak", overwrite: true);
            }
            catch { /* best effort */ }
            MessageBox.Show("读取配置失败，将使用空配置（原文件已备份为 drives.json.bak）：\n" + ex.Message,
                "SunDrive", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _config = new AppConfig();
        }
    }

    private void SaveConfig()
    {
        Directory.CreateDirectory(_manager.AppDataDir);
        var tmp = _manager.ConfigPath + ".tmp";
        File.WriteAllText(tmp, Core.SerializeConfig(_config, SecretProtector.Protect));
        File.Move(tmp, _manager.ConfigPath, overwrite: true);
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
        _selectedId = drive.Id;
        RefreshList();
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
        _selectedId = copy.Id;
        RefreshList();
    }

    private async void DeleteDrive()
    {
        var drive = Selected;
        if (drive == null) return;
        if (MessageBox.Show(this, $"删除存储「{drive.Name}」？云端文件不会被删除。", "SunDrive",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        await _manager.UnmountAsync(drive); // flush cache & release letter first
        _config.Drives.Remove(drive);
        if (_selectedId == drive.Id) _selectedId = null;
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

    private void MountDrive(DriveConfig drive, bool silent = false)
    {
        if (!_manager.Mount(drive, _config, out var error))
        {
            AppendLog($"[{drive.Name}] {error}");
            if (silent) { RefreshList(); return; } // auto-mount: log only, no popups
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
        if (Selected == null && _config.Drives.Count > 0)
            _selectedId = _config.Drives[0].Id;
        _cards.SuspendLayout();
        _cards.Controls.Clear();
        if (_config.Drives.Count == 0)
        {
            var empty = new CardPanel { Height = 132, Margin = new Padding(0, 0, 0, 12), Padding = new Padding(20) };
            empty.Controls.Add(new Label
            {
                Text = "还没有存储\n\n点上方「添加存储」，填好 R2 / S3 / WebDAV / SFTP / FTP\n信息即可挂载为本地盘符，读写都可以。",
                Font = Theme.Body, ForeColor = Theme.TextSecondary, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
            });
            _cards.Controls.Add(empty);
        }
        foreach (var d in _config.Drives)
        {
            var row = new DriveCardRow(d, _manager.StateOf(d), d.Id == _selectedId)
            {
                Margin = new Padding(0, 0, 0, 12),
            };
            row.Click += (_, _) => { _selectedId = d.Id; RefreshList(); };
            row.DoubleClick += (_, _) => { _selectedId = d.Id; EditDrive(); };
            _cards.Controls.Add(row);
        }
        _cards.ResumeLayout();
        LayoutCards();
        RefreshDetail();
    }

    private void RefreshDetail()
    {
        var d = Selected;
        if (d == null)
        {
            _detailTitle.Text = "未选择存储";
            _detailBody.Text = _config.Drives.Count == 0
                ? "添加第一个存储后，这里会显示它的类型、盘符和挂载状态。"
                : "在左侧选择一个存储。";
            _mountBtn.Enabled = _unmountBtn.Enabled = _openBtn.Enabled = false;
            return;
        }
        var state = _manager.StateOf(d);
        _detailTitle.Text = d.Name;
        _detailBody.Text =
            $"类型：{StorageTypeNames.Display(d.Type)}    盘符：{d.DriveLetter}:    状态：{StateText(state)}\n\n" +
            $"远程路径：{Core.RemoteTarget(d)}\n" +
            $"模式：{(d.ReadOnly ? "只读" : "可读写")}    缓存上限：{d.CacheMaxSize}    " +
            $"开机自动挂载：{(d.AutoMount ? "是" : "否")}";
        _mountBtn.Enabled = state is MountState.Unmounted or MountState.Error;
        _unmountBtn.Enabled = state is MountState.Mounted or MountState.Mounting;
        _openBtn.Enabled = state == MountState.Mounted;
    }

    internal static string StateText(MountState s) => s switch
    {
        MountState.Mounted => "已挂载",
        MountState.Mounting => "挂载中",
        MountState.Error => "出错",
        _ => "未挂载",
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

    private async void ExitApp()
    {
        if (_manager.AnyMounted)
        {
            ShowWindow(); // dialog must be visible even when exiting from tray
            var result = MessageBox.Show(this, "还有存储正在挂载，退出前全部卸载吗？",
                "SunDrive", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (result == DialogResult.Cancel) return;
            if (result == DialogResult.Yes) await _manager.UnmountAllAsync(_config.Drives);
        }
        _reallyExit = true;
        _tray.Visible = false;
        Close();
    }

    /// <summary>One storage as an iOS-style white card row with status dot.</summary>
    private sealed class DriveCardRow : Panel
    {
        private readonly DriveConfig _drive;
        private readonly MountState _state;
        private readonly bool _selected;

        public DriveCardRow(DriveConfig drive, MountState state, bool selected)
        {
            _drive = drive;
            _state = state;
            _selected = selected;
            Height = 78;
            BackColor = Theme.Background;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            Theme.FillRounded(g, ClientRectangle, 14,
                _selected ? Theme.SelectedFill : Theme.Card,
                _selected ? Theme.Primary : Theme.Separator);

            float sc = DeviceDpi / 96f;
            int S(double v) => (int)Math.Round(v * sc);
            // drive letter badge
            var badge = new Rectangle(S(14), (Height - S(44)) / 2, S(44), S(44));
            Theme.FillRounded(g, badge, S(12), Theme.Primary);
            TextRenderer.DrawText(g, _drive.DriveLetter + ":", Theme.Font(13f, FontStyle.Bold),
                badge, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            int textX = S(72);
            var nameRect = new Rectangle(textX, S(12), Math.Max(40, Width - textX - S(118)), S(26));
            TextRenderer.DrawText(g, _drive.Name, Theme.BodyBold, nameRect, Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            var subRect = new Rectangle(textX, S(40), Math.Max(40, Width - textX - S(118)), S(22));
            TextRenderer.DrawText(g,
                $"{StorageTypeNames.Display(_drive.Type)} · {(_drive.ReadOnly ? "只读" : "可读写")}",
                Theme.Caption, subRect, Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            // status dot + text, right aligned
            var dotColor = _state switch
            {
                MountState.Mounted => Theme.Green,
                MountState.Mounting => Theme.Orange,
                MountState.Error => Theme.Red,
                _ => ColorTranslator.FromHtml("#C7C7CC"),
            };
            var status = StateText(_state);
            var statusSize = TextRenderer.MeasureText(status, Theme.Caption);
            int statusX = Width - statusSize.Width - S(16);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(dotColor))
                g.FillEllipse(brush, statusX - S(16), Height / 2 - S(5), S(10), S(10));
            TextRenderer.DrawText(g, status, Theme.Caption,
                new Rectangle(statusX, 0, statusSize.Width + 4, Height),
                _state == MountState.Error ? Theme.Red : Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }
    }
}
