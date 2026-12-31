using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SunDrive;

/// <summary>Modern add/edit storage dialog supporting 18 providers across
/// Personal/CN drives (123Pan, Guangyapan, Google Drive, OneDrive, Dropbox,
/// MEGA, pCloud, Koofr, Yandex), Enterprise Object Storage (R2, AWS S3, Aliyun OSS,
/// Tencent COS, Backblaze B2, S3 Compatible), and NAS protocols (WebDAV, SFTP, FTP).
/// Includes one-click OAuth browser login, R2/S3/B2 auto-bucket loading,
/// per-drive custom cache folder picker, and connection testing.</summary>
public sealed class EditDriveForm : Form
{
    private static readonly StorageType[] OrderedTypes =
    {
        // Domestic & Personal
        StorageType.Pan123,
        StorageType.GuangyaPan,
        StorageType.GoogleDrive,
        StorageType.OneDrive,
        StorageType.Dropbox,
        StorageType.Mega,
        StorageType.PCloud,
        StorageType.Koofr,
        StorageType.YandexDisk,
        // Enterprise Object Storage
        StorageType.CloudflareR2,
        StorageType.AwsS3,
        StorageType.AliyunOss,
        StorageType.TencentCos,
        StorageType.BackblazeB2,
        StorageType.S3Compatible,
        // NAS / Protocols
        StorageType.WebDav,
        StorageType.Sftp,
        StorageType.Ftp,
    };

    private readonly DriveConfig _drive;
    private readonly HashSet<string> _usedLetters;
    private readonly string _originalLetter;
    private readonly RcloneManager _manager;
    private readonly Dictionary<string, Control> _fields = new();
    private readonly Dictionary<string, Row> _rows = new();
    private readonly List<Section> _sections = new();

    private readonly ComboBox _catBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, IntegralHeight = false };
    private readonly ComboBox _typeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, IntegralHeight = false };
    private readonly ComboBox _letterBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, IntegralHeight = false };
    private readonly ComboBox _bucketBox = new() { DropDownStyle = ComboBoxStyle.DropDown, IntegralHeight = false };
    private readonly RoundedComboHost _catHost;
    private readonly RoundedComboHost _typeHost;
    private readonly RoundedComboHost _letterHost;
    private readonly RoundedComboHost _bucketHost;

    private readonly PillButton _loadBucketsBtn = new() { Text = "刷新桶列表", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Refresh };
    private readonly Label _bucketStatus = new()
    {
        Font = Theme.Caption, ForeColor = Theme.TextSecondary, AutoSize = false,
        BackColor = Theme.Card, Visible = false, TextAlign = ContentAlignment.MiddleLeft,
    };

    // OAuth row controls
    private readonly PillButton _oauthBtn = new() { Text = "浏览器授权登录", Variant = ButtonVariant.Primary, Glyph = GlyphKind.Plug };
    private readonly Label _oauthStatus = new()
    {
        Font = Theme.Caption, ForeColor = Theme.TextSecondary, AutoSize = false,
        BackColor = Theme.Card, TextAlign = ContentAlignment.MiddleLeft,
    };
    private string _oauthToken = "";
    private string _oneDriveDriveId = "";
    private string _oneDriveDriveType = "personal";
    private bool _authorizing;

    // Inline provider guide banner
    private readonly Label _guideLabel = new()
    {
        Font = Theme.Caption, ForeColor = Theme.TextSecondary, AutoSize = false,
        BackColor = Theme.Card, TextAlign = ContentAlignment.MiddleLeft,
    };

    private List<StorageType> _visibleTypes = new();
    private bool _updatingTypeDropdown;

    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 800 };
    private CancellationTokenSource _probeCts;
    private string _lastAutoSignature = "";
    private bool _loadingBuckets;
    private bool _testingConn;
    private bool _layingOut;

    private readonly Panel _header;
    private readonly Label _titleLbl;
    private readonly Label _subLbl;
    private readonly Panel _scroll;
    private readonly Panel _content;
    private readonly Panel _footer;
    private readonly Label _testStatusLbl;
    private readonly PillButton _testBtn;
    private readonly PillButton _okBtn;
    private readonly PillButton _cancelBtn;

    private sealed class Row
    {
        public string Key;
        public Panel Panel;
        public Label Label;
        public Control Control;
        public bool IsBucket;
        public bool IsOAuth;
        public bool IsGuide;
        public bool Visible = true;
    }

    private sealed class Section
    {
        public SectionLabel Label;
        public CardPanel Card;
        public List<Row> Rows = new();
    }

    private static readonly StorageType[] AllS3Types =
        { StorageType.CloudflareR2, StorageType.AwsS3, StorageType.AliyunOss, StorageType.TencentCos, StorageType.S3Compatible };
    private static readonly StorageType[] AllObjectTypes =
        { StorageType.CloudflareR2, StorageType.AwsS3, StorageType.AliyunOss, StorageType.TencentCos, StorageType.BackblazeB2, StorageType.S3Compatible };
    private static readonly StorageType[] AllWebDavTypes =
        { StorageType.WebDav, StorageType.Pan123, StorageType.GuangyaPan };
    private static readonly StorageType[] AllUserPassTypes =
        { StorageType.WebDav, StorageType.Pan123, StorageType.GuangyaPan, StorageType.Sftp, StorageType.Ftp, StorageType.Mega, StorageType.Koofr };

    private static readonly (string Key, string Label, string Placeholder, bool Secret, StorageType[] Types)[] FieldDefs =
    {
        ("AccountId", "账号 ID（R2）", "32 位 Cloudflare Account ID", false, new[] { StorageType.CloudflareR2 }),
        ("Endpoint",  "Endpoint", "例如 https://oss-cn-hangzhou.aliyuncs.com", false, AllS3Types),
        ("Region",    "Region（可空）", "例如 us-east-1 / ap-shanghai / auto", false, new[] { StorageType.AwsS3, StorageType.AliyunOss, StorageType.TencentCos, StorageType.S3Compatible }),
        ("AccessKey", "Access Key / Key ID", "粘贴 Access Key ID（B2 填 Key ID）", false, AllObjectTypes),
        ("SecretKey", "Secret Key", "粘贴 Secret Access Key（B2 填 Application Key）", true, AllObjectTypes),
        ("Url",       "WebDAV 地址", "https://...", false, AllWebDavTypes),
        ("Host",      "服务器主机", "例如 192.168.1.10 或 nas.example.com", false, new[] { StorageType.Sftp, StorageType.Ftp }),
        ("Port",      "端口（0=默认）", "SFTP 默认 22，FTP 默认 21", false, new[] { StorageType.Sftp, StorageType.Ftp }),
        ("Username",  "账号 / 用户名", "输入用户名或邮箱", false, AllUserPassTypes),
        ("Password",  "密码 / 应用密码", "输入密码（123网盘/Koofr 请填应用密码）", true, AllUserPassTypes),
        ("KeyFile",   "私钥路径（可空）", "例如 C:\\Users\\...\\.ssh\\id_ed25519", false, new[] { StorageType.Sftp }),
    };

    private int U(double v) => Theme.Scale(this, v);

    private StorageType SelectedType =>
        _typeBox.SelectedIndex >= 0 && _typeBox.SelectedIndex < _visibleTypes.Count
            ? _visibleTypes[_typeBox.SelectedIndex]
            : StorageType.CloudflareR2;

    public EditDriveForm(DriveConfig drive, IEnumerable<string> usedLetters, RcloneManager manager)
    {
        _drive = drive;
        _usedLetters = new HashSet<string>(usedLetters, StringComparer.OrdinalIgnoreCase);
        _originalLetter = drive.DriveLetter;
        _manager = manager;
        _oauthToken = drive.OAuthToken ?? "";
        _oneDriveDriveId = drive.OneDriveDriveId ?? "";
        _oneDriveDriveType = string.IsNullOrWhiteSpace(drive.OneDriveDriveType) ? "personal" : drive.OneDriveDriveType;

        bool isNew = string.IsNullOrWhiteSpace(drive.Name);
        Text = isNew ? "添加云存储" : "编辑云存储";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        Theme.ApplyForm(this);
        Icon = Theme.LoadAppIcon();

        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        int initW = Math.Min(U(680), wa.Width - U(40));
        int initH = Math.Min(U(780), wa.Height - U(48));
        ClientSize = new Size(initW, initH);
        MinimumSize = new Size(Math.Min(U(580), wa.Width - U(40)), Math.Min(U(520), wa.Height - U(48)));

        // ---- Header ----
        _header = new Panel { Dock = DockStyle.Top, BackColor = Theme.Background };
        _titleLbl = new Label
        {
            Text = Text,
            Font = Theme.Font(18f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            BackColor = Theme.Background,
            AutoSize = true,
        };
        _subLbl = new Label
        {
            Text = isNew ? "支持 123网盘 / 光鸭网盘 / Google Drive / OneDrive / R2 / S3 / OSS / COS / WebDAV / SFTP / FTP"
                         : $"正在编辑「{drive.Name}」({drive.DriveLetter}:)",
            Font = Theme.Caption,
            ForeColor = Theme.TextSecondary,
            BackColor = Theme.Background,
            AutoSize = true,
        };
        _header.Controls.Add(_titleLbl);
        _header.Controls.Add(_subLbl);

        // ---- Scrollable Content ----
        _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Background };
        Theme.ApplyNativeDarkTheme(_scroll);
        _content = new Panel { Location = Point.Empty, BackColor = Theme.Background };
        _scroll.Controls.Add(_content);
        _scroll.Resize += (_, _) => LayoutContent();

        // ---- Basic Group ----
        var basic = MakeSection("基本信息");
        AddRow(basic, null, "名称", TextBoxFor("Name", drive.Name, "例如：我的 123网盘 / Cloudflare R2"));

        _catBox.Items.AddRange(new object[]
        {
            "全部分类",
            "个人网盘（123网盘 / 光鸭 / Google Drive / OneDrive…）",
            "对象存储（R2 / Amazon S3 / 阿里云 OSS / 腾讯云 COS / B2…）",
            "NAS 与协议（WebDAV / SFTP / FTP）",
        });
        _catBox.SelectedIndex = 0;
        _catHost = new RoundedComboHost(_catBox);
        _catBox.SelectedIndexChanged += (_, _) => PopulateTypeDropdown(SelectedType);
        AddRow(basic, null, "存储分类", _catHost);

        _typeHost = new RoundedComboHost(_typeBox);
        _typeBox.SelectedIndexChanged += (_, _) =>
        {
            if (_updatingTypeDropdown) return;
            _lastAutoSignature = "";
            SetBucketStatus("", false);
            UpdateFieldVisibility();
            ScheduleBucketLoad();
        };
        _fields["Type"] = _typeBox;
        AddRow(basic, null, "存储类型", _typeHost);

        for (char c = 'C'; c <= 'Z'; c++)
        {
            var letter = c.ToString();
            bool occupied = RcloneManager.DriveLetterExists(letter) && !string.Equals(letter, drive.DriveLetter, StringComparison.OrdinalIgnoreCase);
            bool takenByOther = _usedLetters.Contains(letter) && !string.Equals(letter, drive.DriveLetter, StringComparison.OrdinalIgnoreCase);
            _letterBox.Items.Add(occupied || takenByOther ? $"{letter}:（已占用）" : $"{letter}:");
            if (string.Equals(letter, drive.DriveLetter, StringComparison.OrdinalIgnoreCase))
                _letterBox.SelectedIndex = _letterBox.Items.Count - 1;
        }
        if (_letterBox.SelectedIndex < 0) _letterBox.SelectedIndex = 0;
        _letterHost = new RoundedComboHost(_letterBox);
        AddRow(basic, null, "挂载盘符", _letterHost);

        // ---- Connection Group ----
        var conn = MakeSection("连接信息");
        AddGuideRow(conn);
        AddOAuthRow(conn);

        foreach (var (key, label, placeholder, secret, _) in FieldDefs)
        {
            var value = key == "Port"
                ? (drive.Port > 0 ? drive.Port.ToString() : "0")
                : typeof(DriveConfig).GetProperty(key)?.GetValue(drive)?.ToString() ?? "";
            var tb = TextBoxFor(key, value, placeholder);
            if (secret) tb.UseSystemPasswordChar = true;
            if (key == "KeyFile")
            {
                tb.BrowseButtonText = "浏览";
                tb.BrowseClicked += (_, _) => BrowseKeyFile(tb);
            }
            if (key is "AccountId" or "Endpoint" or "Region" or "AccessKey" or "SecretKey")
                tb.TextChangedInner += (_, _) => ScheduleBucketLoad();
            AddRow(conn, key, label, tb);
        }

        _bucketBox.Text = drive.Bucket ?? "";
        _bucketHost = new RoundedComboHost(_bucketBox);
        AddBucketRow(conn);

        // ---- Options Group ----
        var options = MakeSection("挂载与缓存选项");
        AddRow(options, null, "远程子目录（可空）", TextBoxFor("RemotePath", drive.RemotePath, "例如 photos/2026（SFTP 以 / 开头为绝对路径）"));
        AddRow(options, null, "本地缓存上限", TextBoxFor("CacheMaxSize", drive.CacheMaxSize, "50G / 500M / off"));

        var cacheDirTb = TextBoxFor("CacheDir", drive.CacheDir, "留空使用全局缓存目录（建议选 D: 盘等大容量盘）");
        cacheDirTb.BrowseButtonText = "浏览";
        cacheDirTb.BrowseClicked += (_, _) => BrowseCacheDir(cacheDirTb);
        AddRow(options, null, "自定义缓存目录", cacheDirTb);

        var autoMount = new IosToggle { Text = "开机自动挂载该存储", Checked = drive.AutoMount };
        var readOnly = new IosToggle { Text = "只读挂载（默认完整可读写）", Checked = drive.ReadOnly };
        var skipTls = new IosToggle { Text = "忽略 HTTPS/TLS 证书错误（自签 NAS/MinIO 证书）", Checked = drive.SkipTlsVerify };
        _fields["AutoMount"] = autoMount;
        _fields["ReadOnly"] = readOnly;
        _fields["SkipTlsVerify"] = skipTls;
        AddRow(options, null, "", autoMount);
        AddRow(options, null, "", readOnly);
        AddRow(options, null, "", skipTls);

        // ---- Footer Buttons ----
        _testBtn = new PillButton { Text = "测试连接", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Plug };
        _cancelBtn = new PillButton { Text = "取消", Variant = ButtonVariant.Secondary, DialogResult = DialogResult.Cancel };
        _okBtn = new PillButton { Text = "保存配置", Variant = ButtonVariant.Primary, Glyph = GlyphKind.Check };
        _testStatusLbl = new Label
        {
            Font = Theme.Caption, ForeColor = Theme.TextSecondary, BackColor = Theme.Background,
            AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
        };

        _testBtn.Click += async (_, _) => await TestConnectionAsync();
        _okBtn.Click += (_, _) => { if (Apply()) { DialogResult = DialogResult.OK; Close(); } };

        _footer = new Panel { Dock = DockStyle.Bottom, BackColor = Theme.Background };
        _footer.Controls.Add(_testBtn);
        _footer.Controls.Add(_testStatusLbl);
        _footer.Controls.Add(_okBtn);
        _footer.Controls.Add(_cancelBtn);
        _footer.Resize += (_, _) => LayoutFooter();

        Controls.Add(_scroll);
        Controls.Add(_footer);
        Controls.Add(_header);

        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadBucketsAsync(manual: false); };
        _loadBucketsBtn.Click += async (_, _) => await LoadBucketsAsync(manual: true);
        _oauthBtn.Click += async (_, _) => await AuthorizeOAuthAsync();

        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        };

        FormClosed += (_, _) =>
        {
            _debounce.Dispose();
            try { _probeCts?.Cancel(); _probeCts?.Dispose(); } catch { /* ignore */ }
        };

        Opacity = 0;
        DpiChanged += (_, _) => { LayoutHeader(); LayoutFooter(); LayoutContent(); Invalidate(true); };
        Shown += (_, _) =>
        {
            LayoutHeader();
            LayoutFooter();
            LayoutContent();
            Animator.Animate((this, "dlgfade"), 0f, 1f, 170, v => { if (!IsDisposed) Opacity = v; }, Animator.EaseOutCubic);
        };

        PopulateTypeDropdown(drive.Type);
        UpdateOAuthStatusLabel();
        UpdateFieldVisibility();
        ScheduleBucketLoad();
    }

    private void PopulateTypeDropdown(StorageType preferred)
    {
        _updatingTypeDropdown = true;
        try
        {
            var cat = (StorageCategory)_catBox.SelectedIndex;
            _visibleTypes = OrderedTypes
                .Where(t => cat == StorageCategory.All || StorageTypeNames.CategoryOf(t) == cat)
                .ToList();
            _typeBox.BeginUpdate();
            _typeBox.Items.Clear();
            foreach (var t in _visibleTypes)
                _typeBox.Items.Add(StorageTypeNames.Display(t));
            int idx = _visibleTypes.IndexOf(preferred);
            _typeBox.SelectedIndex = idx >= 0 ? idx : 0;
            _typeBox.EndUpdate();
        }
        finally
        {
            _updatingTypeDropdown = false;
        }
        UpdateFieldVisibility();
    }

    // ---------- Construction Helpers ----------
    private Section MakeSection(string title)
    {
        var section = new Section
        {
            Label = new SectionLabel(title),
            Card = new CardPanel(),
        };
        _content.Controls.Add(section.Label);
        _content.Controls.Add(section.Card);
        _sections.Add(section);
        return section;
    }

    private void AddRow(Section section, string key, string label, Control control)
    {
        var row = new Row { Key = key, Control = control, Panel = new Panel { BackColor = Theme.Card } };
        if (!string.IsNullOrEmpty(label))
        {
            row.Label = new Label
            {
                Text = label, Font = Theme.Body, ForeColor = Theme.TextPrimary,
                AutoSize = false, BackColor = Theme.Card, TextAlign = ContentAlignment.MiddleLeft,
            };
            row.Panel.Controls.Add(row.Label);
        }
        row.Panel.Controls.Add(control);
        section.Card.Controls.Add(row.Panel);
        section.Rows.Add(row);
        if (key != null) _rows[key] = row;
    }

    private void AddGuideRow(Section section)
    {
        var row = new Row { Key = "__guide", IsGuide = true, Panel = new Panel { BackColor = Theme.Card } };
        row.Panel.Controls.Add(_guideLabel);
        section.Card.Controls.Add(row.Panel);
        section.Rows.Add(row);
        _rows["__guide"] = row;
    }

    private void AddOAuthRow(Section section)
    {
        var row = new Row { Key = "__oauth", IsOAuth = true, Panel = new Panel { BackColor = Theme.Card } };
        row.Label = new Label
        {
            Text = "账号授权", Font = Theme.Body, ForeColor = Theme.TextPrimary,
            AutoSize = false, BackColor = Theme.Card, TextAlign = ContentAlignment.MiddleLeft,
        };
        row.Panel.Controls.Add(row.Label);
        row.Panel.Controls.Add(_oauthBtn);
        row.Panel.Controls.Add(_oauthStatus);
        section.Card.Controls.Add(row.Panel);
        section.Rows.Add(row);
        _rows["__oauth"] = row;
    }

    private void AddBucketRow(Section section)
    {
        _fields["Bucket"] = _bucketBox;
        var row = new Row { Key = "Bucket", IsBucket = true, Panel = new Panel { BackColor = Theme.Card } };
        row.Label = new Label
        {
            Text = "桶名 (Bucket)", Font = Theme.Body, ForeColor = Theme.TextPrimary,
            AutoSize = false, BackColor = Theme.Card, TextAlign = ContentAlignment.MiddleLeft,
        };
        row.Panel.Controls.Add(row.Label);
        row.Panel.Controls.Add(_bucketHost);
        row.Panel.Controls.Add(_loadBucketsBtn);
        row.Panel.Controls.Add(_bucketStatus);
        section.Card.Controls.Add(row.Panel);
        section.Rows.Add(row);
        _rows["Bucket"] = row;
    }

    private RoundedTextBox TextBoxFor(string key, string value, string placeholder)
    {
        var tb = new RoundedTextBox { Text = value, Placeholder = placeholder, BackColor = Theme.Card };
        _fields[key] = tb;
        return tb;
    }

    private void BrowseKeyFile(RoundedTextBox tb)
    {
        using var dlg = new OpenFileDialog
        {
            Title = "选择 SSH 私钥文件",
            Filter = "私钥文件 (*.pem;*.ppk;id_*)|*.pem;*.ppk;id_*|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            tb.Text = dlg.FileName;
    }

    private void BrowseCacheDir(RoundedTextBox tb)
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "选择该存储专用的本地 VFS 缓存文件夹（留空则使用全局缓存目录）",
            UseDescriptionForTitle = true,
            SelectedPath = tb.Text,
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            tb.Text = dlg.SelectedPath;
    }

    // ---------- Explicit DPI Layout ----------
    private void LayoutHeader()
    {
        _header.Height = U(74);
        _titleLbl.Location = new Point(U(22), U(12));
        _subLbl.Location = new Point(U(23), U(46));
    }

    private void LayoutFooter()
    {
        if (_footer == null || _footer.ClientSize.Width == 0) return;
        _footer.Height = U(68);
        int h = U(38);
        int y = (_footer.ClientSize.Height - h) / 2;
        int pad = U(22);

        int testW = _testBtn.MeasurePreferredWidth(104);
        int okW = _okBtn.MeasurePreferredWidth(112);
        int cancelW = _cancelBtn.MeasurePreferredWidth(84);

        _testBtn.SetBounds(pad, y, testW, h);
        _okBtn.SetBounds(_footer.ClientSize.Width - pad - okW, y, okW, h);
        _cancelBtn.SetBounds(_okBtn.Left - U(10) - cancelW, y, cancelW, h);

        int statusX = _testBtn.Right + U(12);
        int statusW = Math.Max(0, _cancelBtn.Left - statusX - U(10));
        _testStatusLbl.SetBounds(statusX, y, statusW, h);
    }

    private void LayoutContent()
    {
        if (_layingOut || _scroll == null || _sections.Count == 0) return;
        if (_scroll.ClientSize.Width <= 0 || _scroll.ClientSize.Height <= 0) return;
        _layingOut = true;
        try
        {
            int available = _scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - U(2);
            int contentW = Math.Max(available, U(500));
            int margin = U(22);
            int cardW = contentW - margin * 2;
            int labelW = U(144);
            int rowH = U(52);
            int inputH = U(36);

            int y = U(2);
            bool first = true;
            foreach (var section in _sections)
            {
                y += first ? U(4) : U(16);
                first = false;
                section.Label.SetBounds(margin + U(4), y, cardW - U(8), U(22));
                y += U(26);

                int cardY = y;
                int rowY = U(10);
                foreach (var row in section.Rows)
                {
                    row.Panel.Visible = row.Visible;
                    if (!row.Visible) continue;
                    int rowW = cardW - U(32);

                    if (row.IsGuide)
                    {
                        var sz = TextRenderer.MeasureText(_guideLabel.Text, Theme.Caption,
                            new Size(Math.Max(U(120), rowW - U(16)), int.MaxValue), TextFormatFlags.WordBreak);
                        int gh = Math.Max(U(34), sz.Height + U(12));
                        row.Panel.SetBounds(U(16), rowY, rowW, gh);
                        _guideLabel.SetBounds(U(4), 0, rowW - U(8), gh);
                        rowY += gh + U(4);
                        continue;
                    }

                    int h = row.IsBucket && _bucketStatus.Visible ? U(80) : rowH;
                    row.Panel.SetBounds(U(16), rowY, rowW, h);
                    int ctrlX = labelW + U(8);
                    int ctrlW = Math.Max(U(120), rowW - ctrlX);
                    row.Label?.SetBounds(0, 0, labelW, rowH);

                    if (row.IsOAuth)
                    {
                        int btnW = _oauthBtn.MeasurePreferredWidth(148);
                        int boxY = (rowH - inputH) / 2;
                        _oauthBtn.SetBounds(ctrlX, boxY, btnW, inputH);
                        _oauthStatus.SetBounds(ctrlX + btnW + U(12), boxY, Math.Max(U(60), ctrlW - btnW - U(12)), inputH);
                    }
                    else if (row.IsBucket)
                    {
                        int btnW = _loadBucketsBtn.MeasurePreferredWidth(114);
                        int boxY = (rowH - inputH) / 2;
                        _bucketHost.SetBounds(ctrlX, boxY, Math.Max(U(100), ctrlW - btnW - U(8)), inputH);
                        _bucketBox.DropDownHeight = U(220);
                        _loadBucketsBtn.SetBounds(ctrlX + ctrlW - btnW, boxY, btnW, inputH);
                        _bucketStatus.SetBounds(ctrlX, rowH - U(2), ctrlW, U(24));
                    }
                    else if (row.Control is IosToggle)
                    {
                        int th = U(32);
                        row.Control.SetBounds(ctrlX, (rowH - th) / 2, ctrlW, th);
                    }
                    else
                    {
                        row.Control.SetBounds(ctrlX, (rowH - inputH) / 2, ctrlW, inputH);
                        if (row.Control is RoundedComboHost host)
                            host.Combo.DropDownHeight = U(240);
                    }
                    rowY += h;
                }

                int cardH = rowY + U(10);
                section.Card.SetBounds(margin, cardY, cardW, cardH);
                y = cardY + cardH;
            }

            int contentH = y + U(18);
            _content.SetBounds(0, 0, contentW, contentH);
            _scroll.AutoScrollMinSize = new Size(contentW, contentH);
        }
        finally { _layingOut = false; }
    }

    private void SetBucketStatus(string text, bool isError)
    {
        _bucketStatus.Text = text ?? "";
        _bucketStatus.ForeColor = isError ? Theme.Red : Theme.TextSecondary;
        _bucketStatus.Visible = !string.IsNullOrEmpty(text);
        LayoutContent();
    }

    private void UpdateOAuthStatusLabel()
    {
        if (!string.IsNullOrWhiteSpace(_oauthToken))
        {
            _oauthStatus.Text = "✓ 已获取授权令牌（加密保存）";
            _oauthStatus.ForeColor = Theme.Green;
        }
        else
        {
            _oauthStatus.Text = "未授权，点击左侧按钮打开浏览器登录";
            _oauthStatus.ForeColor = Theme.TextSecondary;
        }
    }

    private string ProviderGuideText(StorageType type) => type switch
    {
        StorageType.Pan123 => "提示：在 123网盘「第三方挂载 → WebDAV」获取专属地址、账号（手机号）与应用密码；非会员可填本地 OpenList / AList 的 WebDAV 地址（如 http://127.0.0.1:5244/dav/123pan）。",
        StorageType.GuangyaPan => "提示：光鸭网盘暂未开放原生标准 WebDAV，请填写 OpenList / AList / MoviePilot 转发的 WebDAV 地址（如 http://127.0.0.1:5244/dav/光鸭网盘）及对应账号密码。",
        StorageType.GoogleDrive or StorageType.OneDrive or StorageType.Dropbox or StorageType.PCloud or StorageType.YandexDisk
            => $"提示：点击「浏览器授权登录」并在官方页面确认授权，令牌会自动回填并经 Windows DPAPI 加密保存。",
        StorageType.Koofr => "提示：Koofr 请在后台 Preferences → Password 生成应用专用密码填入下方密码框。",
        StorageType.AliyunOss => "提示：Endpoint 示例 https://oss-cn-hangzhou.aliyuncs.com，填好 Access Key 后会自动列出桶名。",
        StorageType.TencentCos => "提示：Endpoint 可留空（默认 cos.ap-guangzhou.myqcloud.com；填写 Region 如 ap-shanghai / ap-hongkong 后自动生成对应地域地址），填好 SecretId / SecretKey 后自动列出桶名。",
        StorageType.BackblazeB2 => "提示：Access Key 填 B2 的 keyID，Secret Key 填 applicationKey，填好后会自动列出桶名。",
        _ => "",
    };

    private void UpdateFieldVisibility()
    {
        var type = SelectedType;
        foreach (var (key, _, _, _, types) in FieldDefs)
            if (_rows.TryGetValue(key, out var row)) row.Visible = types.Contains(type);

        if (_rows.TryGetValue("Bucket", out var bucketRow))
            bucketRow.Visible = StorageTypeNames.IsObjectStorage(type);
        if (_rows.TryGetValue("__oauth", out var oauthRow))
            oauthRow.Visible = StorageTypeNames.IsOAuthBackend(type);

        var guide = ProviderGuideText(type);
        if (_rows.TryGetValue("__guide", out var guideRow))
        {
            _guideLabel.Text = guide;
            guideRow.Visible = guide.Length > 0;
        }

        // Dynamic helpful placeholders per provider
        if (_fields.TryGetValue("Url", out var urlCtrl) && urlCtrl is RoundedTextBox urlTb)
        {
            urlTb.Placeholder = type switch
            {
                StorageType.Pan123 => "https://webdav-xxx-123pan.cn/webdav 或 http://127.0.0.1:5244/dav/123pan",
                StorageType.GuangyaPan => "http://127.0.0.1:5244/dav/光鸭网盘",
                _ => "https://dav.example.com/dav",
            };
        }
        if (_fields.TryGetValue("Endpoint", out var epCtrl) && epCtrl is RoundedTextBox epTb)
        {
            epTb.Placeholder = type switch
            {
                StorageType.AliyunOss => "https://oss-cn-hangzhou.aliyuncs.com",
                StorageType.TencentCos => "可留空（默认 cos.ap-guangzhou.myqcloud.com，或按 Region 自动生成）",
                StorageType.CloudflareR2 => "可留空（根据账号 ID 自动生成）",
                StorageType.AwsS3 => "可留空（AWS 官方自动根据 Region 路由）",
                _ => "https://s3.example.com",
            };
        }

        LayoutContent();
    }

    private string TextOf(string key) => _fields.TryGetValue(key, out var c) ? (c.Text ?? "").Trim() : "";

    private DriveConfig BuildCandidateFromForm()
    {
        var letterStr = _letterBox.SelectedItem?.ToString() ?? "R:";
        return new DriveConfig
        {
            Id = _drive.Id,
            Name = string.IsNullOrWhiteSpace(TextOf("Name")) ? "test" : TextOf("Name"),
            Type = SelectedType,
            DriveLetter = letterStr.Length > 0 ? letterStr[..1] : "R",
            AccountId = TextOf("AccountId"),
            Endpoint = TextOf("Endpoint"),
            Region = TextOf("Region"),
            Bucket = TextOf("Bucket"),
            AccessKey = TextOf("AccessKey"),
            SecretKey = TextOf("SecretKey"),
            Url = TextOf("Url"),
            Host = TextOf("Host"),
            Port = int.TryParse(TextOf("Port"), out var port) ? port : 0,
            Username = TextOf("Username"),
            Password = TextOf("Password"),
            KeyFile = TextOf("KeyFile"),
            OAuthToken = _oauthToken,
            OneDriveDriveId = _oneDriveDriveId,
            OneDriveDriveType = _oneDriveDriveType,
            RemotePath = TextOf("RemotePath"),
            CacheMaxSize = TextOf("CacheMaxSize"),
            CacheDir = TextOf("CacheDir"),
            AutoMount = (_fields["AutoMount"] as IosToggle)?.Checked ?? false,
            ReadOnly = (_fields["ReadOnly"] as IosToggle)?.Checked ?? false,
            SkipTlsVerify = (_fields["SkipTlsVerify"] as IosToggle)?.Checked ?? false,
        };
    }

    // ---------- OAuth Browser Authorization ----------
    private async Task AuthorizeOAuthAsync()
    {
        if (_authorizing) return;
        var type = SelectedType;
        if (!StorageTypeNames.IsOAuthBackend(type)) return;

        _authorizing = true;
        _oauthBtn.Enabled = false;
        _oauthBtn.Text = "等待浏览器完成…";
        _oauthStatus.Text = "已在浏览器打开登录页，请在浏览器中允许授权…";
        _oauthStatus.ForeColor = Theme.Primary;

        try
        {
            _probeCts?.Cancel();
            _probeCts?.Dispose();
            _probeCts = new CancellationTokenSource();
            var (ok, token, driveId, driveType, msg) = await _manager.AuthorizeOAuthAsync(type, _probeCts.Token);
            if (IsDisposed) return;
            if (ok)
            {
                _oauthToken = token;
                if (!string.IsNullOrEmpty(driveId)) _oneDriveDriveId = driveId;
                if (!string.IsNullOrEmpty(driveType)) _oneDriveDriveType = driveType;
                UpdateOAuthStatusLabel();
                SetTestStatus("✓ 浏览器授权成功", isError: false);
            }
            else
            {
                _oauthStatus.Text = "授权失败：" + msg;
                _oauthStatus.ForeColor = Theme.Red;
            }
        }
        finally
        {
            _authorizing = false;
            if (!IsDisposed)
            {
                _oauthBtn.Enabled = true;
                _oauthBtn.Text = "浏览器授权登录";
            }
        }
    }

    // ---------- Connection Test (all 18 backends) ----------
    private async Task TestConnectionAsync()
    {
        if (_testingConn) return;
        var candidate = BuildCandidateFromForm();
        var type = candidate.Type;

        if (StorageTypeNames.IsObjectStorage(type) &&
            (string.IsNullOrWhiteSpace(candidate.AccessKey) || string.IsNullOrWhiteSpace(candidate.SecretKey)))
        {
            SetTestStatus("请先填写 Access Key 和 Secret Key", isError: true);
            return;
        }
        if (StorageTypeNames.IsWebDavFamily(type) && string.IsNullOrWhiteSpace(candidate.Url))
        {
            SetTestStatus("请先填写 WebDAV URL", isError: true);
            return;
        }
        if (StorageTypeNames.IsOAuthBackend(type) && string.IsNullOrWhiteSpace(candidate.OAuthToken))
        {
            SetTestStatus("请先点击「浏览器授权登录」", isError: true);
            return;
        }
        if (type is StorageType.Sftp or StorageType.Ftp && string.IsNullOrWhiteSpace(candidate.Host))
        {
            SetTestStatus("请先填写服务器主机地址", isError: true);
            return;
        }

        _testingConn = true;
        _testBtn.Enabled = false;
        _testBtn.Text = "测试中…";
        SetTestStatus("正在连接服务器…", isError: false);

        try
        {
            _probeCts?.Cancel();
            _probeCts?.Dispose();
            _probeCts = new CancellationTokenSource();
            var (ok, msg, _) = await _manager.ProbeAsync(candidate, listBucketsOnly: false, _probeCts.Token);
            if (!IsDisposed)
                SetTestStatus(ok ? "✓ " + msg : "✕ " + msg, isError: !ok);
        }
        finally
        {
            _testingConn = false;
            if (!IsDisposed)
            {
                _testBtn.Enabled = true;
                _testBtn.Text = "测试连接";
            }
        }
    }

    private void SetTestStatus(string text, bool isError)
    {
        _testStatusLbl.Text = text ?? "";
        _testStatusLbl.ForeColor = isError ? Theme.Red : (text?.StartsWith("✓") == true ? Theme.Green : Theme.TextSecondary);
    }

    // ---------- Bucket Auto-Load ----------
    private bool BucketCredsReady(out string signature)
    {
        var type = SelectedType;
        signature = "";
        if (!StorageTypeNames.IsObjectStorage(type)) return false;
        var account = TextOf("AccountId");
        var endpoint = TextOf("Endpoint");
        var region = TextOf("Region");
        var access = TextOf("AccessKey");
        var secret = TextOf("SecretKey");
        if (access.Length == 0 || secret.Length == 0) return false;
        if (type == StorageType.CloudflareR2 && account.Length == 0 && endpoint.Length == 0) return false;
        if (type == StorageType.AliyunOss && endpoint.Length == 0) return false;
        signature = string.Join("|", type, account, endpoint, region, access, secret);
        return true;
    }

    private void ScheduleBucketLoad()
    {
        if (_loadingBuckets) return;
        if (!BucketCredsReady(out var signature)) return;
        if (signature == _lastAutoSignature) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private async Task LoadBucketsAsync(bool manual)
    {
        if (_loadingBuckets) return;
        var type = SelectedType;
        if (!StorageTypeNames.IsObjectStorage(type)) return;
        if (!BucketCredsReady(out var signature))
        {
            if (manual) SetBucketStatus("请先填好密钥与 Endpoint/账号 ID", isError: true);
            return;
        }
        if (!manual && signature == _lastAutoSignature) return;
        _lastAutoSignature = signature;

        _loadingBuckets = true;
        _loadBucketsBtn.Enabled = false;
        _loadBucketsBtn.Text = "加载中…";
        SetBucketStatus("正在加载桶列表…", isError: false);

        try
        {
            var probe = BuildCandidateFromForm();
            var (ok, msg, buckets) = await _manager.ProbeAsync(probe, listBucketsOnly: true);
            if (IsDisposed) return;
            if (!ok)
            {
                SetBucketStatus("加载失败：" + msg, isError: true);
                return;
            }
            var current = _bucketBox.Text.Trim();
            _bucketBox.BeginUpdate();
            _bucketBox.Items.Clear();
            foreach (var b in buckets) _bucketBox.Items.Add(b);
            _bucketBox.EndUpdate();

            if (buckets.Count == 0)
            {
                _bucketBox.Text = current;
                SetBucketStatus("该账号下没有桶，可手动输入桶名", isError: false);
            }
            else if (current.Length > 0 && buckets.Contains(current))
            {
                _bucketBox.Text = current;
                SetBucketStatus($"已加载 {buckets.Count} 个桶", isError: false);
            }
            else if (current.Length == 0)
            {
                _bucketBox.SelectedIndex = 0;
                SetBucketStatus($"已加载 {buckets.Count} 个桶，已自动选中第一个", isError: false);
            }
            else
            {
                _bucketBox.Text = current;
                SetBucketStatus($"已加载 {buckets.Count} 个桶（保留当前填写）", isError: false);
            }
        }
        finally
        {
            _loadingBuckets = false;
            if (!IsDisposed)
            {
                _loadBucketsBtn.Enabled = true;
                _loadBucketsBtn.Text = "刷新桶列表";
            }
        }
    }

    // ---------- Apply & Validate ----------
    private bool Apply()
    {
        var letter = _letterBox.SelectedItem?.ToString() ?? "";
        if (string.IsNullOrEmpty(letter))
        {
            MessageBox.Show(this, "请选择一个盘符。", "请检查填写内容", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (letter.Contains("已占用"))
        {
            MessageBox.Show(this, $"盘符 {letter[..1]}: 已被占用，请换一个盘符。",
                "请检查填写内容", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var type = SelectedType;
        int port = 0;
        if (type is StorageType.Sftp or StorageType.Ftp)
        {
            var portText = TextOf("Port");
            if (!string.IsNullOrEmpty(portText) && !int.TryParse(portText, out port))
            {
                MessageBox.Show(this, "端口必须是 0-65535 之间的整数（0 表示默认端口）。",
                    "请检查填写内容", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        _drive.Name = TextOf("Name");
        _drive.Type = type;
        _drive.DriveLetter = letter[..1].ToUpperInvariant();
        _drive.AccountId = TextOf("AccountId");
        _drive.Endpoint = TextOf("Endpoint");
        _drive.Region = TextOf("Region");
        _drive.Bucket = TextOf("Bucket");
        _drive.AccessKey = TextOf("AccessKey");
        _drive.SecretKey = TextOf("SecretKey");
        _drive.Url = TextOf("Url");
        _drive.Host = TextOf("Host");
        _drive.Port = port;
        _drive.Username = TextOf("Username");
        _drive.Password = TextOf("Password");
        _drive.KeyFile = TextOf("KeyFile");
        _drive.OAuthToken = _oauthToken;
        _drive.OneDriveDriveId = _oneDriveDriveId;
        _drive.OneDriveDriveType = _oneDriveDriveType;
        _drive.RemotePath = TextOf("RemotePath");
        _drive.CacheMaxSize = string.IsNullOrWhiteSpace(TextOf("CacheMaxSize")) ? "50G" : TextOf("CacheMaxSize");
        _drive.CacheDir = TextOf("CacheDir");
        _drive.AutoMount = (_fields["AutoMount"] as IosToggle)?.Checked ?? false;
        _drive.ReadOnly = (_fields["ReadOnly"] as IosToggle)?.Checked ?? false;
        _drive.SkipTlsVerify = (_fields["SkipTlsVerify"] as IosToggle)?.Checked ?? false;

        var errors = _drive.Validate().ToList();
        if (_usedLetters.Contains(_drive.DriveLetter) &&
            !string.Equals(_drive.DriveLetter, _originalLetter, StringComparison.OrdinalIgnoreCase))
            errors.Add($"盘符 {_drive.DriveLetter}: 已被其他存储使用");

        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", errors), "请检查填写内容",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }
}
