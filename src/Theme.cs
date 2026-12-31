using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SunDrive;

public enum GlyphKind
{
    None,
    Plus,
    Edit,
    Trash,
    Play,
    Stop,
    Folder,
    Plug,
    Sun,
    Moon,
    ChevronDown,
    ChevronUp,
    Copy,
    Clear,
    Refresh,
    Info,
    Cloud,
    Check,
    Eye,
    EyeOff,
}

public enum ButtonVariant
{
    Secondary,
    Primary,
    Danger,
    Ghost,
    Success,
}

/// <summary>Modern Light &amp; Dark Fluent/Apple-inspired theme with cached fonts
/// (zero GDI font leaks), crisp vector icons, Windows 11 DWM chrome integration,
/// and flicker-free, ResizeRedraw-safe animated owner-drawn controls.</summary>
public static class Theme
{
    private static readonly ConcurrentDictionary<(float Size, FontStyle Style, bool Mono), Font> FontCache = new();
    private static readonly string UiFontFamily = PickFontFamily("Microsoft YaHei UI", "Segoe UI");
    private static readonly string MonoFontFamily = PickFontFamily("Cascadia Mono", "Consolas");

    public static bool IsDark { get; private set; }
    public static event Action ThemeChanged;

    public static void SetDarkMode(bool dark)
    {
        if (IsDark == dark) return;
        IsDark = dark;
        ThemeChanged?.Invoke();
    }

    // ---------- Semantic Color Palette ----------
    public static Color Background       => IsDark ? Html("#0F1117") : Html("#F3F5F9");
    public static Color SurfaceSubtle    => IsDark ? Html("#161A24") : Html("#EBF0F7");
    public static Color Card             => IsDark ? Html("#1A1F2B") : Color.White;
    public static Color CardHover        => IsDark ? Html("#212736") : Html("#F8FAFD");
    public static Color CardBorder       => IsDark ? Html("#2B3245") : Html("#E2E8F0");
    public static Color CardShadow       => IsDark ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(14, 15, 23, 42);
    public static Color Primary          => IsDark ? Html("#3B82F6") : Html("#0066FF");
    public static Color PrimaryHover     => IsDark ? Html("#60A5FA") : Html("#1A75FF");
    public static Color PrimaryPressed   => IsDark ? Html("#2563EB") : Html("#0052CC");
    public static Color PrimarySoft      => IsDark ? Html("#1D2C49") : Html("#EBF3FF");
    public static Color SecondaryFill    => IsDark ? Html("#252B3B") : Html("#E8EEF6");
    public static Color SecondaryHover   => IsDark ? Html("#2F374B") : Html("#DCE4F0");
    public static Color SecondaryPressed => IsDark ? Html("#39435A") : Html("#CED9E8");
    public static Color TextPrimary      => IsDark ? Html("#F1F5F9") : Html("#0F172A");
    public static Color TextSecondary    => IsDark ? Html("#94A3B8") : Html("#64748B");
    public static Color TextMuted        => IsDark ? Html("#64748B") : Html("#94A3B8");
    public static Color Separator        => IsDark ? Html("#2A3142") : Html("#E2E8F0");
    public static Color Green            => IsDark ? Html("#22C55E") : Html("#10B981");
    public static Color GreenSoft        => IsDark ? Html("#132D20") : Html("#ECFDF5");
    public static Color Red              => IsDark ? Html("#F87171") : Html("#EF4444");
    public static Color RedSoft          => IsDark ? Html("#2E191D") : Html("#FEF2F2");
    public static Color RedHover         => IsDark ? Html("#3D2025") : Html("#FEE2E2");
    public static Color Orange           => IsDark ? Html("#FBBF24") : Html("#F59E0B");
    public static Color OrangeSoft       => IsDark ? Html("#2E2414") : Html("#FFFBEB");
    public static Color InputFill        => IsDark ? Html("#131722") : Html("#F1F5F9");
    public static Color InputHover       => IsDark ? Html("#181D2B") : Html("#E8EEF6");
    public static Color InputBorder      => IsDark ? Html("#30384D") : Html("#CBD5E1");
    public static Color SelectedFill     => IsDark ? Html("#1B2A44") : Html("#EFF6FF");
    public static Color LogBg            => IsDark ? Html("#121620") : Html("#F8FAFC");
    public static Color ToastBg          => IsDark ? Html("#273043") : Html("#0F172A");
    public static Color ToastFg          => Color.White;

    public static (Color Top, Color Bottom) StorageAccent(StorageType type) => type switch
    {
        StorageType.CloudflareR2 => (Html("#FB923C"), Html("#EA580C")),
        StorageType.AwsS3        => (Html("#F59E0B"), Html("#B45309")),
        StorageType.AliyunOss    => (Html("#FB923C"), Html("#C2410C")),
        StorageType.TencentCos   => (Html("#38BDF8"), Html("#0369A1")),
        StorageType.BackblazeB2  => (Html("#F87171"), Html("#B91C1C")),
        StorageType.S3Compatible => (Html("#818CF8"), Html("#4F46E5")),
        StorageType.Pan123       => (Html("#60A5FA"), Html("#2563EB")),
        StorageType.GuangyaPan   => (Html("#FBBF24"), Html("#D97706")),
        StorageType.GoogleDrive  => (Html("#34D399"), Html("#059669")),
        StorageType.OneDrive     => (Html("#38BDF8"), Html("#0284C7")),
        StorageType.Dropbox      => (Html("#60A5FA"), Html("#1D4ED8")),
        StorageType.Mega         => (Html("#EF4444"), Html("#991B1B")),
        StorageType.PCloud       => (Html("#2DD4BF"), Html("#0F766E")),
        StorageType.Koofr        => (Html("#4ADE80"), Html("#15803D")),
        StorageType.YandexDisk   => (Html("#FACC15"), Html("#CA8A04")),
        StorageType.WebDav       => (Html("#38BDF8"), Html("#0284C7")),
        StorageType.Sftp         => (Html("#A78BFA"), Html("#7C3AED")),
        StorageType.Ftp          => (Html("#34D399"), Html("#059669")),
        _                        => (Primary, PrimaryPressed),
    };

    private static Color Html(string hex) => ColorTranslator.FromHtml(hex);

    // ---------- Cached Fonts (zero GDI leaks) ----------
    public static Font Font(float size, FontStyle style = FontStyle.Regular) =>
        FontCache.GetOrAdd((size, style, false), k => new Font(UiFontFamily, k.Size, k.Style));

    public static Font MonoFont(float size = 9f) =>
        FontCache.GetOrAdd((size, FontStyle.Regular, true), k => new Font(MonoFontFamily, k.Size, FontStyle.Regular));

    public static Font LargeTitle => Font(21f, FontStyle.Bold);
    public static Font Title      => Font(14f, FontStyle.Bold);
    public static Font SubTitle   => Font(11f, FontStyle.Bold);
    public static Font Body       => Font(9.5f);
    public static Font BodyBold   => Font(9.5f, FontStyle.Bold);
    public static Font Caption    => Font(8.5f);
    public static Font CaptionBold => Font(8.5f, FontStyle.Bold);
    public static Font Mono       => MonoFont(9f);

    private static string PickFontFamily(string preferred, string fallback)
    {
        try
        {
            using var probe = new Font(preferred, 9f);
            if (string.Equals(probe.Name, preferred, StringComparison.OrdinalIgnoreCase))
                return preferred;
        }
        catch { /* fallback */ }
        return fallback;
    }

    // ---------- DPI Scaling ----------
    public static int Scale(Control c, double designPx) =>
        (int)Math.Round(designPx * (c?.DeviceDpi > 0 ? c.DeviceDpi : 96) / 96.0);

    public static float ScaleF(Control c, float designPx) =>
        designPx * (c?.DeviceDpi > 0 ? c.DeviceDpi : 96) / 96f;

    // ---------- Drawing Primitives ----------
    public static GraphicsPath RoundedPath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            path.AddRectangle(new RectangleF(rect.X, rect.Y, 1, 1));
            return path;
        }
        float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f);
        if (r <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }
        float d = r * 2f;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRounded(Graphics g, Rectangle rect, float radius, Color fill, Color? border = null, float borderWidth = 1f)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f);
        using var path = RoundedPath(r, radius);
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        if (border.HasValue)
            using (var pen = new Pen(border.Value, borderWidth)) g.DrawPath(pen, path);
    }

    public static void FillRoundedGradient(Graphics g, Rectangle rect, float radius, Color top, Color bottom)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f);
        using var path = RoundedPath(r, radius);
        using var brush = new LinearGradientBrush(rect, top, bottom, LinearGradientMode.ForwardDiagonal);
        g.FillPath(brush, path);
    }

    public static void DrawSpinner(Graphics g, RectangleF rect, float angleDeg, Color color, float strokeWidth = 2f)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var trackPen = new Pen(Color.FromArgb(45, color), strokeWidth);
        g.DrawEllipse(trackPen, rect);
        using var arcPen = new Pen(color, strokeWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(arcPen, rect, angleDeg, 105f);
    }

    /// <summary>Draw crisp antialiased vector icon centered in rect.</summary>
    public static void DrawGlyph(Graphics g, GlyphKind kind, RectangleF rect, Color color, float stroke = 1.7f)
    {
        if (kind == GlyphKind.None || rect.Width <= 1 || rect.Height <= 1) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        using var brush = new SolidBrush(color);

        float x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
        float cx = x + w / 2f, cy = y + h / 2f;

        switch (kind)
        {
            case GlyphKind.Plus:
                g.DrawLine(pen, cx, y + h * 0.18f, cx, y + h * 0.82f);
                g.DrawLine(pen, x + w * 0.18f, cy, x + w * 0.82f, cy);
                break;

            case GlyphKind.Edit:
                g.DrawLine(pen, x + w * 0.22f, y + h * 0.78f, x + w * 0.72f, y + h * 0.22f);
                g.DrawLine(pen, x + w * 0.62f, y + h * 0.18f, x + w * 0.80f, y + h * 0.34f);
                g.DrawLine(pen, x + w * 0.18f, y + h * 0.84f, x + w * 0.38f, y + h * 0.80f);
                break;

            case GlyphKind.Trash:
                g.DrawLine(pen, x + w * 0.18f, y + h * 0.26f, x + w * 0.82f, y + h * 0.26f);
                g.DrawLine(pen, x + w * 0.38f, y + h * 0.16f, x + w * 0.62f, y + h * 0.16f);
                g.DrawLines(pen, new[]
                {
                    new PointF(x + w * 0.26f, y + h * 0.30f),
                    new PointF(x + w * 0.31f, y + h * 0.84f),
                    new PointF(x + w * 0.69f, y + h * 0.84f),
                    new PointF(x + w * 0.74f, y + h * 0.30f),
                });
                g.DrawLine(pen, x + w * 0.43f, y + h * 0.44f, x + w * 0.44f, y + h * 0.70f);
                g.DrawLine(pen, x + w * 0.57f, y + h * 0.44f, x + w * 0.56f, y + h * 0.70f);
                break;

            case GlyphKind.Play:
                var tri = new[]
                {
                    new PointF(x + w * 0.28f, y + h * 0.18f),
                    new PointF(x + w * 0.82f, cy),
                    new PointF(x + w * 0.28f, y + h * 0.82f),
                };
                g.FillPolygon(brush, tri);
                break;

            case GlyphKind.Stop:
                using (var sq = RoundedPath(new RectangleF(x + w * 0.24f, y + h * 0.24f, w * 0.52f, h * 0.52f), w * 0.12f))
                    g.FillPath(brush, sq);
                break;

            case GlyphKind.Folder:
                using (var fp = new GraphicsPath())
                {
                    fp.AddLines(new[]
                    {
                        new PointF(x + w * 0.12f, y + h * 0.26f),
                        new PointF(x + w * 0.42f, y + h * 0.26f),
                        new PointF(x + w * 0.50f, y + h * 0.36f),
                        new PointF(x + w * 0.88f, y + h * 0.36f),
                        new PointF(x + w * 0.88f, y + h * 0.80f),
                        new PointF(x + w * 0.12f, y + h * 0.80f),
                    });
                    fp.CloseFigure();
                    g.DrawPath(pen, fp);
                }
                break;

            case GlyphKind.Plug:
                // Lightning bolt / test connection
                var bolt = new[]
                {
                    new PointF(x + w * 0.56f, y + h * 0.12f),
                    new PointF(x + w * 0.22f, y + h * 0.54f),
                    new PointF(x + w * 0.50f, y + h * 0.54f),
                    new PointF(x + w * 0.44f, y + h * 0.88f),
                    new PointF(x + w * 0.78f, y + h * 0.46f),
                    new PointF(x + w * 0.50f, y + h * 0.46f),
                };
                g.DrawPolygon(pen, bolt);
                break;

            case GlyphKind.Sun:
                float sr = w * 0.21f;
                g.DrawEllipse(pen, cx - sr, cy - sr, sr * 2f, sr * 2f);
                for (int i = 0; i < 8; i++)
                {
                    float a = i * MathF.PI / 4f;
                    g.DrawLine(pen,
                        cx + MathF.Cos(a) * w * 0.33f, cy + MathF.Sin(a) * h * 0.33f,
                        cx + MathF.Cos(a) * w * 0.44f, cy + MathF.Sin(a) * h * 0.44f);
                }
                break;

            case GlyphKind.Moon:
                {
                    float R = w * 0.38f;
                    float dx = R * 0.58f, dy = -R * 0.36f;
                    float r = R * 0.80f;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float a = (R * R - r * r + dist * dist) / (2f * dist);
                    float hh = MathF.Sqrt(MathF.Max(0f, R * R - a * a));
                    float baseAng = MathF.Atan2(dy, dx);
                    float alpha = MathF.Atan2(hh, a);
                    float beta = MathF.Atan2(hh, dist - a);
                    float toDeg = 180f / MathF.PI;

                    float outStart = (baseAng + alpha) * toDeg;
                    float outSweep = 360f - 2f * alpha * toDeg;
                    float inStart = (baseAng + MathF.PI + beta) * toDeg;
                    float inSweep = -(2f * beta * toDeg);

                    using var mp = new GraphicsPath();
                    mp.AddArc(cx - R, cy - R, R * 2f, R * 2f, outStart, outSweep);
                    mp.AddArc(cx + dx - r, cy + dy - r, r * 2f, r * 2f, inStart, inSweep);
                    mp.CloseFigure();
                    g.FillPath(brush, mp);
                }
                break;

            case GlyphKind.ChevronDown:
                g.DrawLines(pen, new[]
                {
                    new PointF(x + w * 0.22f, y + h * 0.36f),
                    new PointF(cx, y + h * 0.66f),
                    new PointF(x + w * 0.78f, y + h * 0.36f),
                });
                break;

            case GlyphKind.ChevronUp:
                g.DrawLines(pen, new[]
                {
                    new PointF(x + w * 0.22f, y + h * 0.64f),
                    new PointF(cx, y + h * 0.34f),
                    new PointF(x + w * 0.78f, y + h * 0.64f),
                });
                break;

            case GlyphKind.Copy:
                using (var r1 = RoundedPath(new RectangleF(x + w * 0.34f, y + h * 0.30f, w * 0.48f, h * 0.54f), 2f))
                    g.DrawPath(pen, r1);
                g.DrawLines(pen, new[]
                {
                    new PointF(x + w * 0.24f, y + h * 0.66f),
                    new PointF(x + w * 0.18f, y + h * 0.66f),
                    new PointF(x + w * 0.18f, y + h * 0.18f),
                    new PointF(x + w * 0.64f, y + h * 0.18f),
                    new PointF(x + w * 0.64f, y + h * 0.24f),
                });
                break;

            case GlyphKind.Clear:
                g.DrawLine(pen, x + w * 0.24f, y + h * 0.24f, x + w * 0.76f, y + h * 0.76f);
                g.DrawLine(pen, x + w * 0.76f, y + h * 0.24f, x + w * 0.24f, y + h * 0.76f);
                break;

            case GlyphKind.Refresh:
                g.DrawArc(pen, x + w * 0.18f, y + h * 0.18f, w * 0.64f, h * 0.64f, -60, 290);
                g.DrawLines(pen, new[]
                {
                    new PointF(x + w * 0.62f, y + h * 0.14f),
                    new PointF(x + w * 0.80f, y + h * 0.26f),
                    new PointF(x + w * 0.62f, y + h * 0.36f),
                });
                break;

            case GlyphKind.Info:
                g.DrawEllipse(pen, x + w * 0.14f, y + h * 0.14f, w * 0.72f, h * 0.72f);
                g.DrawLine(pen, cx, y + h * 0.45f, cx, y + h * 0.68f);
                g.FillEllipse(brush, cx - stroke * 0.65f, y + h * 0.29f, stroke * 1.3f, stroke * 1.3f);
                break;

            case GlyphKind.Cloud:
                using (var cp = new GraphicsPath())
                {
                    cp.AddArc(x + w * 0.12f, y + h * 0.44f, w * 0.34f, h * 0.34f, 90, 180);
                    cp.AddArc(x + w * 0.28f, y + h * 0.22f, w * 0.42f, h * 0.42f, 180, 180);
                    cp.AddArc(x + w * 0.56f, y + h * 0.42f, w * 0.32f, h * 0.36f, 270, 180);
                    cp.CloseFigure();
                    g.DrawPath(pen, cp);
                }
                break;

            case GlyphKind.Check:
                g.DrawLines(pen, new[]
                {
                    new PointF(x + w * 0.20f, y + h * 0.52f),
                    new PointF(x + w * 0.42f, y + h * 0.74f),
                    new PointF(x + w * 0.82f, y + h * 0.28f),
                });
                break;

            case GlyphKind.Eye:
                g.DrawArc(pen, x + w * 0.12f, y + h * 0.22f, w * 0.76f, h * 0.56f, 180, 180);
                g.DrawArc(pen, x + w * 0.12f, y + h * 0.22f, w * 0.76f, h * 0.56f, 0, 180);
                g.FillEllipse(brush, cx - w * 0.11f, cy - h * 0.11f, w * 0.22f, h * 0.22f);
                break;

            case GlyphKind.EyeOff:
                g.DrawArc(pen, x + w * 0.12f, y + h * 0.22f, w * 0.76f, h * 0.56f, 180, 180);
                g.DrawArc(pen, x + w * 0.12f, y + h * 0.22f, w * 0.76f, h * 0.56f, 0, 180);
                g.DrawLine(pen, x + w * 0.18f, y + h * 0.82f, x + w * 0.82f, y + h * 0.18f);
                break;
        }
    }

    // ---------- App Icon & Windows 11 DWM Chrome ----------
    private static Icon _cachedAppIcon;

    public static Icon LoadAppIcon()
    {
        if (_cachedAppIcon != null) return _cachedAppIcon;
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var name = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("app.ico", StringComparison.OrdinalIgnoreCase));
            if (name != null)
            {
                using var stream = asm.GetManifestResourceStream(name);
                if (stream != null) return _cachedAppIcon = new Icon(stream);
            }
        }
        catch { /* fall through */ }
        try
        {
            var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (icon != null) return _cachedAppIcon = icon;
        }
        catch { /* fall through */ }
        return SystemIcons.Application;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

    public static void ApplyNativeDarkTheme(Control control, bool isCombo = false)
    {
        if (control == null) return;
        void Apply()
        {
            if (control.IsDisposed || !control.IsHandleCreated) return;
            try
            {
                string theme = IsDark
                    ? (isCombo ? "DarkMode_CFD" : "DarkMode_Explorer")
                    : "Explorer";
                SetWindowTheme(control.Handle, theme, null);
            }
            catch { /* older Windows */ }
        }
        if (control.IsHandleCreated) Apply();
        else control.HandleCreated += (_, _) => Apply();
    }

    public static void ApplyWindowChrome(Form form)
    {
        if (form == null || !form.IsHandleCreated) return;
        try
        {
            int dark = IsDark ? 1 : 0;
            // Windows 11 / Win10 20H1+ dark titlebar
            DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
            // Windows 11 rounded corners (DWMWCP_ROUND = 2)
            int corner = 2;
            DwmSetWindowAttribute(form.Handle, 33, ref corner, sizeof(int));
        }
        catch { /* older Windows */ }
    }

    public static void ApplyForm(Form form)
    {
        form.BackColor = Background;
        form.ForeColor = TextPrimary;
        form.Font = Body;
        form.AutoScaleMode = AutoScaleMode.None; // Explicit DPI scaling via Theme.Scale()
        if (form.IsHandleCreated) ApplyWindowChrome(form);
        else form.HandleCreated += (_, _) => ApplyWindowChrome(form);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
    internal const int EM_SETCUEBANNER = 0x1501;
}

/// <summary>Elevated rounded card panel with soft drop shadow and ResizeRedraw
/// (zero repaint ghosting). BackColor is set to Theme.Card so child labels
/// seamlessly inherit the card surface instead of showing ugly gray boxes.</summary>
public sealed class CardPanel : Panel
{
    public int Radius { get; set; } = 14;
    public Color? CustomFill { get; set; }
    public Color? CustomBorder { get; set; }
    public bool ShowShadow { get; set; } = true;

    public CardPanel()
    {
        BackColor = Theme.Card;
        SetStyle(ControlStyles.UserPaint |
                 ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);
    }

    public void RefreshTheme()
    {
        BackColor = CustomFill ?? Theme.Card;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Paint outer corners with parent's background color so rounded edges blend cleanly.
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = ShowShadow ? 2 : 0;
        var cardRect = new Rectangle(pad, pad, Math.Max(1, Width - pad * 2), Math.Max(1, Height - pad * 2 - (ShowShadow ? 1 : 0)));
        float r = Theme.ScaleF(this, Radius);

        if (ShowShadow && cardRect.Width > 4 && cardRect.Height > 4)
        {
            var shadowRect = new RectangleF(cardRect.X, cardRect.Y + 2f, cardRect.Width, cardRect.Height);
            using var sp = Theme.RoundedPath(shadowRect, r);
            using var sb = new SolidBrush(Theme.CardShadow);
            g.FillPath(sb, sp);
        }

        Theme.FillRounded(g, cardRect, r, CustomFill ?? Theme.Card, CustomBorder ?? Theme.CardBorder);
    }
}

/// <summary>Modern pill button with crisp vector glyph, smooth 60fps hover/press
/// color interpolation, tactile press micro-offset, and DPI-aware sizing.</summary>
public sealed class PillButton : Control
{
    private ButtonVariant _variant = ButtonVariant.Secondary;
    private GlyphKind _glyph = GlyphKind.None;
    private bool _hover;
    private bool _pressed;
    private float _hoverAnim;
    private float _pressAnim;
    private DialogResult _dialogResult = DialogResult.None;

    public ButtonVariant Variant
    {
        get => _variant;
        set { _variant = value; Invalidate(); }
    }

    public bool Primary
    {
        get => _variant == ButtonVariant.Primary;
        set => Variant = value ? ButtonVariant.Primary : ButtonVariant.Secondary;
    }

    public bool Danger
    {
        get => _variant == ButtonVariant.Danger;
        set => Variant = value ? ButtonVariant.Danger : ButtonVariant.Secondary;
    }

    public GlyphKind Glyph
    {
        get => _glyph;
        set { _glyph = value; Invalidate(); }
    }

    public bool IconOnly { get; set; }

    public DialogResult DialogResult
    {
        get => _dialogResult;
        set => _dialogResult = value;
    }

    public PillButton()
    {
        Font = Theme.BodyBold;
        Cursor = Cursors.Hand;
        TabStop = true;
        SetStyle(ControlStyles.UserPaint |
                 ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw |
                 ControlStyles.Selectable, true);
    }

    public int MeasurePreferredWidth(int minDesignWidth = 0)
    {
        if (IconOnly) return Theme.Scale(this, Math.Max(36, minDesignWidth));
        var textSz = TextRenderer.MeasureText(Text ?? "", Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        int iconPart = _glyph != GlyphKind.None ? Theme.Scale(this, 22) : 0;
        int padX = Theme.Scale(this, 30);
        return Math.Max(Theme.Scale(this, minDesignWidth), textSz.Width + iconPart + padX);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        AnimateHover(1f);
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        AnimateHover(0f);
        AnimatePress(0f);
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Enabled)
        {
            _pressed = true;
            AnimatePress(1f);
            Focus();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_pressed)
        {
            _pressed = false;
            AnimatePress(0f);
        }
        base.OnMouseUp(e);
    }

    protected override void OnClick(EventArgs e)
    {
        if (!Enabled) return;
        base.OnClick(e);
        if (_dialogResult != DialogResult.None)
        {
            var form = FindForm();
            if (form != null)
            {
                form.DialogResult = _dialogResult;
                form.Close();
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && e.KeyCode is Keys.Space or Keys.Enter)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        if (!Enabled) { _hover = _pressed = false; _hoverAnim = _pressAnim = 0f; }
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    private void AnimateHover(float target) =>
        Animator.Animate((this, "hover"), _hoverAnim, target, 150, v => { _hoverAnim = v; if (!IsDisposed) Invalidate(); });

    private void AnimatePress(float target) =>
        Animator.Animate((this, "press"), _pressAnim, target, 90, v => { _pressAnim = v; if (!IsDisposed) Invalidate(); });

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Animator.Cancel((this, "hover"));
            Animator.Cancel((this, "press"));
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color baseFill, hoverFill, pressFill, fore;
        Color? border = null;

        if (!Enabled)
        {
            baseFill = hoverFill = pressFill = _variant == ButtonVariant.Ghost ? Color.Transparent : Theme.SecondaryFill;
            fore = Theme.TextMuted;
        }
        else
        {
            switch (_variant)
            {
                case ButtonVariant.Primary:
                    baseFill = Theme.Primary;
                    hoverFill = Theme.PrimaryHover;
                    pressFill = Theme.PrimaryPressed;
                    fore = Color.White;
                    break;
                case ButtonVariant.Success:
                    baseFill = Theme.Green;
                    hoverFill = Animator.LerpColor(Theme.Green, Color.White, 0.12f);
                    pressFill = Animator.LerpColor(Theme.Green, Color.Black, 0.12f);
                    fore = Color.White;
                    break;
                case ButtonVariant.Danger:
                    baseFill = Theme.RedSoft;
                    hoverFill = Theme.RedHover;
                    pressFill = Animator.LerpColor(Theme.RedHover, Theme.Red, 0.18f);
                    fore = Theme.Red;
                    break;
                case ButtonVariant.Ghost:
                    baseFill = Color.Transparent;
                    hoverFill = Theme.SecondaryFill;
                    pressFill = Theme.SecondaryHover;
                    fore = Theme.TextSecondary;
                    break;
                default:
                    baseFill = Theme.SecondaryFill;
                    hoverFill = Theme.SecondaryHover;
                    pressFill = Theme.SecondaryPressed;
                    fore = Theme.TextPrimary;
                    break;
            }
        }

        Color fill = Animator.LerpColor(baseFill, hoverFill, _hoverAnim);
        fill = Animator.LerpColor(fill, pressFill, _pressAnim);

        int yOff = (int)Math.Round(_pressAnim * 1f);
        var rect = new Rectangle(0, yOff, Width, Math.Max(1, Height - 1));
        float radius = IconOnly ? rect.Height / 2f : Math.Min(rect.Height / 2f, Theme.ScaleF(this, 11f));

        if (fill.A > 0)
            Theme.FillRounded(g, rect, radius, fill, border);

        if (IconOnly)
        {
            float gs = Theme.ScaleF(this, 16f);
            var gr = new RectangleF((rect.Width - gs) / 2f, rect.Y + (rect.Height - gs) / 2f, gs, gs);
            Theme.DrawGlyph(g, _glyph, gr, fore, Theme.ScaleF(this, 1.6f));
        }
        else if (_glyph != GlyphKind.None)
        {
            float gs = Theme.ScaleF(this, 14f);
            float gap = Theme.ScaleF(this, 6f);
            var textSz = TextRenderer.MeasureText(Text ?? "", Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            float totalW = gs + gap + textSz.Width;
            float startX = Math.Max(Theme.ScaleF(this, 10f), (rect.Width - totalW) / 2f);
            var gr = new RectangleF(startX, rect.Y + (rect.Height - gs) / 2f, gs, gs);
            Theme.DrawGlyph(g, _glyph, gr, fore, Theme.ScaleF(this, 1.65f));
            var tr = new Rectangle((int)Math.Round(startX + gs + gap), rect.Y,
                Math.Max(1, rect.Width - (int)Math.Round(startX + gs + gap) - Theme.Scale(this, 6)), rect.Height);
            TextRenderer.DrawText(g, Text, Font, tr, fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
        else
        {
            TextRenderer.DrawText(g, Text, Font, rect, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        if (Focused && Enabled)
        {
            var focusRect = Rectangle.Inflate(rect, -2, -2);
            using var path = Theme.RoundedPath(focusRect, Math.Max(2f, radius - 2f));
            using var pen = new Pen(Color.FromArgb(110, Theme.Primary), 1.5f);
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>Smoothly animated iOS/Fluent toggle switch with proper DPI text measurement.</summary>
public sealed class IosToggle : Control
{
    private bool _checked;
    private float _progress;
    private float _hover;
    public event EventHandler CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            if (IsHandleCreated)
            {
                Animator.Animate(this, _progress, _checked ? 1f : 0f, 210, v =>
                {
                    _progress = v;
                    if (!IsDisposed) Invalidate();
                }, Animator.EaseOutCubic);
            }
            else
            {
                _progress = _checked ? 1f : 0f;
            }
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public IosToggle()
    {
        Font = Theme.Body;
        Cursor = Cursors.Hand;
        TabStop = true;
        SetStyle(ControlStyles.UserPaint |
                 ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw |
                 ControlStyles.Selectable, true);
    }

    public int MeasurePreferredWidth()
    {
        int trackW = Theme.Scale(this, 44);
        if (string.IsNullOrEmpty(Text)) return trackW + Theme.Scale(this, 4);
        var sz = TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        return trackW + Theme.Scale(this, 12) + sz.Width + Theme.Scale(this, 6);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        Animator.Animate((this, "hover"), _hover, 1f, 140, v => { _hover = v; if (!IsDisposed) Invalidate(); });
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        Animator.Animate((this, "hover"), _hover, 0f, 140, v => { _hover = v; if (!IsDisposed) Invalidate(); });
        base.OnMouseLeave(e);
    }

    protected override void OnClick(EventArgs e) { if (Enabled) Checked = !Checked; base.OnClick(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter) { if (Enabled) Checked = !Checked; e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Animator.Cancel(this);
            Animator.Cancel((this, "hover"));
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int w = Theme.Scale(this, 44);
        int h = Math.Min(Height - 2, Theme.Scale(this, 25));
        var track = new Rectangle(1, (Height - h) / 2, w, h);

        Color offColor = Theme.IsDark ? ColorTranslator.FromHtml("#333B4F") : ColorTranslator.FromHtml("#CBD5E1");
        Color offHover = Theme.IsDark ? ColorTranslator.FromHtml("#404A63") : ColorTranslator.FromHtml("#B6C3D4");
        Color trackOff = Animator.LerpColor(offColor, offHover, _hover);
        Color trackOn = Theme.Green;
        Color trackColor = !Enabled ? Theme.SecondaryFill : Animator.LerpColor(trackOff, trackOn, _progress);

        Theme.FillRounded(g, track, h / 2f, trackColor);

        int pad = Math.Max(2, Theme.Scale(this, 3));
        int knob = Math.Max(8, h - pad * 2);
        float minX = track.X + pad;
        float maxX = track.Right - knob - pad;
        float knobX = Animator.Lerp(minX, maxX, _progress);
        var knobRect = new RectangleF(knobX, track.Y + pad, knob, knob);

        using (var shadow = new SolidBrush(Color.FromArgb(45, 0, 0, 0)))
            g.FillEllipse(shadow, knobRect.X, knobRect.Y + 1f, knob, knob);
        using (var brush = new SolidBrush(Color.White))
            g.FillEllipse(brush, knobRect);

        if (!string.IsNullOrEmpty(Text))
        {
            int gap = Theme.Scale(this, 10);
            var textRect = new Rectangle(track.Right + gap, 0, Math.Max(0, Width - track.Right - gap), Height);
            TextRenderer.DrawText(g, Text, Font, textRect,
                Enabled ? Theme.TextPrimary : Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }
}

/// <summary>Rounded modern text input with animated focus ring, native placeholder,
/// optional password visibility eye toggle, and optional file browse button.</summary>
public sealed class RoundedTextBox : Panel
{
    private readonly TextBox _inner = new();
    private float _focusAnim;
    private bool _passwordMode;
    private bool _passwordVisible;
    private bool _eyeHover;
    private string _placeholder = "";
    private string _browseText;
    private bool _browseHover;

    public event EventHandler TextChangedInner;
    public event EventHandler BrowseClicked;

    public RoundedTextBox()
    {
        BackColor = Theme.Card;
        SetStyle(ControlStyles.UserPaint |
                 ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);

        _inner.BorderStyle = BorderStyle.None;
        _inner.BackColor = Theme.InputFill;
        _inner.ForeColor = Theme.TextPrimary;
        _inner.Font = Theme.Body;
        _inner.TextChanged += (_, _) => TextChangedInner?.Invoke(this, EventArgs.Empty);
        _inner.GotFocus += (_, _) => AnimateFocus(1f);
        _inner.LostFocus += (_, _) => AnimateFocus(0f);
        _inner.HandleCreated += (_, _) => ApplyPlaceholder();
        Controls.Add(_inner);
        LayoutInner();
    }

    public override string Text
    {
        get => _inner.Text;
        set => _inner.Text = value ?? "";
    }

    public string Placeholder
    {
        get => _placeholder;
        set { _placeholder = value ?? ""; ApplyPlaceholder(); }
    }

    public bool UseSystemPasswordChar
    {
        get => _passwordMode;
        set
        {
            _passwordMode = value;
            _passwordVisible = false;
            _inner.UseSystemPasswordChar = value;
            LayoutInner();
            Invalidate();
        }
    }

    public string BrowseButtonText
    {
        get => _browseText;
        set { _browseText = value; LayoutInner(); Invalidate(); }
    }

    public void RefreshTheme()
    {
        BackColor = Parent?.BackColor ?? Theme.Card;
        _inner.BackColor = Theme.InputFill;
        _inner.ForeColor = Theme.TextPrimary;
        Invalidate();
    }

    private void ApplyPlaceholder()
    {
        if (!_inner.IsHandleCreated || string.IsNullOrEmpty(_placeholder)) return;
        Theme.SendMessage(_inner.Handle, Theme.EM_SETCUEBANNER, (IntPtr)1, _placeholder);
    }

    private void AnimateFocus(float target) =>
        Animator.Animate(this, _focusAnim, target, 160, v => { _focusAnim = v; if (!IsDisposed) Invalidate(); });

    private Rectangle AccessoryRect()
    {
        if (_passwordMode)
        {
            int w = Theme.Scale(this, 34);
            return new Rectangle(Width - w - Theme.Scale(this, 4), 2, w, Math.Max(1, Height - 4));
        }
        if (!string.IsNullOrEmpty(_browseText))
        {
            int w = Theme.Scale(this, 56);
            return new Rectangle(Width - w - Theme.Scale(this, 4), Theme.Scale(this, 4), w, Math.Max(1, Height - Theme.Scale(this, 8)));
        }
        return Rectangle.Empty;
    }

    private void LayoutInner()
    {
        int padX = Theme.Scale(this, 12);
        int rightReserve = _passwordMode ? Theme.Scale(this, 38)
            : !string.IsNullOrEmpty(_browseText) ? Theme.Scale(this, 66)
            : padX;
        int y = Math.Max(0, (Height - _inner.PreferredHeight) / 2);
        _inner.SetBounds(padX, y, Math.Max(10, Width - padX - rightReserve), _inner.PreferredHeight);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutInner(); Invalidate(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var acc = AccessoryRect();
        bool inside = !acc.IsEmpty && acc.Contains(e.Location);
        if (_passwordMode && _eyeHover != inside)
        {
            _eyeHover = inside;
            Cursor = inside ? Cursors.Hand : Cursors.IBeam;
            Invalidate();
        }
        else if (!string.IsNullOrEmpty(_browseText) && _browseHover != inside)
        {
            _browseHover = inside;
            Cursor = inside ? Cursors.Hand : Cursors.IBeam;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_eyeHover || _browseHover)
        {
            _eyeHover = _browseHover = false;
            Cursor = Cursors.Default;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var acc = AccessoryRect();
        if (!acc.IsEmpty && acc.Contains(e.Location))
        {
            if (_passwordMode)
            {
                _passwordVisible = !_passwordVisible;
                _inner.UseSystemPasswordChar = !_passwordVisible;
                Invalidate();
                return;
            }
            if (!string.IsNullOrEmpty(_browseText))
            {
                BrowseClicked?.Invoke(this, EventArgs.Empty);
                return;
            }
        }
        _inner.Focus();
        base.OnMouseDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Animator.Cancel(this);
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        var border = Animator.LerpColor(Theme.InputBorder, Theme.Primary, _focusAnim);
        float bw = _focusAnim > 0.05f ? 1.5f : 1f;
        Theme.FillRounded(g, ClientRectangle, Theme.ScaleF(this, 9f), Theme.InputFill, border, bw);

        var acc = AccessoryRect();
        if (!acc.IsEmpty)
        {
            if (_passwordMode)
            {
                float gs = Theme.ScaleF(this, 16f);
                var gr = new RectangleF(acc.X + (acc.Width - gs) / 2f, acc.Y + (acc.Height - gs) / 2f, gs, gs);
                Theme.DrawGlyph(g, _passwordVisible ? GlyphKind.EyeOff : GlyphKind.Eye, gr,
                    _eyeHover ? Theme.Primary : Theme.TextSecondary, Theme.ScaleF(this, 1.5f));
            }
            else if (!string.IsNullOrEmpty(_browseText))
            {
                Theme.FillRounded(g, acc, Theme.ScaleF(this, 6f), _browseHover ? Theme.SecondaryHover : Theme.SecondaryFill);
                TextRenderer.DrawText(g, _browseText, Theme.CaptionBold, acc, Theme.TextPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }
}

/// <summary>Rounded host panel wrapping a ComboBox so dropdowns match RoundedTextBox.</summary>
public sealed class RoundedComboHost : Panel
{
    public ComboBox Combo { get; }
    private float _focusAnim;

    public RoundedComboHost(ComboBox combo)
    {
        Combo = combo;
        BackColor = Theme.Card;
        SetStyle(ControlStyles.UserPaint |
                 ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);

        Combo.FlatStyle = FlatStyle.Flat;
        Combo.BackColor = Theme.InputFill;
        Combo.ForeColor = Theme.TextPrimary;
        Combo.Font = Theme.Body;
        Combo.GotFocus += (_, _) => AnimateFocus(1f);
        Combo.LostFocus += (_, _) => AnimateFocus(0f);
        Theme.ApplyNativeDarkTheme(Combo, isCombo: true);
        Controls.Add(Combo);
        LayoutInner();
    }

    public void RefreshTheme()
    {
        BackColor = Parent?.BackColor ?? Theme.Card;
        Combo.BackColor = Theme.InputFill;
        Combo.ForeColor = Theme.TextPrimary;
        Invalidate();
    }

    private void AnimateFocus(float target) =>
        Animator.Animate(this, _focusAnim, target, 160, v => { _focusAnim = v; if (!IsDisposed) Invalidate(); });

    private void LayoutInner()
    {
        int padX = Theme.Scale(this, 8);
        int y = Math.Max(0, (Height - Combo.PreferredHeight) / 2);
        Combo.SetBounds(padX, y, Math.Max(10, Width - padX * 2), Combo.PreferredHeight);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutInner(); Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Animator.Cancel(this);
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        var border = Animator.LerpColor(Theme.InputBorder, Theme.Primary, _focusAnim);
        Theme.FillRounded(g, ClientRectangle, Theme.ScaleF(this, 9f), Theme.InputFill, border, _focusAnim > 0.05f ? 1.5f : 1f);
    }
}

/// <summary>Floating toast notification banner with smooth slide &amp; fade animation.</summary>
public sealed class ToastBanner : Control
{
    private string _message = "";
    private bool _isError;
    private float _anim;
    private readonly Timer _hideTimer = new() { Interval = 2600 };

    public ToastBanner()
    {
        Visible = false;
        Font = Theme.BodyBold;
        SetStyle(ControlStyles.UserPaint |
                 ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            HideAnimated();
        };
    }

    public void ShowToast(string message, bool isError = false, int durationMs = 2600)
    {
        _message = message ?? "";
        _isError = isError;
        var sz = TextRenderer.MeasureText(_message, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        Width = Math.Min(Theme.Scale(this, 420), sz.Width + Theme.Scale(this, 56));
        Height = Theme.Scale(this, 40);
        Visible = true;
        BringToFront();
        _hideTimer.Stop();
        _hideTimer.Interval = durationMs;
        _hideTimer.Start();

        Animator.Animate(this, _anim, 1f, 220, v =>
        {
            _anim = v;
            PositionInParent();
            if (!IsDisposed) Invalidate();
        }, Animator.EaseOutCubic);
    }

    private void HideAnimated()
    {
        Animator.Animate(this, _anim, 0f, 180, v =>
        {
            _anim = v;
            PositionInParent();
            if (!IsDisposed) Invalidate();
        }, Animator.EaseOutCubic, () => { if (!IsDisposed) Visible = false; });
    }

    public void PositionInParent()
    {
        if (Parent == null) return;
        int margin = Theme.Scale(this, 22);
        int baseY = Parent.ClientSize.Height - Height - margin;
        int offsetY = (int)Math.Round((1f - _anim) * Theme.Scale(this, 18));
        Left = Parent.ClientSize.Width - Width - margin;
        Top = baseY + offsetY;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Animator.Cancel(this);
            _hideTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        int alpha = (int)Math.Round(245 * _anim);
        if (alpha <= 5) return;
        Color bg = _isError ? Color.FromArgb(alpha, Theme.Red) : Color.FromArgb(alpha, Theme.ToastBg);
        Theme.FillRounded(g, ClientRectangle, Height / 2f, bg);

        float gs = Theme.ScaleF(this, 15f);
        var gr = new RectangleF(Theme.ScaleF(this, 14f), (Height - gs) / 2f, gs, gs);
        Theme.DrawGlyph(g, _isError ? GlyphKind.Info : GlyphKind.Check, gr, Color.FromArgb(alpha, Color.White), Theme.ScaleF(this, 1.8f));

        var tr = new Rectangle(Theme.Scale(this, 36), 0, Math.Max(1, Width - Theme.Scale(this, 46)), Height);
        TextRenderer.DrawText(g, _message, Font, tr, Color.FromArgb(alpha, Theme.ToastFg),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

/// <summary>Section caption label with clean uppercase/bold styling.</summary>
public sealed class SectionLabel : Label
{
    public SectionLabel(string text)
    {
        Text = text;
        Font = Theme.CaptionBold;
        ForeColor = Theme.TextSecondary;
        BackColor = Color.Transparent;
        AutoSize = false;
        TextAlign = ContentAlignment.MiddleLeft;
    }
}
