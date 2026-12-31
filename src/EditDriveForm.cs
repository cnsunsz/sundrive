using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SunDrive;

/// <summary>Add / edit one storage. Fields shown depend on the storage type.</summary>
public sealed class EditDriveForm : Form
{
    private readonly DriveConfig _drive;
    private readonly TableLayoutPanel _table;
    private readonly Dictionary<string, Control> _fields = new();
    private readonly Dictionary<string, Label> _labels = new();
    private readonly ComboBox _typeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly ComboBox _letterBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };

    private static readonly (string Key, string Label, bool Secret, StorageType[] Types)[] FieldDefs =
    {
        ("AccountId", "账号 ID（R2）", false, new[] { StorageType.CloudflareR2 }),
        ("Endpoint", "Endpoint（可空）", false, new[] { StorageType.CloudflareR2, StorageType.S3Compatible }),
        ("Region", "Region（可空）", false, new[] { StorageType.S3Compatible }),
        ("Bucket", "桶名", false, new[] { StorageType.CloudflareR2, StorageType.S3Compatible }),
        ("AccessKey", "Access Key ID", false, new[] { StorageType.CloudflareR2, StorageType.S3Compatible }),
        ("SecretKey", "Secret Access Key", true, new[] { StorageType.CloudflareR2, StorageType.S3Compatible }),
        ("Url", "URL", false, new[] { StorageType.WebDav }),
        ("Host", "主机", false, new[] { StorageType.Sftp, StorageType.Ftp }),
        ("Port", "端口（0=默认）", false, new[] { StorageType.Sftp, StorageType.Ftp }),
        ("Username", "用户名", false, new[] { StorageType.WebDav, StorageType.Sftp, StorageType.Ftp }),
        ("Password", "密码", true, new[] { StorageType.WebDav, StorageType.Sftp, StorageType.Ftp }),
        ("KeyFile", "私钥路径（可空，填了则不用密码）", false, new[] { StorageType.Sftp }),
        ("RemotePath", "远程子目录（可空）", false, Enum.GetValues<StorageType>()),
        ("CacheMaxSize", "本地缓存上限（如 50G）", false, Enum.GetValues<StorageType>()),
    };

    public EditDriveForm(DriveConfig drive, IEnumerable<string> usedLetters)
    {
        _drive = drive;
        Text = string.IsNullOrWhiteSpace(drive.Name) ? "添加存储" : "编辑存储";
        Width = 520;
        Height = 620;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        Font = new Font("Microsoft YaHei UI", 9.5f);

        _table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            Padding = new Padding(14),
            AutoSize = true,
        };
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(_table);

        AddRow("名称", TextBoxFor("Name", drive.Name));
        foreach (var t in Enum.GetValues<StorageType>()) _typeBox.Items.Add(StorageTypeNames.Display(t));
        _typeBox.SelectedIndex = (int)drive.Type;
        _typeBox.SelectedIndexChanged += (_, _) => UpdateFieldVisibility();
        AddRow("类型", _typeBox);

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
        AddRow("盘符", _letterBox);

        foreach (var (key, label, secret, _) in FieldDefs)
        {
            var value = key switch
            {
                "Port" => drive.Port.ToString(),
                _ => typeof(DriveConfig).GetProperty(key)?.GetValue(drive)?.ToString() ?? "",
            };
            var tb = TextBoxFor(key, value);
            if (secret) tb.UseSystemPasswordChar = true;
            AddRow(label, tb, key);
        }

        var autoMount = new CheckBox { Text = "开机自动挂载", Checked = drive.AutoMount, AutoSize = true };
        var readOnly = new CheckBox { Text = "只读挂载（默认可读写）", Checked = drive.ReadOnly, AutoSize = true };
        _fields["AutoMount"] = autoMount;
        _fields["ReadOnly"] = readOnly;
        AddRow("", autoMount);
        AddRow("", readOnly);

        var ok = new Button { Text = "保存", Width = 100, Height = 34 };
        var cancel = new Button { Text = "取消", Width = 100, Height = 34, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => { if (Apply()) { DialogResult = DialogResult.OK; Close(); } };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(14), Height = 62,
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;

        UpdateFieldVisibility();
    }

    private TextBox TextBoxFor(string key, string value)
    {
        var tb = new TextBox { Text = value, Width = 260 };
        _fields[key] = tb;
        return tb;
    }

    private void AddRow(string label, Control control, string key = null)
    {
        int row = _table.RowCount++;
        var lbl = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 0) };
        _table.Controls.Add(lbl, 0, row);
        _table.Controls.Add(control, 1, row);
        if (key != null) _labels[key] = lbl;
    }

    private void UpdateFieldVisibility()
    {
        var type = (StorageType)_typeBox.SelectedIndex;
        foreach (var (key, _, _, types) in FieldDefs)
        {
            bool visible = types.Contains(type);
            _fields[key].Visible = visible;
            if (_labels.TryGetValue(key, out var lbl)) lbl.Visible = visible;
        }
    }

    private string TextOf(string key) => (_fields[key] as TextBox)?.Text.Trim() ?? "";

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
        _drive.AutoMount = (_fields["AutoMount"] as CheckBox).Checked;
        _drive.ReadOnly = (_fields["ReadOnly"] as CheckBox).Checked;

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
