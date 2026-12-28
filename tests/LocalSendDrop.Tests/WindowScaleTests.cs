using System.Runtime.InteropServices;
using LocalSendDrop;
using Xunit;

/// <summary>Real windows (invisible), driven with the messages Windows sends when a window changes to another scale.</summary>
[Collection("windows")]
public class WindowScaleTests
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref RECT r);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    const int EnterSizeMove = 0x0231, ExitSizeMove = 0x0232, DisplayChange = 0x007E;

    static readonly ScreenInfo Main = new(new(0, 0, 1920, 1080), new(0, 0, 1920, 1032), 96);
    static readonly ScreenInfo Side = new(new(1920, 0, 2560, 1440), new(1920, 0, 2560, 1368), 144);

    static SettingsForm Settings_() => new(true, () => Task.FromResult(false), _ => Task.CompletedTask) { Opacity = 0, ShowInTaskbar = false };

    /// <summary>Lets the window's own checks run, until it is as expected or the time is up.</summary>
    static void Pump(Func<bool> until, int ms = 3000)
    {
        var end = Environment.TickCount64 + ms;
        while (!until() && Environment.TickCount64 < end) { Application.DoEvents(); Thread.Sleep(10); }
    }

    /// <summary>Runs on a UI thread of its own: windows need one.</summary>
    internal static void OnUi(Action test)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            Effects.Still = true;
            try { test(); } catch (Exception e) { error = e; }
            finally { ScreenInfo.Pretend = null; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>What Windows sends when the window changes to another scale, with the size WinForms had cached.</summary>
    static void SendDpiChange(Form f, int dpi, Rectangle suggested)
    {
        var r = new RECT { L = suggested.Left, T = suggested.Top, R = suggested.Right, B = suggested.Bottom };
        SendMessage(f.Handle, 0x02E0, dpi | (dpi << 16), ref r);
    }

    [Fact]
    public void Settings_keeps_its_size_when_a_scale_change_brings_back_the_default_300_by_300() => OnUi(() =>
    {
        // Seen on 2.7.9: panel on a 100% monitor, main monitor at 150%. The resize in OnLoad set off a scale
        // change that carried the form's old size, and Settings stayed a 300x300 stub with cut text.
        using var f = new SettingsForm(true, () => Task.FromResult(false), _ => Task.CompletedTask) { Opacity = 0, ShowInTaskbar = false };
        f.Show();
        Application.DoEvents();
        var opened = f.Size;
        Assert.True(opened.Width > 400 && opened.Height > 400, $"opened at {opened}");

        SendDpiChange(f, f.DeviceDpi == 96 ? 144 : 96, new Rectangle(f.Left, f.Top, 300, 300));
        Application.DoEvents();

        Assert.True(f.Width > 400 && f.Height > 400, $"shrank from {opened} to {f.Size}");
    });

    /// <summary>Every window, filled, on a small, a middle and a big screen at every scale Windows offers up to 300%.</summary>
    [Theory]
    [InlineData(1366, 768)]
    [InlineData(2560, 1440)]
    [InlineData(3840, 2160)]
    public void Every_window_opens_whole_and_readable(int width, int height) => OnUi(() =>
    {
        using var samples = new WindowCheck.Samples();
        var faults = new List<string>();
        // The small screen is the hard one: every scale. The others at four (--window-check does the rest).
        foreach (var percent in width == 1366 ? WindowCheck.Scales : [100, 150, 200, 300])
        {
            ScreenInfo.Pretend = _ => WindowCheck.Pretend(new Size(width, height), percent);
            foreach (var (name, open) in samples.All)
                faults.AddRange(WindowCheck.Check(open).Select(f => $"{name} at {percent}%: {f}"));
        }
        Assert.True(faults.Count == 0, string.Join(Environment.NewLine, faults.Take(20)));
    });

    /// <summary>A new window must keep the rule too: it has to use the base class that does, and be in the check above.</summary>
    [Fact]
    public void No_window_is_left_out() => OnUi(() =>
    {
        var windows = typeof(SettingsForm).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Form)) && !t.IsAbstract).ToList();
        Assert.All(windows, t => Assert.True(t.IsSubclassOf(typeof(ExactForm)) || t == typeof(ExactForm), $"{t.Name} is a plain Form: use ScaledForm (or ExactForm)"));

        ScreenInfo.Pretend = _ => Main;
        using var samples = new WindowCheck.Samples();
        var opened = new HashSet<Type>();
        foreach (var (_, open) in samples.All) using (var f = open()) opened.Add(f.GetType());
        Assert.Empty(windows.Where(t => t.IsSubclassOf(typeof(ScaledForm)) && !opened.Contains(t)).Select(t => t.Name));
    });

    [Fact]
    public void Its_screen_is_unplugged_it_comes_back_at_the_other_screens_scale() => OnUi(() =>
    {
        var screens = new List<ScreenInfo> { Main, Side };
        ScreenInfo.Pretend = p => screens.FirstOrDefault(s => s.Bounds.Contains(p), screens[0]);
        using var f = Settings_();
        f.Show();
        f.PlaceAt(new Rectangle(2500, 100, 1020, 1200));
        SendMessage(f.Handle, DisplayChange, 0, 0);
        Pump(() => f.Dpi == 144);
        Assert.Equal(144, f.Dpi);
        Assert.True(Side.Work.Contains(f.Bounds), $"{f.Bounds}");

        screens.Remove(Side);
        SendMessage(f.Handle, DisplayChange, 0, 0);
        Pump(() => f.Dpi == 96);

        Assert.Equal(96, f.Dpi);
        Assert.True(Main.Work.Contains(f.Bounds), $"{f.Bounds} is not on the screen that's left");
        Assert.Empty(Faults(f));
    });

    [Fact]
    public void Its_screen_changes_scale_or_gets_smaller_it_fits_again() => OnUi(() =>
    {
        var now = Main;
        ScreenInfo.Pretend = _ => now;
        using var f = Settings_();
        f.Show();
        foreach (var next in new[] { WindowCheck.Pretend(new(1920, 1080), 200), WindowCheck.Pretend(new(1024, 768), 100), WindowCheck.Pretend(new(3840, 2160), 300) })
        {
            now = next;
            SendMessage(f.Handle, DisplayChange, 0, 0);
            Pump(() => Faults(f).Count == 0 && f.Dpi <= next.Dpi && f.Dpi >= Math.Min(next.Dpi, 150));
            Assert.Empty(Faults(f));
        }
        Assert.Equal(288, f.Dpi);
    });

    [Fact]
    public void Something_else_makes_it_tiny_it_is_put_right() => OnUi(() =>
    {
        ScreenInfo.Pretend = _ => Main;
        using var f = Settings_();
        f.Show();
        Application.DoEvents();
        var size = f.Size;
        SetWindowPos(f.Handle, 0, 5, 5, 300, 300, 0x0014);   // NOZORDER | NOACTIVATE
        Assert.Equal(new Size(300, 300), f.Size);
        Pump(() => f.Size == size);
        Assert.Equal(size, f.Size);
        Assert.Empty(Faults(f));
    });

    [Fact]
    public void Dragged_to_a_screen_with_another_scale_it_ends_up_whole() => OnUi(() =>
    {
        ScreenInfo.Pretend = p => p.X < 1920 ? Main : Side;
        using var f = Settings_();
        f.Show();
        SendMessage(f.Handle, EnterSizeMove, 0, 0);
        // The pointer has it half below the edge of the other screen.
        SendDpiChange(f, 144, new Rectangle(3900, 900, 1020, 1230));
        Assert.Equal(144, f.Dpi);
        SendMessage(f.Handle, ExitSizeMove, 0, 0);
        Assert.True(Side.Work.Contains(f.Bounds), $"{f.Bounds}");
        Assert.Empty(Faults(f));
    });

    [Fact]
    public void An_unplugged_monitor_in_the_settings_and_a_strange_corner_open_as_usual() => OnUi(() =>
    {
        ScreenInfo.Pretend = _ => Main;
        var bad = Settings.Parse("""{"Corner":"Middle","Monitor":"\\\\.\\DISPLAY99"}""");
        Assert.Equal("""\\.\DISPLAY99""", bad.Monitor);
        var s = Settings.Current;
        var (corner, monitor) = (s.Corner, s.Monitor);
        (s.Corner, s.Monitor) = (bad.Corner, bad.Monitor);
        try
        {
            using var samples = new WindowCheck.Samples();
            foreach (var (name, open) in samples.All) Assert.True(WindowCheck.Check(open) is { Count: 0 } , name);
        }
        finally { (s.Corner, s.Monitor) = (corner, monitor); }
    });

    [Theory]
    [InlineData("TopLeft")]
    [InlineData("TopRight")]
    [InlineData("BottomLeft")]
    [InlineData("BottomRight")]
    [InlineData("TopCenter")]
    public void The_panel_and_the_cards_fit_in_every_corner(string corner) => OnUi(() =>
    {
        var s = Settings.Current;
        var (before, style) = (s.Corner, s.ZoneStyle);
        s.Corner = corner;
        try
        {
            using var samples = new WindowCheck.Samples();
            foreach (var zone in new[] { "Strip", "Mouth" })
            foreach (var percent in new[] { 100, 300 })
            {
                s.ZoneStyle = zone;
                ScreenInfo.Pretend = _ => WindowCheck.Pretend(new Size(1366, 768), percent);
                foreach (var (name, open) in samples.All.Where(w => w.Name.StartsWith("panel") || w.Name.StartsWith("card-message")))
                {
                    var faults = WindowCheck.Check(open);
                    Assert.True(faults.Count == 0, $"{name}, {zone} at {percent}%: {string.Join("; ", faults)}");
                }
            }
        }
        finally { (s.Corner, s.ZoneStyle) = (before, style); }
    });

    [Fact]
    public void An_exact_window_never_takes_a_suggested_size() => OnUi(() =>
    {
        using var f = new ExactForm { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Opacity = 0, ShowInTaskbar = false };
        f.Show();
        var r = new Rectangle(0, 0, 1920, 1080);
        f.PlaceAt(r);
        SendDpiChange(f, f.DeviceDpi == 96 ? 144 : 96, new Rectangle(0, 0, 300, 300));
        Assert.Equal(r, f.Bounds);
    });

    static List<string> Faults(ScaledForm f)
    {
        var faults = new List<string>();
        WindowCheck.Look(f, faults);
        return faults;
    }
}
