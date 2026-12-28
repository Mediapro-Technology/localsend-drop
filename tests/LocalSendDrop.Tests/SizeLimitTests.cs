using System.Net;
using System.Net.Sockets;
using System.Text;
using LocalSendDrop;
using Xunit;

/// <summary>One device can't fill this PC's memory; files still have no limit.</summary>
[Collection("network")]
public class SizeLimitTests
{
    /// <summary>Spaces are valid JSON filler, sent without holding them all in memory.</summary>
    sealed class Filler(long length) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream s, TransportContext? _)
        {
            var block = Encoding.ASCII.GetBytes(new string(' ', 1 << 16));
            for (var left = length; left > 0; left -= block.Length) await s.WriteAsync(block.AsMemory(0, (int)Math.Min(left, block.Length)));
        }
        protected override bool TryComputeLength(out long l) { l = length; return true; }
    }

    [Theory]
    [InlineData("localsend/v2/register", 100_000)]
    [InlineData("localsend-drop/v1/wave", 100_000)]
    [InlineData("localsend-drop/v1/request", 100_000)]
    [InlineData("localsend-drop/v1/screen/offer", 100_000)]
    [InlineData("localsend/v2/prepare-upload", 65L << 20)]
    public async Task TooBig_IsRefused(string path, long size)
    {
        var (server, d) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = d;
        using var c = LsHttp.Create(Net.Someone("friend"), null, TimeSpan.FromSeconds(30));
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://127.0.0.1:{server.Port}/api/{path}") { Content = new Filler(size) };
        req.Headers.ExpectContinue = true;   // so the answer arrives instead of a cut connection
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task AFile_MayBeBigger()
    {
        var dir = Directory.CreateTempSubdirectory("lsdrop-big-").FullName;
        var before = Settings.Current.SaveDir;
        Settings.Current.SaveDir = dir;
        try
        {
            var them = Net.Someone("them");
            var (server, d) = await Net.Start(them);
            await using var _ = server;
            using var __ = d;
            server.AskAccept = (_, _) => Task.FromResult(true);
            var file = Path.Combine(dir, "big.bin");
            using (var fs = File.Create(file)) fs.SetLength(70L << 20);
            var to = new Device { Fingerprint = them.Fingerprint, Alias = "them", Ip = "127.0.0.1", Port = server.Port };
            Assert.Equal("Sent", await Sender.SendAsync(Net.Someone("me"), 1, to, Sender.FromPaths([file]), () => null, new Progress<(string, double?)>(), default));
            Assert.Equal(70L << 20, new FileInfo(Path.Combine(dir, "big (1).bin")).Length);
        }
        finally { Settings.Current.SaveDir = before; Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task TheSameFileTwice_IsRefused_AndLeavesThePcFree()
    {
        var (server, d) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = d;
        server.AskAccept = (_, _) => Task.FromResult(true);
        using var c = Net.Stranger();
        const string file = """{"fileName":"a","size":1}""";
        var resp = await c.PostAsync($"https://127.0.0.1:{server.Port}/api/localsend/v2/prepare-upload", Net.Json($$"""{"info":{"alias":"x"},"files":{"a":{{file}},"a":{{file}} } }"""));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.False(server.Busy);
    }

    [Theory, InlineData("9223372036854775807"), InlineData("-5")]
    public async Task ImpossibleSizes_AreRefused_AndLeaveThePcFree(string size)
    {
        var (server, d) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = d;
        server.AskAccept = (r, _) => Task.FromResult(r.TotalSize < 0);   // the card adds the sizes up
        using var c = Net.Stranger();
        var file = $$"""{"fileName":"a","size":{{size}}}""";
        var resp = await c.PostAsync($"https://127.0.0.1:{server.Port}/api/localsend/v2/prepare-upload", Net.Json($$"""{"info":{"alias":"x"},"files":{"a":{{file}},"b":{{file}} } }"""));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.False(server.Busy);
    }

    [Fact]
    public async Task WhenAskingFails_ThePcIsFreeAgain()
    {
        var (server, d) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = d;
        server.AskAccept = (_, _) => throw new InvalidOperationException("the card is gone");
        using var c = Net.Stranger();
        await c.PostAsync($"https://127.0.0.1:{server.Port}/api/localsend/v2/prepare-upload", Net.Json(Net.Offer("x")));
        Assert.False(server.Busy);
    }

    [Theory, InlineData(500_000, HttpStatusCode.NoContent, 1), InlineData(2_000_000, HttpStatusCode.RequestEntityTooLarge, 0)]
    public async Task AMessage_HasALimit(int length, HttpStatusCode status, int shown)
    {
        var (server, d) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = d;
        var messages = 0;
        server.MessageReceived += (_, _, _) => messages++;
        using var c = Net.Stranger();
        var resp = await c.PostAsync($"https://127.0.0.1:{server.Port}/api/localsend/v2/prepare-upload",
            Net.Json($$"""{"info":{"alias":"x"},"files":{"a":{"fileName":"m.txt","size":{{length}},"fileType":"text/plain","preview":"{{new string('a', length)}}"} } }"""));
        Assert.Equal(status, resp.StatusCode);
        Assert.Equal(shown, messages);
    }

    [Fact]
    public async Task OneDevice_GetsOnlySoManyConnections()
    {
        var (server, d) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = d;
        var open = new List<TcpClient>();
        try
        {
            for (var i = 0; i < 100; i++)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, server.Port);
                open.Add(c);
            }
            // The ones over the limit are closed from the other side.
            bool Closed(TcpClient c) { try { return c.Client.Poll(0, SelectMode.SelectRead) && c.Client.Available == 0; } catch (SocketException) { return true; } }
            Assert.True(await Net.Until(() => open.Count(Closed) == 100 - 64), $"{open.Count(Closed)} closed");
        }
        finally { foreach (var c in open) c.Dispose(); }
        using var after = Net.Stranger();
        Assert.True(await Net.Until(() => { try { return after.GetAsync($"https://127.0.0.1:{server.Port}/api/localsend/v2/info").Result.IsSuccessStatusCode; } catch { return false; } }));
    }

    [Fact]
    public void KeptMessages_HaveALimit_AndASpammerLosesTheirsFirst()
    {
        Notes.Add("COLLEAGUE", fromMe: false, "hello");
        for (var i = 0; i < 25; i++) Notes.Add("SPAM" + i, fromMe: false, new string('s', 1_000_000));
        Notes.Add("COLLEAGUE", fromMe: false, "are you there?");
        Assert.Equal(["hello", "are you there?"], Notes.For("COLLEAGUE").Select(n => n.Text));
        Assert.True(Enumerable.Range(0, 25).Sum(i => Notes.For("SPAM" + i).Sum(n => n.Text.Length)) <= 20_000_000);
    }

    [Fact]
    public void AHugePicture_IsNotOpened()
    {
        static string Uri(int side)
        {
            using var b = new Bitmap(side, side, System.Drawing.Imaging.PixelFormat.Format1bppIndexed);
            using var ms = new MemoryStream();
            b.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        using var small = Thumbs.FromDataUri(Uri(96));
        Assert.NotNull(small);
        Assert.Null(Thumbs.FromDataUri(Uri(6000)));
    }

    [Fact]
    public async Task AnEndlessAnswer_IsCutOff()
    {
        using var device = new FakeReceiver((_, _) => (200, new string(' ', 3 << 20)));
        using var c = LsHttp.Create(Net.Someone("me"), null, TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<HttpRequestException>(() => c.GetAsync(device.Device().Root + "/x"));
    }
}
