using System.Text;
using System.Text.Json;
using LocalSendDrop;
using Xunit;

/// <summary>Text either arrives or fails; it is never called delivered when the receiver is still waiting for it.</summary>
[Collection("network")]
public class LongTextTests
{
    static (int, string?) Accept(System.Net.HttpListenerRequest r, byte[] body)
    {
        if (!r.Url!.AbsolutePath.EndsWith("prepare-upload")) return (200, null);
        var id = JsonDocument.Parse(body).RootElement.GetProperty("files").EnumerateObject().First().Name;
        return (200, $$"""{"sessionId":"s","files":{"{{id}}":"t"} }""");
    }

    static Task<string> Send(FakeReceiver to, params SendItem[] items) =>
        Sender.SendAsync(Net.Someone("me"), 1, to.Device(), [.. items], () => null, new Progress<(string, double?)>(), default);

    static JsonElement File(FakeReceiver r) => JsonDocument.Parse(r.Calls.First(c => c.Path.EndsWith("prepare-upload")).Body).RootElement.GetProperty("files").EnumerateObject().First().Value;

    [Theory, InlineData(20_000), InlineData(100)]
    public async Task ReceiverWantsTheText_ItIsUploaded(int length)
    {
        var text = new string('é', length);
        using var r = new FakeReceiver(Accept);
        Assert.Equal("Sent", await Send(r, new SendItem("message.txt", null, text)));
        Assert.Equal(text, Encoding.UTF8.GetString(Assert.Single(r.Calls, c => c.Path.EndsWith("/upload")).Body));
    }

    [Theory, InlineData(16 * 1024, true), InlineData(16 * 1024 + 1, false)]
    public async Task Over16Kb_GoesAsAFile(int length, bool message)
    {
        using var r = new FakeReceiver((_, _) => (204, null));
        try { await Send(r, new SendItem("message.txt", null, new string('a', length))); } catch (SendFailed) { }
        Assert.Equal(message ? JsonValueKind.String : JsonValueKind.Null, File(r).GetProperty("preview").ValueKind);
    }

    [Fact]
    public async Task ShortText_IsDelivered()
    {
        using var r = new FakeReceiver((_, _) => (204, null));
        Assert.Equal("Delivered", await Send(r, new SendItem("message.txt", null, "hello")));
    }

    [Theory, InlineData(204, null), InlineData(200, """{"sessionId":"s","files":{}}""")]
    public async Task NothingTaken_IsNotDelivered(int status, string? body)
    {
        using var r = new FakeReceiver((_, _) => (status, body));
        await Assert.ThrowsAsync<SendFailed>(() => Send(r, new SendItem("message.txt", null, new string('a', 20_000))));
    }

    /// <summary>Another LocalSend Drop shows long text as a message; only what's too long even for that becomes a file.</summary>
    [Theory, InlineData(50_000, true), InlineData(1_500_000, false)]
    public async Task BetweenTwoDrops_LongTextArrives(int length, bool message)
    {
        var dir = Directory.CreateTempSubdirectory("lsdrop-text-").FullName;
        var before = Settings.Current.SaveDir;
        Settings.Current.SaveDir = dir;
        try
        {
            var them = Net.Someone("them");
            var (server, d) = await Net.Start(them);
            await using var _ = server;
            using var __ = d;
            server.AskAccept = (_, _) => Task.FromResult(true);
            string? shown = null;
            server.MessageReceived += (_, _, t) => shown = t;
            var text = new string('b', length);
            var to = new Device { Fingerprint = them.Fingerprint, Alias = "them", Ip = "127.0.0.1", Port = server.Port };
            Assert.Equal(message ? "Delivered" : "Sent", await Sender.SendAsync(Net.Someone("me"), 1, to, [new SendItem("message.txt", null, text)], () => null, new Progress<(string, double?)>(), default));
            Assert.Equal(text, message ? shown : System.IO.File.ReadAllText(Path.Combine(dir, "message.txt")));
        }
        finally { Settings.Current.SaveDir = before; Directory.Delete(dir, true); }
    }
}
