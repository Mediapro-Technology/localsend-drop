using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LocalSendDrop;

/// <summary>
/// Diagnostics: `LocalSendDrop.exe --window-check &lt;folder&gt;` opens every window with sample content on pretend screens
/// from 1366x768 to 4K, at 100 to 300%, saves a picture of each, and lists what is wrong: a window outside its screen, a
/// button outside its window, text taller than its box, a list that can't be scrolled to its end.
/// Windows are drawn invisibly. The same check runs in the tests.
/// With `real` after the folder it uses the monitors of this PC as Windows has them now, and opens the dialogs the way the app
/// does, from the panel, for every pair of monitors. With `live` it keeps windows open for 25 seconds and checks them again each
/// time the scaling changes. tests/window-check.ps1 changes the scaling and runs both.
/// </summary>
static class WindowCheck
{
    internal static readonly int[] Scales = [100, 125, 150, 175, 200, 225, 250, 300];
    internal static readonly Size[] Screens = [new(1366, 768), new(1920, 1080), new(2560, 1440), new(3840, 2160)];

    /// <summary>A screen that isn't there: the taskbar takes 48 of its (scaled) pixels at the bottom, as on Windows 11.</summary>
    internal static ScreenInfo Pretend(Size size, int percent) => new(new(Point.Empty, size),
        new(0, 0, size.Width, size.Height - 48 * percent / 100), 96 * percent / 100);

    public static int Run(string folder, string mode)
    {
        folder = Path.GetFullPath(folder);
        // Its own settings and identity: yours are neither read nor changed. Set before anything looks for them.
        Environment.SetEnvironmentVariable("LSDROP_DATA", Path.Combine(folder, "data"));
        return Start(folder, mode);
    }

    static readonly List<string> Log = [];
    static int _opened, _wrong;

    /// <summary>Counts a window; writes down its faults.</summary>
    static void Report(string file, List<string> faults)
    {
        _opened++;
        if (faults.Count > 0) _wrong++;
        foreach (var f in faults) Log.Add($"FAIL  {file}: {f}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Start(string folder, string mode)
    {
        ApplicationConfiguration.Initialize();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Directory.CreateDirectory(folder);
        Effects.Still = true;
        using (var samples = new Samples())
        {
            if (mode == "real") Real(folder, samples);
            else if (mode == "live") Live(folder, samples);
            else Everything(folder, samples);
        }
        Log.Add($"{(_wrong == 0 ? "PASS" : "FAIL")}  {_opened} windows checked, {_wrong} with faults, {watch.Elapsed.TotalSeconds:0} s");
        foreach (var text in Shortened) Log.Add($"note  shortened somewhere: {text}");
        File.WriteAllLines(Path.Combine(folder, "result.txt"), Log);
        return _wrong == 0 ? 0 : 1;
    }

    static void Everything(string folder, Samples samples)
    {
        foreach (var look in Enum.GetValues<Ui.Look>())
        {
            Ui.SetStyle(look);
            foreach (var size in Screens.Where(s => s.Width != 2560))   // the tests do that one too; a picture of it adds nothing
            foreach (var percent in Scales)
            {
                // The other two looks change colours, corners and fonts, not the layout: three scales show it.
                if (look != Ui.Look.Windows11 && (size.Width != 1920 || percent is not (100 or 150 or 300))) continue;
                ScreenInfo.Pretend = _ => Pretend(size, percent);
                using (var panel = samples.OpenPanel())
                    Report($"menu-{look}-{size.Width}x{size.Height}-{percent}.png", CheckMenu(panel, Path.Combine(folder, $"menu-{look}-{size.Width}x{size.Height}-{percent}.png")));
                foreach (var (name, open) in samples.All)
                {
                    var file = $"{name}-{look}-{size.Width}x{size.Height}-{percent}.png";
                    Report(file, Check(open, Path.Combine(folder, file)));
                }
            }
        }
        ScreenInfo.Pretend = null;
    }

    static string Named(Screen s) => $"{Array.FindIndex(Screen.AllScreens, x => x.DeviceName == s.DeviceName) + 1} at {ScreenInfo.At(Middle(s)).Dpi * 100 / 96}%";
    static Point Middle(Screen s) => new(s.Bounds.Left + s.Bounds.Width / 2, s.Bounds.Top + s.Bounds.Height / 2);

    /// <summary>Every window on every monitor, and the dialogs from a panel on one monitor with the pointer on another.</summary>
    static void Real(string folder, Samples samples)
    {
        Log.Add($"Windows text size {new Windows.UI.ViewManagement.UISettings().TextScaleFactor * 100:0}%, main monitor {Named(Screen.PrimaryScreen!)}");
        foreach (var zone in Screen.AllScreens)
        {
            Settings.Current.Monitor = zone.DeviceName;
            ScreenInfo.Pointer = () => Middle(zone);
            foreach (var (name, open) in samples.All)
            {
                var file = $"{name}, monitor {Named(zone)}.png";
                Report(file, Check(open, Path.Combine(folder, file)));
            }
            using var panel = samples.OpenPanel();
            foreach (var pointer in Screen.AllScreens)
            {
                ScreenInfo.Pointer = () => Middle(pointer);
                foreach (var (name, make) in samples.Dialogs)
                {
                    var file = $"{name} from the panel on {Named(zone)}, pointer on {Named(pointer)}.png";
                    Report(file, CheckDialog(make, panel, Path.Combine(folder, file)));
                }
                var menu = $"menu of the panel on {Named(zone)}, pointer on {Named(pointer)}.png";
                Report(menu, CheckMenu(panel, Path.Combine(folder, menu)));
            }
        }
    }

    /// <summary>Opens a dialog as the app does after a click in the panel: the panel is this app's active window, so it becomes the owner.</summary>
    static List<string> CheckDialog(Func<ScaledForm> make, Form panel, string picture)
    {
        var faults = new List<string>();
        SetActiveWindow(panel.Handle);
        if (GetActiveWindow() != panel.Handle) faults.Add("the panel could not be made the active window");
        using var f = make();
        f.Opacity = 0;
        f.ShowInTaskbar = false;
        using var look = new System.Windows.Forms.Timer { Interval = 60 };
        look.Tick += (_, _) => { look.Stop(); Look(f, faults, picture); f.Close(); };
        f.Shown += (_, _) => look.Start();
        f.ShowDialog();
        return faults;
    }

    /// <summary>A menu with a submenu, as the devices have.</summary>
    static List<string> CheckMenu(Control from, string picture)
    {
        var faults = new List<string>();
        using var menu = Ui.Menu();
        menu.Opacity = 0;
        menu.Items.Add("Ask for a file…");
        var more = new ToolStripMenuItem("Mouse and keyboard");
        more.DropDownItems.Add(new ToolStripMenuItem("It's on the right") { Checked = true });
        more.DropDownItems.Add("Unpair");
        menu.Items.Add(more);
        menu.Show(from, new Point(20, 100));
        more.DropDown.Opacity = 0;
        more.ShowDropDown();
        Application.DoEvents();
        var work = ScreenInfo.At(from.Bounds).Work;
        var want = Ui.Body(Ui.DpiOf(from));
        foreach (var (m, end) in new[] { ((ToolStripDropDown)menu, ""), (more.DropDown, "-sub") })
        {
            if (!work.Contains(m.Bounds)) faults.Add($"menu {m.Bounds} is not inside {work}");
            if (m.Items[0].Font.Size != want.Size) faults.Add($"menu{end} font is {m.Items[0].Font.Size:0} px, not {want.Size:0}");
            Draw(m, faults, Path.ChangeExtension(picture, null) + end + ".png");
        }
        return faults;
    }

    /// <summary>Settings, notes and the panel stay open for 25 seconds; two seconds after each change of scale they must be right again.</summary>
    static void Live(string folder, Samples samples)
    {
        var open = new List<(string Name, ScaledForm Form)>();
        foreach (var s in Screen.AllScreens)
        {
            ScreenInfo.Pointer = () => Middle(s);
            open.Add(("settings", samples.All.First(w => w.Name == "settings").Open()));
            open.Add(("notes", samples.All.First(w => w.Name == "notes").Open()));
        }
        open.Add(("panel closed", samples.All.First(w => w.Name == "panel-closed").Open()));
        open.Add(("panel", samples.All.First(w => w.Name == "panel-holding").Open()));   // holding files, it stays open
        string Scales() => string.Join(" and ", Screen.AllScreens.Select(s => $"{ScreenInfo.At(Middle(s)).Dpi * 100 / 96}%"));
        var (now, since, seen) = ("", Environment.TickCount64, false);
        var end = Environment.TickCount64 + 25_000;
        while (Environment.TickCount64 < end)
        {
            Application.DoEvents();
            Thread.Sleep(20);
            if (Scales() is var scales && scales != now) (now, since, seen) = (scales, Environment.TickCount64, false);
            if (seen || Environment.TickCount64 - since < 2000) continue;
            seen = true;
            for (var i = 0; i < open.Count; i++)
            {
                var file = $"open {open[i].Name} {i + 1}, monitors at {now}.png";
                var faults = new List<string>();
                Look(open[i].Form, faults, Path.Combine(folder, file));
                Report(file, faults);
            }
            Log.Add($"checked with the monitors at {now}");
        }
        foreach (var (_, f) in open) f.Dispose();
    }

    [DllImport("user32.dll")] static extern IntPtr SetActiveWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();

    /// <summary>Opens a window, looks for faults, and saves its picture if <paramref name="picture"/> is given.</summary>
    internal static List<string> Check(Func<ScaledForm> open, string? picture = null)
    {
        var faults = new List<string>();
        ScaledForm f;
        try { f = open(); }
        catch (Exception e) { return [$"did not open: {e.GetType().Name}: {e.Message}"]; }
        using (f)
        {
            Application.DoEvents();
            Look(f, faults, picture);
            // The end of a list that scrolls.
            foreach (var list in f.Controls.OfType<ScrollPanel>())
            {
                list.ScrollTo(int.MaxValue / 2);
                Look(f, faults, picture == null ? null : Path.ChangeExtension(picture, null) + "-end.png");
                var last = list.Controls.OfType<Control>().Where(c => c is Card).Max(c => c.Bottom);
                if (last > list.ClientSize.Height) faults.Add($"the list stops {last - list.ClientSize.Height} px before its end");
                if (list.ClientSize.Height < WindowFit.Scale(90, f.Dpi)) faults.Add($"the list is only {list.ClientSize.Height} px high");
            }
        }
        return [.. faults.Distinct()];
    }

    /// <summary>Texts drawn with "…" because they were too wide: fine for a long name, not for our own words.</summary>
    internal static readonly SortedSet<string> Shortened = [];

    /// <summary>Faults of the window as it is now.</summary>
    internal static void Look(ScaledForm f, List<string> faults, string? picture = null)
    {
        var allowed = f.AllowedNow;
        if (!allowed.Contains(f.Bounds)) faults.Add($"window {f.Bounds} is not inside {allowed}");
        Fits(f, faults);
        Draw(f, faults, picture);
    }

    /// <summary>Draws a window into a picture, listening for text that doesn't fit.</summary>
    static void Draw(Control f, List<string> faults, string? picture)
    {
        Ui.Drawing = (text, font, box, flags) =>
        {
            if (text.Length == 0) return;
            var wraps = flags.HasFlag(TextFormatFlags.WordBreak);
            var need = TextRenderer.MeasureText(text, font, wraps ? new Size(box.Width, int.MaxValue) : Size.Empty, flags & ~TextFormatFlags.EndEllipsis);
            if (!wraps && need.Width > box.Width) Shortened.Add(text);
            if (need.Height > box.Height) faults.Add($"text \"{text}\" is {need.Height} px high in a box of {box.Height}");
        };
        try
        {
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
            if (picture != null) bmp.Save(picture, System.Drawing.Imaging.ImageFormat.Png);
        }
        finally { Ui.Drawing = null; }
    }

    /// <summary>Everything in a window is inside it (in a list: across; it scrolls the other way), and text boxes have the window's font.</summary>
    static void Fits(Control parent, List<string> faults)
    {
        var room = parent.ClientRectangle;
        foreach (Control c in parent.Controls)
        {
            if (!c.Visible) continue;
            var inside = parent is ScrollPanel ? c.Left >= 0 && c.Right <= room.Width : room.Contains(c.Bounds);
            if (!inside) faults.Add($"{c.GetType().Name} \"{c.Text}\" {c.Bounds} is not inside its {parent.GetType().Name} {room.Size}");
            if (c is TextBox && FontPixels(c) is var px && px != (int)Math.Round(Ui.Body(Ui.DpiOf(c)).Size))
                faults.Add($"text box \"{c.Text}\" has a font of {px} px, not {Ui.Body(Ui.DpiOf(c)).Size:0}");
            Fits(c, faults);
        }
    }

    /// <summary>The size of the font Windows draws a control with (Windows Forms can hand it another than the one set).</summary>
    static int FontPixels(Control c)
    {
        var font = new LOGFONT();
        return GetObject(SendMessage(c.Handle, 0x31 /* WM_GETFONT */, 0, 0), Marshal.SizeOf<LOGFONT>(), ref font) == 0 ? 0 : Math.Abs(font.Height);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct LOGFONT
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, Script, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
    }
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetObject(IntPtr obj, int size, ref LOGFONT font);

    /// <summary>Every window that has something in it, filled the way a busy day fills them.</summary>
    internal sealed class Samples : IDisposable
    {
        const string LongName = "Conference Room B, front of house, second machine";
        readonly Identity _id = Identity.LoadOrCreate();
        readonly Discovery _few, _none, _many;
        readonly string _picture = Path.Combine(Identity.DataDir, "Site survey 01.png");

        public Samples()
        {
            _few = new Discovery(_id);
            _none = new Discovery(_id);
            _many = new Discovery(_id);
            using (var bmp = new Bitmap(320, 200))
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.SteelBlue);
                bmp.Save(_picture, System.Drawing.Imaging.ImageFormat.Png);
            }
            // In memory only.
            var s = Settings.Current;
            s.Favorites = ["C3"];
            s.Trusted = ["A1", "B2"];
            s.Groups = [new DeviceGroup { Name = "Design team", Members = ["C3", "B2", "Z9"] }];
            Pairing.UseForTest([new PairedPc { Fingerprint = "A1", Alias = "STUDIO-PC", Edge = Edge.Right }]);
            KvmSync.PeerDisplays["A1"] = [new DisplayInfo(0, new Rectangle(0, 0, 1920, 1080))];
            if (Notes.For("A1").Count == 0)
            {
                Notes.Add("A1", fromMe: false, "Can you send me the floor plan?");
                Notes.Add("A1", fromMe: true, "Sure, sending it now. It's the v3 with the new stairs, and the site survey photos are in the same folder.");
                Notes.Add("A1", fromMe: false, "Got it, thanks!");
            }
            if (History.Latest(1).Count == 0)
                foreach (var (peer, title, ok) in new[] { ("STUDIO-PC", "Site survey 01.png", true), (LongName, "3 files", false) })
                    History.Add(new HistoryEntry { Time = DateTime.UtcNow.AddMinutes(-5), Received = ok, Peer = peer, Paths = [_picture], Title = title, Ok = ok, Error = ok ? null : "declined" });
        }

        /// <summary>The devices around, seen just now (one that isn't seen again drops off the list).</summary>
        void SeeDevices()
        {
            static void Add(Discovery d, string alias, string model, string type, string fp) =>
                d.Upsert(new DeviceInfo { Alias = alias, DeviceModel = model, DeviceType = type, Fingerprint = fp }, IPAddress.Loopback);
            Add(_few, "STUDIO-PC", "Windows", "desktop", "A1");
            Add(_few, "Sara's Pixel 8", "Google", "mobile", "B2");
            Add(_few, LongName, "Mac", "desktop", "C3");
            for (var i = 1; i <= 25; i++) Add(_many, $"PC {i:00}", "Windows", "desktop", $"M{i}");
        }

        public IEnumerable<(string Name, Func<ScaledForm> Open)> All =>
        [
            ("settings", () => Shown(NewSettings())),
            ("panel-closed", () => Panel(_few, null)),
            ("panel", () => Panel(_few, p => p.ShowExpanded())),
            ("panel-empty", () => Panel(_none, p => p.ShowExpanded())),
            ("panel-many", () => Panel(_many, p => p.ShowExpanded())),
            ("panel-holding", () => Panel(_few, p => p.ShowShare([_picture, .. Enumerable.Range(1, 9).Select(i => $@"C:\missing\{i}.pdf")]))),
            ("card-ask", () => Card(c => _ = c.Ask(Request(), CancellationToken.None))),
            ("card-receiving", () => Card(c => { c.Receiving(Request()); c.OnProgress("s", 4_800_000, 10_200_000); })),
            ("card-message", () => Card(c => c.OnMessage("STUDIO-PC", "A1", string.Join(" ", Enumerable.Repeat("Meeting moved to 3 pm, room B. Bring the floor plan.", 8))))),
            ("card-request", () => Card(c => c.OnFileRequest(new FileRequest(LongName, "C3", "127.0.0.1", 53317, "The signed contract from yesterday")))),
            ("card-pair", () => Card(c => _ = c.OnPairRequest("STUDIO-PC", "123 456", CancellationToken.None))),
            ("notes", () => Shown(new NotesForm("A1", LongName, _ => Task.FromResult<string?>(null)))),
            ("qr", () => Shown(new QrForm(QrShare.Start("This PC", [new SendItem("Site survey 01.png", _picture, null)], null)))),
            ("qr-inbox", () => Shown(new QrForm(QrShare.Start("This PC", [], null, upload: true)))),
            ("prompt", () => Shown(new PromptForm("Ask STUDIO-PC for a file", "Optional: say what you need", "Ask"))),
            ("pair-edge", () => Shown(new EdgeForm("STUDIO-PC"))),
            ("pair-code", () => Shown(new CodeForm("STUDIO-PC", "123 456"))),
            ("sharing-bar", () => Shown(new SharingBar(ScreenInfo.At(Point.Empty).Bounds))),
            ("screen-viewer", () => Shown(new ScreenViewer(new ScreenOffer("STUDIO-PC", "A1", "127.0.0.1", 9, "x"), _id))),
        ];

        IncomingRequest Request() => new()
        {
            SessionId = "s", SenderAlias = "STUDIO-PC", SenderIp = "127.0.0.1", SenderFingerprint = "A1",
            Files =
            [
                new("1", "Site survey 01.png", 4_200_000, null, null, Thumbs.DataUri(_picture)),
                new("2", "Floor plan v3, with the new stairs and the changes from Tuesday.pdf", 6_000_000, null, null),
            ],
        };

        SettingsForm NewSettings()
        {
            SeeDevices();
            return new(true, () => Task.FromResult(false), _ => Task.CompletedTask,
                new PcAccess(() => _few.Devices, fp => fp == "A1", _ => { }, (_, _) => { }));
        }

        static ScaledForm Shown(ScaledForm f)
        {
            f.Opacity = 0;
            f.ShowInTaskbar = false;
            f.Show();
            return f;
        }

        ScaledForm Panel(Discovery d, Action<DropPanel>? then)
        {
            SeeDevices();
            var p = new DropPanel(_id, d, (_, _) => { }) { Opacity = 0 };
            p.Show();
            then?.Invoke(p);
            p.Opacity = 0;
            return p;
        }

        public DropPanel OpenPanel() => (DropPanel)Panel(_few, p => p.ShowExpanded());

        /// <summary>The windows the app opens with ShowDialog, not opened yet.</summary>
        public IEnumerable<(string Name, Func<ScaledForm> Make)> Dialogs =>
        [
            ("settings", NewSettings),
            ("prompt", () => new PromptForm("Ask STUDIO-PC for a file", "Optional: say what you need", "Ask")),
            ("pair-edge", () => new EdgeForm("STUDIO-PC")),
        ];

        static ScaledForm Card(Action<IncomingCard> show)
        {
            var c = new IncomingCard { Opacity = 0 };
            show(c);
            return c;
        }

        public void Dispose()
        {
            _few.Dispose();
            _none.Dispose();
            _many.Dispose();
        }
    }
}
