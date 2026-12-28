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

    static JsonElement File(FakeReceiver r) => JsonDocument.Parse(r.Calls[0].Body).RootElement.GetProperty("files").EnumerateObject().First().Value;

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

    [Fact]
    public async Task BetweenTwoDrops_LongTextArrivesAsAFile()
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
            var text = new string('b', 50_000);
            var to = new Device { Fingerprint = them.Fingerprint, Alias = "them", Ip = "127.0.0.1", Port = server.Port };
            Assert.Equal("Sent", await Sender.SendAsync(Net.Someone("me"), 1, to, [new SendItem("message.txt", null, text)], () => null, new Progress<(string, double?)>(), default));
            Assert.Equal(text, System.IO.File.ReadAllText(Path.Combine(dir, "message.txt")));
        }
        finally { Settings.Current.SaveDir = before; Directory.Delete(dir, true); }
    }
}
