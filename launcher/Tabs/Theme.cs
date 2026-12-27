using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace MKVSDCLauncher.Tabs;

/// <summary>
/// The launcher's look, after the game's own menus: dark slate and smoke, steel edges, tall narrow capitals, pale blue
/// entries with the chosen one in white, red on the left against blue on the right. Everything is drawn here at run time;
/// nothing comes from the game. Colours, fonts, DPI scale, the backdrop, and the Win32 bits (dark title bar and scrollbars).
/// Every pixel size goes through <see cref="S"/>; fonts through <see cref="Font"/>. Body text colours meet WCAG AA (4.5:1)
/// on <see cref="Bg"/> and <see cref="Surface"/>.
/// </summary>
static class Theme
{
    static Color C(string hex) => ColorTranslator.FromHtml(hex);

    public static readonly Color
        Bg = C("#10151B"),          // page panels, dialogs
        Side = C("#080A0D"),        // title bar, footers
        Surface = C("#1A212A"),     // buttons, lists, inputs
        Surface2 = C("#28323E"),    // hover, chosen row
        Line = C("#46525F"),        // quiet borders
        Steel = C("#C3CAD0"),       // bright edges
        SteelDark = C("#69747E"),
        Ink = C("#F2F4F6"),         // body text
        Muted = C("#B0BAC5"),       // secondary text
        Faint = C("#74808B"),       // disabled text only
        Menu = C("#A3B5FF"),        // entries that can be chosen, headings
        Blue = C("#3E6BFF"),        // focus and hover edges
        Primary = C("#2650C9"),     // main button (white text 6.7:1)
        PrimaryHot = C("#3462E6"),
        PrimaryDown = C("#19388F"),
        Red = C("#C3202B"),
        RedDark = C("#6E1018"),
        Error = C("#FF8A80"),       // error text
        Gold = C("#E0AE4A");        // warnings, questions

    /// <summary>System DPI (the launcher is SystemAware).</summary>
    public static float Dpi { get; private set; } = 96;
    /// <summary>--screenshot-all: target DPI / real DPI, so 100%, 150% and 200% shots come out of one PC. 1 otherwise.</summary>
    public static float Sim { get; private set; } = 1;
    /// <summary>--screenshot-all: draw focus marks although no key was pressed.</summary>
    public static bool ForceCues { get; set; }
    public static float Scale => Dpi / 96f * Sim;
    public static int S(float px) => (int)Math.Round(px * Scale);

    /// <param name="simPercent">Only for --screenshot-all: render as if Windows display scale were this.</param>
    public static void Init(int? simPercent = null)
    {
        try { using var g = Graphics.FromHwnd(IntPtr.Zero); Dpi = g.DpiX; } catch { Dpi = 96; }
        if (simPercent is int p and > 0) Sim = p * 96f / 100f / Dpi;
    }

    // ---------------------------------------------------------------- body fonts (Windows' own)

    static readonly HashSet<string> Families = FontFamily.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    static string Pick(params string[] names) => names.FirstOrDefault(Families.Contains) ?? "Segoe UI";

    static readonly string TextFamily = Pick("Segoe UI Variable Text", "Segoe UI");
    static readonly string SemiFamily = Pick("Segoe UI Variable Text Semibold", "Segoe UI Semibold");
    static readonly string IconFamily = Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");

    static readonly Dictionary<(string, float), Font> fonts = new();
    static Font Get(string fam, float pt)
    {
        if (!fonts.TryGetValue((fam, pt), out var f)) fonts[(fam, pt)] = f = new Font(fam, pt * Sim);
        return f;
    }

    /// <summary>Body text (point size before the screenshot simulation).</summary>
    public static Font Font(float pt = 10f, bool semibold = false) => Get(semibold ? SemiFamily : TextFamily, pt);
    public static Font Body => Font();
    public static Font Semi => Font(10f, true);
    public static Font Icon(float pt) => Get(IconFamily, pt);

    // ---------------------------------------------------------------- display type (Fonts/Amarante, SIL OFL)

    /// <summary>Amarante set narrower than drawn, close to the proportions of the game's menu letters.</summary>
    const float Narrow = 0.84f;
    static readonly PrivateFontCollection embedded = new();
    static readonly FontFamily DisplayFamily = LoadDisplay();
    static readonly (float Top, float Height) Caps = MeasureCaps();

    static FontFamily LoadDisplay()
    {
        try
        {
            using var s = typeof(Theme).Assembly.GetManifestResourceStream("Amarante.ttf")!;
            var b = new byte[s.Length];
            s.ReadExactly(b);
            var mem = Marshal.AllocCoTaskMem(b.Length);   // GDI+ reads from it for as long as the program runs
            Marshal.Copy(b, 0, mem, b.Length);
            embedded.AddMemoryFont(mem, b.Length);
            return embedded.Families[0];
        }
        catch { return new FontFamily(SemiFamily); }
    }

    static GraphicsPath RawPath(string t, float em)
    {
        var p = new GraphicsPath();
        using var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
        if (t.Length > 0) p.AddString(t, DisplayFamily, (int)(DisplayFamily.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold), em, PointF.Empty, sf);
        return p;
    }

    static (float, float) MeasureCaps()
    {
        using var p = RawPath("H", 100);
        var b = p.GetBounds();
        return (b.Y / 100, b.Height / 100);
    }

    /// <summary>Height of a capital letter at this size.</summary>
    public static float CapHeight(float em) => Caps.Height * em;

    /// <summary>Outline of a line of display type; x = left edge of the letters, midY = middle of the capitals.</summary>
    public static GraphicsPath DisplayPath(string t, float x, float midY, float em)
    {
        var p = RawPath(t, em);
        var b = p.GetBounds();
        using var m = new Matrix();
        m.Translate(x, midY - (Caps.Top + Caps.Height / 2) * em);
        m.Scale(Narrow, 1);
        m.Translate(-b.X, 0);
        p.Transform(m);
        return p;
    }

    public static float DisplayWidth(string t, float em)
    {
        using var p = RawPath(t, em);
        return p.GetBounds().Width * Narrow;
    }

    /// <summary>The largest size up to em at which the text is no wider than maxW.</summary>
    public static float FitDisplay(string t, float em, float maxW)
    {
        float w = DisplayWidth(t, em);
        return w > maxW && w > 0 ? em * maxW / w : em;
    }

    public static void DrawDisplay(Graphics g, string t, float x, float midY, float em, Color col, bool shadow = true)
    {
        using var p = DisplayPath(t, x, midY, em);
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (shadow) Offset(g, p, Color.FromArgb(170, 0, 0, 0), Math.Max(1, em * 0.045f));
        using (var b = new SolidBrush(col)) g.FillPath(b, p);
        g.SmoothingMode = old;
    }

    /// <summary>Letters like cast metal: light on top, darker below, with a thin rim.</summary>
    public static void DrawSteelType(Graphics g, GraphicsPath p, float em, Color rim)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Offset(g, p, Color.FromArgb(190, 0, 0, 0), em * 0.05f);
        using (var pen = new Pen(rim, Math.Max(1.2f, em * 0.055f)) { LineJoin = LineJoin.Round }) g.DrawPath(pen, p);
        var b = p.GetBounds();
        using (var br = SteelBrush(b)) g.FillPath(br, p);
        g.SmoothingMode = old;
    }

    static void Offset(Graphics g, GraphicsPath p, Color c, float d)
    {
        g.TranslateTransform(d, d);
        using (var b = new SolidBrush(c)) g.FillPath(b, p);
        g.TranslateTransform(-d, -d);
    }

    // ---------------------------------------------------------------- shapes

    public static LinearGradientBrush SteelBrush(RectangleF r, float angle = 90f)
    {
        r = RectangleF.Inflate(r, 1, 1);
        var b = new LinearGradientBrush(r, Color.White, SteelDark, angle);
        b.InterpolationColors = new ColorBlend
        {
            Colors = new[] { C("#FFFFFF"), C("#D7DCE0"), C("#98A2AB"), C("#C9D0D5"), C("#7D8790") },
            Positions = new[] { 0f, 0.42f, 0.55f, 0.72f, 1f },
        };
        return b;
    }

    /// <summary>The pointer of the menu: a flat steel diamond with a light upper and a dark lower half.</summary>
    public static void DrawDiamond(Graphics g, float cx, float cy, float w, float h)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PointF l = new(cx - w / 2, cy), r = new(cx + w / 2, cy), t = new(cx, cy - h / 2), b = new(cx, cy + h / 2), m = new(cx, cy);
        using (var sh = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillPolygon(sh, new[] { l, new PointF(cx, cy - h / 2), r, new PointF(cx, cy + h * 0.68f) });
        void Facet(Color c, params PointF[] p) { using var br = new SolidBrush(c); g.FillPolygon(br, p); }
        using (var whole = new SolidBrush(C("#D5DADE"))) g.FillPolygon(whole, new[] { l, t, r, b });
        Facet(C("#FFFFFF"), l, t, m);
        Facet(C("#E3E7EA"), t, r, m);
        Facet(C("#A2ABB3"), l, m, b);
        Facet(C("#7C868F"), m, r, b);
        g.SmoothingMode = old;
    }

    /// <summary>A steel ring around a red and a blue half with VS across: the launcher's own mark (also its icon).</summary>
    public static void DrawMark(Graphics g, RectangleF r)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float ring = Math.Max(1.5f, r.Width * 0.085f);
        using (var sb = SteelBrush(r, 60f)) g.FillEllipse(sb, r);
        using (var edge = new Pen(Color.FromArgb(200, 0, 0, 0), Math.Max(1, r.Width * 0.012f))) g.DrawEllipse(edge, r);
        var inner = RectangleF.Inflate(r, -ring, -ring);
        using (var disc = new GraphicsPath())
        {
            disc.AddEllipse(inner);
            var state = g.Save();
            g.SetClip(disc, CombineMode.Intersect);
            using (var red = new LinearGradientBrush(RectangleF.Inflate(inner, 1, 1), C("#E8303A"), C("#5E0A12"), 90f)) g.FillRectangle(red, inner);
            float mid = inner.X + inner.Width / 2, lean = inner.Width * 0.16f;
            var half = new[] { new PointF(mid + lean, inner.Y - 1), new PointF(inner.Right + 1, inner.Y - 1), new PointF(inner.Right + 1, inner.Bottom + 1), new PointF(mid - lean, inner.Bottom + 1) };
            using (var blue = new LinearGradientBrush(RectangleF.Inflate(inner, 1, 1), C("#4A78FF"), C("#0D1F63"), 90f)) g.FillPolygon(blue, half);
            using (var seam = new Pen(Color.FromArgb(210, 255, 255, 255), Math.Max(1, r.Width * 0.018f))) g.DrawLine(seam, half[0], half[3]);
            g.Restore(state);
            using var dark = new Pen(Color.FromArgb(180, 0, 0, 0), Math.Max(1, r.Width * 0.02f));
            g.DrawEllipse(dark, inner);
        }
        float em = r.Width * 0.60f, w = DisplayWidth("VS", em);
        using (var p = DisplayPath("VS", r.X + (r.Width - w) / 2, r.Y + r.Height / 2, em))
            DrawSteelType(g, p, em * 1.2f, Color.FromArgb(235, 8, 10, 13));
        g.SmoothingMode = old;
    }

    /// <summary>A steel edge around a rectangle (light above, dark below) with a dark line outside it.</summary>
    public static void DrawFrame(Graphics g, Rectangle r, Color? edge = null, int thick = 1)
    {
        using (var o = new Pen(Color.FromArgb(200, 0, 0, 0))) g.DrawRectangle(o, r.X, r.Y, r.Width - 1, r.Height - 1);
        for (int i = 1; i <= thick; i++)
        {
            Color a = edge ?? SteelDark, b = edge ?? Line;
            using var pa = new Pen(a); using var pb = new Pen(b);
            int x0 = r.X + i, y0 = r.Y + i, x1 = r.Right - 1 - i, y1 = r.Bottom - 1 - i;
            g.DrawLine(pb, x0, y0, x0, y1); g.DrawLine(pb, x0, y1, x1, y1); g.DrawLine(pb, x1, y0, x1, y1);
            g.DrawLine(pa, x0, y0, x1, y0);
        }
    }

    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    // ---------------------------------------------------------------- backdrop

    /// <summary>Marks a control whose background is the window's backdrop.</summary>
    public interface IOnBackdrop { }

    static Bitmap? smoke, drop;

    /// <summary>Drifting smoke over dark slate, lit red from the left and blue from the right. Made once, small, then stretched.</summary>
    static Bitmap Smoke()
    {
        const int W = 400, H = 260;
        var rnd = new Random(1031);
        var grid = new float[64, 64];
        for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++) grid[x, y] = (float)rnd.NextDouble();
        float Noise(float x, float y)
        {
            int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
            float fx = x - xi, fy = y - yi;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            float G(int a, int b) => grid[a & 63, b & 63];
            float u = G(xi, yi) + (G(xi + 1, yi) - G(xi, yi)) * fx, v = G(xi, yi + 1) + (G(xi + 1, yi + 1) - G(xi, yi + 1)) * fx;
            return u + (v - u) * fy;
        }
        float Cloud(float x, float y)
        {
            float s = 0, a = 0.5f;
            for (int o = 0; o < 5; o++) { s += Noise(x, y) * a; x = x * 2.03f + 7.1f; y = y * 2.03f + 3.7f; a *= 0.5f; }
            return s;
        }
        var px = new int[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                float u = x / (float)W, v = y / (float)H;
                float n = Cloud(u * 4.2f + Cloud(u * 3, v * 2.4f) * 1.6f, v * 3f);
                float s = Math.Clamp((n - 0.34f) * 2.3f, 0, 1);
                float red = MathF.Exp(-((u - 0.02f) * (u - 0.02f) * 5f + (v - 0.95f) * (v - 0.95f) * 3f)) * (0.25f + s);
                float blue = MathF.Exp(-((u - 1f) * (u - 1f) * 4.5f + (v - 0.25f) * (v - 0.25f) * 2.2f)) * (0.25f + s);
                float edge = 1 - 0.45f * MathF.Pow(Math.Abs(v - 0.45f) * 2, 2);
                float R = (9 + 34 * s) * edge + 74 * red + 6 * blue, G = (12 + 42 * s) * edge + 8 * red + 22 * blue, B = (16 + 54 * s) * edge + 12 * red + 92 * blue;
                float grain = ((float)rnd.NextDouble() - 0.5f) * 3;   // hides banding
                int c8(float f) => (int)Math.Clamp(f + grain, 0, 255);
                px[y * W + x] = 255 << 24 | c8(R) << 16 | c8(G) << 8 | c8(B);
            }
        var bmp = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
        var d = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        Marshal.Copy(px, 0, d.Scan0, px.Length);
        bmp.UnlockBits(d);
        return bmp;
    }

    /// <summary>Paints the part of the window's backdrop that lies behind this control.</summary>
    public static void PaintBackdrop(Graphics g, Control c)
    {
        var form = c.FindForm();
        if (form == null || form.ClientSize.Width < 1 || form.ClientSize.Height < 1) { g.Clear(Bg); return; }
        if (drop == null || drop.Size != form.ClientSize)
        {
            drop?.Dispose();
            smoke ??= Smoke();
            drop = new Bitmap(form.ClientSize.Width, form.ClientSize.Height, PixelFormat.Format32bppPArgb);
            using var dg = Graphics.FromImage(drop);
            dg.InterpolationMode = InterpolationMode.HighQualityBilinear;
            dg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var ia = new ImageAttributes();
            ia.SetWrapMode(WrapMode.TileFlipXY);
            dg.DrawImage(smoke, new Rectangle(Point.Empty, drop.Size), 0, 0, smoke.Width, smoke.Height, GraphicsUnit.Pixel, ia);
        }
        int ox = 0, oy = 0;
        for (Control? k = c; k != null && k != form; k = k.Parent) { ox += k.Left; oy += k.Top; }
        var r = Rectangle.Intersect(Rectangle.Ceiling(g.ClipBounds), new Rectangle(Point.Empty, c.Size));
        if (r.Width < 1 || r.Height < 1) return;
        g.DrawImage(drop, r, new Rectangle(r.X + ox, r.Y + oy, r.Width, r.Height), GraphicsUnit.Pixel);
    }

    /// <summary>What is behind a control: the backdrop, or its parent's plain colour.</summary>
    public static void PaintBehind(Graphics g, Control c)
    {
        if (c is IOnBackdrop || c.Parent is IOnBackdrop) PaintBackdrop(g, c);
        else g.Clear(c.Parent?.BackColor ?? Bg);
    }

    // ---------------------------------------------------------------- Win32

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);

    static int Ref(Color c) => c.R | (c.G << 8) | (c.B << 16);

    /// <summary>Dark title bar (Windows 10 2004+), and on Windows 11 a black caption, light caption text and a steel border.</summary>
    public static void DarkWindow(Form f)
    {
        f.BackColor = Bg;
        f.ForeColor = Ink;
        f.Font = Body;
        void Apply()
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(f.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4);
                int cap = Ref(Side), txt = Ref(Ink), border = Ref(SteelDark);
                DwmSetWindowAttribute(f.Handle, 35, ref cap, 4);
                DwmSetWindowAttribute(f.Handle, 36, ref txt, 4);
                DwmSetWindowAttribute(f.Handle, 34, ref border, 4);
            }
            catch { /* older Windows: default title bar */ }
        }
        if (f.IsHandleCreated) Apply(); else f.HandleCreated += (_, _) => Apply();
    }

    /// <summary>Dark scrollbars on a control and on every scrollable child added now or later.</summary>
    public static void DarkScroll(Control root)
    {
        void One(Control c)
        {
            if (c is ScrollableControl or ListBox or ComboBox or TextBoxBase)
            {
                string cls = c is ComboBox ? "DarkMode_CFD" : "DarkMode_Explorer";
                if (c.IsHandleCreated) SetWindowTheme(c.Handle, cls, null);
                else c.HandleCreated += (_, _) => SetWindowTheme(c.Handle, cls, null);
            }
            foreach (Control k in c.Controls) One(k);
            c.ControlAdded += (_, e) => { if (e.Control != null) One(e.Control); };
        }
        One(root);
    }
}
