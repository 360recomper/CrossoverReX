using System.Drawing.Drawing2D;

namespace MKVSDCLauncher.Tabs;

// The window's frame: the menu on the left (a steel bracket with a diamond that slides to the chosen page, like the game's
// main menu), the page panels, and the message box.

/// <summary>Menu + page area. SelectedIndex / SelectedIndexChanged work like a TabControl's.</summary>
public sealed class NavHost : Panel, Theme.IOnBackdrop
{
    const int SideW = 224;
    readonly SidePanel side;
    readonly List<Control> pages = new();
    int sel = -1;

    public event EventHandler? SelectedIndexChanged;

    public NavHost()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Dock = DockStyle.Fill;
        side = new SidePanel(this);
        Controls.Add(side);
    }

    public int Count => pages.Count;

    public int SelectedIndex
    {
        get => sel;
        set
        {
            if (value < 0 || value >= pages.Count || value == sel) return;
            SuspendLayout();
            sel = value;
            pages[value].Visible = true;
            pages[value].BringToFront();
            for (int i = 0; i < pages.Count; i++) if (i != value) pages[i].Visible = false;
            ResumeLayout();
            side.Choose(value);
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <param name="framed">Title above and a steel edge around the view (the Play page paints itself on the backdrop).</param>
    public void Add(string title, Control view, bool framed)
    {
        Control page = framed ? new Page(title, view) : view;
        page.Visible = false;
        pages.Add(page);
        Controls.Add(page);
        side.Add(title);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        int w = Theme.S(SideW);
        side.SetBounds(0, 0, w, Height);
        foreach (var p in pages) p.SetBounds(w, 0, Math.Max(0, Width - w), Height);
    }

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackdrop(e.Graphics, this);

    public void Next(int step)
    {
        if (pages.Count > 0) SelectedIndex = ((sel < 0 ? 0 : sel) + step + pages.Count) % pages.Count;
    }

    /// <summary>--screenshot-all: the menu entry of the shown page, for the focus picture.</summary>
    internal void FocusMenu() => side.FocusItem(sel);

    sealed class SidePanel : Panel, Theme.IOnBackdrop
    {
        readonly NavHost host;
        readonly List<NavItem> items = new();
        readonly System.Windows.Forms.Timer slide = new() { Interval = 15 };
        readonly LinkButton credits = new() { Text = "Credits", AccessibleName = "Credits" };
        float at = -1;   // where the diamond is, in entries

        public SidePanel(NavHost host)
        {
            this.host = host;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            slide.Tick += (_, _) =>
            {
                float d = host.sel - at;
                at = Math.Abs(d) < 0.02f ? host.sel : at + d * 0.34f;
                if (at == host.sel) slide.Stop();
                Invalidate(new Rectangle(0, 0, Theme.S(46), Height));
            };
            credits.Click += (_, _) => Credits.Show();
            Controls.Add(credits);
        }

        int Top0 => Height < Theme.S(520) ? Theme.S(108) : Theme.S(136);
        static int ItemH => Theme.S(54);

        public void Add(string title)
        {
            int idx = items.Count;
            var it = new NavItem(title) { TabIndex = idx };
            it.Click += (_, _) => host.SelectedIndex = idx;
            it.StepMenu += step => { host.Next(step); items[host.sel].Focus(); };
            items.Add(it);
            Controls.Add(it);
            credits.TabIndex = idx + 1;
        }

        public void Choose(int i)
        {
            for (int k = 0; k < items.Count; k++) items[k].Selected = k == i;
            if (at < 0 || !IsHandleCreated || !SystemInformation.IsMenuAnimationEnabled) { at = i; Invalidate(); }
            else slide.Start();
        }

        public void FocusItem(int i) => items[i].Focus();

        protected override void OnLayout(LayoutEventArgs e)
        {
            for (int i = 0; i < items.Count; i++) items[i].SetBounds(Theme.S(48), Top0 + Theme.S(8) + i * ItemH, Width - Theme.S(52), ItemH);
            credits.Size = credits.GetPreferredSize(Size.Empty);
            credits.Location = new Point(Width - credits.Width - Theme.S(18), Height - credits.Height - Theme.S(14));
        }

        protected override void Dispose(bool disposing) { if (disposing) slide.Dispose(); base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.PaintBackdrop(g, this);
            // The mark, and a steel plate that comes out from behind it.
            float mark = Theme.S(70), mx = Theme.S(14), my = Top0 / 2f - mark / 2 - Theme.S(4);
            var plate = new Rectangle((int)(mx + mark * 0.6f), (int)(my + mark * 0.23f), Theme.S(148), (int)(mark * 0.54f));
            using (var steel = Theme.SteelBrush(plate)) g.FillRectangle(steel, plate);
            using (var dark = new Pen(Color.FromArgb(220, 0, 0, 0))) g.DrawRectangle(dark, plate.X, plate.Y, plate.Width - 1, plate.Height - 1);
            var well = Rectangle.Inflate(plate, -Theme.S(3), -Theme.S(3));
            using (var wb = new LinearGradientBrush(new Rectangle(well.X, well.Y - 1, well.Width, well.Height + 2), Color.FromArgb(18, 22, 28), Color.FromArgb(44, 52, 62), 90f)) g.FillRectangle(wb, well);
            float px = mx + mark + Theme.S(7);
            Theme.DrawDisplay(g, "LAUNCHER", px, plate.Y + plate.Height / 2f, Theme.FitDisplay("LAUNCHER", Theme.S(23), well.Right - px - Theme.S(5)), Theme.Ink);
            Theme.DrawMark(g, new RectangleF(mx, my, mark, mark));

            // The bracket, and the diamond at the chosen page.
            int bx = Theme.S(24), by = Top0, bw = Math.Max(3, Theme.S(6)), bh = items.Count * ItemH + Theme.S(16), arm = Theme.S(18);
            void Bar(Rectangle r, float angle)
            {
                using (var sh = new SolidBrush(Color.FromArgb(130, 0, 0, 0))) g.FillRectangle(sh, r.X + 2, r.Y + 2, r.Width, r.Height);
                using (var b = Theme.SteelBrush(r, angle)) g.FillRectangle(b, r);
                using (var tone = new SolidBrush(Color.FromArgb(90, 20, 26, 34))) g.FillRectangle(tone, r);
                using (var p = new Pen(Color.FromArgb(200, 0, 0, 0))) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            }
            Bar(new Rectangle(bx, by, arm, bw), 90f);
            Bar(new Rectangle(bx, by + bh - bw, arm, bw), 90f);
            Bar(new Rectangle(bx, by, bw, bh), 0f);
            if (at >= 0) Theme.DrawDiamond(g, bx + bw / 2f, by + Theme.S(8) + (at + 0.5f) * ItemH, Theme.S(38), Theme.S(18));

            TextRenderer.DrawText(g, "Version " + AppVersion.Installed, Theme.Font(9f), new Rectangle(Theme.S(20), credits.Top, credits.Left - Theme.S(20), credits.Height), Theme.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>One menu entry: pale blue, the chosen one larger and white. Up and Down move through the menu.</summary>
sealed class NavItem : Control, Theme.IOnBackdrop
{
    bool hover, selected;
    public event Action<int>? StepMenu;

    public NavItem(string title)
    {
        Text = title;
        AccessibleName = title;
        AccessibleRole = AccessibleRole.PageTab;
        TabStop = false;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }

    /// <summary>Tab reaches only the chosen entry; the arrow keys go on from there.</summary>
    public bool Selected { get => selected; set { if (selected != value) { selected = TabStop = value; Invalidate(); } } }
    internal bool PreviewHover { set { hover = value; Invalidate(); } }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) { OnClick(EventArgs.Empty); e.Handled = true; }
        if (e.KeyCode is Keys.Up or Keys.Down) { StepMenu?.Invoke(e.KeyCode == Keys.Up ? -1 : 1); e.Handled = true; }
        base.OnKeyDown(e);
    }

    /// <summary>Screen readers and other tools press the entry through this.</summary>
    protected override AccessibleObject CreateAccessibilityInstance() => new Acc(this);
    sealed class Acc : ControlAccessibleObject
    {
        readonly NavItem it;
        public Acc(NavItem it) : base(it) => this.it = it;
        public override string DefaultAction => "Open";
        public override void DoDefaultAction() => it.OnClick(EventArgs.Empty);
        public override AccessibleStates State => base.State | (it.selected ? AccessibleStates.Selected : 0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.PaintBackdrop(g, this);
        string t = Text.ToUpperInvariant();
        float em = Theme.S(selected ? 39 : 33);
        em = Theme.FitDisplay(t, em, Width - Theme.S(8));
        Theme.DrawDisplay(g, t, Theme.S(6), Height / 2f, em, selected || hover ? Color.White : Theme.Menu);
        if (Focused && (ShowFocusCues || Theme.ForceCues))
        {
            int w = (int)Theme.DisplayWidth(t, em), y = Height / 2 + (int)(Theme.CapHeight(em) / 2) + Theme.S(5);
            using var b = new SolidBrush(Theme.Blue);
            g.FillRectangle(b, Theme.S(6), y, w, Math.Max(2, Theme.S(3)));
        }
    }
}

/// <summary>A page: title in steel letters, then the view in a steel edge on a dark panel.</summary>
sealed class Page : Panel, Theme.IOnBackdrop
{
    readonly Control view;
    readonly string title;

    public Page(string title, Control view)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        this.title = title.ToUpperInvariant();
        this.view = view;
        view.Dock = DockStyle.None;
        view.BackColor = Theme.Bg;
        Controls.Add(view);
    }

    int TitleH => Height < Theme.S(520) ? Theme.S(60) : Theme.S(84);
    Rectangle Frame => new(0, TitleH, Math.Max(4, Width - Theme.S(20)), Math.Max(4, Height - TitleH - Theme.S(20)));

    protected override void OnLayout(LayoutEventArgs e) => view.Bounds = Rectangle.Inflate(Frame, -2, -2);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.PaintBackdrop(g, this);
        float em = Theme.S(46), midY = TitleH / 2f + Theme.S(2);
        using (var p = Theme.DisplayPath(title, Theme.S(4), midY, em)) Theme.DrawSteelType(g, p, em, Color.FromArgb(210, 6, 8, 12));
        int x = (int)Theme.DisplayWidth(title, em) + Theme.S(22), w = Width - Theme.S(20) - x, h = Math.Max(2, Theme.S(3));
        if (w > 4)
        {
            using var b = new LinearGradientBrush(new Rectangle(x - 1, 0, w + 2, h), Theme.Steel, Color.FromArgb(0, Theme.SteelDark), 0f);
            g.FillRectangle(b, x, (int)midY, w, h);
        }
        Theme.DrawFrame(g, Frame);
    }
}

/// <summary>Who made what, and the licence of the letters.</summary>
static class Credits
{
    public static string Text
    {
        get
        {
            string ofl = "";
            try { using var s = new StreamReader(typeof(Credits).Assembly.GetManifestResourceStream("Amarante-OFL.txt")!); ofl = s.ReadToEnd().Trim(); } catch { }
            return $"{Branding.ProductName}, launcher {AppVersion.Launcher}. Free software under the GNU GPL v3.0. All credits: CREDITS.md in the game folder.\n\n" +
                "Made by fans. All trademarks belong to their owners. Not affiliated with or endorsed by them. No game files are included.\n\n" +
                "Letters: Amarante by Sorkin Type Co.\n\n" + ofl.Replace("\r\n", "\n");
        }
    }

    public static void Show() => DarkBox.Show(Text, "Credits");
}

/// <summary>The launcher's own message box, in the theme. Same arguments and results as MessageBox.Show.</summary>
public static class DarkBox
{
    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None)
    {
        var owner = Form.ActiveForm is { Visible: true } a ? a : Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Visible);
        using var f = Create(text, caption, buttons, icon, owner != null);
        return f.ShowDialog(owner);
    }

    public static Form Create(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, bool hasOwner = true)
    {
        var spec = buttons switch
        {
            MessageBoxButtons.OKCancel => new[] { ("OK", DialogResult.OK), ("Cancel", DialogResult.Cancel) },
            MessageBoxButtons.YesNo => new[] { ("Yes", DialogResult.Yes), ("No", DialogResult.No) },
            MessageBoxButtons.YesNoCancel => new[] { ("Yes", DialogResult.Yes), ("No", DialogResult.No), ("Cancel", DialogResult.Cancel) },
            MessageBoxButtons.RetryCancel => new[] { ("Retry", DialogResult.Retry), ("Cancel", DialogResult.Cancel) },
            _ => new[] { ("OK", DialogResult.OK) },
        };
        return Create(text, caption, icon, spec.Select(b => new BoxButton(b.Item1, b.Item2)).ToArray(), hasOwner);
    }

    /// <summary>A footer button. <paramref name="Click"/> set and Result = None: runs it and keeps the box open
    /// (open a web page, a folder); otherwise the box closes with Result. The first button is the primary one.</summary>
    public sealed record BoxButton(string Label, DialogResult Result, Action? Click = null);

    public static DialogResult Show(string text, string caption, MessageBoxIcon icon, params BoxButton[] buttons)
    {
        var owner = Form.ActiveForm is { Visible: true } a ? a : Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Visible);
        using var f = Create(text, caption, icon, buttons, owner != null);
        return f.ShowDialog(owner);
    }

    public static Form Create(string text, string caption, MessageBoxIcon icon, BoxButton[] spec, bool hasOwner = true)
    {
        var f = new Form
        {
            Text = caption, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = !hasOwner, StartPosition = hasOwner ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen,
            KeyPreview = true, AutoScaleMode = AutoScaleMode.None, TopMost = !hasOwner,
        };
        Theme.DarkWindow(f);

        (string glyph, Color col) = icon switch
        {
            MessageBoxIcon.Question => ("?", Theme.PrimaryDown),
            MessageBoxIcon.Warning => ("!", Theme.Mix(Theme.Gold, Color.Black, 0.45f)),
            MessageBoxIcon.Error => ("!", Theme.Red),
            MessageBoxIcon.Information => ("i", Theme.PrimaryDown),
            _ => ("", Theme.Ink),
        };
        int pad = Theme.S(24), iconW = glyph.Length > 0 ? Theme.S(52) : 0, gap = glyph.Length > 0 ? Theme.S(16) : 0;
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        int maxW = Math.Min(Theme.S(560), screen.Width - Theme.S(160)), maxH = Math.Min(Theme.S(420), screen.Height - Theme.S(180));
        var msg = new TextBlock { Text = text, ForeColor = Theme.Ink, Font = Theme.Body };
        var sz = msg.GetPreferredSize(new Size(maxW, 0));
        int msgW = Math.Max(sz.Width + Theme.S(4), Theme.S(260)), msgH = sz.Height;
        Control msgHost = msg;
        msg.Size = new Size(msgW, msgH);
        if (msgH > maxH)
        {
            var sp = new Stack { Padding = new Padding(0, 0, Theme.S(8), 0), Size = new Size(msgW + SystemInformation.VerticalScrollBarWidth + Theme.S(12), maxH) };
            sp.Controls.Add(msg);
            Theme.DarkScroll(sp);
            msgHost = sp;
            msgH = maxH;
            f.MouseWheel += (_, e) => sp.ScrollBy(-e.Delta);
            f.KeyDown += (_, e) =>
            {
                int d = e.KeyCode switch { Keys.Down => Theme.S(40), Keys.Up => -Theme.S(40), Keys.PageDown => maxH * 4 / 5, Keys.PageUp => -maxH * 4 / 5, _ => 0 };
                if (d != 0) { sp.ScrollBy(d); e.Handled = true; }
            };
        }
        int bodyH = Math.Max(msgH, iconW) + pad * 2;
        msgHost.Location = new Point(pad + iconW + gap, pad);
        f.Controls.Add(msgHost);
        if (glyph.Length > 0)
            f.Controls.Add(new GlyphBadge(glyph, col) { Location = new Point(pad, pad - Theme.S(2)), Size = new Size(iconW, iconW) });

        var foot = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(62), BackColor = Theme.Side, Padding = new Padding(0, 1, 0, 0) };
        foot.Paint += (_, e) => { using var p = new Pen(Theme.SteelDark); e.Graphics.DrawLine(p, 0, 0, foot.Width, 0); };
        foot.Resize += (_, _) => foot.Invalidate();
        var row = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false,
                                        Padding = new Padding(0, Theme.S(13), Theme.S(16), 0), BackColor = Theme.Side };
        var made = new List<FlatButton>();
        foreach (var bs in spec)
        {
            int w = Math.Max(Theme.S(96), TextRenderer.MeasureText(bs.Label, Theme.Semi).Width + Theme.S(28));
            var b = new FlatButton
            {
                Text = bs.Label, DialogResult = bs.Click != null && bs.Result == DialogResult.None ? DialogResult.None : bs.Result,
                Kind = made.Count == 0 ? BtnKind.Primary : BtnKind.Normal,
                Size = new Size(w, Theme.S(36)), Margin = new Padding(Theme.S(8), 0, 0, 0),
            };
            if (bs.Click is { } act) b.Click += (_, _) => { try { act(); } catch { } };
            made.Add(b);
        }
        for (int i = made.Count - 1; i >= 0; i--) row.Controls.Add(made[i]);   // RightToLeft: last added = leftmost
        foot.Controls.Add(row);
        f.Controls.Add(foot);
        f.AcceptButton = made[0];
        f.CancelButton = made.Count > 1 ? made[^1] : made[0];
        f.ActiveControl = made[0];
        int btnW = made.Sum(b => b.Width + Theme.S(8)) + Theme.S(32);
        f.ClientSize = new Size(Math.Max(pad + iconW + gap + msgHost.Width + pad, btnW), bodyH + foot.Height);
        f.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.C) { try { Clipboard.SetText(caption + "\r\n\r\n" + text); } catch { } e.Handled = true; }
        };
        return f;
    }

    sealed class GlyphBadge : Control
    {
        readonly string glyph; readonly Color col;
        public GlyphBadge(string glyph, Color col)
        {
            this.glyph = glyph; this.col = col;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float c = Width / 2f, r = Width / 2f - 1;
            PointF[] Tile(float k) => new[] { new PointF(c, c - k), new PointF(c + k, c), new PointF(c, c + k), new PointF(c - k, c) };
            using (var steel = Theme.SteelBrush(new RectangleF(0, 0, Width, Height))) g.FillPolygon(steel, Tile(r));
            using (var dark = new SolidBrush(Theme.Side)) g.FillPolygon(dark, Tile(r - Theme.S(3)));
            using (var b = new SolidBrush(col)) g.FillPolygon(b, Tile(r - Theme.S(4)));
            float em = Height * 0.52f, w = Theme.DisplayWidth(glyph, em);
            Theme.DrawDisplay(g, glyph, c - w / 2, c, em, Color.White);
        }
    }
}
