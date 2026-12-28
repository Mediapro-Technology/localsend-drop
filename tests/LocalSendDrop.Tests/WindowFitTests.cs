using LocalSendDrop;
using Xunit;

/// <summary>The size of a window, as plain sums: any screen, any scale, any nonsense.</summary>
public class WindowFitTests
{
    public static IEnumerable<object[]> ScreensAndScales() =>
        from size in new[] { new Size(1024, 768), new(1366, 768), new(1920, 1080), new(1080, 1920), new(2560, 1440), new(3840, 2160) }
        from percent in new[] { 100, 125, 150, 175, 200, 225, 250, 300, 350, 500 }
        select new object[] { size.Width, size.Height, percent };

    static Func<int, Size, Size> Fixed(int w, int h) => (dpi, _) => new(WindowFit.Scale(w, dpi), WindowFit.Scale(h, dpi));

    [Theory, MemberData(nameof(ScreensAndScales))]
    public void Fits_the_room_and_keeps_its_shape(int width, int height, int percent)
    {
        var screen = new ScreenInfo(new(0, 0, width, height), new(0, 0, width, height - 48 * percent / 100), 96 * percent / 100);
        var (dpi, size) = WindowFit.Solve(screen, 24, Fixed(560, 380));

        Assert.True(size.Width <= screen.Work.Width && size.Height <= screen.Work.Height, $"{size} in {screen.Work}");
        Assert.InRange(dpi, WindowFit.SmallestDpi, screen.Dpi);
        // Never cut: what it got is what it needs at the scale it's drawn at.
        Assert.Equal(new Size(WindowFit.Scale(560, dpi), WindowFit.Scale(380, dpi)), size);
        // Smaller than the screen's own scale only if there is no room for that.
        if (dpi < screen.Dpi)
        {
            var full = Fixed(560, 380)(screen.Dpi, default);
            var room = WindowFit.Room(screen.Work, WindowFit.Scale(24, screen.Dpi));
            Assert.True(full.Width > room.Width || full.Height > room.Height);
        }
    }

    [Theory]
    [InlineData(1366, 768, 96)]      // no working area reported yet
    [InlineData(0, 0, 96)]
    [InlineData(-5, -5, 96)]
    [InlineData(1920, 1080, 0)]
    [InlineData(1920, 1080, -96)]
    [InlineData(1920, 1080, 1_000_000)]
    [InlineData(int.MaxValue, int.MaxValue, 96)]
    public void Nonsense_from_the_screen_still_gives_a_window(int width, int height, int dpi)
    {
        var (scale, size) = WindowFit.Solve(new(new(0, 0, width, height), new(0, 0, width, height), dpi), 24, Fixed(560, 380));
        Assert.InRange(scale, WindowFit.SmallestDpi, WindowFit.LargestDpi);
        Assert.True(size.Width >= 1 && size.Height >= 1);
        if (width > 600 && dpi is > 0 and < 300) Assert.True(size.Width >= 400 && size.Height >= 270, $"{size}");
    }

    [Theory]
    [InlineData(int.MaxValue, int.MaxValue)]
    [InlineData(0, 0)]
    [InlineData(-300, -300)]
    [InlineData(1, 100_000)]
    public void Nonsense_from_the_window_never_leaves_the_screen(int width, int height)
    {
        var work = new Rectangle(-1920, 40, 1920, 1000);
        var (_, size) = WindowFit.Solve(new(work, work, 144), 24, (_, _) => new(width, height));
        Assert.True(size.Width is >= 1 and <= 1920 && size.Height is >= 1 and <= 1000, $"{size}");
    }

    [Theory]
    [InlineData(5000, 5000, 1020, 1230)]              // its screen is gone
    [InlineData(-32000, -32000, 1020, 1230)]          // where Windows puts minimized windows
    [InlineData(int.MaxValue, int.MinValue, 300, 300)]
    [InlineData(100, 100, 99_999, 99_999)]
    [InlineData(100, 100, 0, -7)]
    public void Any_place_is_brought_inside(int x, int y, int width, int height)
    {
        foreach (var work in new[] { new Rectangle(0, 0, 1920, 1032), new Rectangle(-2560, -200, 2560, 1392), new Rectangle(1920, 0, 800, 600) })
            Assert.True(work.Contains(WindowFit.Inside(new(x, y, width, height), work)));
    }

    [Fact]
    public void A_window_that_fits_stays_where_it_is()
    {
        var r = new Rectangle(100, 200, 680, 820);
        Assert.Equal(r, WindowFit.Inside(r, new(0, 0, 1920, 1080)));
    }

    [Fact]
    public void Fonts_have_whole_pixels_at_every_scale()
    {
        foreach (var percent in new[] { 50, 100, 125, 150, 175, 200, 225, 250, 300 })
        {
            var dpi = 96 * percent / 100;
            Assert.Equal((int)Math.Ceiling(14 * percent / 100.0), (int)Math.Round(Ui.Body(dpi).Size));
            Assert.Equal((int)Math.Ceiling(12 * percent / 100.0), (int)Math.Round(Ui.Caption(dpi).Size));
        }
    }
}

/// <summary>A damaged settings file: the app still starts, and every window still opens.</summary>
public class SettingsFileTests
{
    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{"Corner":""")]
    [InlineData("""{"Corner":null,"Trusted":null,"Groups":null,"Favorites":null,"Nicknames":null,"Paired":null,"Zones":null,"PeerSize":null,"Crossing":null,"Theme":null,"ZoneStyle":null,"ReceiveMode":null}""")]
    [InlineData("""{"Corner":"Middle","Monitor":"\\\\.\\DISPLAY99","ZoneStyle":"Cloud","ReceiveMode":"maybe","Theme":"Windows95","OpenDelay":-2147483648}""")]
    [InlineData("""{"Groups":[null,{"Name":null},{"Name":"x","Members":null}],"Paired":[null,{"Fingerprint":null}],"Zones":[null],"Crossing":{"Glow":null}}""")]
    public void Anything_wrong_becomes_the_default(string json)
    {
        var s = Settings.Parse(json);
        Assert.Equal("TopLeft", s.Corner);
        Assert.Equal("Strip", s.ZoneStyle);
        Assert.Equal("ask", s.ReceiveMode);
        Assert.InRange(s.OpenDelay, 0, 10_000);
        Assert.NotNull(s.TargetScreen);
        Assert.Empty(s.Groups);
        Assert.Empty(s.Trusted);
        Assert.Empty(s.Paired);
        Assert.Empty(s.Zones);
        Assert.Empty(s.Favorites);
        Assert.Empty(s.Nicknames);
        Assert.Empty(s.PeerSize);
        Assert.True(s.Crossing.Glow.Value);
    }

    [Fact]
    public void Good_values_are_kept()
    {
        var s = Settings.Parse("""{"Corner":"TopCenter","ZoneStyle":"Mouth","ReceiveMode":"known","OpenDelay":300,"Trusted":["A"],"Groups":[{"Name":"Team","Members":["A"]}]}""");
        Assert.Equal(("TopCenter", "Mouth", "known", 300), (s.Corner, s.ZoneStyle, s.ReceiveMode, s.OpenDelay));
        Assert.Equal(["A"], s.Trusted);
        Assert.Equal("Team", Assert.Single(s.Groups).Name);
    }
}
