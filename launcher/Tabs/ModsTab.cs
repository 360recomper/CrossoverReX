using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;

namespace MKVSDCLauncher.Tabs;

/// <summary>Mod packs: the list on the left (tick = on), the chosen pack's text and buttons on the right.</summary>
public class ModsTab : ILauncherTab
{
    readonly Body root;
    readonly StatusStripe status = new();
    readonly PackList list = new();
    readonly Stack sheet = new() { MaxLine = int.MaxValue / 4 };
    readonly TextBlock head = new() { ForeColor = Theme.Muted, Middle = true };
    readonly FlatButton add, remove;
    readonly Heading name = new("") { Big = true, Margin = new Padding(0, 0, 0, Theme.S(6)) };
    readonly DarkCheck on = new() { Text = "Use this pack" };
    readonly Tools tools;
    readonly AboutSheet about = new();
    readonly TextBlock empty = Ui.Text("No mod packs yet.\n\nA mod pack is a .zip file that adds fighters or costumes, one or several at once. Press Add mod pack to choose one. " +
        "Your game files are not changed, and you can switch every pack off again.\n\nThe hidden boss fighter is already in the game and needs no pack.");
    bool loading, unseen;
    CancellationTokenSource? cts;   // a pack is being added

    public string Title => "Mods";
    public Control View => root;

    public ModsTab()
    {
        add = Ui.Primary(Ui.Btn("Add mod pack...", Pick, 150));
        remove = Ui.Btn("Remove...", RemoveChosen);
        tools = new Tools(on, remove);
        sheet.Controls.AddRange(new Control[] { name, tools, about, empty });
        root = new Body(this);
        root.Controls.AddRange(new Control[] { head, add, list, sheet, status });
        list.SelectedIndexChanged += (_, _) => ShowChosen();
        list.Toggle += Switch;
        list.Delete += RemoveChosen;
        status.Cancelled += () => cts?.Cancel();
        on.CheckedChanged += (_, _) => { if (!loading && list.Chosen is { } p) Switch(p, on.Checked); };
    }

    public void OnShown()
    {
        if (cts == null && !unseen) status.Show("");
        unseen = false;
        Reload();
    }

    void Reload() => Fill(ModPacks.List());

    void Fill(List<ModPacks.Pack> packs)
    {
        var keep = list.Chosen?.Id;
        // By the name shown; ModPacks.List goes by folder, which is the order the game gets them in.
        list.Fill(packs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), keep);
        ShowChosen();
        Count();
        root.PerformLayout();
    }

    void Count()
    {
        int all = list.Items.Count, used = list.Packs.Count(p => p.Enabled);
        head.Text = all == 0 ? "Extra fighters and costumes for the game." : $"{used} of {all} {(all == 1 ? "pack is" : "packs are")} on. Changes count from the next Play.";
    }

    void ShowChosen()
    {
        var p = list.Chosen;
        bool has = p != null;
        list.Visible = has;
        name.Visible = tools.Visible = about.Visible = has;
        empty.Visible = !has;
        if (p != null)
        {
            loading = true;
            name.Text = p.Name; about.Text = p.About; on.Checked = p.Enabled;
            loading = false;
        }
        sheet.AutoScrollPosition = Point.Empty;
        sheet.PerformLayout();
    }

    void Switch(ModPacks.Pack p, bool to)
    {
        if (!Try(() => ModPacks.SetEnabled(p.Id, to))) { Reload(); return; }
        list.Replace(p.Id, p with { Enabled = to });
        loading = true;
        if (list.Chosen?.Id == p.Id) on.Checked = to;
        loading = false;
        if (cts == null) status.Show("");
        Count();
    }

    void RemoveChosen()
    {
        if (cts != null || list.Chosen is not { } p) return;
        if (DarkBox.Show($"Remove the mod pack \"{p.Name}\"?\n\nIts files are deleted from the modpacks folder. To use it again you need its .zip.", "Remove mod pack", MessageBoxIcon.Question,
                new DarkBox.BoxButton("Remove", DialogResult.OK), new DarkBox.BoxButton("Cancel", DialogResult.Cancel)) != DialogResult.OK) return;
        if (Try(() => ModPacks.Remove(p.Id))) status.Show($"Removed: {p.Name}.", Note.Good);
        Reload();
    }

    bool Try(Action a)
    {
        try { a(); return true; }
        catch (Exception ex) { status.Show(ex.Message, Note.Bad); return false; }
    }

    async void Pick()
    {
        if (cts != null) return;
        using var dlg = new OpenFileDialog { Title = "Mod pack", Filter = "Mod pack (*.zip)|*.zip" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var before = list.Packs.Select(p => p.Id).ToHashSet();
        List<ModPacks.Added>? added = null;
        string say = ""; var kind = Note.Good;
        cts = new CancellationTokenSource();
        add.Enabled = remove.Enabled = false;
        const string Doing = "Adding the mod pack";
        status.Progress(Doing, "", 0, true);
        var bar = new Progress<(string Name, double Part)>(p => { if (cts != null) status.Progress(Doing, p.Name, p.Part, true); });
        try
        {
            var stop = cts.Token;
            added = await Task.Run(() => ModPacks.Add(dlg.FileName, bar, stop));
        }
        catch (OperationCanceledException) { say = "Cancelled. Nothing was changed."; kind = Note.Info; }
        catch (Exception ex) { say = ex.Message + "\nNothing was changed."; kind = Note.Bad; }
        cts.Dispose(); cts = null;
        add.Enabled = remove.Enabled = true;
        Reload();
        if (added != null) say = AddedText(added, list.Packs.Where(p => !p.Enabled).Select(p => p.Id).ToHashSet());
        status.Show(say, kind);
        unseen = !root.Visible;
        if (added != null) list.Choose(added.FirstOrDefault(a => !before.Contains(a.Id))?.Id ?? added[0].Id);
    }

    static string AddedText(List<ModPacks.Added> added, HashSet<string> off)
    {
        int still = added.Count(a => off.Contains(a.Id));   // replaced, and switched off before
        if (added.Count == 1) return $"Added: {added[0].Name}. " + (still > 0 ? "It is switched off, as before." : "It is used from the next Play.");
        return $"Added {added.Count} mod packs. They are used from the next Play." + (still > 0 ? $" Still switched off, as before: {still}." : "");
    }

    /// <summary>--screenshot-all.</summary>
    internal void Preview(string state)
    {
        var packs = ModPacks.List();
        status.Show("");
        switch (state)
        {
            case "some-off": Fill(packs.Select((p, i) => p with { Enabled = i is not (2 or 6) }).ToList()); list.Choose(packs.ElementAtOrDefault(2)?.Id); break;
            case "many": Fill(Enumerable.Range(0, 2).SelectMany(k => packs.Select(p => p with { Id = p.Id + k, Name = p.Name + (k > 0 ? " (second look)" : "") })).ToList()); break;
            case "empty": Fill(new()); break;
            case "error": Fill(packs); status.Show("This is not a mod pack: it has no game packages (.xxx) and no add-on text files.", Note.Bad); break;
            case "adding": Fill(packs); status.Progress("Adding the mod pack", "Costume pack", 0.42, true); break;
            case "added": Fill(packs); status.Show(AddedText(packs.Select(p => new ModPacks.Added(p.Id, p.Name)).ToList(), new()), Note.Good); break;
            default: Fill(packs); break;
        }
    }

    internal void FocusList() => list.Focus();

    /// <summary>The tick on the left and Remove on the right.</summary>
    sealed class Tools : Panel
    {
        readonly DarkCheck on; readonly FlatButton remove;
        public Tools(DarkCheck on, FlatButton remove)
        {
            this.on = on; this.remove = remove;
            BackColor = Theme.Bg;
            Margin = new Padding(0, 0, 0, Theme.S(12));
            Controls.Add(on); Controls.Add(remove);
        }
        public override Size GetPreferredSize(Size p) => new(p.Width, remove.Height);
        protected override void OnLayout(LayoutEventArgs e)
        {
            remove.Location = new Point(Width - remove.Width, 0);
            on.SetBounds(-Theme.S(3), 0, Math.Min(on.GetPreferredSize(Size.Empty).Width, remove.Left), Height);
        }
    }

    sealed class Body : Panel
    {
        readonly ModsTab t;
        public Body(ModsTab t) { this.t = t; BackColor = Theme.Bg; DoubleBuffered = true; ResizeRedraw = true; }
        int ListW => t.list.Visible ? Math.Clamp(Width * 40 / 100, Theme.S(190), Theme.S(290)) : 0;

        protected override void OnLayout(LayoutEventArgs e)
        {
            int pad = Theme.S(14), bar = Theme.S(60), bottom = t.status.Visible ? t.status.Height : 0;
            t.status.SetBounds(0, Height - bottom, Width, t.status.Height);
            t.add.Location = new Point(Width - pad - t.add.Width, (bar - t.add.Height) / 2);
            t.head.SetBounds(Theme.S(18), 0, Math.Max(0, t.add.Left - Theme.S(30)), bar);
            int h = Math.Max(0, Height - bar - bottom - 1), lw = ListW;
            t.list.SetBounds(0, bar + 1, lw, h);
            t.sheet.SetBounds(lw + (lw > 0 ? 1 : 0), bar + 1, Math.Max(0, Width - lw - 1), h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var p = new Pen(Theme.Line);
            int bar = Theme.S(60);
            e.Graphics.DrawLine(p, 0, bar, Width, bar);
            if (t.list.Visible) e.Graphics.DrawLine(p, t.list.Right, bar, t.list.Right, Height);
        }
    }

    /// <summary>The packs. Click a tick (or Space) switches a pack, Up / Down choose, Delete removes.</summary>
    sealed class PackList : ListBox
    {
        sealed class Entry
        {
            public ModPacks.Pack Pack = null!;
            public override string ToString() => Pack.Name + (Pack.Enabled ? ", on" : ", off");   // what a screen reader says
        }

        int hot = -1;
        public event Action<ModPacks.Pack, bool>? Toggle;
        public event Action? Delete;

        public PackList()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Side;
            ForeColor = Theme.Ink;
            Font = Theme.Semi;
            ItemHeight = Theme.S(38);
            IntegralHeight = false;
            AccessibleName = "Mod packs";
        }

        public IEnumerable<ModPacks.Pack> Packs => Items.Cast<Entry>().Select(e => e.Pack);
        public ModPacks.Pack? Chosen => (SelectedItem as Entry)?.Pack;

        public void Fill(List<ModPacks.Pack> packs, string? choose)
        {
            BeginUpdate();
            Items.Clear();
            foreach (var p in packs) Items.Add(new Entry { Pack = p });
            EndUpdate();
            hot = -1;
            if (packs.Count > 0) SelectedIndex = Math.Max(0, packs.FindIndex(p => p.Id == choose));
        }

        public void Choose(string? id)
        {
            int i = id == null ? -1 : Packs.ToList().FindIndex(p => p.Id == id);
            if (i >= 0) SelectedIndex = i;
        }

        public void Replace(string id, ModPacks.Pack with)
        {
            for (int i = 0; i < Items.Count; i++)
                if (((Entry)Items[i]).Pack.Id == id) { ((Entry)Items[i]).Pack = with; Invalidate(GetItemRectangle(i)); }
        }

        Rectangle Tick(Rectangle r) { int b = Theme.S(20); return new Rectangle(r.X + Theme.S(16), r.Y + (r.Height - b) / 2, b, b); }

        int At(Point p) { int i = IndexFromPoint(p); return i >= 0 && i < Items.Count && GetItemRectangle(i).Contains(p) ? i : -1; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = At(e.Location);
            // The whole left part of the row, so the tick is easy to hit.
            if (e.Button == MouseButtons.Left && i >= 0 && e.X < Tick(GetItemRectangle(i)).Right + Theme.S(5)) Flip(i);
        }

        void Flip(int i) { var p = ((Entry)Items[i]).Pack; Toggle?.Invoke(p, !p.Enabled); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode is Keys.Space or Keys.Enter && SelectedIndex >= 0) { Flip(SelectedIndex); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Delete && SelectedIndex >= 0) { Delete?.Invoke(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        void Hot(int i)
        {
            if (i == hot) return;
            int old = hot; hot = i;
            foreach (int k in new[] { old, i }) if (k >= 0 && k < Items.Count) Invalidate(GetItemRectangle(k));
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int i = At(e.Location); Hot(i); Cursor = i >= 0 ? Cursors.Hand : Cursors.Default; }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hot(-1); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count || e.Bounds.Width < 1 || e.Bounds.Height < 1) return;
            var pack = ((Entry)Items[e.Index]).Pack;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            // Drawn beside the screen and copied over, so rows don't flicker.
            using var bmp = new Bitmap(e.Bounds.Width, e.Bounds.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                var r = new Rectangle(0, 0, bmp.Width, bmp.Height);
                g.Clear(sel ? Theme.Surface2 : e.Index == hot ? Theme.Surface : Theme.Side);
                if (sel)
                {
                    using (var glow = new LinearGradientBrush(new Rectangle(-1, 0, r.Width + 2, r.Height), Color.FromArgb(130, Theme.Primary), Color.FromArgb(0, Theme.Primary), 0f)) g.FillRectangle(glow, r);
                    using var edge = new Pen(Focused ? Theme.Blue : Theme.SteelDark, Focused ? Math.Max(2, Theme.S(2)) : 1) { Alignment = PenAlignment.Inset };
                    g.DrawRectangle(edge, 0, 0, r.Width - 1, r.Height - 1);
                }
                var tick = Tick(r);
                DarkCheck.DrawBox(g, tick, pack.Enabled, true, e.Index == hot);
                int x = tick.Right + Theme.S(12), off = pack.Enabled ? 0 : Theme.S(36);
                TextRenderer.DrawText(g, pack.Name, Font, new Rectangle(x, 0, r.Width - x - off - Theme.S(6), r.Height), sel ? Color.White : pack.Enabled ? Theme.Ink : Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                if (off > 0) TextRenderer.DrawText(g, "Off", Theme.Font(9f), new Rectangle(r.Width - off, 0, off - Theme.S(8), r.Height), Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
            e.Graphics.DrawImageUnscaled(bmp, e.Bounds.Location);
        }
    }

    /// <summary>A pack's text. Sentences like "Force Ball: Down, Back, Y." become the two columns of a move list; the rest stays text.</summary>
    sealed class AboutSheet : Control
    {
        const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;
        static readonly Regex Sentence = new(@"(?<=[.!?])\s+(?=[A-Z0-9])");
        static readonly Regex MoveLine = new(@"^([^:]{2,28}):\s+(\S.*)$", RegexOptions.Singleline);
        List<(string? Label, string Text)> rows = new();

        public AboutSheet()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            rows = new();
            foreach (var s in Sentence.Split(Text.Trim()).Where(s => s.Length > 0))
            {
                var m = MoveLine.Match(s);
                if (m.Success) rows.Add((m.Groups[1].Value, m.Groups[2].Value.TrimEnd('.')));
                else if (rows.Count > 0 && rows[^1].Label == null) rows[^1] = (null, rows[^1].Text + " " + s);
                else rows.Add((null, s));
            }
            base.OnTextChanged(e);
            Invalidate();
        }

        public override Size GetPreferredSize(Size p) => new(p.Width, Go(null, p.Width));

        protected override void OnPaint(PaintEventArgs e) { Theme.PaintBehind(e.Graphics, this); Go(e.Graphics, Width); }

        /// <summary>Draws (or only measures) and returns the height.</summary>
        int Go(Graphics? g, int w)
        {
            int y = 0, col = Math.Min(Theme.S(160), w * 42 / 100), gap = Theme.S(12), pad = Theme.S(5);
            bool wasMove = false;
            int H(string t, Font f, int width) => TextRenderer.MeasureText(t, f, new Size(Math.Max(1, width), int.MaxValue), Wrap).Height;
            foreach (var (label, text) in rows)
            {
                if ((label != null) != wasMove && y > 0) y += Theme.S(10);
                wasMove = label != null;
                if (label == null)
                {
                    int h = H(text, Theme.Body, w);
                    if (g != null) TextRenderer.DrawText(g, text, Theme.Body, new Rectangle(0, y, w, h), Theme.Muted, Wrap);
                    y += h + pad;
                    continue;
                }
                int hl = H(label, Theme.Semi, col - gap), ht = H(text, Theme.Body, w - col), row = Math.Max(hl, ht) + 2 * pad;
                if (g != null)
                {
                    using (var line = new Pen(Theme.Mix(Theme.Bg, Theme.Line, 0.55f))) g.DrawLine(line, 0, y + row - 1, w, y + row - 1);
                    TextRenderer.DrawText(g, label, Theme.Semi, new Rectangle(0, y + pad, col - gap, hl), Theme.Menu, Wrap);
                    TextRenderer.DrawText(g, text, Theme.Body, new Rectangle(col, y + pad, w - col, ht), Theme.Ink, Wrap);
                }
                y += row;
            }
            return y;
        }
    }
}
