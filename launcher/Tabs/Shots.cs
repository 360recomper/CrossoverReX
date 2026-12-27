using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MKVSDCLauncher.Tabs;

/// <summary>
/// Hidden option for UI checks: MKvsDC Launcher.exe --screenshot-all &lt;dir&gt; [percent] [full|small]. Opens the launcher
/// window, shows every page, state and dialog in turn and saves a PNG of each. The number simulates that Windows display
/// scale on any PC (Theme.Sim); "small" uses the smallest window. Never starts the game and writes nothing but the PNGs.
/// Everything is rendered off-screen (-32000,-32000), never activated, no taskbar button; PNGs come from PrintWindow.
/// </summary>
static class Shots
{
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT r, int size);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rc, IntPtr rgn, uint flags);
    static readonly Point Off = new(-32000, -32000);

    public static int Run(string dir, int pct, bool small)
    {
        Directory.CreateDirectory(dir);
        int rc = 0;
        var form = new MainForm(false, preview: true) { StartPosition = FormStartPosition.Manual, ShowInTaskbar = false, Location = Off };
        if (small) { form.MinimumSize = Size.Empty; form.Size = form.SizeForTests(740, 460); }
        else { form.MinimumSize = Size.Empty; form.Size = form.SizeForTests(1000, 700); }
        form.Shown += async (_, _) =>
        {
            try { await Go(form, dir, small ? $"{pct}s" : $"{pct}", small); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(dir, $"{pct}{(small ? "s" : "")}-error.txt"), ex.ToString()); rc = 1; }
            form.Close();
        };
        Application.Run(form);
        return rc;
    }

    static int n;

    static async Task Go(MainForm form, string dir, string tag, bool small)
    {
        string P(string name) => Path.Combine(dir, $"{tag}-{++n:00}-{name}.png");
        var nav = form.Nav;
        await Settle();
        async Task Snap(string name) { await Settle(); Capture(form, P(name)); }
        for (int i = 0; i < form.Tabs.Count; i++)
        {
            var t = form.Tabs[i];
            nav.SelectedIndex = i;
            var slug = t.Title.ToLowerInvariant();
            await Snap(slug);
            if (Scroller(t.View) is { } sc)
            {
                sc.AutoScrollPosition = new Point(0, sc.DisplayRectangle.Height);
                await Snap(slug + "-bottom");
                sc.AutoScrollPosition = Point.Empty;
            }
            switch (t)
            {
                case PlayTab play:
                    foreach (var s in new[] { "ready", "hover", "building", "error", "update", "updating", "offline" }) { play.Preview(s); await Snap("play-" + s); }
                    break;
                case SetupTab setup:
                    foreach (var s in new[] { "new", "copying", "preparing", "error", "tool-gone", "done" }) { setup.Preview(s); await Snap("setup-" + s); }
                    break;
                case ModsTab mods:
                    foreach (var s in new[] { "some-off", "many", "empty", "error", "adding", "added" }) { mods.Preview(s); await Snap("mods-" + s); }
                    break;
                case SettingsTab set: set.Preview("saved"); await Snap("settings-saved"); break;
            }
        }
        // The marks a keyboard user sees.
        Theme.ForceCues = true;
        async Task Focused(string page, Action focus) { nav.SelectedIndex = form.Tabs.ToList().FindIndex(t => t.Title == page); focus(); await Snap("focus-" + page.ToLowerInvariant()); }
        nav.FocusMenu(); await Settle();   // the first focus of a window that was never active gets lost
        await Focused("Play", () => ((PlayTab)form.Tabs[0]).FocusPlay());
        await Focused("Setup", nav.FocusMenu);
        await Focused("Mods", () => form.Tabs.OfType<ModsTab>().First().FocusList());
        await Focused("Settings", () => form.Tabs.OfType<SettingsTab>().First().FocusFirst());
        Theme.ForceCues = false;
        if (small) return;

        var boxes = new (string Name, string Text, string Caption, MessageBoxButtons B, MessageBoxIcon I)[]
        {
            ("box-update", PlayTab.UpdateQuestion("9.9", 212), "Update", MessageBoxButtons.OKCancel, MessageBoxIcon.Question),
            ("box-updated", "Updated to version 9.9. The replaced files are in the update-backups folder.", Branding.LauncherTitle, MessageBoxButtons.OK, MessageBoxIcon.None),
            ("box-credits", Credits.Text, "Credits", MessageBoxButtons.OK, MessageBoxIcon.None),
        };
        foreach (var b in boxes)
        {
            using var f = DarkBox.Create(b.Text, b.Caption, b.B, b.I);
            ShowOff(f);
            await Settle();
            Capture(f, P(b.Name));
            f.Close();
        }
        // Native-only: the renderer error dialog (replaces the old fallback-to-Emulated box), cache build and device.
        var errs = new (string Name, string Text, string? Gpu)[]
        {
            ("box-renderer-cache", RendererError.CacheText(new ShaderCache.Result(false,
                "XenosRecomp.exe, which translates the shaders, failed (exit code 0x7).", 4)), "NVIDIA GeForce RTX 4060 Laptop GPU"),
            ("box-renderer-tool", RendererError.CacheText(new ShaderCache.Result(false, ShaderCache.TranslatorGoneText, 4, true)), null),
            ("box-renderer-device", RendererError.GameText(NativeRenderer.DeviceFailedExitCode, new Dictionary<string, string>
            {
                ["what"] = "Direct3D 12 device creation failed: no graphics card accepted a Direct3D 12 device (feature level 12_0 or newer, shader model 6)",
                ["gpu"] = "Intel(R) HD Graphics 4000 (vendor 0x8086, 128 MB)", ["feature_level"] = "11_0",
                ["log"] = @"C:\Games\MKVSDC\mkvsdc.log",
            }), "Intel(R) HD Graphics 4000"),
        };
        foreach (var e in errs)
        {
            using var f = DarkBox.Create(e.Text, RendererError.Caption, MessageBoxIcon.Error, RendererError.Buttons(e.Gpu, NativeRenderer.LogFile, e.Gpu != null));
            ShowOff(f);
            await Settle();
            Capture(f, P(e.Name));
            f.Close();
        }
    }

    /// <summary>Shown off-screen without taking focus from whatever the user is doing.</summary>
    static void ShowOff(Form d)
    {
        d.ShowInTaskbar = false;
        d.TopMost = false;
        d.StartPosition = FormStartPosition.Manual;
        d.Location = Off;
        ShowWindow(d.Handle, 4);   // SW_SHOWNOACTIVATE
    }

    static async Task Settle(int ms = 250)
    {
        Application.DoEvents();
        await Task.Delay(ms);
        Application.DoEvents();
    }

    static IEnumerable<Control> All(Control c)
    {
        foreach (Control k in c.Controls) { yield return k; foreach (var x in All(k)) yield return x; }
    }

    /// <summary>The page's scrolling column when it has more content than fits.</summary>
    static ScrollableControl? Scroller(Control view) =>
        new[] { view }.Concat(All(view)).OfType<ScrollableControl>().FirstOrDefault(s => s.AutoScroll && s.Visible && s.VerticalScroll.Visible);

    /// <summary>The launcher's mark as an icon file with the usual sizes (PNG entries).</summary>
    public static void MakeIcon(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pngs = sizes.Select(z =>
        {
            // Drawn larger and reduced: smoother at small sizes.
            int k = Math.Max(1, 512 / z);
            using var big = new Bitmap(z * k, z * k, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(big)) Theme.DrawMark(g, new RectangleF(k * z * 0.01f, k * z * 0.01f, k * z * 0.98f, k * z * 0.98f));
            using var bmp = new Bitmap(z, z, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(big, 0, 0, z, z);
            }
            using var m = new MemoryStream();
            bmp.Save(m, ImageFormat.Png);
            return m.ToArray();
        }).ToArray();
        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int at = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            byte z = (byte)(sizes[i] == 256 ? 0 : sizes[i]);
            w.Write(z); w.Write(z); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(pngs[i].Length); w.Write(at);
            at += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }

    /// <summary>The first PrintWindow after a page or dialog change can come back half painted off-screen, so print twice and keep the second.</summary>
    static void Capture(Form f, string path)
    {
        CaptureOnce(f, null);
        System.Threading.Thread.Sleep(120); Application.DoEvents();
        CaptureOnce(f, path);
    }

    static void CaptureOnce(Form f, string? path)
    {
        for (int i = 0; i < 3; i++) { f.Invalidate(true); f.Update(); f.Refresh(); RedrawWindow(f.Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0100 | 0x0400); Application.DoEvents(); System.Threading.Thread.Sleep(40); Application.DoEvents(); }
        GetWindowRect(f.Handle, out var w);
        using var full = new Bitmap(w.R - w.L, w.B - w.T, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(full))
        {
            var hdc = g.GetHdc();
            try { PrintWindow(f.Handle, hdc, 2); }   // PW_RENDERFULLCONTENT: works for off-screen windows
            finally { g.ReleaseHdc(hdc); }
        }
        if (path == null) return;
        // crop the invisible resize borders to the visible frame (DWMWA_EXTENDED_FRAME_BOUNDS)
        var crop = new Rectangle(0, 0, full.Width, full.Height);
        if (DwmGetWindowAttribute(f.Handle, 9, out var rc, Marshal.SizeOf<RECT>()) == 0)
        {
            var vis = Rectangle.Intersect(crop, new Rectangle(rc.L - w.L, rc.T - w.T, rc.R - rc.L, rc.B - rc.T));
            if (vis.Width > 0 && vis.Height > 0) crop = vis;
        }
        using var bmp = full.Clone(crop, PixelFormat.Format32bppArgb);
        bmp.Save(path, ImageFormat.Png);
    }
}
