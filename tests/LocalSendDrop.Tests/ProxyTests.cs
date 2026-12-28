using System.Net;
using System.Net.Sockets;
using LocalSendDrop;
using Xunit;

/// <summary>Devices on this network are talked to directly.</summary>
[Collection("network")]
public class ProxyTests
{
    [Fact]
    public async Task TheProxyOfWindows_IsNotUsed()
    {
        var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var called = proxy.AcceptTcpClientAsync();
        var before = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new WebProxy($"http://127.0.0.1:{((IPEndPoint)proxy.LocalEndpoint).Port}");
        try
        {
            using var device = new FakeReceiver((_, _) => (200, "{}"));
            using var c = LsHttp.Create(Net.Someone("me"), null, TimeSpan.FromSeconds(3));
            try { Assert.True((await c.GetAsync(device.Device().Root + "/x")).IsSuccessStatusCode); }
            catch (Exception e) when (e is TaskCanceledException or HttpRequestException) { }
            Assert.False(called.IsCompleted);
            Assert.Single(device.Calls);
        }
        finally { HttpClient.DefaultProxy = before; proxy.Stop(); }
    }

    [Fact]
    public async Task ARedirect_IsNotFollowed()
    {
        using var elsewhere = new FakeReceiver((_, _) => (200, "{}"));
        using var device = new FakeReceiver((_, _) => (307, elsewhere.Device().Root + "/x"));
        using var c = LsHttp.Create(Net.Someone("me"), null, TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.TemporaryRedirect, (await c.PostAsync(device.Device().Root + "/x", new StringContent("secret"))).StatusCode);
        Assert.Empty(elsewhere.Calls);
    }
}
