using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace SunDrive;

/// <summary>iOS-style light theme: colors, fonts and owner-drawn controls
/// (rounded cards, pill buttons, iOS toggle switch, rounded text input).</summary>
public static class Theme
{
    public static readonly Color Background = ColorTranslator.FromHtml("#F2F2F7");
    public static readonly Color Card = Color.White;
    public static readonly Color Primary = ColorTranslator.FromHtml("#007AFF");
    public static readonly Color PrimaryPressed = ColorTranslator.FromHtml("#0062CC");
    public static readonly Color SecondaryFill = ColorTranslator.FromHtml("#E9E9EB");
    public static readonly Color TextPrimary = ColorTranslator.FromHtml("#1C1C1E");
    public static readonly Color TextSecondary = ColorTranslator.FromHtml("#8E8E93");
    public static readonly Color Separator = ColorTranslator.FromHtml("#E5E5EA");
    public static readonly Color Green = ColorTranslator.FromHtml("#34C759");
    public static readonly Color Red = ColorTranslator.FromHtml("#FF3B30");
    public static readonly Color Orange = ColorTranslator.FromHtml("#FF9500");
    public static readonly Color InputFill = ColorTranslator.FromHtml("#F2F2F7");
    public static readonly Color SelectedFill = ColorTranslator.FromHtml("#EAF3FF");

    // Segoe UI first; Windows font-linking falls back to Microsoft YaHei for CJK.
    public static Font Font(float size, FontStyle style = FontStyle.Regular) =>
        new("Segoe UI", size, style);
    public static Font LargeTitle => Font(26f, FontStyle.Bold);
    public static Font Title => Font(15f, FontStyle.Bold);
    public static Font Body => Font(10f);
    public static Font BodyBold => Font(10f, FontStyle.Bold);
    public static Font Caption => Font(9f);
    public static Font Mono => new("Consolas", 9f);

    public static GraphicsPath RoundedPath(RectangleF rect, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRounded(Graphics g, Rectangle rect, int radius, Color fill, Color? border = null)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1, rect.Height - 1);
        using var path = RoundedPath(r, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f));
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        if (border.HasValue)
            using (var pen = new Pen(border.Value)) g.DrawPath(pen, path);
    }

    public static void StyleComboBox(ComboBox box)
    {
        box.FlatStyle = FlatStyle.Flat;
        box.BackColor = InputFill;
        box.ForeColor = TextPrimary;
        box.Font = Body;
    }

    /// <summary>App icon from the embedded assets/app.ico resource (works in
    /// single-file publish); falls back to the exe icon, then the default.</summary>
    public static Icon LoadAppIcon()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var name = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("app.ico", StringComparison.OrdinalIgnoreCase));
            if (name != null)
            {
                using var stream = asm.GetManifestResourceStream(name);
                if (stream != null) return new Icon(stream);
            }
        }
        catch { /* fall through */ }
        try
        {
            var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (icon != null) return icon;
        }
        catch { /* fall through */ }
        return SystemIcons.Application;
    }

    public static void ApplyForm(Form form)
    {
        form.BackColor = Background;
        form.ForeColor = TextPrimary;
        form.Font = Body;
        form.AutoScaleMode = AutoScaleMode.Dpi;
    }
}

/// <summary>White rounded card panel.</summary>
public sealed class CardPanel : Panel
{
    public int Radius { get; set; } = 14;
    public CardPanel()
    {
        BackColor = Theme.Background;
        DoubleBuffered = true;
        Padding = new Padding(16);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Theme.FillRounded(e.Graphics, ClientRectangle, Radius, Theme.Card, Theme.Separator);
    }
}

/// <summary>iOS pill button. Primary = system blue, otherwise light gray.</summary>
public sealed class PillButton : Button
{
    public bool Primary { get; set; }
    public bool Danger { get; set; }
    private bool _hover, _pressed;

    public PillButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Theme.Background;
        Font = Theme.Font(10f, FontStyle.Bold);
        Cursor = Cursors.Hand;
        Height = 38;
        Padding = new Padding(14, 0, 14, 0);
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        Color fill, fore;
        if (!Enabled)
        {
            fill = Theme.SecondaryFill; fore = Theme.TextSecondary;
        }
        else if (Primary)
        {
            fill = _pressed ? Theme.PrimaryPressed : Theme.Primary; fore = Color.White;
        }
        else if (Danger)
        {
            fill = _pressed ? ColorTranslator.FromHtml("#FFE5E3") : ColorTranslator.FromHtml("#FFF2F1");
            fore = Theme.Red;
        }
        else
        {
            fill = _pressed ? ColorTranslator.FromHtml("#DCDCE0") : Theme.SecondaryFill;
            fore = Theme.Primary;
        }
        if (_hover && Enabled && !Primary && !Danger) fill = ColorTranslator.FromHtml("#E0E0E4");
        Theme.FillRounded(g, ClientRectangle, Height / 2, fill);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis);
        if (Focused && Enabled)
        {
            var r = Rectangle.Inflate(ClientRectangle, -2, -2);
            using var path = Theme.RoundedPath(r, r.Height / 2f);
            using var pen = new Pen(Color.FromArgb(90, Theme.Primary), 1.5f);
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>iOS toggle switch with a text label on the right.</summary>
public sealed class IosToggle : Control
{
    private bool _checked;
    public event EventHandler CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set { if (_checked != value) { _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); } }
    }

    public IosToggle()
    {
        Font = Theme.Body;
        ForeColor = Theme.TextPrimary;
        Cursor = Cursors.Hand;
        Height = 32;
        Width = 240;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.Selectable, true);
        TabStop = true;
    }

    protected override void OnClick(EventArgs e) { if (Enabled) Checked = !Checked; base.OnClick(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter) { if (Enabled) Checked = !Checked; e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        float scale = DeviceDpi / 96f;
        int w = (int)(51 * scale), h = Math.Min(Height, (int)(31 * scale));
        var track = new Rectangle(0, (Height - h) / 2, w, h);
        var trackColor = !Enabled ? Theme.SecondaryFill : Checked ? Theme.Green : ColorTranslator.FromHtml("#E9E9EA");
        Theme.FillRounded(g, track, h / 2, trackColor);
        int pad = Math.Max(2, (int)(2 * scale));
        int knob = h - pad * 2;
        int knobX = Checked ? track.Right - knob - pad : track.X + pad;
        var knobRect = new Rectangle(knobX, track.Y + pad, knob, knob);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var shadow = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
            g.FillEllipse(shadow, knobRect.X, knobRect.Y + 1, knob, knob);
        using (var brush = new SolidBrush(Color.White))
            g.FillEllipse(brush, knobRect);
        if (!string.IsNullOrEmpty(Text))
        {
            int gap = (int)(10 * scale);
            var textRect = new Rectangle(w + gap, 0, Math.Max(0, Width - w - gap), Height);
            TextRenderer.DrawText(g, Text, Font, textRect,
                Enabled ? Theme.TextPrimary : Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>Rounded light-gray text input (borderless TextBox inside).</summary>
public sealed class RoundedTextBox : Panel
{
    private readonly TextBox _inner = new();
    public event EventHandler TextChangedInner;

    public RoundedTextBox()
    {
        Height = 36;
        BackColor = Theme.Card; // corners blend with the white card behind
        DoubleBuffered = true;
        _inner.BorderStyle = BorderStyle.None;
        _inner.BackColor = Theme.InputFill;
        _inner.ForeColor = Theme.TextPrimary;
        _inner.Font = Theme.Body;
        _inner.TextChanged += (_, _) => TextChangedInner?.Invoke(this, EventArgs.Empty);
        Controls.Add(_inner);
        LayoutInner();
    }

    public override string Text
    {
        get => _inner.Text;
        set => _inner.Text = value ?? "";
    }

    public bool UseSystemPasswordChar
    {
        get => _inner.UseSystemPasswordChar;
        set => _inner.UseSystemPasswordChar = value;
    }

    private void LayoutInner()
    {
        int padX = (int)(12 * DeviceDpi / 96.0);
        int y = Math.Max(0, (Height - _inner.PreferredHeight) / 2);
        _inner.SetBounds(padX, y, Math.Max(10, Width - padX * 2), _inner.PreferredHeight);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutInner(); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Theme.FillRounded(e.Graphics, ClientRectangle, 10, Theme.InputFill,
            _inner.Focused ? Theme.Primary : null);
    }
    protected override void OnClick(EventArgs e) { _inner.Focus(); base.OnClick(e); }
}

/// <summary>Section caption label (iOS grouped-list header style).</summary>
public sealed class SectionLabel : Label
{
    public SectionLabel(string text)
    {
        Text = text;
        Font = Theme.Font(9f, FontStyle.Bold);
        ForeColor = Theme.TextSecondary;
        AutoSize = true;
        Margin = new Padding(4, 10, 0, 6);
    }
}
