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
/// dropdown that auto-loads the account's bucket list via `rclone lsd`.</summary>
public sealed class EditDriveForm : Form
{
    private readonly DriveConfig _drive;
    private readonly Dictionary<string, Control> _fields = new();
    private readonly Dictionary<string, Panel> _rows = new();
    private readonly Dictionary<string, (TableLayoutPanel Table, int Index)> _rowPos = new();
    private readonly ComboBox _typeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _letterBox = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _bucketBox = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly PillButton _loadBucketsBtn = new() { Text = "加载桶列表", Width = 138, Height = 36 };
    private readonly Label _bucketStatus = new()
    {
        Font = Theme.Caption, ForeColor = Theme.TextSecondary, AutoSize = false,
        Height = 20, Visible = false,
    };
    private readonly Timer _debounce = new() { Interval = 800 };
    private string _lastAutoSignature = "";
    private bool _loadingBuckets;
    private Panel _bucketRow;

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

    public EditDriveForm(DriveConfig drive, IEnumerable<string> usedLetters)
    {
        _drive = drive;
        Text = string.IsNullOrWhiteSpace(drive.Name) ? "添加存储" : "编辑存储";
        Width = 640;
        Height = 780;
        MinimumSize = new Size(560, 560);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        Theme.ApplyForm(this);
        Icon = Theme.LoadAppIcon();

        var header = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = Theme.Background };
        header.Controls.Add(new Label
        {
            Text = Text, Font = Theme.Font(22f, FontStyle.Bold), ForeColor = Theme.TextPrimary,
            AutoSize = true, Location = new Point(22, 16),
        });

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Background };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoSize = true, BackColor = Theme.Background, Padding = new Padding(20, 0, 20, 16),
        };
        scroll.Controls.Add(flow);
        scroll.Resize += (_, _) =>
        {
            flow.Width = scroll.ClientSize.Width;
            foreach (Control c in flow.Controls) c.Width = Math.Max(420, scroll.ClientSize.Width - 40);
        };

        // ---- basic group ----
        var basic = MakeCard(flow, "基本信息");
        AddRow(basic, "名称", TextBoxFor("Name", drive.Name));
        foreach (var t in Enum.GetValues<StorageType>()) _typeBox.Items.Add(StorageTypeNames.Display(t));
        _typeBox.SelectedIndex = (int)drive.Type;
        Theme.StyleComboBox(_typeBox);
        _typeBox.SelectedIndexChanged += (_, _) => { UpdateFieldVisibility(); ScheduleBucketLoad(); };
        _fields["Type"] = _typeBox;
        AddRow(basic, "类型", _typeBox);

        var used = new HashSet<string>(usedLetters, StringComparer.OrdinalIgnoreCase);
        for (char c = 'C'; c <= 'Z'; c++)
        {
            var letter = c.ToString();
            bool occupied = Directory.Exists(letter + ":\\") && letter != drive.DriveLetter;
            bool takenByOther = used.Contains(letter) && letter != drive.DriveLetter;
            _letterBox.Items.Add(occupied || takenByOther ? letter + "（已占用）" : letter);
            if (letter == drive.DriveLetter) _letterBox.SelectedIndex = _letterBox.Items.Count - 1;
        }
        if (_letterBox.SelectedIndex < 0) _letterBox.SelectedIndex = 0;
        Theme.StyleComboBox(_letterBox);
        AddRow(basic, "盘符", _letterBox);

        // ---- connection group ----
        var conn = MakeCard(flow, "连接信息");
        foreach (var (key, label, secret, _) in FieldDefs)
        {
            var value = key == "Port"
                ? drive.Port.ToString()
                : typeof(DriveConfig).GetProperty(key)?.GetValue(drive)?.ToString() ?? "";
            var tb = TextBoxFor(key, value);
            if (secret) tb.UseSystemPasswordChar = true;
            if (key is "AccountId" or "Endpoint" or "AccessKey" or "SecretKey")
                tb.TextChangedInner += (_, _) => ScheduleBucketLoad();
            AddRow(conn, label, tb, key);
        }
        _bucketRow = BuildBucketRow(conn, drive.Bucket);

        // ---- options group ----
        var options = MakeCard(flow, "选项");
        AddRow(options, "远程子目录（可空）", TextBoxFor("RemotePath", drive.RemotePath));
        AddRow(options, "本地缓存上限", TextBoxFor("CacheMaxSize", drive.CacheMaxSize));
        var autoMount = new IosToggle { Text = "开机自动挂载", Checked = drive.AutoMount, Width = 300 };
        var readOnly = new IosToggle { Text = "只读挂载（默认可读写）", Checked = drive.ReadOnly, Width = 340 };
        _fields["AutoMount"] = autoMount;
        _fields["ReadOnly"] = readOnly;
        AddRow(options, "", autoMount);
        AddRow(options, "", readOnly);

        // ---- buttons ----
        var ok = new PillButton { Text = "保存", Width = 130, Primary = true };
        var cancel = new PillButton { Text = "取消", Width = 110, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => { if (Apply()) { DialogResult = DialogResult.OK; Close(); } };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(20, 10, 20, 16), Height = 72, BackColor = Theme.Background,
        };
        cancel.Margin = new Padding(12, 0, 0, 0);
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        AcceptButton = ok;
        CancelButton = cancel;

        Controls.Add(scroll);
        Controls.Add(buttons);
        Controls.Add(header);

        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadBucketsAsync(manual: false); };
        _loadBucketsBtn.Click += async (_, _) => await LoadBucketsAsync(manual: true);
        FormClosed += (_, _) => _debounce.Dispose();

        UpdateFieldVisibility();
        // Existing drive with credentials: auto-load once on open.
        ScheduleBucketLoad();
    }

    // ---------- layout helpers ----------
    private CardPanel MakeCard(FlowLayoutPanel flow, string title)
    {
        var label = new SectionLabel(title);
        flow.Controls.Add(label);
        var card = new CardPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(16, 8, 16, 8), Margin = new Padding(0, 0, 0, 8),
        };
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Card,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.Controls.Add(table);
        card.Tag = table;
        flow.Controls.Add(card);
        return card;
    }

    private Panel AddRow(CardPanel card, string label, Control control, string key = null)
    {
        var table = (TableLayoutPanel)card.Tag;
        var row = new Panel { Height = 48, Dock = DockStyle.Fill, BackColor = Theme.Card };
        if (!string.IsNullOrEmpty(label))
        {
            row.Controls.Add(new Label
            {
                Text = label, Font = Theme.Body, ForeColor = Theme.TextPrimary,
                AutoSize = false, Width = 168, Dock = DockStyle.Left,
                TextAlign = ContentAlignment.MiddleLeft,
            });
        }
        control.Dock = DockStyle.Fill;
        if (control is RoundedTextBox or ComboBox)
            control.Margin = new Padding(0, 6, 0, 6);
        var holder = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Padding = new Padding(0, 6, 0, 6) };
        holder.Controls.Add(control);
        row.Controls.Add(holder);
        int r = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        table.Controls.Add(row, 0, r);
        if (key != null) { _rows[key] = row; _rowPos[key] = (table, r); }
        return row;
    }

    private RoundedTextBox TextBoxFor(string key, string value)
    {
        var tb = new RoundedTextBox { Text = value };
        _fields[key] = tb;
        return tb;
    }

    private Panel BuildBucketRow(CardPanel card, string bucket)
    {
        Theme.StyleComboBox(_bucketBox);
        _bucketBox.Text = bucket ?? "";
        _fields["Bucket"] = _bucketBox;

        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card };
        _loadBucketsBtn.Dock = DockStyle.Right;
        var comboHolder = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Padding = new Padding(0, 0, 10, 0) };
        _bucketBox.Dock = DockStyle.Fill;
        comboHolder.Controls.Add(_bucketBox);
        inner.Controls.Add(comboHolder);
        inner.Controls.Add(_loadBucketsBtn);

        var wrap = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card };
        _bucketStatus.Dock = DockStyle.Bottom;
        inner.Dock = DockStyle.Top;
        inner.Height = 36;
        wrap.Controls.Add(_bucketStatus);
        wrap.Controls.Add(inner);

        var row = AddRow(card, "桶名", wrap, "Bucket");
        return row;
    }

    private void SetBucketStatus(string text, bool isError)
    {
        _bucketStatus.Text = text ?? "";
        _bucketStatus.ForeColor = isError ? Theme.Red : Theme.TextSecondary;
        _bucketStatus.Visible = !string.IsNullOrEmpty(text);
        if (_rowPos.TryGetValue("Bucket", out var pos))
            pos.Table.RowStyles[pos.Index].Height = _bucketStatus.Visible ? 72 : 48;
        PerformLayout();
    }

    private void UpdateFieldVisibility()
    {
        var type = (StorageType)_typeBox.SelectedIndex;
        foreach (var (key, _, _, types) in FieldDefs)
            SetRowVisible(key, types.Contains(type));
        SetRowVisible("Bucket", StorageTypeNames.IsObjectStorage(type));
    }

    private void SetRowVisible(string key, bool visible)
    {
        if (!_rows.TryGetValue(key, out var row)) return;
        row.Visible = visible;
        if (_rowPos.TryGetValue(key, out var pos))
            pos.Table.RowStyles[pos.Index].Height =
                visible ? (key == "Bucket" && _bucketStatus.Visible ? 72 : 48) : 0;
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
        _drive.Name = TextOf("Name");
        _drive.Type = (StorageType)_typeBox.SelectedIndex;
        _drive.DriveLetter = _letterBox.SelectedItem.ToString()[..1];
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
        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", errors), "请检查填写内容",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }
}
