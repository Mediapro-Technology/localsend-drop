using System.Net;
using System.Net.Http.Json;
using System.Text;
using LocalSendDrop;
using Xunit;

/// <summary>A device in the list only changes address when the device itself shows it's there.</summary>
[Collection("network")]
public class DiscoveryTrustTests
{
    static readonly IPAddress Here = IPAddress.Loopback, Elsewhere = IPAddress.Parse("127.0.0.66");

    static DeviceInfo Info(string fingerprint, int port, string protocol = "https", bool? announce = null) =>
        new() { Alias = "STUDIO", Fingerprint = fingerprint, Port = port, Protocol = protocol, Announce = announce };

    static byte[] Bytes(DeviceInfo i) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(i, Json.Options);

    [Theory, InlineData("http"), InlineData("https")]
    public async Task ForgedAnswer_LeavesTheDeviceAlone(string protocol)
    {
        using var fake = new FakeReceiver((_, _) => (200, "{}"), "127.0.0.66");
        using var d = new Discovery(Net.Someone("me"));
        d.Upsert(Info("ABC", 5000), Here);
        foreach (var announce in new[] { false, true }) d.OnDatagram(Bytes(Info("ABC", fake.Port, protocol, announce)), Elsewhere);
        await Task.Delay(700);
        var known = Assert.Single(d.Devices, x => x.Fingerprint == "ABC");
        Assert.Equal("https://127.0.0.1:5000", known.Root);
        Assert.Equal("ABC", LsHttp.PinFor(known));
    }

    [Theory, InlineData("http"), InlineData("https")]
    public async Task ForgedRegister_LeavesTheDeviceAlone(string protocol)
    {
        var (server, d) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = d;
        d.Upsert(Info("ABC", 5000), Here);
        using var stranger = Net.Stranger();
        using var other = LsHttp.Create(Net.Someone("other"), null, TimeSpan.FromSeconds(10));   // its own certificate, someone else's name
        foreach (var c in new[] { stranger, other })
            await c.PostAsJsonAsync($"https://127.0.0.1:{server.Port}/api/localsend/v2/register", Info("ABC", 6000, protocol), Json.Options);
        await Task.Delay(500);
        Assert.Equal("https://127.0.0.1:5000", Assert.Single(d.Devices, x => x.Fingerprint == "ABC").Root);
    }

    [Fact]
    public async Task RealDevice_IsFound_AndMayMove()
    {
        var studio = Net.Someone("STUDIO");
        var (there, theirs) = await Net.Start(studio);
        await using var _ = there;
        using var __ = theirs;
        using var d = new Discovery(Net.Someone("me"));
        d.Upsert(Info(studio.Fingerprint, 5000), Elsewhere);
        d.OnDatagram(Bytes(Info(studio.Fingerprint, there.Port, announce: false)), Here);
        Assert.True(await Net.Until(() => d.Devices.Single().Root == $"https://127.0.0.1:{there.Port}"));
    }

    [Fact]
    public async Task RealDevice_RegistersWithItsCertificate()
    {
        var (server, d) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = d;
        var phone = Net.Someone("Phone");
        using var c = LsHttp.Create(phone, null, TimeSpan.FromSeconds(10));
        await c.PostAsJsonAsync($"https://127.0.0.1:{server.Port}/api/localsend/v2/register", Info(phone.Fingerprint, 7000), Json.Options);
        Assert.Equal(phone.Fingerprint, Assert.Single(d.Devices).Fingerprint);
    }

    [Fact]
    public async Task WithoutEncryption_IsADeviceOfItsOwn_AndStaysWhileItAnswers()
    {
        using var old = new FakeReceiver((_, _) => (200, """{"alias":"Phone","fingerprint":"ABC"}"""));
        using var fake = new FakeReceiver((_, _) => (200, """{"alias":"Phone","fingerprint":"ABC"}"""), "127.0.0.66");
        using var d = new Discovery(Net.Someone("me"));
        d.Upsert(Info("ABC", 5000), Here);
        d.OnDatagram(Bytes(Info("ABC", old.Port, "http", true)), Here);
        Assert.True(await Net.Until(() => d.Devices.Count == 2));
        var plain = d.Devices.Single(x => x.Protocol == "http");
        Assert.NotEqual("ABC", plain.Fingerprint);   // no pin, nickname or trust of the encrypted one

        d.OnDatagram(Bytes(Info("ABC", fake.Port, "http", true)), Elsewhere);
        await Task.Delay(700);
        Assert.Equal("127.0.0.1", plain.Ip);
        old.Dispose();
        d.OnDatagram(Bytes(Info("ABC", fake.Port, "http", true)), Elsewhere);
        Assert.True(await Net.Until(() => plain.Ip == "127.0.0.66", 12000));   // gone there: a new address is fine
    }

    [Theory, InlineData("ftp", 80), InlineData("https", 0), InlineData("https", 70000)]
    public void Nonsense_IsIgnored(string protocol, int port)
    {
        using var d = new Discovery(Net.Someone("me"));
        d.Upsert(Info("ABC", port, protocol), Here);
        Assert.Empty(d.Devices);
    }
}
