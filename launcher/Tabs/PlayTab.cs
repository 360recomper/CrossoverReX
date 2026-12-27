using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace MKVSDCLauncher.Tabs;

/// <summary>The title, the Play button, one line saying whether everything is ready, and (when the updater is on) updates.</summary>
public class PlayTab : ILauncherTab
{
    readonly Hero root = new();
    readonly FlatButton play, setup, updBtn, newsBtn, checkBtn;
    readonly TextBlock info = new() { Font = Theme.Font(11f), ForeColor = Theme.Ink };
    readonly AccentBar cacheBar = new() { Known = false, Visible = false };
    readonly Panel upd = new Framed();
    readonly TextBlock updText = new() { Font = Theme.Semi, ForeColor = Theme.Ink, Middle = true }, updInfo = new() { ForeColor = Theme.Muted, Middle = true };
    readonly AccentBar updBar = new() { Maximum = 1000, Visible = false };
    readonly DarkCheck checkUpd = new() { Text = "Look for updates at start", Font = Theme.Body };
    Updater.Release? latest;
    bool loading, updating, buildingCache, showUpdates = Updater.Enabled;

    /// <summary>Raised (UI thread) when the check finds a newer release.</summary>
    public event Action<Updater.Release>? UpdateFound;
    /// <summary>Raised after an update that did not need a restart.</summary>
    public event Action? Updated;
    /// <summary>"Open Setup" was pressed.</summary>
    public event Action? SetupWanted;

    public string Title => "Play";
    public Control View => root;

    public PlayTab()
    {
        play = new FlatButton { Kind = BtnKind.Play, Text = "Play" };
        play.Click += (_, _) => Launch();
        setup = Ui.Primary(Ui.Btn("Open Setup", () => SetupWanted?.Invoke(), 130));
        setup.Visible = false;
        updBtn = Ui.Primary(Ui.Btn("Update", async () => await RunUpdate()));
        newsBtn = Ui.Btn("What's new", () => OpenUrl(latest?.Page ?? Updater.ReleasesPage));
        checkBtn = Ui.Btn("Check now", async () => await CheckForUpdates(true));
        updBtn.Visible = newsBtn.Visible = false;
        checkUpd.CheckedChanged += (_, _) => { if (!loading) { var c = Config.Load(); c.CheckForUpdates = checkUpd.Checked; c.Save(); } };
        upd.Controls.AddRange(new Control[] { updText, updBtn, newsBtn, updBar, updInfo, checkUpd, checkBtn });
        upd.Layout += (_, _) => LayoutUpdates();
        root.Controls.AddRange(new Control[] { play, info, setup, cacheBar, upd });
        root.Layout += (_, _) => Arrange();
        root.VisibleChanged += (_, _) => { if (root.Visible) Arrange(); };
    }

    void Arrange()
    {
        int x = Theme.S(16), w = Math.Min(Theme.S(660), root.Width - x - Theme.S(28)), gap = Theme.S(14);
        if (w < 1 || root.Height < 1) return;
        upd.Visible = showUpdates;
        int updH = showUpdates ? Theme.S(108) : 0;
        int infoH = Math.Max(Theme.S(24), info.GetPreferredSize(new Size(w, 0)).Height);
        int below = Theme.S(84) + gap + infoH + (setup.Visible ? gap + setup.Height : 0) + (cacheBar.Visible ? gap + Theme.S(16) : 0) + (showUpdates ? updH + 2 * gap : 0) + Theme.S(28);
        int title = Math.Clamp(root.Height - below, Theme.S(84), Theme.S(290));
        root.TitleArea = new Rectangle(x, 0, w, title);
        int y = title;
        play.SetBounds(x, y, w, Theme.S(84)); y += play.Height + gap;
        info.SetBounds(x, y, w, infoH); y += infoH + gap;
        if (setup.Visible) { setup.Location = new Point(x, y); y += setup.Height + gap; }
        if (cacheBar.Visible) cacheBar.SetBounds(x, y, w, Theme.S(16));
        upd.SetBounds(x, root.Height - updH - Theme.S(24), w, updH);
    }

    void LayoutUpdates()
    {
        int p = Theme.S(14), w = upd.Width - 2 * p, rowH = Theme.S(36), y = Theme.S(12);
        int right = p + w;
        if (updBtn.Visible) { updBtn.Location = new Point(right - updBtn.Width, y); right -= updBtn.Width + Theme.S(8); }
        if (newsBtn.Visible) { newsBtn.Location = new Point(right - newsBtn.Width, y); right -= newsBtn.Width + Theme.S(8); }
        updText.SetBounds(p, y, Math.Max(0, right - p), rowH);
        y += rowH + Theme.S(10);
        checkBtn.Visible = checkUpd.Visible = !updBar.Visible;
        if (updBar.Visible)
        {
            updBar.SetBounds(p, y, w, Theme.S(14));
            updInfo.SetBounds(p, y + Theme.S(16), w, Theme.S(22));
            return;
        }
        checkUpd.SetBounds(p - Theme.S(3), y + Theme.S(3), checkUpd.GetPreferredSize(Size.Empty).Width, Theme.S(30));
        checkBtn.Location = new Point(p + w - checkBtn.Width, y);
        int ix = checkUpd.Right + Theme.S(12);
        updInfo.SetBounds(ix, y, Math.Max(0, checkBtn.Left - ix - Theme.S(8)), rowH);
    }

    void Say(string text, Note kind = Note.Info)
    {
        info.ForeColor = kind == Note.Bad ? Theme.Error : Theme.Ink;
        info.Text = text;
        root.PerformLayout();
    }

    /// <summary>--screenshot-all.</summary>
    internal void Preview(string state)
    {
        play.Enabled = state != "building";
        play.PreviewHover = state == "hover";
        setup.Visible = false;
        cacheBar.Visible = state == "building";
        showUpdates = Updater.Enabled || state is "update" or "updating";
        Say(state == "building" ? CacheBusy : state == "error" ? "Could not start the game: Access is denied." : ReadyText(12, 13, false), state == "error" ? Note.Bad : Note.Info);
        bool found = state is "update" or "updating";
        if (found) updText.Text = $"Version 9.9 is out. You have {AppVersion.Installed}."; else Have(state == "offline" ? NoCheck : "");
        updBtn.Visible = newsBtn.Visible = found;
        updBtn.Enabled = state != "updating";
        updBar.Visible = state == "updating"; updBar.Value = 420;
        updInfo.Text = state == "updating" ? "Downloading MKvsDC-Recomp-v9.9.zip..." : "";
        root.PerformLayout(); upd.PerformLayout();
    }

    internal void FocusPlay() => play.Focus();

    bool CanPlay => Paths.IsInstalled && Paths.AssetsReady && !updating && !buildingCache;

    const string CacheBusy = "Preparing the graphics (shader cache) from your game files. This happens once and takes several minutes. The game starts when it is done.";

    static string ReadyText(int on, int all, bool firstStart) =>
        "Ready." + (all == 0 ? "" : on == all ? $" All {all} mod packs are on." : $" {on} of {all} mod packs are on.") +
        (firstStart ? " The first start prepares the graphics, which takes several minutes." : "");

    public void OnShown()
    {
        loading = true;
        checkUpd.Checked = Config.Load().CheckForUpdates;
        loading = false;
        play.Enabled = CanPlay;
        if (buildingCache) return;
        setup.Visible = Paths.IsInstalled && !Paths.AssetsReady;
        if (!Paths.IsInstalled) Say("mkvsdc.exe is missing. Put this launcher in the game folder.", Note.Bad);
        else if (!Paths.AssetsReady) Say("The game is not set up yet. You need your own disc image (.iso) and title update 1.");
        else { var packs = ModPacks.List(); Say(ReadyText(packs.Count(p => p.Enabled), packs.Count, !ShaderCache.Present)); }
        if (updText.Text.Length == 0) Have();
    }

    const string NoCheck = "Could not check for updates.";

    /// <summary>The first line of the update row while there is no newer version; the small space beside the tick is too narrow.</summary>
    void Have(string more = "")
    {
        updText.Text = $"You have version {AppVersion.Installed}. {more}".TrimEnd();
        updInfo.Text = "";
    }

    /// <summary>Asks for the latest release; shows the update row when it is newer. Quiet on errors unless asked. Does
    /// nothing (no network call) while the updater is off.</summary>
    public async Task CheckForUpdates(bool manual)
    {
        if (!Updater.Enabled || updating) return;
        if (manual) updInfo.Text = "Checking...";
        try
        {
            latest = await Updater.FetchLatest();
            if (latest.IsNewer)
            {
                updText.Text = $"Version {latest.Version} is out. You have {AppVersion.Installed}.";
                updBtn.Visible = newsBtn.Visible = true;
                updInfo.Text = latest.Game == null ? "No download yet." : "";
                updBtn.Enabled = latest.Game != null;
                upd.PerformLayout();
                UpdateFound?.Invoke(latest);
            }
            else if (manual) { updBtn.Visible = newsBtn.Visible = false; Have("That is the latest one."); upd.PerformLayout(); }
        }
        // Nothing published yet is no fault; neither is a PC without internet.
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { if (manual) Failed("No update found."); }
        catch (Exception ex)
        {
            NativeRenderer.Log("update check: " + ex.Message);
            if (manual) Failed(NoCheck);
        }
        // An update found earlier stays on offer.
        void Failed(string text) { if (updBtn.Visible) updInfo.Text = "Could not check."; else Have(text); }
    }

    async Task RunUpdate()
    {
        var rel = latest;
        if (rel?.Game == null) return;
        if (Updater.GameRunning()) { updInfo.Text = "Close the game first."; return; }
        if (DarkBox.Show(UpdateQuestion(rel.Version, rel.Game.Size / 1048576.0), "Update", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        updating = true; updBtn.Enabled = play.Enabled = false; updBar.Visible = true; updBar.Value = 0;
        upd.PerformLayout();
        try
        {
            updInfo.Text = $"Downloading {rel.Game.Name}...";
            var zip = await Updater.Download(rel.Game, new Progress<double>(f => updBar.Value = (int)Math.Clamp(f * 1000, 0, 1000)), CancellationToken.None);
            updInfo.Text = "Download checked. Replacing files...";
            var res = await Task.Run(() => Updater.Apply(zip, rel.Tag));
            Updater.CleanDownloads();
            updBtn.Visible = newsBtn.Visible = false;
            if (res.RestartExe != null)
            {
                Process.Start(new ProcessStartInfo(res.RestartExe, "--updated") { WorkingDirectory = Paths.Root, UseShellExecute = false });
                Application.Exit();
                return;
            }
            Have("The update is installed.");
            Updated?.Invoke();
        }
        catch (Exception ex)
        {
            NativeRenderer.Log("update failed: " + ex.Message);
            updInfo.Text = "";
            Say("The update was not installed, you can go on playing. " + ex.Message, Note.Bad);
            updBtn.Enabled = true;
        }
        finally { updating = false; updBar.Visible = false; play.Enabled = CanPlay; upd.PerformLayout(); }
    }

    internal static string UpdateQuestion(string version, double mb) =>
        $"Download version {version} ({mb:0} MB) and install it?\n\n" +
        "Your settings, saves, mods and game files stay as they are. The replaced files are kept in the update-backups folder.";

    static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    /// <param name="force">Build the shader cache again even if it looks right.</param>
    async void Launch(bool force = false)
    {
        try
        {
            if (Updater.GameRunning()) { Say("The game is already running."); return; }
            if (ModPacks.Adding) { Say("A mod pack is still being added (Mods page). Press Play again when it is done."); return; }
            if (!NativeRenderer.Available)
            {
                // Native-only: the launcher never starts the emulated renderer. A build without the native renderer
                // compiled in (build.bat nonative / census) is a development build: run mkvsdc.exe by hand.
                Say("This mkvsdc.exe was built without the native renderer, so the launcher can't start it.", Note.Bad);
                return;
            }
            // No fallback. A failed build shows what failed and what to do; the game is not started.
            while (force || !ShaderCache.Current)
            {
                buildingCache = cacheBar.Visible = true; play.Enabled = false;
                Say(CacheBusy);
                ShaderCache.Result? failed;
                try { bool f = force; failed = await Task.Run(() => NativeRenderer.PrepareCache(f)); }
                finally { buildingCache = cacheBar.Visible = false; play.Enabled = CanPlay; }
                Say("");
                if (failed == null) break;
                if (RendererError.ShowCacheFailure(failed) != DialogResult.Retry)
                {
                    Say("The game was not started: the shader cache could not be built. Details are in launcher-native.log.", Note.Bad);
                    return;
                }
                force = true;
            }
            NativeRenderer.PlayFrom(root, () => Launch(true));
        }
        catch (Exception ex)
        {
            Say("Could not start the game: " + ex.Message, Note.Bad);
            play.Enabled = CanPlay;
        }
    }

    /// <summary>A steel-edged panel on the backdrop.</summary>
    sealed class Framed : Panel
    {
        public Framed() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Theme.Bg; }
        protected override void OnPaint(PaintEventArgs e) => Theme.DrawFrame(e.Graphics, ClientRectangle);
    }

    /// <summary>The backdrop with the title: MK against DC, red light against blue, a gold rule and RECOMP below.</summary>
    sealed class Hero : Panel, Theme.IOnBackdrop
    {
        Rectangle area;
        public Rectangle TitleArea { get => area; set { if (area != value) { area = value; Invalidate(); } } }

        public Hero() => SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.PaintBackdrop(g, this);
            if (area.Width < 10 || area.Height < 10) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = Math.Min(area.Height, Theme.S(230)), top = area.Y + (area.Height - h) * 0.55f;
            float cx = area.X + area.Width / 2f, cy = top + h * 0.43f;
            float em = h * 0.80f, vs = em * 0.36f, gap = em * 0.13f;
            float wl = Theme.DisplayWidth("MK", em), wr = Theme.DisplayWidth("DC", em), wv = Theme.DisplayWidth("VS", vs);
            float total = wl + wr + wv + gap * 2, fit = Math.Min(1, area.Width * 0.92f / total);
            em *= fit; vs *= fit; gap *= fit; wl *= fit; wr *= fit; wv *= fit; total *= fit;
            float x = cx - total / 2, xv = x + wl + gap, xr = xv + wv + gap;
            Glow(g, x + wl * 0.45f, cy, wl * 0.95f, em * 0.75f, Color.FromArgb(170, 214, 36, 40));
            Glow(g, xr + wr * 0.55f, cy, wr * 1.05f, em * 0.75f, Color.FromArgb(170, 44, 92, 240));
            using (var l = Theme.DisplayPath("MK", x, cy, em)) Theme.DrawSteelType(g, l, em, Color.FromArgb(255, 58, 8, 12));
            using (var r = Theme.DisplayPath("DC", xr, cy, em)) Theme.DrawSteelType(g, r, em, Color.FromArgb(255, 8, 20, 64));
            using (var v = Theme.DisplayPath("VS", xv, cy, vs)) Theme.DrawSteelType(g, v, vs * 1.3f, Color.FromArgb(255, 10, 12, 16));

            // Gold rules left and right of RECOMP.
            float ry = cy + Theme.CapHeight(em) / 2 + h * 0.145f, rem = em * 0.21f;
            const string word = "RECOMP";
            float ls = rem * 0.22f, ww = word.Sum(c => Theme.DisplayWidth(c.ToString(), rem)) + ls * (word.Length - 1), wx = cx - ww / 2;
            foreach (var c in word) { Theme.DrawDisplay(g, c.ToString(), wx, ry, rem, Color.FromArgb(240, 214, 150)); wx += Theme.DisplayWidth(c.ToString(), rem) + ls; }
            float rule = total / 2 - ww / 2 - rem * 0.7f, th = Math.Max(2, Theme.S(3));
            if (rule > 4)
            {
                var a = new RectangleF(cx - total / 2, ry - th / 2, rule, th);
                var b = new RectangleF(cx + ww / 2 + rem * 0.7f, ry - th / 2, rule, th);
                using (var br = new LinearGradientBrush(RectangleF.Inflate(a, 1, 1), Color.FromArgb(0, Theme.Gold), Theme.Gold, 0f)) g.FillRectangle(br, a);
                using (var br = new LinearGradientBrush(RectangleF.Inflate(b, 1, 1), Theme.Gold, Color.FromArgb(0, Theme.Gold), 0f)) g.FillRectangle(br, b);
            }
        }

        static void Glow(Graphics g, float x, float y, float rx, float ry, Color col)
        {
            using var p = new GraphicsPath();
            p.AddEllipse(x - rx, y - ry, rx * 2, ry * 2);
            using var b = new PathGradientBrush(p) { CenterColor = col, SurroundColors = new[] { Color.FromArgb(0, col) }, FocusScales = new PointF(0.05f, 0.05f) };
            b.SetSigmaBellShape(1f);
            g.FillPath(b, p);
        }
    }
}
