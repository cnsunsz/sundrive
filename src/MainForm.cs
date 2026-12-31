using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SunDrive;

public sealed class MainForm : Form
{
    public const string AppVersion = "v0.5.1";
    private const int MaxLogLines = 800;

    private readonly RcloneManager _manager = new();
    private AppConfig _config = new();
    private readonly List<string> _logLines = new();
    private readonly ToolTip _tips = new();

    // Header
    private readonly HeaderBar _header = new();
    private readonly PillButton _themeBtn = new() { Variant = ButtonVariant.Secondary, IconOnly = true, Glyph = GlyphKind.Moon };
    private readonly IosToggle _proxyToggle = new() { Text = "系统代理" };
    private readonly IosToggle _autostartToggle = new() { Text = "开机自启" };

    // Toolbar
    private readonly PillButton _addBtn = new() { Text = "添加存储", Variant = ButtonVariant.Primary, Glyph = GlyphKind.Plus };
    private readonly PillButton _editBtn = new() { Text = "编辑", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Edit };
    private readonly PillButton _deleteBtn = new() { Text = "删除", Variant = ButtonVariant.Danger, Glyph = GlyphKind.Trash };
    private readonly PillButton _cacheDirBtn = new() { Text = "缓存目录", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Folder };
    private readonly PillButton _mountAllBtn = new() { Text = "全部挂载", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Play };
    private readonly PillButton _unmountAllBtn = new() { Text = "全部卸载", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Stop };

    // Left drive list
    private readonly SectionLabel _listHeader = new("我的存储");
    private readonly Panel _cardsHost = new() { AutoScroll = true };
    private readonly List<DriveCardRow> _cardRows = new();
    private EmptyListCard _emptyCard;

    // Right detail dashboard
    private readonly CardPanel _detailCard = new();
    private readonly DetailDashboard _detailCanvas = new();
    private readonly PillButton _mountBtn = new() { Text = "挂载", Variant = ButtonVariant.Primary, Glyph = GlyphKind.Play };
    private readonly PillButton _unmountBtn = new() { Text = "卸载", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Stop };
    private readonly PillButton _openBtn = new() { Text = "资源管理器", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Folder };
    private readonly PillButton _organizeBtn = new() { Text = "云端直移/复制", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Cloud };
    private readonly PillButton _testBtn = new() { Text = "测试连接", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Plug };
    private readonly NoticeBanner _notice = new();

    // Bottom collapsible log drawer
    private readonly CardPanel _logCard = new();
    private readonly LogHeaderBar _logHeader = new();
    private readonly PillButton _copyLogBtn = new() { Text = "复制", Variant = ButtonVariant.Ghost, Glyph = GlyphKind.Copy };
    private readonly PillButton _clearLogBtn = new() { Text = "清空", Variant = ButtonVariant.Ghost, Glyph = GlyphKind.Clear };
    private readonly TextBox _logBox = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None,
        WordWrap = false,
    };

    // Floating toast & tray
    private readonly ToastBanner _toast = new();
    private readonly NotifyIcon _tray = new();
    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 1500 };

    private readonly bool _startMinimized;
    private string _selectedId;
    private bool _reallyExit;
    private bool _logExpanded = true;
    private float _logExpandAnim = 1f;
    private bool _spinnerSubscribed;
    private float _spinnerAngle;
    private float _pulsePhase;
    private bool _testingSelected;
    private bool _syncingToggle;
    private bool _exiting;
    private readonly HashSet<string> _deletingIds = new();

    private DriveConfig Selected => _config.Drives.FirstOrDefault(d => d.Id == _selectedId);
    private int U(double v) => Theme.Scale(this, v);

    public MainForm(bool startMinimized = false)
    {
        _startMinimized = startMinimized;
        Text = "SunDrive - 云存储挂载";
        StartPosition = FormStartPosition.CenterScreen;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);

        LoadConfig();
        _manager.UseSystemProxy = _config.UseSystemProxy;
        Theme.SetDarkMode(_config.DarkMode);
        _logExpanded = _config.LogExpanded;
        _logExpandAnim = _logExpanded ? 1f : 0f;

        Theme.ApplyForm(this);
        Icon = Theme.LoadAppIcon();

        // DPI-aware initial window size clamped to current screen working area
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Width = Math.Min(U(1060), wa.Width - U(40));
        Height = Math.Min(U(750), wa.Height - U(40));
        MinimumSize = new Size(Math.Min(U(840), wa.Width - U(40)), Math.Min(U(580), wa.Height - U(40)));
        KeyPreview = true;
        KeyDown += OnMainKeyDown;

        BuildControls();
        BuildTray();
        ApplyThemeColors();

        Theme.ThemeChanged += OnThemeChanged;
        _manager.Log += msg => SafeUi(() => AppendLog(msg));
        _manager.StateChanged += () => SafeUi(() => { RefreshAll(); SyncSpinnerLoop(); });
        _manager.StatsUpdated += () => SafeUi(() => { UpdateDetailData(); });
        _pollTimer.Tick += (_, _) => _manager.RefreshStates(_config.Drives);
        _pollTimer.Start();

        Resize += (_, _) => LayoutAll();
        DpiChanged += (_, _) => { LayoutAll(); Invalidate(true); };

        if (!_startMinimized) Opacity = 0;

        Shown += (_, _) =>
        {
            LayoutAll();
            if (_startMinimized)
            {
                Hide();
            }
            else
            {
                Animator.Animate((this, "fadein"), 0f, 1f, 220, v =>
                {
                    if (!IsDisposed) Opacity = v;
                }, Animator.EaseOutCubic);
            }

            CheckDependencies();
            foreach (var d in _config.Drives.Where(d => d.AutoMount))
                MountDrive(d, silent: true);
            RefreshAll();
            SyncSpinnerLoop();
        };
    }

    private void OnMainKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.N) { AddDrive(); e.Handled = true; }
        else if (e.Control && e.KeyCode == Keys.E && _editBtn.Enabled) { EditDrive(); e.Handled = true; }
        else if (e.Control && e.KeyCode == Keys.L) { ToggleLogDrawer(); e.Handled = true; }
    }

    private void SafeUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }
        catch { /* form closing */ }
    }

    // ---------- Build Controls ----------
    private void BuildControls()
    {
        // Header
        _header.AppIcon = Icon;
        _header.VersionText = AppVersion;
        _themeBtn.Click += (_, _) =>
        {
            _config.DarkMode = !Theme.IsDark;
            Theme.SetDarkMode(_config.DarkMode);
            SaveConfig();
            _toast.ShowToast(Theme.IsDark ? "已切换至深色模式" : "已切换至浅色模式");
        };
        _tips.SetToolTip(_themeBtn, "切换浅色 / 深色主题");

        _syncingToggle = true;
        _proxyToggle.Checked = _config.UseSystemProxy;
        _autostartToggle.Checked = _config.StartWithWindows;
        _syncingToggle = false;

        var (_, sysProxy) = RcloneManager.GetWindowsSystemProxy();
        _tips.SetToolTip(_proxyToggle, string.IsNullOrEmpty(sysProxy)
            ? "开启后 rclone 会自动继承 Windows 系统代理（当前未检测到系统代理）"
            : $"开启后 rclone 自动继承系统代理（当前检测到：{sysProxy}），重新挂载生效");

        _proxyToggle.CheckedChanged += (_, _) =>
        {
            if (_syncingToggle) return;
            _config.UseSystemProxy = _proxyToggle.Checked;
            _manager.UseSystemProxy = _config.UseSystemProxy;
            SaveConfig();
            var (_, detected) = RcloneManager.GetWindowsSystemProxy();
            _toast.ShowToast(_proxyToggle.Checked
                ? (string.IsNullOrEmpty(detected) ? "已开启跟随系统代理（当前未启用系统代理）" : $"已开启系统代理（{detected}），重新挂载生效")
                : "已关闭系统代理（将直连云端），重新挂载生效");
        };

        _autostartToggle.CheckedChanged += (_, _) =>
        {
            if (_syncingToggle) return;
            _config.StartWithWindows = _autostartToggle.Checked;
            bool ok = SetAutostart(_autostartToggle.Checked);
            SaveConfig();
            if (ok)
                _toast.ShowToast(_autostartToggle.Checked ? "已开启开机自启（后台静默启动）" : "已关闭开机自启");
            else
                _toast.ShowToast("写入启动项失败，请检查权限", isError: true);
        };

        Controls.Add(_header);
        Controls.Add(_themeBtn);
        Controls.Add(_proxyToggle);
        Controls.Add(_autostartToggle);

        // Toolbar
        _addBtn.Click += (_, _) => AddDrive();
        _editBtn.Click += (_, _) => EditDrive();
        _deleteBtn.Click += (_, _) => DeleteDrive();
        _cacheDirBtn.Click += (_, _) => ConfigureGlobalCacheDir();
        UpdateCacheDirTooltip();
        _mountAllBtn.Click += (_, _) =>
        {
            int count = 0;
            foreach (var d in _config.Drives)
            {
                if (_manager.StateOf(d) is MountState.Unmounted or MountState.Error)
                {
                    MountDrive(d);
                    count++;
                }
            }
            if (count > 0) _toast.ShowToast($"正在挂载 {count} 个存储…");
        };
        _unmountAllBtn.Click += async (_, _) =>
        {
            _toast.ShowToast("正在优雅卸载所有存储…");
            await _manager.UnmountAllAsync(_config.Drives);
            _toast.ShowToast("已全部卸载");
        };

        Controls.Add(_addBtn);
        Controls.Add(_editBtn);
        Controls.Add(_deleteBtn);
        Controls.Add(_cacheDirBtn);
        Controls.Add(_mountAllBtn);
        Controls.Add(_unmountAllBtn);

        // Left drive list
        Controls.Add(_listHeader);
        Controls.Add(_cardsHost);

        // Right detail dashboard
        _mountBtn.Click += (_, _) => { if (Selected != null) MountDrive(Selected); };
        _unmountBtn.Click += async (_, _) => { if (Selected != null) await _manager.UnmountAsync(Selected); };
        _openBtn.Click += (_, _) => OpenExplorer();
        _organizeBtn.Click += (_, _) => OpenCloudOrganizer();
        _testBtn.Click += async (_, _) => await TestSelectedDriveAsync();

        _tips.SetToolTip(_organizeBtn, "直接调用云端服务端 API 移动、复制与重命名文件/文件夹（0 本地流量）");

        _detailCard.Controls.Add(_detailCanvas);
        _detailCard.Controls.Add(_mountBtn);
        _detailCard.Controls.Add(_unmountBtn);
        _detailCard.Controls.Add(_openBtn);
        _detailCard.Controls.Add(_organizeBtn);
        _detailCard.Controls.Add(_testBtn);
        Controls.Add(_detailCard);
        Controls.Add(_notice);

        // Bottom log drawer
        _logHeader.Click += (_, _) => ToggleLogDrawer();
        _copyLogBtn.Click += (_, _) =>
        {
            if (_logLines.Count == 0) { _toast.ShowToast("暂无日志可复制"); return; }
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, _logLines));
                _toast.ShowToast($"已复制 {_logLines.Count} 条日志");
            }
            catch (Exception ex) { _toast.ShowToast("复制失败：" + ex.Message, isError: true); }
        };
        _clearLogBtn.Click += (_, _) =>
        {
            _logLines.Clear();
            _logBox.Clear();
            _logHeader.LineCount = 0;
            _logHeader.Invalidate();
            _toast.ShowToast("日志已清空");
        };

        _logBox.Font = Theme.Mono;
        _logCard.Controls.Add(_logHeader);
        _logCard.Controls.Add(_copyLogBtn);
        _logCard.Controls.Add(_clearLogBtn);
        _logCard.Controls.Add(_logBox);
        Controls.Add(_logCard);

        // Floating toast on top
        Controls.Add(_toast);
        _toast.BringToFront();
    }

    // ---------- Explicit DPI Layout ----------
    private void LayoutAll()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;

        int pad = U(20);
        int w = ClientSize.Width;
        int h = ClientSize.Height;

        // 1. Header bar
        int headerH = U(66);
        int toggleW = _autostartToggle.MeasurePreferredWidth();
        int proxyW = _proxyToggle.MeasurePreferredWidth();
        int toggleH = U(32);
        int themeBtnSz = U(34);
        int rightX = w - pad;

        _autostartToggle.SetBounds(rightX - toggleW, U(17), toggleW, toggleH);
        rightX -= toggleW + U(12);
        _proxyToggle.SetBounds(rightX - proxyW, U(17), proxyW, toggleH);
        rightX -= proxyW + U(12);
        _themeBtn.SetBounds(rightX - themeBtnSz, U(16), themeBtnSz, themeBtnSz);
        rightX -= themeBtnSz + U(12);
        _header.SetBounds(pad, U(6), Math.Max(U(200), rightX - pad), headerH);

        // 2. Toolbar
        int toolY = headerH + U(12);
        int btnH = U(36);
        int gap = U(8);

        int x = pad;
        int addW = _addBtn.MeasurePreferredWidth(116);
        _addBtn.SetBounds(x, toolY, addW, btnH); x += addW + gap;

        int editW = _editBtn.MeasurePreferredWidth(78);
        _editBtn.SetBounds(x, toolY, editW, btnH); x += editW + gap;

        int delW = _deleteBtn.MeasurePreferredWidth(78);
        _deleteBtn.SetBounds(x, toolY, delW, btnH); x += delW + gap;

        int cacheW = _cacheDirBtn.MeasurePreferredWidth(104);
        _cacheDirBtn.SetBounds(x, toolY, cacheW, btnH);

        int unmountAllW = _unmountAllBtn.MeasurePreferredWidth(104);
        int mountAllW = _mountAllBtn.MeasurePreferredWidth(104);
        _unmountAllBtn.SetBounds(w - pad - unmountAllW, toolY, unmountAllW, btnH);
        _mountAllBtn.SetBounds(w - pad - unmountAllW - gap - mountAllW, toolY, mountAllW, btnH);

        // 3. Bottom collapsible log drawer
        int collapsedH = U(44);
        int expandedH = U(158);
        int logH = (int)Math.Round(Animator.Lerp(collapsedH, expandedH, _logExpandAnim));
        int logY = h - pad - logH;
        _logCard.SetBounds(pad, logY, w - pad * 2, logH);

        int logInnerPad = U(14);
        int logHeaderH = U(36);
        int smallBtnH = U(28);
        int clearW = _clearLogBtn.MeasurePreferredWidth(64);
        int copyW = _copyLogBtn.MeasurePreferredWidth(64);
        int logCardW = _logCard.Width;

        _clearLogBtn.SetBounds(logCardW - logInnerPad - clearW, U(5), clearW, smallBtnH);
        _copyLogBtn.SetBounds(_clearLogBtn.Left - U(6) - copyW, U(5), copyW, smallBtnH);
        _logHeader.SetBounds(logInnerPad, U(4), Math.Max(U(120), _copyLogBtn.Left - logInnerPad - U(8)), logHeaderH);
        _logHeader.Expanded = _logExpanded;

        bool showLogBody = _logExpandAnim > 0.08f;
        _logBox.Visible = showLogBody;
        if (showLogBody)
        {
            int boxTop = logHeaderH + U(6);
            int boxH = Math.Max(1, logH - boxTop - U(10));
            _logBox.SetBounds(logInnerPad, boxTop, Math.Max(1, logCardW - logInnerPad * 2), boxH);
        }

        // 4. Main split workspace
        int bodyTop = toolY + btnH + U(16);
        int bodyBottom = logY - U(14);
        int bodyH = Math.Max(U(180), bodyBottom - bodyTop);
        int splitGap = U(16);
        int totalInnerW = w - pad * 2;
        int leftW = Math.Clamp((int)Math.Round(totalInnerW * 0.38), U(280), U(380));
        int rightColX = pad + leftW + splitGap;
        int rightW = Math.Max(U(300), totalInnerW - leftW - splitGap);

        // Left column
        int secH = U(24);
        _listHeader.SetBounds(pad + U(2), bodyTop, leftW - U(4), secH);
        _cardsHost.SetBounds(pad, bodyTop + secH + U(6), leftW, Math.Max(U(100), bodyH - secH - U(6)));
        LayoutDriveCards();

        // Right column: detail card + notice banner
        int noticeH = _notice.MeasureHeight(rightW);
        int noticeGap = U(12);
        int detailTop = bodyTop + secH + U(6);
        int detailH = Math.Max(U(160), bodyBottom - detailTop - noticeH - noticeGap);

        _detailCard.SetBounds(rightColX, detailTop, rightW, detailH);
        LayoutDetailCard();

        _notice.SetBounds(rightColX, detailTop + detailH + noticeGap, rightW, noticeH);

        _toast.PositionInParent();
    }

    private void LayoutDriveCards()
    {
        int availW = _cardsHost.ClientSize.Width;
        if (_cardsHost.VerticalScroll.Visible)
            availW -= U(4);
        int cardW = Math.Max(U(220), availW - U(4));

        if (_emptyCard != null && _emptyCard.Visible)
        {
            _emptyCard.SetBounds(0, 0, cardW, Math.Max(U(220), _cardsHost.ClientSize.Height - U(2)));
            return;
        }

        int y = 0;
        int rowH = U(76);
        int rowGap = U(10);
        int scrollY = _cardsHost.AutoScrollPosition.Y;
        foreach (var row in _cardRows)
        {
            row.SetBounds(0, y + scrollY, cardW, rowH);
            y += rowH + rowGap;
        }
    }

    private void LayoutDetailCard()
    {
        int pad = U(20);
        int cw = _detailCard.Width;
        int ch = _detailCard.Height;
        bool hasSelection = Selected != null;

        _mountBtn.Visible = _unmountBtn.Visible = _openBtn.Visible = _organizeBtn.Visible = _testBtn.Visible = hasSelection;

        if (!hasSelection)
        {
            _detailCanvas.SetBounds(pad, pad, Math.Max(1, cw - pad * 2), Math.Max(1, ch - pad * 2));
            return;
        }

        int btnH = U(38);
        int btnGap = U(8);
        int btnY = Math.Max(pad, ch - pad - btnH);

        _detailCanvas.SetBounds(pad, pad, Math.Max(1, cw - pad * 2), Math.Max(U(80), btnY - pad - U(10)));

        int x = pad;
        int mW = _mountBtn.MeasurePreferredWidth(84);
        _mountBtn.SetBounds(x, btnY, mW, btnH); x += mW + btnGap;

        int uW = _unmountBtn.MeasurePreferredWidth(84);
        _unmountBtn.SetBounds(x, btnY, uW, btnH); x += uW + btnGap;

        int oW = _openBtn.MeasurePreferredWidth(108);
        _openBtn.SetBounds(x, btnY, oW, btnH); x += oW + btnGap;

        int orgW = _organizeBtn.MeasurePreferredWidth(128);
        _organizeBtn.SetBounds(x, btnY, orgW, btnH); x += orgW + btnGap;

        int tW = _testBtn.MeasurePreferredWidth(96);
        if (x + tW <= cw - pad)
        {
            _testBtn.SetBounds(x, btnY, tW, btnH);
        }
        else
        {
            _testBtn.Visible = false;
        }
    }

    // ---------- Theme Switching ----------
    private void OnThemeChanged()
    {
        ApplyThemeColors();
        Theme.ApplyWindowChrome(this);
        Invalidate(true);
    }

    private void ApplyThemeColors()
    {
        BackColor = Theme.Background;
        ForeColor = Theme.TextPrimary;
        _themeBtn.Glyph = Theme.IsDark ? GlyphKind.Sun : GlyphKind.Moon;
        _listHeader.ForeColor = Theme.TextSecondary;
        _cardsHost.BackColor = Theme.Background;

        _detailCard.RefreshTheme();
        _detailCanvas.BackColor = Theme.Card;
        _logCard.RefreshTheme();
        _logHeader.BackColor = Theme.Card;
        _logBox.BackColor = Theme.LogBg;
        _logBox.ForeColor = Theme.TextPrimary;
        Theme.ApplyNativeDarkTheme(_logBox);
        Theme.ApplyNativeDarkTheme(_cardsHost);
        _emptyCard?.RefreshTheme();

        _header.Invalidate();
        _detailCanvas.Invalidate();
        _notice.Invalidate();
        _logHeader.Invalidate();
        foreach (var r in _cardRows) r.Invalidate();
    }

    // ---------- Animated Collapsible Log ----------
    private void ToggleLogDrawer()
    {
        _logExpanded = !_logExpanded;
        _config.LogExpanded = _logExpanded;
        SaveConfig();
        _logHeader.Expanded = _logExpanded;
        _logHeader.Invalidate();

        Animator.Animate((this, "logdrawer"), _logExpandAnim, _logExpanded ? 1f : 0f, 240, v =>
        {
            _logExpandAnim = v;
            if (!IsDisposed) LayoutAll();
        }, Animator.EaseOutCubic);
    }

    // ---------- Spinner & Pulse Loop (active only when needed) ----------
    private void SyncSpinnerLoop()
    {
        bool needLoop = _manager.AnyTransitioning || _manager.MountedCount > 0 || _testingSelected;
        if (needLoop && !_spinnerSubscribed)
        {
            _spinnerSubscribed = true;
            Animator.SubscribeLoop(this, nowMs =>
            {
                if (IsDisposed || !Visible) return;
                _spinnerAngle = (float)((nowMs * 0.32) % 360.0);
                _pulsePhase = (float)((nowMs / 1100.0) * Math.PI * 2.0);
                foreach (var r in _cardRows)
                {
                    if (r.NeedsAnimation) r.SetAnimPhase(_spinnerAngle, _pulsePhase);
                }
                if (_detailCanvas.NeedsAnimation)
                    _detailCanvas.SetAnimPhase(_spinnerAngle, _pulsePhase);
            });
        }
        else if (!needLoop && _spinnerSubscribed)
        {
            _spinnerSubscribed = false;
            Animator.UnsubscribeLoop(this);
        }
    }

    // ---------- Tray ----------
    private void BuildTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开主窗口", null, (_, _) => ShowWindow());
        menu.Items.Add("全部挂载", null, (_, _) => { foreach (var d in _config.Drives) MountDrive(d); });
        menu.Items.Add("全部卸载", null, async (_, _) => await _manager.UnmountAllAsync(_config.Drives));
        menu.Items.Add("清理本地缓存", null, (_, _) =>
        {
            if (_manager.AnyMounted)
                _toast.ShowToast("请先卸载所有存储后再清理缓存", isError: true);
            else if (_manager.ClearCacheOnly(_config.CacheDir))
                _toast.ShowToast("本地 VFS 缓存已清理");
            else
                _toast.ShowToast("清理缓存时有文件被占用", isError: true);
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出 SunDrive", null, (_, _) => ExitApp());
        _tray.Icon = Icon;
        _tray.Text = "SunDrive - 云存储挂载";
        _tray.ContextMenuStrip = menu;
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => ShowWindow();
    }

    public void ShowWindow()
    {
        SafeUi(() =>
        {
            Opacity = 1;
            Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            LayoutAll();
        });
    }

    // ---------- Config ----------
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
            try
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
        try
        {
            Directory.CreateDirectory(_manager.AppDataDir);
            var tmp = _manager.ConfigPath + ".tmp";
            File.WriteAllText(tmp, Core.SerializeConfig(_config, SecretProtector.Protect));
            File.Move(tmp, _manager.ConfigPath, overwrite: true);
            // Only keep rclone.conf on disk when at least one drive is mounted;
            // Mount() regenerates it fresh to avoid leaving unencrypted credentials around.
            if (_manager.AnyMounted)
                _manager.WriteRcloneConf(_config);
        }
        catch (Exception ex)
        {
            AppendLog("保存配置失败：" + ex.Message);
        }
    }

    private static bool SetAutostart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return false;
            if (enabled) key.SetValue("SunDrive", $"\"{Application.ExecutablePath}\" --minimized");
            else key.DeleteValue("SunDrive", throwOnMissingValue: false);
            return true;
        }
        catch { return false; }
    }

    private void UpdateCacheDirTooltip()
    {
        var eff = Core.ResolveCacheDir(null, _config, _manager.LocalDataDir);
        _tips.SetToolTip(_cacheDirBtn, $"全局 VFS 缓存目录：{eff}\n点击可自定义到 D: 盘等大容量分区，或在单个存储中单独覆盖");
    }

    private void ConfigureGlobalCacheDir()
    {
        using var dlg = new Form
        {
            Text = "自定义缓存目录",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            Icon = Icon,
        };
        Theme.ApplyForm(dlg);
        int S(double v) => Theme.Scale(this, v);
        dlg.ClientSize = new Size(S(540), S(204));

        var lbl = new Label
        {
            Text = "全局 VFS 缓存根目录（SunDrive 会在其中创建独立 sundrive-vfs 子目录，安全清理不误删其他文件）：",
            Font = Theme.Caption, ForeColor = Theme.TextSecondary, BackColor = Theme.Background,
            AutoSize = false, Bounds = new Rectangle(S(20), S(16), S(500), S(38)),
        };
        var tb = new RoundedTextBox
        {
            Text = _config.CacheDir ?? "",
            Placeholder = $"默认：{_manager.CacheDir}",
            BrowseButtonText = "浏览",
            Bounds = new Rectangle(S(20), S(62), S(500), S(38)),
        };
        tb.BrowseClicked += (_, _) =>
        {
            using var fb = new FolderBrowserDialog
            {
                Description = "选择全局缓存根目录（建议选 D: 盘等剩余空间大的磁盘）",
                UseDescriptionForTitle = true,
                SelectedPath = tb.Text,
            };
            if (fb.ShowDialog(dlg) == DialogResult.OK) tb.Text = fb.SelectedPath;
        };

        var resetBtn = new PillButton { Text = "恢复默认", Variant = ButtonVariant.Secondary };
        resetBtn.Click += (_, _) => tb.Text = "";
        var clearBtn = new PillButton { Text = "清理缓存", Variant = ButtonVariant.Danger };
        clearBtn.Click += (_, _) =>
        {
            if (_manager.AnyMounted)
                MessageBox.Show(dlg, "请先卸载所有已挂载存储后再清理缓存。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (_manager.ClearCacheOnly(tb.Text))
                MessageBox.Show(dlg, "本地 VFS 缓存已清理完成。", "清理成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        var okBtn = new PillButton { Text = "保存", Variant = ButtonVariant.Primary, Glyph = GlyphKind.Check, DialogResult = DialogResult.OK };
        var cancelBtn = new PillButton { Text = "取消", Variant = ButtonVariant.Secondary, DialogResult = DialogResult.Cancel };

        int bh = S(36), by = dlg.ClientSize.Height - bh - S(18);
        int resetW = resetBtn.MeasurePreferredWidth(88);
        int clearW = clearBtn.MeasurePreferredWidth(88);
        int okW = okBtn.MeasurePreferredWidth(88);
        int cancelW = cancelBtn.MeasurePreferredWidth(80);
        resetBtn.SetBounds(S(20), by, resetW, bh);
        clearBtn.SetBounds(resetBtn.Right + S(8), by, clearW, bh);
        okBtn.SetBounds(dlg.ClientSize.Width - S(20) - okW, by, okW, bh);
        cancelBtn.SetBounds(okBtn.Left - S(8) - cancelW, by, cancelW, bh);

        dlg.Controls.AddRange(new Control[] { lbl, tb, resetBtn, clearBtn, cancelBtn, okBtn });
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        var newDir = (tb.Text ?? "").Trim();
        if (newDir.Length > 0)
        {
            try { Directory.CreateDirectory(newDir); }
            catch (Exception ex)
            {
                _toast.ShowToast("缓存目录无效：" + ex.Message, isError: true, durationMs: 3600);
                return;
            }
        }
        _config.CacheDir = newDir;
        SaveConfig();
        UpdateCacheDirTooltip();
        UpdateDetailData();
        var eff = Core.ResolveCacheDir(null, _config, _manager.LocalDataDir);
        _toast.ShowToast($"缓存目录已设为：{eff}（重新挂载生效）", durationMs: 3200);
    }

    // ---------- Drive Actions ----------
    private void AddDrive()
    {
        var drive = new DriveConfig { DriveLetter = NextFreeLetter() };
        using var form = new EditDriveForm(drive, _config.Drives.Select(d => d.DriveLetter), _manager);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        _config.Drives.Add(drive);
        SaveConfig();
        _selectedId = drive.Id;
        RefreshAll();
        _toast.ShowToast($"已添加存储「{drive.Name}」");
    }

    private void EditDrive(DriveConfig target = null)
    {
        var drive = target ?? Selected;
        if (drive == null) return;
        if (_manager.StateOf(drive) is MountState.Mounted or MountState.Mounting or MountState.Unmounting)
        {
            _toast.ShowToast("请先卸载后再编辑该存储", isError: true);
            return;
        }
        var copy = drive.Clone();
        using var form = new EditDriveForm(copy, _config.Drives.Select(d => d.DriveLetter), _manager);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        var index = _config.Drives.IndexOf(drive);
        if (index >= 0) _config.Drives[index] = copy;
        SaveConfig();
        _selectedId = copy.Id;
        RefreshAll();
        _toast.ShowToast($"已更新存储「{copy.Name}」");
    }

    private void DuplicateDrive(DriveConfig source)
    {
        if (source == null) return;
        var copy = source.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = source.Name + " 副本";
        copy.DriveLetter = NextFreeLetter();
        copy.AutoMount = false;
        _config.Drives.Add(copy);
        SaveConfig();
        _selectedId = copy.Id;
        RefreshAll();
        _toast.ShowToast($"已复制为「{copy.Name}」({copy.DriveLetter}:)");
    }

    private async void DeleteDrive(DriveConfig target = null)
    {
        var drive = target ?? Selected;
        if (drive == null || _deletingIds.Contains(drive.Id)) return;
        if (MessageBox.Show(this, $"确定要删除存储「{drive.Name}」吗？\n云端文件不会被删除。", "删除存储",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _deletingIds.Add(drive.Id);
        try
        {
            await _manager.UnmountAsync(drive);
            _config.Drives.Remove(drive);
            if (_selectedId == drive.Id) _selectedId = null;
            SaveConfig();
            RefreshAll();
            _toast.ShowToast($"已删除存储「{drive.Name}」");
        }
        finally
        {
            _deletingIds.Remove(drive.Id);
        }
    }

    private async System.Threading.Tasks.Task TestSelectedDriveAsync()
    {
        var drive = Selected;
        if (drive == null || _testingSelected) return;
        _testingSelected = true;
        _testBtn.Enabled = false;
        _testBtn.Text = "测试中…";
        SyncSpinnerLoop();
        AppendLog($"[{drive.Name}] 正在测试连接…");
        try
        {
            var (ok, msg, _) = await _manager.ProbeAsync(drive);
            if (IsDisposed) return;
            AppendLog($"[{drive.Name}] 测试连接{(ok ? "成功" : "失败")}：{msg}");
            _toast.ShowToast(ok ? $"连接成功：{msg}" : $"连接失败：{msg}", isError: !ok, durationMs: ok ? 3000 : 4200);
        }
        finally
        {
            _testingSelected = false;
            if (!IsDisposed)
            {
                _testBtn.Text = "测试连接";
                _testBtn.Enabled = Selected != null;
                SyncSpinnerLoop();
            }
        }
    }

    private string NextFreeLetter()
    {
        var used = new HashSet<string>(_config.Drives.Select(d => d.DriveLetter), StringComparer.OrdinalIgnoreCase);
        for (char c = 'R'; c <= 'Z'; c++)
            if (!used.Contains(c.ToString()) && !RcloneManager.DriveLetterExists(c.ToString())) return c.ToString();
        for (char c = 'C'; c < 'R'; c++)
            if (!used.Contains(c.ToString()) && !RcloneManager.DriveLetterExists(c.ToString())) return c.ToString();
        return "R";
    }

    private void MountDrive(DriveConfig drive, bool silent = false)
    {
        if (!_manager.Mount(drive, _config, out var error))
        {
            AppendLog($"[{drive.Name}] {error}");
            if (silent) { RefreshAll(); return; }
            if (error.Contains("rclone.exe")) OfferDownload("rclone", "https://rclone.org/downloads/");
            else if (error.Contains("WinFsp")) OfferDownload("WinFsp", "https://winfsp.dev/rel/");
            else _toast.ShowToast(error, isError: true, durationMs: 3600);
        }
        RefreshAll();
        SyncSpinnerLoop();
    }

    private void OpenCloudOrganizer(DriveConfig target = null)
    {
        var drive = target ?? Selected;
        if (drive == null) return;
        using var form = new CloudOrganizerForm(drive, _manager);
        form.ShowDialog(this);
    }

    private void OpenExplorer(DriveConfig target = null)
    {
        var drive = target ?? Selected;
        if (drive == null) return;
        if (_manager.StateOf(drive) != MountState.Mounted)
        {
            _toast.ShowToast("该存储尚未挂载成功", isError: true);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", drive.DriveLetter + ":\\") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _toast.ShowToast("打开资源管理器失败：" + ex.Message, isError: true);
        }
    }

    // ---------- Dependencies ----------
    private void CheckDependencies()
    {
        bool hasRclone = RcloneManager.IsRcloneAvailable(out bool isEmbedded);
        bool hasWinFsp = RcloneManager.IsWinFspInstalled();
        _detailCanvas.SetDependencyStatus(hasRclone, isEmbedded, hasWinFsp);
        if (!hasRclone)
            AppendLog("提示：未检测到 rclone.exe，请将 rclone.exe 放到程序目录或加入 PATH。");
        if (!hasWinFsp)
            AppendLog("提示：未检测到 WinFsp，请前往 https://winfsp.dev/rel/ 安装后再挂载。");
    }

    private void OfferDownload(string name, string url)
    {
        var result = MessageBox.Show(this,
            $"未检测到 {name}，SunDrive 需要它才能挂载云盘。\n现在打开官网下载页面吗？\n{url}",
            "缺少依赖", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (result == DialogResult.Yes)
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    // ---------- Refresh UI (zero control disposal leaks) ----------
    private void RefreshAll()
    {
        if (Selected == null && _config.Drives.Count > 0)
            _selectedId = _config.Drives[0].Id;

        int total = _config.Drives.Count;
        int mounted = _manager.MountedCount;
        _header.UpdateCounts(mounted, total);
        _listHeader.Text = total > 0 ? $"我的存储  ({total})" : "我的存储";

        // Update toolbar button enablement
        var sel = Selected;
        var selState = _manager.StateOf(sel);
        _editBtn.Enabled = sel != null && selState is MountState.Unmounted or MountState.Error;
        _deleteBtn.Enabled = sel != null;
        _mountAllBtn.Enabled = total > 0;
        _unmountAllBtn.Enabled = _manager.AnyMounted;

        // Update tray tooltip
        _tray.Text = mounted > 0 ? $"SunDrive - 已挂载 {mounted} 个云盘" : "SunDrive - 云存储挂载";

        RebuildCardList();
        UpdateDetailData();
        LayoutAll();
    }

    private void RebuildCardList()
    {
        _cardsHost.SuspendLayout();

        // Properly dispose removed rows so zero HWNDs/GDI handles leak!
        foreach (var old in _cardRows)
        {
            _cardsHost.Controls.Remove(old);
            old.Dispose();
        }
        _cardRows.Clear();

        if (_config.Drives.Count == 0)
        {
            if (_emptyCard == null)
            {
                _emptyCard = new EmptyListCard();
                _emptyCard.AddClicked += (_, _) => AddDrive();
                _cardsHost.Controls.Add(_emptyCard);
            }
            _emptyCard.Visible = true;
            _emptyCard.RefreshTheme();
        }
        else
        {
            if (_emptyCard != null) _emptyCard.Visible = false;
            foreach (var d in _config.Drives)
            {
                var st = _manager.StateOf(d);
                var row = new DriveCardRow(d, st, d.Id == _selectedId);
                row.SetAnimPhase(_spinnerAngle, _pulsePhase);
                row.Click += (_, _) => SelectDrive(d.Id);
                row.DoubleClick += (_, _) =>
                {
                    SelectDrive(d.Id);
                    if (_manager.StateOf(d) == MountState.Mounted) OpenExplorer(d);
                    else EditDrive(d);
                };
                row.ContextMenuStrip = BuildDriveContextMenu(d);
                _cardRows.Add(row);
                _cardsHost.Controls.Add(row);
            }
        }

        _cardsHost.ResumeLayout(false);
        LayoutDriveCards();
    }

    private ContextMenuStrip BuildDriveContextMenu(DriveConfig d)
    {
        var st = _manager.StateOf(d);
        var menu = new ContextMenuStrip();
        var mountItem = menu.Items.Add("挂载", null, (_, _) => MountDrive(d));
        mountItem.Enabled = st is MountState.Unmounted or MountState.Error;

        var unmountItem = menu.Items.Add("卸载", null, async (_, _) => await _manager.UnmountAsync(d));
        unmountItem.Enabled = st is MountState.Mounted or MountState.Mounting;

        var openItem = menu.Items.Add("打开资源管理器", null, (_, _) => OpenExplorer(d));
        openItem.Enabled = st == MountState.Mounted;
        menu.Items.Add("云端直移 / 复制（0 本地流量）", null, (_, _) => OpenCloudOrganizer(d));

        menu.Items.Add(new ToolStripSeparator());
        var editItem = menu.Items.Add("编辑配置", null, (_, _) => EditDrive(d));
        editItem.Enabled = st is MountState.Unmounted or MountState.Error;
        menu.Items.Add("复制配置", null, (_, _) => DuplicateDrive(d));
        menu.Items.Add("删除", null, (_, _) => DeleteDrive(d));
        return menu;
    }

    private void SelectDrive(string id)
    {
        if (_selectedId == id) return;
        _selectedId = id;
        foreach (var r in _cardRows)
            r.SetSelected(r.DriveId == _selectedId);

        var sel = Selected;
        var selState = _manager.StateOf(sel);
        _editBtn.Enabled = sel != null && selState is MountState.Unmounted or MountState.Error;
        _deleteBtn.Enabled = sel != null;

        UpdateDetailData(animateTransition: true);
        LayoutDetailCard();
    }

    private void UpdateDetailData(bool animateTransition = false)
    {
        var d = Selected;
        var state = _manager.StateOf(d);
        var stats = _manager.StatsOf(d);
        _detailCanvas.SetDrive(d, state, stats, animateTransition);

        if (d == null)
        {
            _mountBtn.Enabled = _unmountBtn.Enabled = _openBtn.Enabled = _organizeBtn.Enabled = _testBtn.Enabled = false;
            return;
        }
        _mountBtn.Enabled = state is MountState.Unmounted or MountState.Error;
        _unmountBtn.Enabled = state is MountState.Mounted or MountState.Mounting;
        _openBtn.Enabled = state == MountState.Mounted;
        _organizeBtn.Enabled = true;
        _testBtn.Enabled = !_testingSelected;
    }

    internal static string StateText(MountState s) => s switch
    {
        MountState.Mounted => "已挂载",
        MountState.Mounting => "挂载中…",
        MountState.Unmounting => "卸载中…",
        MountState.Error => "连接出错",
        _ => "未挂载",
    };

    private void AppendLog(string msg)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        _logLines.Add(line);
        if (_logLines.Count > MaxLogLines)
        {
            _logLines.RemoveRange(0, _logLines.Count - MaxLogLines);
            _logBox.Lines = _logLines.ToArray();
            _logBox.SelectionStart = _logBox.TextLength;
            _logBox.ScrollToCaret();
        }
        else
        {
            _logBox.AppendText(line + "\r\n");
        }
        _logHeader.LineCount = _logLines.Count;
        _logHeader.Invalidate();
    }

    // ---------- Close / Exit ----------
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(2000, "SunDrive", "已最小化到系统托盘，云盘挂载保持运行。右键托盘图标可退出。",
                ToolTipIcon.Info);
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Theme.ThemeChanged -= OnThemeChanged;
            Animator.UnsubscribeLoop(this);
            Animator.Cancel((this, "fadein"));
            Animator.Cancel((this, "logdrawer"));
            _pollTimer.Stop();
            _pollTimer.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _tips.Dispose();
            _manager.Dispose();
        }
        base.Dispose(disposing);
    }

    private async void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try
        {
            if (_manager.AnyMounted)
            {
                ShowWindow();
                var result = MessageBox.Show(this,
                    "还有云存储正在挂载。\n退出 SunDrive 将优雅卸载所有云盘并自动清理临时运行文件与缓存，确定退出吗？",
                    "退出 SunDrive", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (result != DialogResult.Yes) return;
                await _manager.UnmountAllAsync(_config.Drives);
            }
            _manager.CleanupRuntime(cleanCache: true);
            _reallyExit = true;
            _tray.Visible = false;
            Close();
        }
        finally
        {
            _exiting = false;
        }
    }

    // =========================================================================
    // Inner Custom Visual Components
    // =========================================================================

    private sealed class HeaderBar : Control
    {
        public Icon AppIcon { get; set; }
        public string VersionText { get; set; } = AppVersion;
        private int _mounted, _total;

        public HeaderBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void UpdateCounts(int mounted, int total)
        {
            if (_mounted == mounted && _total == total) return;
            _mounted = mounted;
            _total = total;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            int U(double v) => Theme.Scale(this, v);
            int iconSz = U(42);
            int iconY = (Height - iconSz) / 2;
            if (AppIcon != null)
            {
                using var bmp = AppIcon.ToBitmap();
                g.DrawImage(bmp, new Rectangle(0, iconY, iconSz, iconSz));
            }

            int textX = iconSz + U(14);
            var titleSz = TextRenderer.MeasureText("SunDrive", Theme.LargeTitle, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int titleY = U(6);
            TextRenderer.DrawText(g, "SunDrive", Theme.LargeTitle,
                new Rectangle(textX, titleY, titleSz.Width + U(4), titleSz.Height),
                Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding);

            // Version pill cleanly aligned to right of title
            var verSz = TextRenderer.MeasureText(VersionText, Theme.CaptionBold, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int pillW = verSz.Width + U(14);
            int pillH = U(20);
            int pillX = textX + titleSz.Width + U(10);
            int pillY = titleY + (titleSz.Height - pillH) / 2 + U(1);
            var verRect = new Rectangle(pillX, pillY, pillW, pillH);
            Theme.FillRounded(g, verRect, pillH / 2f, Theme.PrimarySoft);
            TextRenderer.DrawText(g, VersionText, Theme.CaptionBold, verRect, Theme.Primary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // Subtitle below title (never overlaps!)
            int subY = titleY + titleSz.Height + U(2);
            TextRenderer.DrawText(g, "免费 · 读写不限盘数 · 无广告", Theme.Caption,
                new Rectangle(textX, subY, Math.Max(10, Width - textX - U(130)), U(20)),
                Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            // Status summary pill on the right of HeaderBar
            string summary = _total == 0 ? "暂无存储" : $"{_mounted} / {_total} 已挂载";
            var sumSz = TextRenderer.MeasureText(summary, Theme.CaptionBold, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int dotSz = U(8);
            int sumW = sumSz.Width + dotSz + U(24);
            int sumH = U(28);
            int sumX = Width - sumW;
            if (sumX > pillX + pillW + U(14))
            {
                var sumRect = new Rectangle(sumX, (Height - sumH) / 2, sumW, sumH);
                Color pillBg = _mounted > 0 ? Theme.GreenSoft : Theme.SecondaryFill;
                Color pillFg = _mounted > 0 ? Theme.Green : Theme.TextSecondary;
                Theme.FillRounded(g, sumRect, sumH / 2f, pillBg);
                using (var dotBrush = new SolidBrush(pillFg))
                    g.FillEllipse(dotBrush, sumRect.X + U(10), sumRect.Y + (sumH - dotSz) / 2f, dotSz, dotSz);
                TextRenderer.DrawText(g, summary, Theme.CaptionBold,
                    new Rectangle(sumRect.X + U(10) + dotSz + U(6), sumRect.Y, sumSz.Width + U(4), sumH),
                    pillFg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    private sealed class EmptyListCard : Control
    {
        private readonly PillButton _ctaBtn = new()
        {
            Text = "添加第一个存储",
            Variant = ButtonVariant.Primary,
            Glyph = GlyphKind.Plus,
        };
        public event EventHandler AddClicked;

        public EmptyListCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _ctaBtn.Click += (_, _) => AddClicked?.Invoke(this, EventArgs.Empty);
            Controls.Add(_ctaBtn);
            Resize += (_, _) => LayoutBtn();
        }

        public void RefreshTheme()
        {
            BackColor = Theme.Card;
            Invalidate();
            _ctaBtn.Invalidate();
        }

        private void LayoutBtn()
        {
            int U(double v) => Theme.Scale(this, v);
            int bw = _ctaBtn.MeasurePreferredWidth(156);
            int bh = U(38);
            int contentH = U(52) + U(14) + U(24) + U(42) + U(14) + bh;
            int topY = Math.Max(U(18), (Height - contentH) / 2);
            _ctaBtn.SetBounds((Width - bw) / 2, topY + U(52 + 14 + 24 + 42 + 14), bw, bh);
        }

        protected override void OnPaintBackground(PaintEventArgs e) =>
            e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int U(double v) => Theme.Scale(this, v);

            var card = new Rectangle(2, 2, Math.Max(1, Width - 4), Math.Max(1, Height - 5));
            using (var sp = Theme.RoundedPath(new RectangleF(card.X, card.Y + 2, card.Width, card.Height), U(14)))
            using (var sb = new SolidBrush(Theme.CardShadow))
                g.FillPath(sb, sp);
            Theme.FillRounded(g, card, U(14), Theme.Card, Theme.CardBorder);

            int bh = U(38);
            int contentH = U(52) + U(14) + U(24) + U(42) + U(14) + bh;
            int topY = Math.Max(U(18), (Height - contentH) / 2);

            // Soft circular icon badge
            int circleSz = U(52);
            var circleRect = new Rectangle((Width - circleSz) / 2, topY, circleSz, circleSz);
            using (var cb = new SolidBrush(Theme.PrimarySoft))
                g.FillEllipse(cb, circleRect);
            float gs = Theme.ScaleF(this, 26f);
            Theme.DrawGlyph(g, GlyphKind.Cloud,
                new RectangleF(circleRect.X + (circleSz - gs) / 2f, circleRect.Y + (circleSz - gs) / 2f, gs, gs),
                Theme.Primary, Theme.ScaleF(this, 2f));

            TextRenderer.DrawText(g, "还没有云存储", Theme.SubTitle,
                new Rectangle(U(16), circleRect.Bottom + U(14), Width - U(32), U(24)),
                Theme.TextPrimary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            TextRenderer.DrawText(g, "支持 123网盘 / 光鸭 / GDrive / OneDrive\nR2 / S3 / OSS / COS / WebDAV / SFTP / FTP", Theme.Caption,
                new Rectangle(U(20), circleRect.Bottom + U(42), Width - U(40), U(42)),
                Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);
        }
    }

    /// <summary>Modern storage card row with gradient badge, animated hover/selection
    /// accent bar, and animated status dot / rotating spinner.</summary>
    private sealed class DriveCardRow : Control
    {
        private readonly DriveConfig _drive;
        private readonly MountState _state;
        private bool _selected;
        private float _hoverAnim;
        private float _selectAnim;
        private float _spinnerAngle;
        private float _pulsePhase;

        public string DriveId => _drive.Id;
        public bool NeedsAnimation => _state is MountState.Mounting or MountState.Unmounting or MountState.Mounted;

        public DriveCardRow(DriveConfig drive, MountState state, bool selected)
        {
            _drive = drive;
            _state = state;
            _selected = selected;
            _selectAnim = selected ? 1f : 0f;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetSelected(bool selected)
        {
            if (_selected == selected) return;
            _selected = selected;
            Animator.Animate((this, "sel"), _selectAnim, selected ? 1f : 0f, 180, v =>
            {
                _selectAnim = v;
                if (!IsDisposed) Invalidate();
            }, Animator.EaseOutCubic);
        }

        public void SetAnimPhase(float spinnerAngle, float pulsePhase)
        {
            _spinnerAngle = spinnerAngle;
            _pulsePhase = pulsePhase;
            if (!IsDisposed) Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            Animator.Animate((this, "hov"), _hoverAnim, 1f, 140, v => { _hoverAnim = v; if (!IsDisposed) Invalidate(); });
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            Animator.Animate((this, "hov"), _hoverAnim, 0f, 140, v => { _hoverAnim = v; if (!IsDisposed) Invalidate(); });
            base.OnMouseLeave(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Animator.Cancel((this, "sel"));
                Animator.Cancel((this, "hov"));
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int U(double v) => Theme.Scale(this, v);

            var rect = new Rectangle(2, 2, Math.Max(1, Width - 4), Math.Max(1, Height - 5));
            Color baseBg = Animator.LerpColor(Theme.Card, Theme.CardHover, _hoverAnim);
            Color fill = Animator.LerpColor(baseBg, Theme.SelectedFill, _selectAnim);
            Color border = Animator.LerpColor(Theme.CardBorder, Theme.Primary, _selectAnim);

            using (var sp = Theme.RoundedPath(new RectangleF(rect.X, rect.Y + 2, rect.Width, rect.Height), U(13)))
            using (var sb = new SolidBrush(Theme.CardShadow))
                g.FillPath(sb, sp);

            Theme.FillRounded(g, rect, U(13), fill, border, _selectAnim > 0.2f ? 1.5f : 1f);

            // Animated left selection accent pill
            if (_selectAnim > 0.05f)
            {
                int barH = (int)Math.Round(U(34) * _selectAnim);
                var barRect = new Rectangle(rect.X + U(4), rect.Y + (rect.Height - barH) / 2, U(4), Math.Max(4, barH));
                Theme.FillRounded(g, barRect, U(2), Theme.Primary);
            }

            // Gradient drive letter badge
            int badgeSz = U(42);
            var badge = new Rectangle(rect.X + U(15), rect.Y + (rect.Height - badgeSz) / 2, badgeSz, badgeSz);
            var (topC, botC) = Theme.StorageAccent(_drive.Type);
            Theme.FillRoundedGradient(g, badge, U(11), topC, botC);
            TextRenderer.DrawText(g, _drive.DriveLetter + ":", Theme.Font(12f, FontStyle.Bold),
                badge, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // Right-aligned status pill
            string stText = StateText(_state);
            var stSz = TextRenderer.MeasureText(stText, Theme.CaptionBold, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int iconW = U(12);
            int pillW = stSz.Width + iconW + U(18);
            int pillH = U(24);
            var pillRect = new Rectangle(rect.Right - pillW - U(12), rect.Y + (rect.Height - pillH) / 2, pillW, pillH);

            Color pillBg, pillFg;
            switch (_state)
            {
                case MountState.Mounted:
                    pillBg = Theme.GreenSoft; pillFg = Theme.Green; break;
                case MountState.Mounting:
                case MountState.Unmounting:
                    pillBg = Theme.OrangeSoft; pillFg = Theme.Orange; break;
                case MountState.Error:
                    pillBg = Theme.RedSoft; pillFg = Theme.Red; break;
                default:
                    pillBg = Theme.SecondaryFill; pillFg = Theme.TextSecondary; break;
            }
            Theme.FillRounded(g, pillRect, pillH / 2f, pillBg);

            if (_state is MountState.Mounting or MountState.Unmounting)
            {
                float spSz = Theme.ScaleF(this, 10f);
                Theme.DrawSpinner(g, new RectangleF(pillRect.X + U(7), pillRect.Y + (pillH - spSz) / 2f, spSz, spSz),
                    _spinnerAngle, pillFg, Theme.ScaleF(this, 1.8f));
            }
            else
            {
                float dotSz = Theme.ScaleF(this, 7f);
                float dx = pillRect.X + U(8);
                float dy = pillRect.Y + (pillH - dotSz) / 2f;
                if (_state == MountState.Mounted)
                {
                    float pulse = (MathF.Sin(_pulsePhase) + 1f) * 0.5f;
                    float ring = dotSz + Theme.ScaleF(this, 4.5f) * pulse;
                    int alpha = (int)Math.Round(95 * (1f - pulse));
                    using var rb = new SolidBrush(Color.FromArgb(alpha, pillFg));
                    g.FillEllipse(rb, dx + (dotSz - ring) / 2f, dy + (dotSz - ring) / 2f, ring, ring);
                }
                using var db = new SolidBrush(pillFg);
                g.FillEllipse(db, dx, dy, dotSz, dotSz);
            }

            TextRenderer.DrawText(g, stText, Theme.CaptionBold,
                new Rectangle(pillRect.X + U(20), pillRect.Y, stSz.Width + U(4), pillH),
                pillFg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // Title & subtitle
            int textX = badge.Right + U(12);
            int textW = Math.Max(U(40), pillRect.Left - textX - U(8));
            TextRenderer.DrawText(g, _drive.Name, Theme.BodyBold,
                new Rectangle(textX, rect.Y + U(14), textW, U(22)),
                Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            string sub = $"{StorageTypeNames.ShortBadge(_drive.Type)} · {(_drive.ReadOnly ? "只读" : "可读写")}";
            TextRenderer.DrawText(g, sub, Theme.Caption,
                new Rectangle(textX, rect.Y + U(38), textW, U(20)),
                Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>Owner-drawn right-side dashboard panel for either the selected drive's
    /// rich info grid or the welcome/dependency overview when empty.</summary>
    private sealed class DetailDashboard : Control
    {
        private DriveConfig _drive;
        private MountState _state;
        private DriveStats? _stats;
        private bool _hasRclone = true;
        private bool _rcloneEmbedded;
        private bool _hasWinFsp = true;
        private float _fadeAnim = 1f;
        private float _spinnerAngle;
        private float _pulsePhase;

        public bool NeedsAnimation => _drive != null && _state is MountState.Mounting or MountState.Unmounting or MountState.Mounted;

        public DetailDashboard()
        {
            BackColor = Theme.Card;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetDependencyStatus(bool hasRclone, bool rcloneEmbedded, bool hasWinFsp)
        {
            _hasRclone = hasRclone;
            _rcloneEmbedded = rcloneEmbedded;
            _hasWinFsp = hasWinFsp;
            Invalidate();
        }

        public void SetDrive(DriveConfig drive, MountState state, DriveStats? stats, bool animate)
        {
            _drive = drive;
            _state = state;
            _stats = stats;
            if (animate)
            {
                _fadeAnim = 0.25f;
                Animator.Animate(this, 0.25f, 1f, 180, v =>
                {
                    _fadeAnim = v;
                    if (!IsDisposed) Invalidate();
                }, Animator.EaseOutCubic);
            }
            else
            {
                _fadeAnim = 1f;
                Invalidate();
            }
        }

        public void SetAnimPhase(float spinnerAngle, float pulsePhase)
        {
            _spinnerAngle = spinnerAngle;
            _pulsePhase = pulsePhase;
            if (!IsDisposed) Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Animator.Cancel(this);
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int U(double v) => Theme.Scale(this, v);

            if (_drive == null)
            {
                PaintWelcome(g, U);
                return;
            }

            int slideOff = (int)Math.Round((1f - _fadeAnim) * U(8));

            // Top hero row: big badge + title + type tag + status badge
            int badgeSz = U(50);
            var badge = new Rectangle(0, slideOff, badgeSz, badgeSz);
            var (topC, botC) = Theme.StorageAccent(_drive.Type);
            Theme.FillRoundedGradient(g, badge, U(14), topC, botC);
            TextRenderer.DrawText(g, _drive.DriveLetter + ":", Theme.Font(15f, FontStyle.Bold),
                badge, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // Status pill on right
            string stText = StateText(_state);
            var stSz = TextRenderer.MeasureText(stText, Theme.BodyBold, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int pillW = stSz.Width + U(34);
            int pillH = U(30);
            var pillRect = new Rectangle(Width - pillW, slideOff + (badgeSz - pillH) / 2, pillW, pillH);

            Color pillBg, pillFg;
            switch (_state)
            {
                case MountState.Mounted: pillBg = Theme.GreenSoft; pillFg = Theme.Green; break;
                case MountState.Mounting:
                case MountState.Unmounting: pillBg = Theme.OrangeSoft; pillFg = Theme.Orange; break;
                case MountState.Error: pillBg = Theme.RedSoft; pillFg = Theme.Red; break;
                default: pillBg = Theme.SecondaryFill; pillFg = Theme.TextSecondary; break;
            }
            Theme.FillRounded(g, pillRect, pillH / 2f, pillBg);

            if (_state is MountState.Mounting or MountState.Unmounting)
            {
                float spSz = Theme.ScaleF(this, 12f);
                Theme.DrawSpinner(g, new RectangleF(pillRect.X + U(10), pillRect.Y + (pillH - spSz) / 2f, spSz, spSz),
                    _spinnerAngle, pillFg, Theme.ScaleF(this, 2f));
            }
            else
            {
                float dotSz = Theme.ScaleF(this, 8f);
                float dx = pillRect.X + U(11);
                float dy = pillRect.Y + (pillH - dotSz) / 2f;
                if (_state == MountState.Mounted)
                {
                    float pulse = (MathF.Sin(_pulsePhase) + 1f) * 0.5f;
                    float ring = dotSz + Theme.ScaleF(this, 5f) * pulse;
                    using var rb = new SolidBrush(Color.FromArgb((int)Math.Round(90 * (1f - pulse)), pillFg));
                    g.FillEllipse(rb, dx + (dotSz - ring) / 2f, dy + (dotSz - ring) / 2f, ring, ring);
                }
                using var db = new SolidBrush(pillFg);
                g.FillEllipse(db, dx, dy, dotSz, dotSz);
            }
            TextRenderer.DrawText(g, stText, Theme.BodyBold,
                new Rectangle(pillRect.X + U(25), pillRect.Y, stSz.Width + U(4), pillH),
                pillFg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // Title + Subtitle
            int tx = badge.Right + U(14);
            int tw = Math.Max(U(80), pillRect.Left - tx - U(10));
            TextRenderer.DrawText(g, _drive.Name, Theme.Title,
                new Rectangle(tx, slideOff + U(1), tw, U(28)),
                Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, StorageTypeNames.Display(_drive.Type), Theme.Caption,
                new Rectangle(tx, slideOff + U(30), tw, U(18)),
                Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            // Hairline separator
            int sepY = slideOff + badgeSz + U(16);
            using (var sepPen = new Pen(Theme.Separator, 1f))
                g.DrawLine(sepPen, 0, sepY, Width, sepY);

            // 2-row responsive info grid:
            // Row 1: 3 equal tiles (盘符 | 读写模式 | 缓存与自启)
            // Row 2: 2 tiles in 1:2 ratio (实时传输状态 | 宽幅远程目标)
            int gridTop = sepY + U(14);
            int colGap = U(10);
            int rowGap = U(10);
            int availH = Math.Max(U(96), Height - gridTop - U(4));
            int tileH = Math.Clamp((availH - rowGap) / 2, U(44), U(64));

            int col3W = (Width - colGap * 2) / 3;
            int col3LastW = Width - (col3W + colGap) * 2;

            DrawTile(g, new Rectangle(0, gridTop, col3W, tileH), "挂载盘符", $"{_drive.DriveLetter}:\\", U);
            DrawTile(g, new Rectangle(col3W + colGap, gridTop, col3W, tileH),
                "读写模式", _drive.ReadOnly ? "只读模式" : "完整可读写", U);
            DrawTile(g, new Rectangle((col3W + colGap) * 2, gridTop, col3LastW, tileH),
                "缓存 / 自启", $"{_drive.CacheMaxSize} · {(_drive.AutoMount ? "开机自动" : "手动")}", U);

            int r2Y = gridTop + tileH + rowGap;
            string speedText = _state == MountState.Mounted
                ? (_stats.HasValue ? $"{Core.FormatSpeed(_stats.Value.SpeedBytesPerSec)} · {Core.FormatBytes(_stats.Value.TotalBytes)}" : "已就绪 · 空闲")
                : (_state == MountState.Mounting ? "正在建立连接…" : "未挂载");

            int leftTileW = col3W;
            int rightTileW = Width - leftTileW - colGap;
            DrawTile(g, new Rectangle(0, r2Y, leftTileW, tileH), "实时传输", speedText, U);
            DrawTile(g, new Rectangle(leftTileW + colGap, r2Y, rightTileW, tileH),
                "远程目标", Core.FriendlyEndpoint(_drive), U);
        }

        private void DrawTile(Graphics g, Rectangle rect, string label, string value, Func<double, int> U)
        {
            if (rect.Height < U(30) || rect.Width < U(60)) return;
            Theme.FillRounded(g, rect, U(10), Theme.SurfaceSubtle);
            int px = U(12);
            int mid = rect.Y + rect.Height / 2;
            TextRenderer.DrawText(g, label, Theme.Caption,
                new Rectangle(rect.X + px, rect.Y + U(6), rect.Width - px * 2, Math.Max(U(16), mid - rect.Y - U(6))),
                Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, value ?? "", Theme.BodyBold,
                new Rectangle(rect.X + px, mid, rect.Width - px * 2, Math.Max(U(18), rect.Bottom - mid - U(6))),
                Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        private void PaintWelcome(Graphics g, Func<double, int> U)
        {
            TextRenderer.DrawText(g, "欢迎使用 SunDrive", Theme.Title,
                new Rectangle(0, 0, Width, U(30)),
                Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "添加云存储后，即可在此查看状态、实时传输速率并一键挂载为 Windows 本地盘符。", Theme.Body,
                new Rectangle(0, U(34), Width, U(40)),
                Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);

            int sepY = U(82);
            using (var pen = new Pen(Theme.Separator, 1f)) g.DrawLine(pen, 0, sepY, Width, sepY);

            // Runtime environment check cards
            int y = sepY + U(16);
            int gap = U(10);
            int halfW = (Width - gap) / 2;
            int envH = U(54);
            DrawEnvBadge(g, new Rectangle(0, y, halfW, envH), "rclone 引擎",
                _hasRclone ? (_rcloneEmbedded ? "已就绪（内置单文件）" : "已就绪") : "未找到 rclone.exe", _hasRclone, U);
            DrawEnvBadge(g, new Rectangle(halfW + gap, y, Width - halfW - gap, envH), "WinFsp 驱动",
                _hasWinFsp ? "已安装" : "未安装（挂载必需）", _hasWinFsp, U);

            // Feature highlights
            int fY = y + envH + U(16);
            int fH = Math.Max(U(54), Height - fY - U(4));
            int colW = (Width - gap * 2) / 3;
            DrawTile(g, new Rectangle(0, fY, colW, Math.Min(fH, U(66))), "对象存储读写", "R2 / S3 原生读写", U);
            DrawTile(g, new Rectangle(colW + gap, fY, colW, Math.Min(fH, U(66))), "无数量限制", "C-Z 盘符随心挂", U);
            DrawTile(g, new Rectangle((colW + gap) * 2, fY, Width - (colW + gap) * 2, Math.Min(fH, U(66))), "安全存储", "DPAPI 本地加密", U);
        }

        private void DrawEnvBadge(Graphics g, Rectangle rect, string title, string status, bool ok, Func<double, int> U)
        {
            Theme.FillRounded(g, rect, U(10), ok ? Theme.GreenSoft : Theme.RedSoft);
            Color fg = ok ? Theme.Green : Theme.Red;
            float gs = Theme.ScaleF(this, 16f);
            Theme.DrawGlyph(g, ok ? GlyphKind.Check : GlyphKind.Info,
                new RectangleF(rect.X + U(12), rect.Y + (rect.Height - gs) / 2f, gs, gs), fg, Theme.ScaleF(this, 2f));
            int tx = rect.X + U(36);
            TextRenderer.DrawText(g, title, Theme.Caption,
                new Rectangle(tx, rect.Y + U(8), rect.Width - U(44), U(16)),
                Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, status, Theme.BodyBold,
                new Rectangle(tx, rect.Y + U(26), rect.Width - U(44), U(20)),
                fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    private sealed class NoticeBanner : Control
    {
        private const string Message =
            "挂载盘内删除文件会直接同步删除云端文件（无回收站），请谨慎操作。关闭窗口将最小化至系统托盘，右键托盘图标可退出。";

        public NoticeBanner()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public int MeasureHeight(int width)
        {
            int U(double v) => Theme.Scale(this, v);
            int textW = Math.Max(U(120), width - U(48));
            var sz = TextRenderer.MeasureText(Message, Theme.Caption, new Size(textW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            return Math.Max(U(44), sz.Height + U(18));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int U(double v) => Theme.Scale(this, v);

            Theme.FillRounded(g, new Rectangle(0, 0, Width, Height), U(11), Theme.OrangeSoft,
                Color.FromArgb(65, Theme.Orange));

            float gs = Theme.ScaleF(this, 16f);
            Theme.DrawGlyph(g, GlyphKind.Info,
                new RectangleF(U(12), (Height - gs) / 2f, gs, gs), Theme.Orange, Theme.ScaleF(this, 1.7f));

            TextRenderer.DrawText(g, Message, Theme.Caption,
                new Rectangle(U(36), U(8), Math.Max(10, Width - U(48)), Math.Max(10, Height - U(16))),
                Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }

    private sealed class LogHeaderBar : Control
    {
        public bool Expanded { get; set; } = true;
        public int LineCount { get; set; }
        private bool _hover;

        public LogHeaderBar()
        {
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int U(double v) => Theme.Scale(this, v);

            float gs = Theme.ScaleF(this, 14f);
            Theme.DrawGlyph(g, Expanded ? GlyphKind.ChevronDown : GlyphKind.ChevronUp,
                new RectangleF(U(2), (Height - gs) / 2f, gs, gs),
                _hover ? Theme.Primary : Theme.TextSecondary, Theme.ScaleF(this, 1.8f));

            var lblSz = TextRenderer.MeasureText("运行日志", Theme.BodyBold, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int lx = U(22);
            TextRenderer.DrawText(g, "运行日志", Theme.BodyBold,
                new Rectangle(lx, 0, lblSz.Width + U(4), Height),
                _hover ? Theme.Primary : Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            string badgeText = LineCount > 0 ? $"{LineCount} 条" : "空闲";
            var bSz = TextRenderer.MeasureText(badgeText, Theme.Caption, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int bw = bSz.Width + U(14);
            int bh = U(20);
            var bRect = new Rectangle(lx + lblSz.Width + U(10), (Height - bh) / 2, bw, bh);
            Theme.FillRounded(g, bRect, bh / 2f, Theme.SurfaceSubtle);
            TextRenderer.DrawText(g, badgeText, Theme.Caption, bRect, Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}
