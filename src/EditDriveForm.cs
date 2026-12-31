using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SunDrive;

/// <summary>Add / edit one storage. iOS-style grouped cards; fields shown
/// depend on the storage type. For R2/S3 the bucket field is an editable
/// dropdown that auto-loads the account's bucket list via `rclone lsd`.
///
/// Layout is fully explicit (absolute bounds computed in LayoutContent,
/// scaled by DeviceDpi). No AutoSize/Flow/Table containers: v0.2.0 used
/// AutoSize cards around a percent-column TableLayoutPanel whose rows were
/// all Dock=Fill, so the preferred width computed to ~0 and the cards
/// collapsed into narrow strips on real machines.</summary>
public sealed class EditDriveForm : Form
{
    private readonly DriveConfig _drive;
    private readonly HashSet<string> _usedLetters;
    private readonly string _originalLetter;
    private readonly Dictionary<string, Control> _fields = new();
    private readonly Dictionary<string, Row> _rows = new();
    private readonly List<Section> _sections = new();
    private readonly ComboBox _typeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, IntegralHeight = false };
    private readonly ComboBox _letterBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, IntegralHeight = false };
    private readonly ComboBox _bucketBox = new() { DropDownStyle = ComboBoxStyle.DropDown, IntegralHeight = false };
    private readonly PillButton _loadBucketsBtn = new() { Text = "加载桶列表" };
    private readonly Label _bucketStatus = new()
    {
        Font = Theme.Caption, ForeColor = Theme.TextSecondary, AutoSize = false,
        BackColor = Theme.Card, Visible = false,
        TextAlign = ContentAlignment.MiddleLeft,
    };
    private readonly Timer _debounce = new() { Interval = 800 };
    private string _lastAutoSignature = "";
    private bool _loadingBuckets;
    private bool _layingOut;

    private Panel _header, _scroll, _content, _buttons;
    private PillButton _okBtn, _cancelBtn;

    private sealed class Row
    {
        public string Key;
        public Panel Panel;
        public Label Label;
        public Control Control;      // main input (null for bucket row)
        public bool IsBucket;
        public bool Visible = true;
    }

    private sealed class Section
    {
        public SectionLabel Label;
        public CardPanel Card;
        public List<Row> Rows = new();
    }

    private static readonly (string Key, string Label, bool Secret, StorageType[] Types)[] FieldDefs =
    {
        ("AccountId", "账号 ID（R2）", false, new[] { StorageType.CloudflareR2 }),
        ("Endpoint", "Endpoint（可空）", false, new[] { StorageType.CloudflareR2, StorageType.S3Compatible }),
        ("Region", "Region（可空）", false, new[] { StorageType.S3Compatible }),
        ("AccessKey", "Access Key ID", false, new[] { StorageType.CloudflareR2, StorageType.S3Compatible }),
        ("SecretKey", "Secret Access Key", true, new[] { StorageType.CloudflareR2, StorageType.S3Compatible }),
        ("Url", "URL", false, new[] { StorageType.WebDav }),
        ("Host", "主机", false, new[] { StorageType.Sftp, StorageType.Ftp }),
        ("Port", "端口（0=默认）", false, new[] { StorageType.Sftp, StorageType.Ftp }),
        ("Username", "用户名", false, new[] { StorageType.WebDav, StorageType.Sftp, StorageType.Ftp }),
        ("Password", "密码", true, new[] { StorageType.WebDav, StorageType.Sftp, StorageType.Ftp }),
        ("KeyFile", "私钥路径（可空）", false, new[] { StorageType.Sftp }),
    };

    /// <summary>Design-unit -> device pixels at the current DPI.</summary>
    private int U(double v) => (int)Math.Round(v * DeviceDpi / 96.0);

    public EditDriveForm(DriveConfig drive, IEnumerable<string> usedLetters)
    {
        _drive = drive;
        _usedLetters = new HashSet<string>(usedLetters, StringComparer.OrdinalIgnoreCase);
        _originalLetter = drive.DriveLetter;
        Text = string.IsNullOrWhiteSpace(drive.Name) ? "添加存储" : "编辑存储";
        ClientSize = new Size(660, 800);
        MinimumSize = new Size(600, 600);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        Theme.ApplyForm(this);
        Icon = Theme.LoadAppIcon();

        // ---- header ----
        _header = new Panel { Dock = DockStyle.Top, Height = 72, BackColor = Theme.Background };
        _header.Controls.Add(new Label
        {
            Text = Text, Font = Theme.Font(22f, FontStyle.Bold), ForeColor = Theme.TextPrimary,
            AutoSize = true, Location = new Point(20, 14),
        });

        // ---- scrollable content (explicit layout, see LayoutContent) ----
        _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Background };
        _content = new Panel { Location = new Point(0, 0), BackColor = Theme.Background };
        _scroll.Controls.Add(_content);
        _scroll.Resize += (_, _) => LayoutContent();

        // ---- basic group ----
        var basic = MakeSection("基本信息");
        AddRow(basic, null, "名称", TextBoxFor("Name", drive.Name));
        foreach (var t in Enum.GetValues<StorageType>()) _typeBox.Items.Add(StorageTypeNames.Display(t));
        _typeBox.SelectedIndex = (int)drive.Type;
        Theme.StyleComboBox(_typeBox);
        _typeBox.SelectedIndexChanged += (_, _) => { UpdateFieldVisibility(); ScheduleBucketLoad(); };
        _fields["Type"] = _typeBox;
        AddRow(basic, null, "类型", _typeBox);

        for (char c = 'C'; c <= 'Z'; c++)
        {
            var letter = c.ToString();
            bool occupied = Directory.Exists(letter + ":\\") && letter != drive.DriveLetter;
            bool takenByOther = _usedLetters.Contains(letter) && letter != drive.DriveLetter;
            _letterBox.Items.Add(occupied || takenByOther ? letter + "（已占用）" : letter);
            if (letter == drive.DriveLetter) _letterBox.SelectedIndex = _letterBox.Items.Count - 1;
        }
        if (_letterBox.SelectedIndex < 0) _letterBox.SelectedIndex = 0;
        Theme.StyleComboBox(_letterBox);
        AddRow(basic, null, "盘符", _letterBox);

        // ---- connection group ----
        var conn = MakeSection("连接信息");
        foreach (var (key, label, secret, _) in FieldDefs)
        {
            var value = key == "Port"
                ? drive.Port.ToString()
                : typeof(DriveConfig).GetProperty(key)?.GetValue(drive)?.ToString() ?? "";
            var tb = TextBoxFor(key, value);
            if (secret) tb.UseSystemPasswordChar = true;
            if (key is "AccountId" or "Endpoint" or "AccessKey" or "SecretKey")
                tb.TextChangedInner += (_, _) => ScheduleBucketLoad();
            AddRow(conn, key, label, tb);
        }
        AddBucketRow(conn, drive.Bucket);

        // ---- options group ----
        var options = MakeSection("选项");
        AddRow(options, null, "远程子目录（可空）", TextBoxFor("RemotePath", drive.RemotePath));
        AddRow(options, null, "本地缓存上限", TextBoxFor("CacheMaxSize", drive.CacheMaxSize));
        var autoMount = new IosToggle { Text = "开机自动挂载", Checked = drive.AutoMount };
        var readOnly = new IosToggle { Text = "只读挂载（默认可读写）", Checked = drive.ReadOnly };
        _fields["AutoMount"] = autoMount;
        _fields["ReadOnly"] = readOnly;
        AddRow(options, null, "", autoMount);
        AddRow(options, null, "", readOnly);

        // ---- buttons ----
        _okBtn = new PillButton { Text = "保存", Primary = true };
        _cancelBtn = new PillButton { Text = "取消", DialogResult = DialogResult.Cancel };
        _okBtn.Click += (_, _) => { if (Apply()) { DialogResult = DialogResult.OK; Close(); } };
        _buttons = new Panel { Dock = DockStyle.Bottom, Height = 74, BackColor = Theme.Background };
        _buttons.Controls.Add(_okBtn);
        _buttons.Controls.Add(_cancelBtn);
        _buttons.Resize += (_, _) => LayoutButtons();
        AcceptButton = _okBtn;
        CancelButton = _cancelBtn;

        Controls.Add(_scroll);
        Controls.Add(_buttons);
        Controls.Add(_header);

        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadBucketsAsync(manual: false); };
        _loadBucketsBtn.Click += async (_, _) => await LoadBucketsAsync(manual: true);
        FormClosed += (_, _) => _debounce.Dispose();
        Shown += (_, _) => { LayoutButtons(); LayoutContent(); };

        UpdateFieldVisibility();
        // Existing drive with credentials: auto-load once on open.
        ScheduleBucketLoad();
    }

    // ---------- construction helpers ----------
    private Section MakeSection(string title)
    {
        var section = new Section
        {
            Label = new SectionLabel(title) { AutoSize = false, Margin = new Padding(0) },
            Card = new CardPanel { Padding = new Padding(0) },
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
                AutoSize = false, BackColor = Theme.Card,
                TextAlign = ContentAlignment.MiddleLeft,
            };
            row.Panel.Controls.Add(row.Label);
        }
        row.Panel.Controls.Add(control);
        section.Card.Controls.Add(row.Panel);
        section.Rows.Add(row);
        if (key != null) _rows[key] = row;
    }

    private void AddBucketRow(Section section, string bucket)
    {
        Theme.StyleComboBox(_bucketBox);
        _bucketBox.Text = bucket ?? "";
        _fields["Bucket"] = _bucketBox;
        var row = new Row { Key = "Bucket", IsBucket = true, Panel = new Panel { BackColor = Theme.Card } };
        row.Label = new Label
        {
            Text = "桶名", Font = Theme.Body, ForeColor = Theme.TextPrimary,
            AutoSize = false, BackColor = Theme.Card,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        row.Panel.Controls.Add(row.Label);
        row.Panel.Controls.Add(_bucketBox);
        row.Panel.Controls.Add(_loadBucketsBtn);
        row.Panel.Controls.Add(_bucketStatus);
        section.Card.Controls.Add(row.Panel);
        section.Rows.Add(row);
        _rows["Bucket"] = row;
    }

    private RoundedTextBox TextBoxFor(string key, string value)
    {
        var tb = new RoundedTextBox { Text = value, BackColor = Theme.Card };
        _fields[key] = tb;
        return tb;
    }

    // ---------- explicit layout ----------
    private void LayoutButtons()
    {
        if (_buttons == null || _buttons.ClientSize.Width == 0) return;
        int h = U(42), y = Math.Max(0, (_buttons.ClientSize.Height - h) / 2);
        int cancelW = U(112), okW = U(132), right = _buttons.ClientSize.Width - U(20);
        _cancelBtn.SetBounds(right - cancelW, y, cancelW, h);
        _okBtn.SetBounds(right - cancelW - U(12) - okW, y, okW, h);
    }

    private void LayoutContent()
    {
        if (_layingOut || _scroll == null || _sections.Count == 0) return;
        if (_scroll.ClientSize.Width == 0 || _scroll.ClientSize.Height == 0) return;
        _layingOut = true;
        try
        {
            _header.Height = U(72);
            _buttons.Height = U(74);

            int available = _scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
            int contentW = Math.Max(available, U(560));
            int margin = U(20);
            int cardW = contentW - margin * 2;
            int labelW = U(152);
            int rowH = U(56);
            int inputH = U(40);

            int y = U(2);
            bool first = true;
            foreach (var section in _sections)
            {
                y += first ? U(4) : U(18);
                first = false;
                section.Label.SetBounds(margin + U(4), y, cardW - U(8), U(26));
                y += U(26) + U(8);

                int cardY = y;
                int rowY = U(8);
                foreach (var row in section.Rows)
                {
                    row.Panel.Visible = row.Visible;
                    if (!row.Visible) continue;
                    int h = row.IsBucket && _bucketStatus.Visible ? U(86) : rowH;
                    int rowW = cardW - U(32);
                    row.Panel.SetBounds(U(16), rowY, rowW, h);
                    int ctrlX = labelW + U(8);
                    int ctrlW = Math.Max(U(120), rowW - ctrlX);
                    row.Label?.SetBounds(0, 0, labelW, rowH);
                    if (row.IsBucket)
                    {
                        int btnW = U(142);
                        _bucketBox.SetBounds(ctrlX, U(8), Math.Max(U(100), ctrlW - btnW - U(10)), inputH);
                        _bucketBox.DropDownHeight = U(240);
                        _loadBucketsBtn.SetBounds(ctrlX + ctrlW - btnW, U(8), btnW, inputH);
                        _bucketStatus.SetBounds(ctrlX, U(54), ctrlW, U(24));
                    }
                    else if (row.Control is IosToggle)
                    {
                        int th = U(36);
                        row.Control.SetBounds(ctrlX, (rowH - th) / 2, Math.Min(U(400), ctrlW), th);
                    }
                    else
                    {
                        row.Control.SetBounds(ctrlX, (rowH - inputH) / 2, ctrlW, inputH);
                        if (row.Control is ComboBox combo) combo.DropDownHeight = U(240);
                    }
                    rowY += h;
                }
                int cardH = rowY + U(8);
                section.Card.SetBounds(margin, cardY, cardW, cardH);
                y = cardY + cardH;
            }
            int contentH = y + U(20);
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

    private void UpdateFieldVisibility()
    {
        var type = (StorageType)_typeBox.SelectedIndex;
        foreach (var (key, _, _, types) in FieldDefs)
            if (_rows.TryGetValue(key, out var row)) row.Visible = types.Contains(type);
        if (_rows.TryGetValue("Bucket", out var bucketRow))
            bucketRow.Visible = StorageTypeNames.IsObjectStorage(type);
        LayoutContent();
    }

    private string TextOf(string key) => _fields.TryGetValue(key, out var c) ? (c.Text ?? "").Trim() : "";

    // ---------- bucket auto-load ----------
    private bool BucketCredsReady(out string signature)
    {
        var type = (StorageType)_typeBox.SelectedIndex;
        signature = "";
        if (!StorageTypeNames.IsObjectStorage(type)) return false;
        var account = TextOf("AccountId");
        var endpoint = TextOf("Endpoint");
        var access = TextOf("AccessKey");
        var secret = TextOf("SecretKey");
        if (access.Length == 0 || secret.Length == 0) return false;
        if (type == StorageType.CloudflareR2 && account.Length == 0 && endpoint.Length == 0) return false;
        signature = string.Join("|", type, account, endpoint, access, secret);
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
        var type = (StorageType)_typeBox.SelectedIndex;
        if (!StorageTypeNames.IsObjectStorage(type)) return;
        if (!BucketCredsReady(out var signature))
        {
            if (manual)
                SetBucketStatus(type == StorageType.CloudflareR2
                    ? "先填账号 ID（或 endpoint）、Access Key 和 Secret Key"
                    : "先填 Access Key 和 Secret Key", isError: true);
            return;
        }
        if (!manual && signature == _lastAutoSignature) return;
        _lastAutoSignature = signature;

        var rclone = RcloneManager.FindRclone();
        if (rclone == null)
        {
            SetBucketStatus("找不到 rclone.exe，请先把 rclone.exe 放到程序同目录", isError: true);
            return;
        }

        _loadingBuckets = true;
        _loadBucketsBtn.Enabled = false;
        _loadBucketsBtn.Text = "加载中…";
        SetBucketStatus("正在加载桶列表…", isError: false);

        var probe = new DriveConfig
        {
            Id = "probe", // RemoteName -> sundrive_probe
            Name = "probe",
            Type = type,
            AccountId = TextOf("AccountId"),
            Endpoint = TextOf("Endpoint"),
            Region = TextOf("Region"),
            AccessKey = TextOf("AccessKey"),
            SecretKey = TextOf("SecretKey"),
        };
        string tmpConf = Path.Combine(Path.GetTempPath(),
            "sundrive-probe-" + Guid.NewGuid().ToString("N") + ".conf");
        try
        {
            File.WriteAllText(tmpConf, Core.BuildRcloneConf(new[] { probe }));
            var (exitCode, stdout, stderr) = await RunRcloneAsync(rclone,
                new[] { "lsd", "sundrive_probe:", "--config", tmpConf,
                        "--contimeout", "10s", "--timeout", "20s" },
                timeoutMs: 20000);
            if (IsDisposed) return;
            if (exitCode != 0)
            {
                SetBucketStatus("加载失败：" + ShortenError(stderr, stdout, exitCode), isError: true);
                return;
            }
            var buckets = Core.ParseBucketList(stdout);
            var current = _bucketBox.Text.Trim();
            _bucketBox.BeginUpdate();
            _bucketBox.Items.Clear();
            foreach (var b in buckets) _bucketBox.Items.Add(b);
            _bucketBox.EndUpdate();
            if (buckets.Count == 0)
            {
                _bucketBox.Text = current;
                SetBucketStatus("该账号下没有桶，可手输桶名", isError: false);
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
                SetBucketStatus($"已加载 {buckets.Count} 个桶（当前填写的不在列表中，已保留）", isError: false);
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                SetBucketStatus("加载失败：" + Truncate(ex.Message, 140), isError: true);
        }
        finally
        {
            try { File.Delete(tmpConf); } catch { /* temp file */ }
            _loadingBuckets = false;
            if (!IsDisposed)
            {
                _loadBucketsBtn.Enabled = true;
                _loadBucketsBtn.Text = "加载桶列表";
            }
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunRcloneAsync(
        string rclone, string[] args, int timeoutMs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = rclone,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        using var cts = new System.Threading.CancellationTokenSource(timeoutMs);
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw new TimeoutException("连接超时（20 秒），请检查网络/代理或 endpoint");
        }
        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }

    private static string ShortenError(string stderr, string stdout, int exitCode)
    {
        var text = (stderr ?? "") + "\n" + (stdout ?? "");
        string hint =
            text.Contains("SignatureDoesNotMatch") || text.Contains("InvalidAccessKeyId") ||
            text.Contains("403") ? "密钥错误或无权限（403）" :
            text.Contains("NoSuchBucket") ? "桶不存在" :
            text.Contains("dial") || text.Contains("timeout") || text.Contains("connection") ?
                "网络连接失败，请检查网络/代理" : "";
        var line = text.Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("20")) ?? "";
        var detail = Truncate(line, 120);
        if (hint.Length > 0 && detail.Length > 0) return hint + "：" + detail;
        if (hint.Length > 0) return hint;
        return detail.Length > 0 ? detail : $"rclone 退出代码 {exitCode}";
    }

    private static string Truncate(string s, int max) =>
        s == null ? "" : s.Length <= max ? s : s[..max] + "…";

    // ---------- apply ----------
    private bool Apply()
    {
        var letter = _letterBox.SelectedItem?.ToString() ?? "";
        if (letter.Contains("已占用"))
        {
            MessageBox.Show(this, $"盘符 {letter[..1]}: 已被占用，请换一个盘符。",
                "请检查填写内容", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        _drive.Name = TextOf("Name");
        _drive.Type = (StorageType)_typeBox.SelectedIndex;
        _drive.DriveLetter = letter[..1];
        _drive.AccountId = TextOf("AccountId");
        _drive.Endpoint = TextOf("Endpoint");
        _drive.Region = TextOf("Region");
        _drive.Bucket = TextOf("Bucket");
        _drive.AccessKey = TextOf("AccessKey");
        _drive.SecretKey = TextOf("SecretKey");
        _drive.Url = TextOf("Url");
        _drive.Host = TextOf("Host");
        _drive.Port = int.TryParse(TextOf("Port"), out var port) ? port : 0;
        _drive.Username = TextOf("Username");
        _drive.Password = TextOf("Password");
        _drive.KeyFile = TextOf("KeyFile");
        _drive.RemotePath = TextOf("RemotePath");
        _drive.CacheMaxSize = TextOf("CacheMaxSize");
        _drive.AutoMount = (_fields["AutoMount"] as IosToggle).Checked;
        _drive.ReadOnly = (_fields["ReadOnly"] as IosToggle).Checked;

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
