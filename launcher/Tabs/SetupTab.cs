namespace MKVSDCLauncher.Tabs;

/// <summary>First-run setup in three steps: the player's own disc image -> assets\, title update 1, then the shader cache.
/// The DLC section (UFC's) is only added when Setup.DlcUi is true.</summary>
public class SetupTab : ILauncherTab
{
    readonly Panel root = new() { BackColor = Theme.Bg };
    readonly StatusStripe status = new();
    readonly TextBlock intro = Ui.Text("");
    readonly Step disc, update, cache;
    readonly FlatButton isoBtn, tuBtn, cacheBtn;
    readonly List<FlatButton> dlcBtns = new();
    CancellationTokenSource? cts;
    string doing = "";

    public string Title => "Setup";
    public Control View => root;

    public SetupTab()
    {
        var col = new Stack { Dock = DockStyle.Fill };
        isoBtn = Ui.Btn("Choose disc image...", async () => await RunIso(), 180);
        tuBtn = Ui.Btn("Choose title update...", async () => await RunTu(), 180);
        cacheBtn = Ui.Btn("Prepare now", async () => await RunCache(), 180);
        disc = new Step(1, "Game disc", "Your own disc image (.iso) of the Xbox 360 game, title ID 4D5707E9. About 6 GB are copied into the assets folder.", isoBtn);
        update = new Step(2, "Title update 1", "The game's update from your own console. The file is named TU_16LE1V9_... or similar.", tuBtn);
        cache = new Step(3, "Graphics", "The launcher prepares the graphics (shader cache) from your game files. This starts by itself after step 2 and takes several minutes.", cacheBtn);
        col.Controls.AddRange(new Control[] { intro, disc, update, cache });

        bool dlc = Setup.DlcUi;
        if (dlc)
        {
            col.Controls.Add(new Heading("DLC (optional)"));
            col.Controls.Add(Ui.Text("A folder or a zip with your Xbox 360 DLC packages. They are unpacked into the userdata folder."));
            dlcBtns.Add(Ui.Btn("Choose DLC folder...", async () => await RunDlcFolder(), 180));
            dlcBtns.Add(Ui.Btn("Choose DLC file...", async () => await RunDlcFile(), 180));
            col.Controls.AddRange(dlcBtns.ToArray<Control>());
        }
        status.Cancelled += () => cts?.Cancel();
        root.Controls.Add(col);
        root.Controls.Add(status);
    }

    void Busy(bool busy)
    {
        isoBtn.Enabled = !busy;
        tuBtn.Enabled = !busy && File.Exists(Path.Combine(Paths.Assets, "default.xex"));
        cacheBtn.Enabled = !busy && Paths.AssetsReady && Paths.IsInstalled;
        foreach (var b in dlcBtns) b.Enabled = !busy;
    }

    /// <summary>--screenshot-all.</summary>
    internal void Preview(string state)
    {
        switch (state)
        {
            case "new": Mark(false, false, false); isoBtn.Enabled = true; tuBtn.Enabled = cacheBtn.Enabled = false; status.Show(""); break;
            case "copying":
                Mark(false, false, false); isoBtn.Enabled = tuBtn.Enabled = cacheBtn.Enabled = false;
                status.Progress("Copying the game files", @"Asset\BGND_Metropolis.xxx", 0.42, true); break;
            case "preparing":
                Mark(true, true, false); isoBtn.Enabled = tuBtn.Enabled = cacheBtn.Enabled = false;
                status.Progress("Building the shader cache...", "", -1, true); break;
            case "error":
                Mark(false, false, false); isoBtn.Enabled = true; tuBtn.Enabled = cacheBtn.Enabled = false;
                status.Show("This is not the right game (title 45410912, expected 4D5707E9).", Note.Bad); break;
            case "tool-gone":
                Mark(true, true, false); isoBtn.Enabled = tuBtn.Enabled = cacheBtn.Enabled = true;
                status.Show(Setup.TranslatorGoneText, Note.Bad); break;
            case "done": Mark(true, true, true); isoBtn.Enabled = tuBtn.Enabled = cacheBtn.Enabled = true; status.Show("Setup is done. Open the Play page to start.", Note.Good); break;
        }
    }

    void Mark(bool hasDisc, bool hasUpdate, bool hasCache)
    {
        disc.Done = hasDisc; update.Done = hasUpdate; cache.Done = hasCache;
        disc.Now = !hasDisc; update.Now = hasDisc && !hasUpdate; cache.Now = hasDisc && hasUpdate && !hasCache;
        isoBtn.Text = hasDisc ? "Copy again..." : "Choose disc image...";
        tuBtn.Text = hasUpdate ? "Install again..." : "Choose title update...";
        cacheBtn.Text = hasCache ? "Prepare again" : "Prepare now";
        intro.Text = hasDisc && hasUpdate && hasCache ? "Everything is set up." : "Three steps, done once. If you cancel, choose the same file again to go on where it stopped.";
    }

    public void OnShown()
    {
        if (cts != null) return;   // still working: the page already shows how far it is
        Mark(File.Exists(Path.Combine(Paths.Assets, "default.xex")), Paths.AssetsReady, Paths.AssetsReady && ShaderCache.Present);
        Busy(false);
    }

    async Task Run(string what, Func<IProgress<(string, double)>, CancellationToken, string> work)
    {
        if (cts != null) return;
        cts = new CancellationTokenSource();
        Busy(true);
        doing = what;
        status.Progress(doing, "", -1, true);
        bool finished = false;
        var prog = new Progress<(string name, double frac)>(p =>
        {
            if (finished) return;
            // frac < 0: a step with no percentage to show; its name says what is going on.
            if (p.frac < 0) status.Progress(p.name, "", -1, true);
            else status.Progress(doing, p.name, p.frac, true);
        });
        string say; Note kind = Note.Good;
        try
        {
            say = await Task.Run(() => work(prog, cts.Token));
            if (say.Contains("could not", StringComparison.OrdinalIgnoreCase)) kind = Note.Bad;
        }
        catch (OperationCanceledException) { say = "Cancelled. Choose the same file again to go on where it stopped."; kind = Note.Info; }
        catch (Exception ex) { say = ex.Message; kind = Note.Bad; }
        finished = true;
        cts.Dispose();
        cts = null;
        status.Show(say, kind);
        OnShown();
    }

    Task RunIso()
    {
        using var dlg = new OpenFileDialog { Title = "Game disc image", Filter = "Disc image (*.iso)|*.iso|All files|*.*" };
        if (dlg.ShowDialog() != DialogResult.OK) return Task.CompletedTask;
        var iso = dlg.FileName;
        return Run("Copying the game files", (p, ct) =>
        {
            Setup.ImportIso(iso, Paths.Assets, p, ct);
            return Setup.FinishImport(Paths.Assets, p, ct);
        });
    }

    Task RunTu()
    {
        using var dlg = new OpenFileDialog { Title = "Title update 1", Filter = "All files|*.*" };
        if (dlg.ShowDialog() != DialogResult.OK) return Task.CompletedTask;
        var package = dlg.FileName;
        return Run("Installing the title update", (p, ct) =>
        {
            TitleUpdate.Install(package, Paths.Assets, Paths.Update, ct);
            return Setup.FinishImport(Paths.Assets, p, ct);
        });
    }

    Task RunCache() => Run("Preparing the graphics", (p, ct) => Setup.FinishImport(Paths.Assets, p, ct));

    Task RunDlcFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Folder with your Xbox 360 DLC packages (or zips of them)" };
        return dlg.ShowDialog() == DialogResult.OK ? RunDlc(dlg.SelectedPath) : Task.CompletedTask;
    }

    Task RunDlcFile()
    {
        using var dlg = new OpenFileDialog { Title = "DLC zip or package", Filter = "Zip or package|*.zip;*|All files|*.*" };
        return dlg.ShowDialog() == DialogResult.OK ? RunDlc(dlg.FileName) : Task.CompletedTask;
    }

    Task RunDlc(string src) =>
        Run("Installing DLC", (p, ct) => string.Join("\n", Setup.ImportDlc(src, Paths.UserData, p, ct)));

    /// <summary>One step: a diamond with its number (a tick once done), what it needs, and its button.</summary>
    sealed class Step : Panel
    {
        readonly int number;
        readonly string title;
        readonly TextBlock about;
        readonly FlatButton button;
        bool done, now;

        public Step(int number, string title, string text, FlatButton button)
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            this.number = number; this.title = title.ToUpperInvariant(); this.button = button;
            BackColor = Theme.Surface;
            Margin = new Padding(0, Theme.S(4), 0, Theme.S(10));
            AccessibleName = title;
            about = Ui.Text(text);
            Controls.Add(about);
            Controls.Add(button);
        }

        public bool Done { get => done; set { done = value; Invalidate(); } }
        /// <summary>The step to do next: brighter edge, blue button.</summary>
        public bool Now { get => now; set { now = value; button.Kind = value ? BtnKind.Primary : BtnKind.Normal; Invalidate(); } }

        int Left0 => Theme.S(74);
        static int TitleBottom => Theme.S(44);
        /// <summary>The button goes below the text where there is little room.</summary>
        bool Wide(int w) => w >= Theme.S(560);
        int TextW(int w) => w - Left0 - Theme.S(18) - (Wide(w) ? button.Width + Theme.S(18) : 0);

        public override Size GetPreferredSize(Size p)
        {
            int h = TitleBottom + about.GetPreferredSize(new Size(TextW(p.Width), 0)).Height + Theme.S(16);
            return new Size(p.Width, Math.Max(Theme.S(88), Wide(p.Width) ? h : h + button.Height + Theme.S(4)));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int w = TextW(Width), h = about.GetPreferredSize(new Size(w, 0)).Height;
            about.SetBounds(Left0, TitleBottom, w, h);
            button.Location = Wide(Width) ? new Point(Width - Theme.S(18) - button.Width, (Height - button.Height) / 2) : new Point(Left0, TitleBottom + h + Theme.S(8));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.DrawFrame(g, ClientRectangle, now ? Theme.Steel : Theme.Line);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float cx = Theme.S(37), cy = Math.Min(Height / 2f, Theme.S(48)), r = Theme.S(23);
            PointF[] Tile(float k) => new[] { new PointF(cx, cy - k), new PointF(cx + k, cy), new PointF(cx, cy + k), new PointF(cx - k, cy) };
            if (done || now) using (var steel = Theme.SteelBrush(new RectangleF(cx - r, cy - r, 2 * r, 2 * r))) g.FillPolygon(steel, Tile(r));
            else using (var line = new SolidBrush(Theme.Line)) g.FillPolygon(line, Tile(r));
            using (var fill = new SolidBrush(done ? Theme.Primary : now ? Theme.Red : Theme.Bg)) g.FillPolygon(fill, Tile(r - Theme.S(3)));
            if (done)
            {
                using var pen = new Pen(Color.White, Theme.S(2.6f)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
                float k = Theme.S(8);
                g.DrawLines(pen, new[] { new PointF(cx - k, cy), new PointF(cx - k * 0.25f, cy + k * 0.7f), new PointF(cx + k, cy - k * 0.7f) });
            }
            else
            {
                string n = number.ToString();
                float em = Theme.S(24);
                Theme.DrawDisplay(g, n, cx - Theme.DisplayWidth(n, em) / 2, cy, em, now ? Color.White : Theme.Muted);
            }
            Theme.DrawDisplay(g, title, Left0, Theme.S(26), Theme.S(23), now ? Theme.Ink : done ? Theme.Menu : Theme.Muted);
            float tx = Left0 + Theme.DisplayWidth(title, Theme.S(23)) + Theme.S(14);
            if (done) TextRenderer.DrawText(g, "Done", Theme.Semi, new Rectangle((int)tx, 0, Theme.S(80), Theme.S(52)), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}
