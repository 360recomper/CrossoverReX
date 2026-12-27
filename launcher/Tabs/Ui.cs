namespace MKVSDCLauncher.Tabs;

static class Ui
{
    /// <summary>Button with a minimum width; grows to fit its text.</summary>
    public static FlatButton Btn(string text, Action click, int w = 90)
    {
        var b = new FlatButton { Text = text };
        b.Size = new Size(Math.Max(Theme.S(w), TextRenderer.MeasureText(text, b.Font).Width + Theme.S(28)), Theme.S(36));
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Marks a button as the page's main action (blue).</summary>
    public static FlatButton Primary(FlatButton b) { b.Kind = BtnKind.Primary; return b; }

    public static TextBlock Text(string t, bool strong = false) => new()
    {
        Text = t, Font = strong ? Theme.Semi : Theme.Body, ForeColor = strong ? Theme.Ink : Theme.Muted, Margin = new Padding(0, 0, 0, Theme.S(8)),
    };

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }
}

/// <summary>Text that wraps to the width it is given and says how high it then is.</summary>
public class TextBlock : Control
{
    const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;
    /// <summary>Middle of the control instead of its top (single lines beside a button).</summary>
    public bool Middle { get; set; }

    public TextBlock()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.StaticText;
        TabStop = false;
    }

    public override Size GetPreferredSize(Size p) =>
        Text.Length == 0 ? Size.Empty : TextRenderer.MeasureText(Text, Font, new Size(p.Width > 0 ? p.Width : int.MaxValue, int.MaxValue), Flags);

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); Parent?.PerformLayout(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.PaintBehind(e.Graphics, this);
        var r = ClientRectangle;
        if (Middle) { int h = GetPreferredSize(Size).Height; r.Y = Math.Max(0, (Height - h) / 2); }
        TextRenderer.DrawText(e.Graphics, Text, Font, r, Enabled ? ForeColor : Theme.Faint, Flags | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Section heading: narrow capitals and a steel line that runs out to the right.</summary>
sealed class Heading : Control
{
    readonly float em = Theme.S(22);
    public Heading(string t)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Text = t;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        Margin = new Padding(0, Theme.S(14), 0, Theme.S(8));
    }
    /// <summary>A pack's name: larger, white, no line.</summary>
    public bool Big { get; init; }
    float Em => Big ? em * 1.35f : em;
    public override Size GetPreferredSize(Size p) => new(p.Width, (int)(Em * 1.15f));
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.PaintBehind(g, this);
        string t = Text.ToUpperInvariant();
        float s = Theme.FitDisplay(t, Em, Width - 2);
        Theme.DrawDisplay(g, t, 1, Height / 2f, s, Big ? Theme.Ink : Theme.Menu);
        int x = (int)Theme.DisplayWidth(t, s) + Theme.S(14), w = Width - x;
        if (Big || w < 8) return;
        using var b = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(x - 1, 0, w + 2, 2), Theme.SteelDark, Theme.Bg, 0f);
        g.FillRectangle(b, x, Height / 2, w, Math.Max(1, Theme.S(1)));
    }
}

/// <summary>A column that scrolls: children below each other, as wide as the column; buttons and check boxes keep their size.</summary>
public class Stack : Panel
{
    bool busy;

    public Stack()
    {
        DoubleBuffered = true;
        AutoScroll = true;
        BackColor = Theme.Bg;
        Padding = new Padding(Theme.S(22), Theme.S(16), Theme.S(22), Theme.S(18));
    }

    /// <summary>Lines longer than this are hard to read.</summary>
    public int MaxLine { get; set; } = Theme.S(720);

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) PerformLayout(); }

    public void ScrollBy(int dy) => AutoScrollPosition = new Point(0, Math.Max(0, -AutoScrollPosition.Y + dy));

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (busy) return;
        busy = true;
        try
        {
            // The scrollbar takes width, which can make text higher: go again when it comes or goes.
            for (int pass = 0; pass < 3; pass++)
            {
                int before = ClientSize.Width, w = Math.Max(Theme.S(60), Math.Min(MaxLine, before - Padding.Horizontal)), y = Padding.Top;
                foreach (Control c in Controls)
                {
                    if (!c.Visible) continue;
                    var size = c.GetPreferredSize(new Size(w - c.Margin.Horizontal, 0));
                    int cw = c is FlatButton ? c.Width : c is DarkCheck ? Math.Min(size.Width, w) : w - c.Margin.Horizontal, ch = c is FlatButton ? c.Height : size.Height;
                    if (ch == 0) { c.SetBounds(Padding.Left, y + AutoScrollPosition.Y, cw, 0); continue; }
                    y += c.Margin.Top;
                    c.SetBounds(Padding.Left + c.Margin.Left, y + AutoScrollPosition.Y, cw, ch);
                    y += ch + c.Margin.Bottom;
                }
                AutoScrollMinSize = new Size(0, y + Padding.Bottom);
                base.OnLayout(e);
                if (ClientSize.Width == before) break;
            }
        }
        finally { busy = false; }
    }
}

public enum Note { Info, Good, Bad }

/// <summary>The strip at the bottom of a page: what just happened, and for long work a progress bar and Cancel. Hidden when empty.</summary>
sealed class StatusStripe : Panel
{
    readonly TextBlock text = new() { Font = Theme.Semi, Middle = true };
    readonly TextBlock detail = new() { ForeColor = Theme.Muted };
    readonly AccentBar bar = new() { Maximum = 1000, Visible = false };
    readonly FlatButton cancel;
    Note note;

    public event Action? Cancelled;

    public StatusStripe()
    {
        DoubleBuffered = true;
        Dock = DockStyle.Bottom;
        BackColor = Theme.Side;
        Visible = false;
        cancel = Ui.Btn("Cancel", () => Cancelled?.Invoke());
        cancel.Visible = false;
        Controls.AddRange(new Control[] { text, bar, detail, cancel });
    }

    public string Message => text.Text;

    public void Show(string message, Note kind = Note.Info)
    {
        note = kind;
        bar.Visible = cancel.Visible = false;
        detail.Text = "";
        text.ForeColor = kind == Note.Bad ? Theme.Error : Theme.Ink;
        text.Text = message;
        Visible = message.Length > 0;
        Fit();
        Invalidate();
    }

    /// <param name="part">0 to 1, or less than 0 when there is no percentage.</param>
    public void Progress(string message, string what, double part, bool canCancel)
    {
        note = Note.Info;
        text.ForeColor = Theme.Ink;
        text.Text = part >= 0 ? $"{message}  {part * 100:0}%" : message;
        detail.Text = what;
        bar.Known = part >= 0;
        if (part >= 0) bar.Value = (int)Math.Clamp(part * 1000, 0, 1000);
        bar.Visible = Visible = true;
        cancel.Visible = canCancel;
        Fit();
        Invalidate();
    }

    void Fit()
    {
        if (!Visible || Parent == null || Width < 1) return;
        int pad = Theme.S(14), h = text.GetPreferredSize(new Size(TextWidth, 0)).Height + pad * 2;
        if (bar.Visible) h += Theme.S(8) + Theme.S(16) + Theme.S(6) + Theme.S(18);
        Height = Math.Clamp(h, Theme.S(48), Math.Max(Theme.S(48), Parent.Height / 2));
        PerformLayout();
    }

    int TextX => Theme.S(48);
    int TextWidth => Math.Max(Theme.S(60), Width - TextX - Theme.S(18) - (cancel.Visible ? cancel.Width + Theme.S(16) : 0));

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Fit(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); Fit(); }
    protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); if (Parent != null) Parent.SizeChanged += (_, _) => Fit(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        int pad = Theme.S(14), x = TextX, w = TextWidth;
        if (!bar.Visible) { text.SetBounds(x, Theme.S(6), w, Math.Max(0, Height - Theme.S(12))); return; }
        int th = text.GetPreferredSize(new Size(w, 0)).Height, y = pad;
        text.SetBounds(x, y, w, th); y += th + Theme.S(8);
        bar.SetBounds(x, y, w, Theme.S(16)); y += Theme.S(16) + Theme.S(6);
        detail.SetBounds(x, y, w, Theme.S(20));
        cancel.Location = new Point(Width - Theme.S(18) - cancel.Width, (Height - cancel.Height) / 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        using (var p = new Pen(note == Note.Bad ? Theme.Red : Theme.SteelDark)) g.DrawLine(p, 0, 0, Width, 0);
        float cy = bar.Visible ? Theme.S(14) + Theme.S(9) : Height / 2f;
        Theme.DrawDiamond(g, Theme.S(25), cy, Theme.S(26), Theme.S(12));
    }
}
