using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MKVSDCLauncher.Tabs;

// The themed controls: subclasses of the stock WinForms controls (same events, keys and accessibility), only the painting
// differs. Square steel edges like the game's select screen; the control in focus gets a bright frame like its cursor.

public enum BtnKind { Normal, Primary, Play }

public class FlatButton : Button
{
    bool hover, down;
    BtnKind kind;
    public BtnKind Kind { get => kind; set { kind = value; Invalidate(); } }
    /// <summary>--screenshot-all: paint as if the mouse were over it.</summary>
    internal bool PreviewHover { set { hover = value; Invalidate(); } }

    public FlatButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        BackColor = Theme.Surface;
        ForeColor = Theme.Ink;
        Cursor = Cursors.Hand;
        Font = Theme.Semi;
        UseMnemonic = false;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    bool Cues => Focused && (ShowFocusCues || Theme.ForceCues);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.PaintBehind(g, this);
        if (Kind == BtnKind.Play) { PaintPlay(g); return; }
        bool on = Enabled, main = Kind == BtnKind.Primary;
        var r = new Rectangle(0, 0, Width, Height);
        Color top, bottom, edge;
        if (!on) { top = bottom = Theme.Mix(Theme.Surface, Theme.Bg, 0.6f); edge = Theme.Mix(Theme.Line, Theme.Bg, 0.5f); }
        else if (main)
        {
            top = down ? Theme.PrimaryDown : hover ? Theme.PrimaryHot : Theme.Primary;
            bottom = down ? Theme.PrimaryDown : hover ? Theme.Primary : Theme.PrimaryDown;
            edge = hover ? Color.White : Theme.Steel;
        }
        else
        {
            top = down ? Theme.Surface : hover ? Theme.Mix(Theme.Surface2, Color.White, 0.08f) : Theme.Surface2;
            bottom = down ? Theme.Surface : hover ? Theme.Surface2 : Theme.Surface;
            edge = hover ? Theme.Steel : Theme.SteelDark;
        }
        using (var b = new LinearGradientBrush(new Rectangle(0, -1, Width, Height + 2), top, bottom, 90f)) g.FillRectangle(b, r);
        Theme.DrawFrame(g, r, edge);
        if (on && Cues) FocusFrame(g, r);
        TextRenderer.DrawText(g, Text, Font, r, !on ? Theme.Faint : main ? Color.White : ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    internal static void FocusFrame(Graphics g, Rectangle r)
    {
        int t = Math.Max(2, Theme.S(2));
        using var p = new Pen(Theme.Blue, t) { Alignment = PenAlignment.Inset };
        g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
        using var w = new Pen(Color.White);
        g.DrawRectangle(w, r.X + t, r.Y + t, r.Width - 1 - 2 * t, r.Height - 1 - 2 * t);
    }

    /// <summary>The big plate: red half against blue half, steel edge, the word between two diamonds when pointed at.</summary>
    void PaintPlay(Graphics g)
    {
        bool on = Enabled, hot = on && (hover || Cues);
        var r = new Rectangle(0, 0, Width, Height);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float mid = Width / 2f, lean = Height * 0.22f;
        float k = !on ? 0 : down ? 0.75f : hot ? 1.25f : 1f;
        Color Tone(int red, int green, int blue) => Color.FromArgb(Math.Min(255, (int)(red * k)), Math.Min(255, (int)(green * k)), Math.Min(255, (int)(blue * k)));
        Color r1 = on ? Tone(196, 28, 40) : Theme.Surface2, r2 = on ? Tone(92, 10, 20) : Theme.Surface;
        Color b1 = on ? Tone(44, 88, 222) : Theme.Surface2, b2 = on ? Tone(16, 36, 112) : Theme.Surface;
        using (var red = new LinearGradientBrush(new Rectangle(0, -1, Width, Height + 2), r1, r2, 90f)) g.FillRectangle(red, r);
        using (var blue = new LinearGradientBrush(new Rectangle(0, -1, Width, Height + 2), b1, b2, 90f))
            g.FillPolygon(blue, new[] { new PointF(mid + lean, -1), new PointF(Width + 1, -1), new PointF(Width + 1, Height + 1), new PointF(mid - lean, Height + 1) });
        // Dark pool behind the word, so white reads on both halves.
        using (var pool = new GraphicsPath())
        {
            pool.AddEllipse(mid - Height * 2.3f, -Height * 0.6f, Height * 4.6f, Height * 2.2f);
            using var pb = new PathGradientBrush(pool) { CenterColor = Color.FromArgb(on ? 150 : 60, 4, 6, 10), SurroundColors = new[] { Color.FromArgb(0, 4, 6, 10) } };
            g.FillPath(pb, pool);
        }
        if (on) using (var shine = new LinearGradientBrush(new Rectangle(0, -1, Width, Height / 2 + 2), Color.FromArgb(46, 255, 255, 255), Color.FromArgb(6, 255, 255, 255), 90f))
            g.FillRectangle(shine, 0, 0, Width, Height / 2);
        g.SmoothingMode = SmoothingMode.None;
        Theme.DrawFrame(g, r, !on ? Theme.Line : hot ? Color.White : Theme.Steel, Math.Max(1, Theme.S(2)));
        if (on && Cues) FocusFrame(g, r);
        string t = Text.ToUpperInvariant();
        float em = Height * 0.66f, w = Theme.DisplayWidth(t, em);
        if (on)
        {
            using var p = Theme.DisplayPath(t, mid - w / 2, Height / 2f, em);
            Theme.DrawSteelType(g, p, em, Color.FromArgb(220, 5, 7, 11));
        }
        else Theme.DrawDisplay(g, t, mid - w / 2, Height / 2f, em, Theme.Faint);
        if (hot)
        {
            float dw = Height * 0.52f, dh = Height * 0.24f, gap = Height * 0.62f;
            Theme.DrawDiamond(g, mid - w / 2 - gap, Height / 2f, dw, dh);
            Theme.DrawDiamond(g, mid + w / 2 + gap, Height / 2f, dw, dh);
        }
    }
}

/// <summary>A quiet text button (sidebar footer).</summary>
sealed class LinkButton : Button, Theme.IOnBackdrop
{
    bool hover;
    public LinkButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
        Font = Theme.Font(9f);
    }
    public override Size GetPreferredSize(Size p) => TextRenderer.MeasureText(Text, Font) + new Size(Theme.S(6), Theme.S(8));
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.PaintBehind(e.Graphics, this);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, hover || Focused ? Color.White : Theme.Menu,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && (ShowFocusCues || Theme.ForceCues)) using (var p = new Pen(Theme.Blue)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>Check box: a square steel tile, blue with a white tick when on.</summary>
public class DarkCheck : CheckBox
{
    bool hover;
    static int Box => Theme.S(20);
    static int Gap => Theme.S(10);

    public DarkCheck()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        Padding = Padding.Empty;
        AutoSize = false;
        UseMnemonic = false;
        Font = Theme.Semi;
        ForeColor = Theme.Ink;
    }

    public override Size GetPreferredSize(Size proposed)
    {
        var t = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        return new Size(Theme.S(4) + Box + Gap + t.Width + Theme.S(6), Math.Max(Box, t.Height) + Theme.S(10));
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }

    internal static void DrawBox(Graphics g, Rectangle b, bool on, bool enabled, bool hover)
    {
        g.SmoothingMode = SmoothingMode.None;
        Color a = !enabled ? Theme.Surface : on ? (hover ? Theme.PrimaryHot : Theme.Primary) : hover ? Theme.Surface2 : Theme.Side;
        using (var br = new SolidBrush(a)) g.FillRectangle(br, b);
        using (var p = new Pen(!enabled ? Theme.Line : hover ? Color.White : on ? Theme.Steel : Theme.SteelDark)) g.DrawRectangle(p, b.X, b.Y, b.Width - 1, b.Height - 1);
        if (!on) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(enabled ? Color.White : Theme.Faint, Math.Max(1.6f, b.Width * 0.12f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[]
        {
            new PointF(b.X + b.Width * 0.24f, b.Y + b.Height * 0.52f),
            new PointF(b.X + b.Width * 0.42f, b.Y + b.Height * 0.70f),
            new PointF(b.X + b.Width * 0.77f, b.Y + b.Height * 0.30f),
        });
        g.SmoothingMode = SmoothingMode.None;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.PaintBehind(g, this);
        var box = new Rectangle(Theme.S(3), (Height - Box) / 2, Box, Box);
        DrawBox(g, box, Checked, Enabled, hover);
        if (Focused && (ShowFocusCues || Theme.ForceCues))
            using (var p = new Pen(Theme.Blue, Math.Max(2, Theme.S(2)))) g.DrawRectangle(p, Rectangle.Inflate(box, Theme.S(2), Theme.S(2)));
        var tr = new Rectangle(box.Right + Gap, 0, Width - box.Right - Gap, Height);
        TextRenderer.DrawText(g, Text, Font, tr, Enabled ? ForeColor : Theme.Faint,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Drop-down list: the closed box is painted here; the open list is owner-drawn.</summary>
public class DarkCombo : ComboBox
{
    bool hover;

    public DarkCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = Theme.Surface;
        ForeColor = Theme.Ink;
        Font = Theme.Body;
        ItemHeight = Theme.S(28);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnDropDownClosed(EventArgs e) { Invalidate(); base.OnDropDownClosed(e); }
    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    /// <summary>Scrolling the page with the wheel must not change the setting that happens to have the focus.</summary>
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (DroppedDown) { base.OnMouseWheel(e); return; }
        if (e is HandledMouseEventArgs h) h.Handled = true;
        for (var p = Parent; p != null; p = p.Parent) if (p is Stack s) { s.ScrollBy(-e.Delta); break; }
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var b = new SolidBrush(sel ? Theme.Primary : Theme.Surface)) e.Graphics.FillRectangle(b, e.Bounds);
        var r = new Rectangle(e.Bounds.X + Theme.S(10), e.Bounds.Y, e.Bounds.Width - Theme.S(12), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, r, sel ? Color.White : Theme.Ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PAINTSTRUCT { public IntPtr hdc; public int fErase; public int l, t, r, b; public int fRestore, fIncUpdate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved; }
    [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);
    [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);

    protected override void WndProc(ref Message m)
    {
        const int WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014;
        if (m.Msg == WM_ERASEBKGND) { m.Result = 1; return; }
        if (m.Msg == WM_PAINT && m.WParam == IntPtr.Zero)
        {
            var hdc = BeginPaint(Handle, out var ps);
            try
            {
                using var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
                using (var g = Graphics.FromImage(bmp)) PaintBox(g);
                using var screen = Graphics.FromHdc(hdc);
                screen.DrawImageUnscaled(bmp, 0, 0);
            }
            finally { EndPaint(Handle, ref ps); }
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    void PaintBox(Graphics g)
    {
        var r = new Rectangle(0, 0, Width, Height);
        bool lit = hover || DroppedDown;
        using (var b = new LinearGradientBrush(new Rectangle(0, -1, Width, Height + 2),
            !Enabled ? Theme.Bg : lit ? Theme.Mix(Theme.Surface2, Color.White, 0.08f) : Theme.Surface2, !Enabled ? Theme.Bg : lit ? Theme.Surface2 : Theme.Surface, 90f)) g.FillRectangle(b, r);
        Theme.DrawFrame(g, r, !Enabled ? Theme.Line : lit ? Theme.Steel : Theme.SteelDark);
        if (Focused) FlatButton.FocusFrame(g, r);
        int arrowW = Theme.S(34);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(Theme.S(10), 0, Width - arrowW - Theme.S(10), Height), Enabled ? ForeColor : Theme.Faint,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float cx = Width - arrowW / 2f, cy = Height / 2f, a = Theme.S(5);
        using var tri = new SolidBrush(!Enabled ? Theme.Faint : lit ? Color.White : Theme.Steel);
        g.FillPolygon(tri, new[] { new PointF(cx - a, cy - a * 0.5f), new PointF(cx + a, cy - a * 0.5f), new PointF(cx, cy + a * 0.6f) });
    }
}

/// <summary>Progress bar in a steel edge, red turning to blue; Marquee style moves a lit part along it.</summary>
public class AccentBar : ProgressBar
{
    readonly System.Windows.Forms.Timer anim = new() { Interval = 30 };
    float phase;

    public AccentBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        anim.Tick += (_, _) => { phase = (phase + 0.012f) % 1f; Invalidate(); };
    }

    /// <summary>Set false while there is no percentage to show.</summary>
    public bool Known
    {
        get => Style != ProgressBarStyle.Marquee;
        set { Style = value ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee; Run(); }
    }

    void Run() { anim.Enabled = IsHandleCreated && Visible && !Known; Invalidate(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Run(); }
    protected override void OnHandleDestroyed(EventArgs e) { anim.Enabled = false; base.OnHandleDestroyed(e); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); Run(); }
    protected override void Dispose(bool disposing) { if (disposing) anim.Dispose(); base.Dispose(disposing); }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        // PBM_SETPOS, PBM_DELTAPOS, PBM_SETSTEP/STEPIT, PBM_SETRANGE32: the value changed, repaint.
        if (m.Msg is 0x0402 or 0x0403 or 0x0405 or 0x0406) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var b = new SolidBrush(Theme.Side)) g.FillRectangle(b, ClientRectangle);
        var t = Rectangle.Inflate(ClientRectangle, -2, -2);
        if (t.Width > 0 && t.Height > 0)
        {
            RectangleF fill;
            if (!Known)
            {
                float seg = t.Width * 0.28f;
                fill = RectangleF.Intersect(new RectangleF(t.X - seg + (t.Width + seg) * phase, t.Y, seg, t.Height), t);
            }
            else fill = new RectangleF(t.X, t.Y, t.Width * (Maximum > Minimum ? (Value - Minimum) / (float)(Maximum - Minimum) : 0), t.Height);
            if (fill.Width >= 1)
            {
                using (var fb = new LinearGradientBrush(new RectangleF(t.X - 1, t.Y, t.Width + 2, t.Height), Theme.Red, Theme.Blue, 0f)) g.FillRectangle(fb, fill);
                using var shine = new SolidBrush(Color.FromArgb(44, 255, 255, 255));
                g.FillRectangle(shine, fill.X, fill.Y, fill.Width, fill.Height * 0.45f);
            }
        }
        Theme.DrawFrame(g, ClientRectangle, Theme.SteelDark);
    }
}
