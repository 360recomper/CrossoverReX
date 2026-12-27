using System.Globalization;

namespace MKVSDCLauncher.Tabs;

/// <summary>The game options that live in mkvsdc.toml. Each change rewrites only its own line. Only options this game
/// really has (cvars that exist in the MKvsDC build): mkvsdc_native_scale (src/native/ufc_resources.cpp),
/// mkvsdc_native_adapter (src/reblue/gpu/device.cpp), mkvsdc_native_upscale (src/reblue/gpu/present.cpp) and the SDK's
/// fullscreen / pause_on_focus_loss (ui/window.cpp). A fight frame-rate row comes when WP1 allows one; UFC's photo
/// mode, gameplay, unlock, roster and music rows have no MKvsDC counterpart.</summary>
public class SettingsTab : ILauncherTab
{
    readonly Panel root = new() { BackColor = Theme.Bg };
    readonly Stack col = new() { Dock = DockStyle.Fill };
    readonly StatusStripe status = new();
    bool loading;

    readonly DarkCombo scale = new();
    // Graphics card. gpuValues[i] is what item i writes ("" = Automatic).
    readonly DarkCombo gpu = new();
    readonly List<string> gpuValues = new();
    readonly Dictionary<string, DarkCheck> checks = new();
    readonly Dictionary<string, (DarkCombo box, string[] values, string def)> choices = new();

    public string Title => "Settings";
    public Control View => root;

    /// <summary>mkvsdc_native_scale: a multiple of 1280x720 in steps of 0.25 up to 4; 0 (the cvar's default) = the SDK's
    /// resolution_scale, which is 1.</summary>
    public const string ScaleKey = "mkvsdc_native_scale";
    static readonly string[] ScaleNames = { "1x (720p, original)", "1.5x (1080p)", "2x (1440p)", "3x (4K)" };
    static readonly double[] ScaleValues = { 1.0, 1.5, 2.0, 3.0 };

    public SettingsTab()
    {
        col.Controls.Add(Ui.Text("Changes are saved at once and count from the next start of the game. In the game, F4 opens the same settings."));

        col.Controls.Add(new Heading("Graphics"));
        scale.Items.AddRange(ScaleNames);
        scale.SelectedIndexChanged += (_, _) =>
        {
            if (loading || scale.SelectedIndex < 0) return;
            var v = ScaleValues[scale.SelectedIndex].ToString("0.0#", CultureInfo.InvariantCulture);
            Write(t => t.Set(ScaleKey, v));
        };
        col.Controls.Add(new SettingRow("Resolution", "Higher is sharper and needs a faster graphics card.", scale));
        // Native-only: no Renderer or Graphics backend rows; the launcher always starts the Direct3D 12 renderer.
        gpu.SelectedIndexChanged += (_, _) =>
        {
            if (loading || gpu.SelectedIndex < 0) return;
            var v = gpuValues[gpu.SelectedIndex];
            Write(t => t.SetStr(Gpu.TomlKey, v));
        };
        col.Controls.Add(new SettingRow("Graphics card", "Automatic takes the faster card in PCs that have two.", gpu));
        col.Controls.Add(Choice("mkvsdc_native_upscale", "Fit to the window", "How a smaller picture is enlarged. AMD FSR 1 is sharper, Bilinear is softer. Automatic uses FSR 1 only when the picture is smaller than the window.",
            new[] { "Automatic (default)", "Bilinear", "Always AMD FSR 1" }, new[] { "auto", "bilinear", "fsr" }, "auto"));

        col.Controls.Add(new Heading("Window"));
        col.Controls.Add(Check("fullscreen", "Full screen", true, "Off: the game runs in a window."));
        col.Controls.Add(Check("pause_on_focus_loss", "Mute in the background", false, "No sound while you use another window. The game itself keeps running."));

        col.Controls.Add(new Heading("Controls"));
        col.Controls.Add(Choice("mkvsdc_movement", "Movement", "Original: jump and duck on the D-pad, side step with the left stick.\n" +
            "Cleaner stick: the same, without side steps by accident.\n" +
            "Everything on the stick: tap up or down to side step, hold up to jump, hold down to duck. The D-pad works as before.",
            new[] { "Original (default)", "Cleaner stick", "Everything on the stick" }, new[] { "original", "clean", "stick" }, "original"));

        col.Controls.Add(new Heading("Fighters"));
        col.Controls.Add(Check("mkvsdc_select_grid", "Show extra fighters on the select screen", true, "Off: they are in the hidden row that RB opens, as in the original."));

        root.Controls.Add(col);
        root.Controls.Add(status);
    }

    /// <summary>Automatic, then every card Windows lists. A saved name that isn't listed (another PC, a
    /// removed card) is kept as its own item, so opening Settings never changes it.</summary>
    void LoadGpus(Toml t)
    {
        var saved = t.GetStr(Gpu.TomlKey, "");
        gpu.Items.Clear();
        gpuValues.Clear();
        gpu.Items.Add("Automatic (default)");
        gpuValues.Add("");
        foreach (var n in Gpu.AdapterNames()) { gpu.Items.Add(n); gpuValues.Add(n); }
        if (saved.Length > 0 && !gpuValues.Contains(saved)) { gpu.Items.Add(saved + " (not found)"); gpuValues.Add(saved); }
        gpu.SelectedIndex = Math.Max(0, gpuValues.IndexOf(saved));
    }

    /// <summary>The list item for a saved mkvsdc_native_scale: the nearest offered step; 0, missing or unreadable = 1x.</summary>
    public static int ScaleIndex(string? saved)
    {
        if (!double.TryParse(saved, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0) return 0;
        int best = 0;
        for (int i = 1; i < ScaleValues.Length; i++)
            if (Math.Abs(ScaleValues[i] - v) < Math.Abs(ScaleValues[best] - v)) best = i;
        return best;
    }

    Control Check(string key, string text, bool def, string hint)
    {
        var cb = new DarkCheck { Text = text, Tag = def };
        cb.CheckedChanged += (_, _) => { if (!loading) Write(t => t.Set(key, cb.Checked)); };
        checks[key] = cb;
        return new SettingRow("", hint, cb);
    }

    /// <summary>A list whose items write a string value.</summary>
    Control Choice(string key, string label, string hint, string[] names, string[] values, string def)
    {
        var box = new DarkCombo();
        box.Items.AddRange(names);
        box.SelectedIndexChanged += (_, _) =>
        {
            if (loading) return;
            var v = values[box.SelectedIndex];
            Write(t => t.SetStr(key, v));
        };
        choices[key] = (box, values, def);
        return new SettingRow(label, hint, box);
    }

    /// <summary>Name and explanation on the left, the list on the right (below them where there is little room). A check
    /// box carries its own name, with the explanation under it.</summary>
    sealed class SettingRow : Panel
    {
        readonly TextBlock name, hint;
        readonly Control box;

        public SettingRow(string label, string text, Control box)
        {
            this.box = box;
            DoubleBuffered = true;
            BackColor = Theme.Bg;
            Margin = new Padding(0, 0, 0, Theme.S(12));
            name = Ui.Text(label, true);
            hint = Ui.Text(text);
            if (label.Length > 0) box.AccessibleName = label;
            box.AccessibleDescription = text;
            Controls.AddRange(new[] { name, box, hint });
        }

        static bool Wide(int w) => w >= Theme.S(520);

        int Place(int w, bool apply)
        {
            void Put(Control c, int x, int y, int cw, int ch) { if (apply) c.SetBounds(x, y, cw, ch); }
            if (box is DarkCheck)
            {
                var s = box.GetPreferredSize(Size.Empty);
                int hx = Theme.S(33), hh = hint.GetPreferredSize(new Size(w - hx, 0)).Height;
                Put(box, 0, 0, Math.Min(w, s.Width), s.Height);
                Put(hint, hx, s.Height, w - hx, hh);
                return s.Height + hh;
            }
            int bw = Wide(w) ? Theme.S(240) : Math.Min(w, Theme.S(320)), bh = box.Height, tw = Wide(w) ? w - bw - Theme.S(24) : w;
            int nh = name.GetPreferredSize(new Size(tw, 0)).Height, th = hint.GetPreferredSize(new Size(tw, 0)).Height, gap = Theme.S(3);
            Put(name, 0, 0, tw, nh);
            Put(hint, 0, nh + gap, tw, th);
            int left = nh + gap + th;
            if (Wide(w)) { Put(box, w - bw, 0, bw, bh); return Math.Max(left, bh); }
            Put(box, 0, left + Theme.S(6), bw, bh);
            return left + Theme.S(6) + bh;
        }

        public override Size GetPreferredSize(Size p) => new(p.Width, Place(p.Width, false));
        protected override void OnLayout(LayoutEventArgs e) => Place(Width, true);
    }

    void Write(Action<Toml> edit)
    {
        try
        {
            var t = new Toml(); edit(t); t.Save();
            status.Show(Updater.GameRunning() ? "Saved. The game is running: it counts from the next start." : "Saved.", Note.Good);
        }
        catch (Exception ex) { status.Show("Could not save mkvsdc.toml: " + ex.Message, Note.Bad); }
    }

    /// <summary>--screenshot-all.</summary>
    internal void Preview(string state) => status.Show(state == "saved" ? "Saved." : "", Note.Good);
    internal void FocusFirst() => gpu.Focus();

    public void OnShown()
    {
        loading = true;
        try { Fill(new Toml()); status.Show(""); }
        catch (Exception ex) { status.Show("Could not read mkvsdc.toml: " + ex.Message, Note.Bad); }
        finally { loading = false; }
    }

    void Fill(Toml t)
    {
        foreach (var (k, cb) in checks) cb.Checked = t.GetBool(k, (bool)cb.Tag!);
        scale.SelectedIndex = ScaleIndex(t.Get(ScaleKey));
        LoadGpus(t);
        foreach (var (k, c) in choices)
        {
            int i = Array.IndexOf(c.values, t.GetStr(k, c.def));
            c.box.SelectedIndex = i >= 0 ? i : Array.IndexOf(c.values, c.def);
        }
    }
}
