using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SunDrive;

/// <summary>Server-side Cloud File Organizer ("云端直移 / 复制").
/// Calls `rclone moveto` / `copyto` / `mkdir` / `deletefile` / `purge` directly
/// against the remote backend so moving and copying files or entire folders
/// consumes ZERO local bandwidth and never freezes Windows Explorer.
/// Automatically invokes rclone RC `/vfs/refresh` after every mutation.</summary>
public sealed class CloudOrganizerForm : Form
{
    private readonly DriveConfig _drive;
    private readonly RcloneManager _manager;
    private string _currentDir = "";
    private List<RemoteEntry> _entries = new();
    private CancellationTokenSource _opCts;
    private bool _busy;

    private readonly Label _titleLbl = new() { Font = Theme.Font(17f, FontStyle.Bold), AutoSize = true };
    private readonly Label _subLbl = new() { Font = Theme.Caption, AutoSize = true };

    private readonly PillButton _upBtn = new() { Text = "上级", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.ChevronUp };
    private readonly RoundedTextBox _pathBox = new() { Placeholder = "/ （输入相对路径按回车跳转）" };
    private readonly PillButton _refreshBtn = new() { Text = "刷新", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Refresh };
    private readonly PillButton _mkdirBtn = new() { Text = "新建文件夹", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Plus };

    private readonly CardPanel _listCard = new();
    private readonly DoubleBufferedListView _list = new()
    {
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = true,
        BorderStyle = BorderStyle.None,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        OwnerDraw = true,
        HideSelection = false,
    };

    private readonly PillButton _moveBtn = new() { Text = "云端移动至…", Variant = ButtonVariant.Primary, Glyph = GlyphKind.Play };
    private readonly PillButton _copyBtn = new() { Text = "云端复制至…", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Copy };
    private readonly PillButton _renameBtn = new() { Text = "重命名", Variant = ButtonVariant.Secondary, Glyph = GlyphKind.Edit };
    private readonly PillButton _deleteBtn = new() { Text = "删除", Variant = ButtonVariant.Danger, Glyph = GlyphKind.Trash };
    private readonly PillButton _cancelOpBtn = new() { Text = "取消操作", Variant = ButtonVariant.Danger, Visible = false };
    private readonly Label _statusLbl = new() { Font = Theme.Caption, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToastBanner _toast = new();

    private int U(double v) => Theme.Scale(this, v);

    public CloudOrganizerForm(DriveConfig drive, RcloneManager manager)
    {
        _drive = drive;
        _manager = manager;

        Text = $"云端直移 / 复制 - {drive.Name} ({drive.DriveLetter}:)";
        StartPosition = FormStartPosition.CenterParent;
        Theme.ApplyForm(this);
        Icon = Theme.LoadAppIcon();

        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Width = Math.Min(U(900), wa.Width - U(48));
        Height = Math.Min(U(640), wa.Height - U(48));
        MinimumSize = new Size(Math.Min(U(700), wa.Width - U(48)), Math.Min(U(480), wa.Height - U(48)));

        BuildControls();
        Resize += (_, _) => LayoutAll();
        DpiChanged += (_, _) => { LayoutAll(); Invalidate(true); };

        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F5 && !_busy) { _ = LoadDirAsync(_currentDir); e.Handled = true; }
            else if (e.KeyCode == Keys.Escape && !_busy) { Close(); e.Handled = true; }
        };

        FormClosing += (_, _) =>
        {
            try { _opCts?.Cancel(); _opCts?.Dispose(); } catch { /* ignore */ }
        };

        Opacity = 0;
        Shown += async (_, _) =>
        {
            LayoutAll();
            Animator.Animate((this, "orgfade"), 0f, 1f, 170, v => { if (!IsDisposed) Opacity = v; }, Animator.EaseOutCubic);
            await LoadDirAsync("");
        };
    }

    private void BuildControls()
    {
        _titleLbl.Text = $"云端直移 / 复制 · {_drive.Name} ({_drive.DriveLetter}:)";
        _titleLbl.ForeColor = Theme.TextPrimary;
        _titleLbl.BackColor = Theme.Background;

        _subLbl.Text = "直接调用服务端 API 移动、复制与重命名文件/文件夹（0 本地流量，完成后自动刷新挂载盘）";
        _subLbl.ForeColor = Theme.TextSecondary;
        _subLbl.BackColor = Theme.Background;

        _upBtn.Click += async (_, _) => await GoUpAsync();
        _refreshBtn.Click += async (_, _) => await LoadDirAsync(_currentDir);
        _mkdirBtn.Click += async (_, _) => await MakeDirFlowAsync();

        _pathBox.BackColor = Theme.Background;
        foreach (Control child in _pathBox.Controls)
        {
            if (child is TextBox tb)
            {
                tb.KeyDown += async (_, e) =>
                {
                    if (e.KeyCode == Keys.Enter && !_busy)
                    {
                        e.SuppressKeyPress = true;
                        await LoadDirAsync(Core.NormalizeRelPath(_pathBox.Text));
                    }
                };
            }
        }

        // Modern owner-drawn ListView
        _list.BackColor = Theme.Card;
        _list.ForeColor = Theme.TextPrimary;
        _list.Font = Theme.Body;
        _list.Columns.Add("名称", 420);
        _list.Columns.Add("类型", 90);
        _list.Columns.Add("大小", 110);
        _list.Columns.Add("修改时间", 160);
        Theme.ApplyNativeDarkTheme(_list);

        _list.DrawColumnHeader += DrawListHeader;
        _list.DrawItem += (_, _) => { /* drawn in DrawSubItem */ };
        _list.DrawSubItem += DrawListSubItem;
        _list.SelectedIndexChanged += (_, _) => UpdateActionButtons();
        _list.DoubleClick += async (_, _) =>
        {
            if (_busy || _list.SelectedItems.Count != 1) return;
            if (_list.SelectedItems[0].Tag is RemoteEntry entry && entry.IsDir)
            {
                var next = string.IsNullOrEmpty(_currentDir) ? entry.Name : $"{_currentDir}/{entry.Name}";
                await LoadDirAsync(next);
            }
        };
        _list.KeyDown += async (_, e) =>
        {
            if (_busy) return;
            if (e.KeyCode == Keys.Back) { await GoUpAsync(); e.Handled = true; }
            else if (e.KeyCode == Keys.Delete && _list.SelectedItems.Count > 0) { await DeleteFlowAsync(); e.Handled = true; }
            else if (e.KeyCode == Keys.F2 && _list.SelectedItems.Count == 1) { await RenameFlowAsync(); e.Handled = true; }
        };

        _listCard.Controls.Add(_list);

        _moveBtn.Click += async (_, _) => await TransferFlowAsync(isMove: true);
        _copyBtn.Click += async (_, _) => await TransferFlowAsync(isMove: false);
        _renameBtn.Click += async (_, _) => await RenameFlowAsync();
        _deleteBtn.Click += async (_, _) => await DeleteFlowAsync();
        _cancelOpBtn.Click += (_, _) => { try { _opCts?.Cancel(); } catch { /* ignore */ } };

        _statusLbl.ForeColor = Theme.TextSecondary;
        _statusLbl.BackColor = Theme.Background;

        Controls.AddRange(new Control[]
        {
            _titleLbl, _subLbl,
            _upBtn, _pathBox, _refreshBtn, _mkdirBtn,
            _listCard,
            _moveBtn, _copyBtn, _renameBtn, _deleteBtn, _cancelOpBtn, _statusLbl,
            _toast,
        });
        _toast.BringToFront();
        UpdateActionButtons();
    }

    private void LayoutAll()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        int pad = U(20);
        int w = ClientSize.Width;
        int h = ClientSize.Height;

        _titleLbl.Location = new Point(pad, U(14));
        _subLbl.Location = new Point(pad + U(1), U(46));

        int navY = U(74);
        int navH = U(36);
        int gap = U(8);

        int upW = _upBtn.MeasurePreferredWidth(76);
        int refW = _refreshBtn.MeasurePreferredWidth(76);
        int mkW = _mkdirBtn.MeasurePreferredWidth(106);

        _upBtn.SetBounds(pad, navY, upW, navH);
        _mkdirBtn.SetBounds(w - pad - mkW, navY, mkW, navH);
        _refreshBtn.SetBounds(_mkdirBtn.Left - gap - refW, navY, refW, navH);
        int pathX = _upBtn.Right + gap;
        _pathBox.SetBounds(pathX, navY, Math.Max(U(120), _refreshBtn.Left - gap - pathX), navH);

        int statusH = U(24);
        int actionH = U(38);
        int statusY = h - pad - statusH;
        int actionY = statusY - U(10) - actionH;

        int listTop = navY + navH + U(14);
        int listH = Math.Max(U(140), actionY - listTop - U(14));
        _listCard.SetBounds(pad, listTop, w - pad * 2, listH);

        int innerPad = U(10);
        _list.SetBounds(innerPad, innerPad, Math.Max(1, _listCard.Width - innerPad * 2), Math.Max(1, _listCard.Height - innerPad * 2));
        if (_list.Columns.Count == 4)
        {
            int lw = Math.Max(U(260), _list.ClientSize.Width - U(4));
            int cType = U(74), cSize = U(96), cTime = U(146);
            _list.Columns[0].Width = Math.Max(U(160), lw - cType - cSize - cTime);
            _list.Columns[1].Width = cType;
            _list.Columns[2].Width = cSize;
            _list.Columns[3].Width = cTime;
        }

        int ax = pad;
        int mW = _moveBtn.MeasurePreferredWidth(124);
        _moveBtn.SetBounds(ax, actionY, mW, actionH); ax += mW + gap;
        int cW = _copyBtn.MeasurePreferredWidth(124);
        _copyBtn.SetBounds(ax, actionY, cW, actionH); ax += cW + gap;
        int rW = _renameBtn.MeasurePreferredWidth(84);
        _renameBtn.SetBounds(ax, actionY, rW, actionH); ax += rW + gap;
        int dW = _deleteBtn.MeasurePreferredWidth(78);
        _deleteBtn.SetBounds(ax, actionY, dW, actionH);

        int cancelW = _cancelOpBtn.MeasurePreferredWidth(96);
        _cancelOpBtn.SetBounds(w - pad - cancelW, actionY, cancelW, actionH);

        _statusLbl.SetBounds(pad, statusY, w - pad * 2, statusH);
        _toast.PositionInParent();
    }

    private void DrawListHeader(object sender, DrawListViewColumnHeaderEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(Theme.SurfaceSubtle))
            g.FillRectangle(bg, e.Bounds);
        using (var pen = new Pen(Theme.Separator, 1f))
            g.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var r = new Rectangle(e.Bounds.X + U(8), e.Bounds.Y, Math.Max(1, e.Bounds.Width - U(12)), e.Bounds.Height);
        TextRenderer.DrawText(g, e.Header.Text, Theme.CaptionBold, r, Theme.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    private void DrawListSubItem(object sender, DrawListViewSubItemEventArgs e)
    {
        var g = e.Graphics;
        bool selected = e.Item.Selected;
        Color rowBg = selected ? Theme.SelectedFill : (e.ItemIndex % 2 == 1 ? Theme.SurfaceSubtle : Theme.Card);
        using (var bg = new SolidBrush(rowBg))
            g.FillRectangle(bg, e.Bounds);

        if (e.ColumnIndex == 0 && e.Item.Tag is RemoteEntry entry)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float gs = Theme.ScaleF(this, 15f);
            var gr = new RectangleF(e.Bounds.X + U(8), e.Bounds.Y + (e.Bounds.Height - gs) / 2f, gs, gs);
            if (entry.IsDir)
                Theme.DrawGlyph(g, GlyphKind.Folder, gr, Theme.Orange, Theme.ScaleF(this, 1.7f));
            else
                Theme.DrawGlyph(g, GlyphKind.Cloud, gr, Theme.Primary, Theme.ScaleF(this, 1.5f));

            var tr = new Rectangle(e.Bounds.X + U(30), e.Bounds.Y, Math.Max(1, e.Bounds.Width - U(36)), e.Bounds.Height);
            TextRenderer.DrawText(g, e.SubItem.Text, entry.IsDir ? Theme.BodyBold : Theme.Body, tr, Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
        else
        {
            var tr = new Rectangle(e.Bounds.X + U(8), e.Bounds.Y, Math.Max(1, e.Bounds.Width - U(12)), e.Bounds.Height);
            TextRenderer.DrawText(g, e.SubItem.Text, Theme.Caption, tr, Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    private void SetBusy(bool busy, string status = null)
    {
        _busy = busy;
        _upBtn.Enabled = !busy && !string.IsNullOrEmpty(_currentDir);
        _refreshBtn.Enabled = !busy;
        _mkdirBtn.Enabled = !busy;
        _cancelOpBtn.Visible = busy;
        UpdateActionButtons();
        if (status != null) _statusLbl.Text = status;
    }

    private void UpdateActionButtons()
    {
        int sel = _list.SelectedItems.Count;
        _moveBtn.Enabled = !_busy && sel > 0;
        _copyBtn.Enabled = !_busy && sel > 0;
        _renameBtn.Enabled = !_busy && sel == 1;
        _deleteBtn.Enabled = !_busy && sel > 0;
        _upBtn.Enabled = !_busy && !string.IsNullOrEmpty(_currentDir);
    }

    private async Task GoUpAsync()
    {
        if (string.IsNullOrEmpty(_currentDir)) return;
        int idx = _currentDir.LastIndexOf('/');
        await LoadDirAsync(idx > 0 ? _currentDir[..idx] : "");
    }

    private async Task LoadDirAsync(string relDir)
    {
        _currentDir = Core.NormalizeRelPath(relDir);
        _pathBox.Text = "/" + _currentDir;
        SetBusy(true, $"正在读取云端目录 /{_currentDir} …");
        try
        {
            _opCts?.Cancel();
            _opCts?.Dispose();
            _opCts = new CancellationTokenSource();
            var (ok, err, entries) = await _manager.ListRemoteEntriesAsync(_drive, _currentDir, _opCts.Token);
            if (IsDisposed) return;
            if (!ok)
            {
                SetBusy(false, "读取失败：" + err);
                _toast.ShowToast("读取失败：" + err, isError: true, durationMs: 3800);
                return;
            }
            _entries = entries;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var item in _entries)
            {
                var li = new ListViewItem(item.Name) { Tag = item };
                li.SubItems.Add(item.IsDir ? "文件夹" : "文件");
                li.SubItems.Add(item.IsDir ? "—" : Core.FormatBytes(item.Size));
                li.SubItems.Add(item.ModTime == DateTime.MinValue ? "—" : item.ModTime.ToString("yyyy-MM-dd HH:mm"));
                _list.Items.Add(li);
            }
            _list.EndUpdate();
            int dirs = _entries.Count(x => x.IsDir);
            int files = _entries.Count - dirs;
            SetBusy(false, $"当前目录：/{_currentDir}（{dirs} 个文件夹，{files} 个文件）");
        }
        finally
        {
            if (!IsDisposed && _busy) SetBusy(false);
        }
    }

    private List<RemoteEntry> SelectedEntries() =>
        _list.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<RemoteEntry>().ToList();

    private string CombineRel(string dir, string name) =>
        string.IsNullOrEmpty(dir) ? name : $"{dir}/{name}";

    private async Task TransferFlowAsync(bool isMove)
    {
        var items = SelectedEntries();
        if (items.Count == 0) return;

        var suggestions = new List<string> { "/" };
        if (!string.IsNullOrEmpty(_currentDir))
        {
            int idx = _currentDir.LastIndexOf('/');
            string parent = idx > 0 ? "/" + _currentDir[..idx] : "/";
            if (!suggestions.Contains(parent)) suggestions.Add(parent);
            suggestions.Add("/" + _currentDir);
        }
        foreach (var d in _entries.Where(e => e.IsDir))
            suggestions.Add("/" + CombineRel(_currentDir, d.Name));

        string actionName = isMove ? "云端移动" : "云端复制";
        string promptTitle = $"{actionName}（已选 {items.Count} 项，不走本地流量）";
        string targetInput = PromptPathDialog(promptTitle, "目标文件夹路径（例如 /archive/2026，不存在会自动创建）：",
            "/" + _currentDir, suggestions);
        if (targetInput == null) return;

        string targetDir = Core.NormalizeRelPath(targetInput);
        if (string.Equals(targetDir, _currentDir, StringComparison.OrdinalIgnoreCase) && isMove)
        {
            _toast.ShowToast("目标目录与当前目录相同", isError: true);
            return;
        }

        SetBusy(true, $"正在准备{actionName}…");
        _opCts?.Cancel();
        _opCts?.Dispose();
        _opCts = new CancellationTokenSource();

        int okCount = 0;
        string lastErr = null;
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                string src = CombineRel(_currentDir, item.Name);
                string dstName = item.Name;
                if (!isMove && string.Equals(targetDir, _currentDir, StringComparison.OrdinalIgnoreCase))
                {
                    int dot = item.IsDir ? -1 : item.Name.LastIndexOf('.');
                    dstName = dot > 0
                        ? item.Name[..dot] + " - 副本" + item.Name[dot..]
                        : item.Name + " - 副本";
                }
                string dst = CombineRel(targetDir, dstName);
                if (item.IsDir && (dst.Equals(src, StringComparison.OrdinalIgnoreCase) ||
                    dst.StartsWith(src + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    lastErr = $"不能将文件夹「{item.Name}」移动到自身内部";
                    continue;
                }

                int step = i + 1;
                _statusLbl.Text = $"正在{actionName} ({step}/{items.Count})：{item.Name} …";
                var (ok, msg) = await _manager.ServerSideTransferAsync(_drive, isMove, src, dst,
                    line => SafeStatus($"[{step}/{items.Count}] {item.Name} · {line}"),
                    _opCts.Token);

                if (ok) okCount++;
                else lastErr = msg;
                if (_opCts.IsCancellationRequested) break;
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                SetBusy(false);
                await LoadDirAsync(_currentDir);
                if (okCount == items.Count)
                    _toast.ShowToast($"{actionName}完成（{okCount} 项，0 本地流量，挂载盘已刷新）", durationMs: 3200);
                else if (okCount > 0)
                    _toast.ShowToast($"部分完成：{okCount}/{items.Count} 项（{lastErr}）", isError: true, durationMs: 4200);
                else
                    _toast.ShowToast($"{actionName}失败：{lastErr}", isError: true, durationMs: 4200);
            }
        }
    }

    private async Task RenameFlowAsync()
    {
        var items = SelectedEntries();
        if (items.Count != 1) return;
        var item = items[0];

        string newName = PromptPathDialog($"云端重命名「{item.Name}」", "输入新名称（服务端直改，0 本地流量）：", item.Name, null);
        if (string.IsNullOrWhiteSpace(newName)) return;
        newName = newName.Trim().Trim('/', '\\');
        if (newName == item.Name || newName.Contains('/') || newName.Contains('\\'))
        {
            if (newName != item.Name) _toast.ShowToast("名称不能包含斜杠", isError: true);
            return;
        }

        string src = CombineRel(_currentDir, item.Name);
        string dst = CombineRel(_currentDir, newName);
        SetBusy(true, $"正在云端重命名 {item.Name} -> {newName} …");
        _opCts?.Cancel();
        _opCts?.Dispose();
        _opCts = new CancellationTokenSource();

        var (ok, msg) = await _manager.ServerSideTransferAsync(_drive, isMove: true, src, dst,
            SafeStatus, _opCts.Token);
        if (IsDisposed) return;
        SetBusy(false);
        await LoadDirAsync(_currentDir);
        _toast.ShowToast(ok ? $"已重命名为「{newName}」" : "重命名失败：" + msg, isError: !ok);
    }

    private async Task MakeDirFlowAsync()
    {
        string name = PromptPathDialog("新建云端文件夹", "输入文件夹名称：", "", null);
        if (string.IsNullOrWhiteSpace(name)) return;
        name = Core.NormalizeRelPath(name);
        if (name.Length == 0) return;

        string target = CombineRel(_currentDir, name);
        SetBusy(true, $"正在创建文件夹 {name} …");
        var (ok, msg) = await _manager.MakeRemoteDirAsync(_drive, target);
        if (IsDisposed) return;
        SetBusy(false);
        await LoadDirAsync(_currentDir);
        _toast.ShowToast(ok ? $"已创建「{name}」" : "创建失败：" + msg, isError: !ok);
    }

    private async Task DeleteFlowAsync()
    {
        var items = SelectedEntries();
        if (items.Count == 0) return;
        string summary = items.Count == 1 ? $"「{items[0].Name}」" : $"选中的 {items.Count} 个项目";
        if (MessageBox.Show(this, $"确定要永久删除云端 {summary} 吗？\n此操作没有回收站，无法撤销。",
                "删除云端文件", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

        SetBusy(true, "正在删除云端项目…");
        int okCount = 0;
        string lastErr = null;
        foreach (var item in items)
        {
            string rel = CombineRel(_currentDir, item.Name);
            var (ok, msg) = await _manager.DeleteRemoteEntryAsync(_drive, rel, item.IsDir);
            if (ok) okCount++; else lastErr = msg;
        }
        if (IsDisposed) return;
        SetBusy(false);
        await LoadDirAsync(_currentDir);
        _toast.ShowToast(okCount == items.Count ? $"已删除 {okCount} 项" : $"删除失败：{lastErr}", isError: okCount != items.Count);
    }

    private void SafeStatus(string text)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) BeginInvoke(() => { if (!IsDisposed) _statusLbl.Text = text; });
            else _statusLbl.Text = text;
        }
        catch { /* form closing */ }
    }

    private string PromptPathDialog(string title, string caption, string initialValue, List<string> suggestions)
    {
        using var dlg = new Form
        {
            Text = title,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            Icon = Icon,
        };
        Theme.ApplyForm(dlg);
        // Scale using the active parent window's actual DPI (dlg handle is not created yet)
        int S(double v) => Theme.Scale(this, v);
        dlg.ClientSize = new Size(S(500), S(suggestions != null ? 190 : 170));

        var lbl = new Label
        {
            Text = caption,
            Font = Theme.Body,
            ForeColor = Theme.TextPrimary,
            BackColor = Theme.Background,
            AutoSize = false,
            Bounds = new Rectangle(S(20), S(18), S(460), S(24)),
        };

        Control inputCtrl;
        Func<string> getVal;
        if (suggestions != null)
        {
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, IntegralHeight = false };
            foreach (var s in suggestions) cb.Items.Add(s);
            cb.Text = initialValue ?? "/";
            var host = new RoundedComboHost(cb) { Bounds = new Rectangle(S(20), S(50), S(460), S(38)) };
            inputCtrl = host;
            getVal = () => cb.Text;
        }
        else
        {
            var tb = new RoundedTextBox { Text = initialValue ?? "", Bounds = new Rectangle(S(20), S(50), S(460), S(38)) };
            inputCtrl = tb;
            getVal = () => tb.Text;
        }

        var okBtn = new PillButton { Text = "确定", Variant = ButtonVariant.Primary, Glyph = GlyphKind.Check, DialogResult = DialogResult.OK };
        var cancelBtn = new PillButton { Text = "取消", Variant = ButtonVariant.Secondary, DialogResult = DialogResult.Cancel };
        int bh = S(36), okW = okBtn.MeasurePreferredWidth(92), cancelW = cancelBtn.MeasurePreferredWidth(84);
        int by = dlg.ClientSize.Height - bh - S(18);
        okBtn.SetBounds(dlg.ClientSize.Width - S(20) - okW, by, okW, bh);
        cancelBtn.SetBounds(okBtn.Left - S(10) - cancelW, by, cancelW, bh);

        dlg.Controls.AddRange(new Control[] { lbl, inputCtrl, cancelBtn, okBtn });
        dlg.KeyPreview = true;
        dlg.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { dlg.DialogResult = DialogResult.OK; dlg.Close(); }
            else if (e.KeyCode == Keys.Escape) { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); }
        };

        return dlg.ShowDialog(this) == DialogResult.OK ? getVal() : null;
    }

    private sealed class DoubleBufferedListView : ListView
    {
        public DoubleBufferedListView()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }
    }
}
