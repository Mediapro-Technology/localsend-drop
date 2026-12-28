using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using LocalSendDrop;
using Xunit;

/// <summary>The receiver has one port pair for the whole PC and QrShare's port is shared, so these run one after another.</summary>
[CollectionDefinition("network", DisableParallelization = true)]
public class NetworkCollection;

/// <summary>Other devices, all on this PC: nothing here listens on or sends to the real network.</summary>
static class Net
{
    /// <summary>A device of its own, with its own certificate.</summary>
    public static Identity Someone(string alias)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=" + alias, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return new Identity(X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet), alias);
    }

    public static async Task<(Server Server, Discovery Discovery)> Start(Identity id)
    {
        var d = new Discovery(id);
        var s = new Server(id, d) { Listen = IPAddress.Loopback };
        await s.StartAsync();
        d.HttpPort = s.Port;
        return (s, d);
    }

    /// <summary>A caller without a certificate.</summary>
    public static HttpClient Stranger() => new(new SocketsHttpHandler
    {
        UseProxy = false,
        SslOptions = new() { RemoteCertificateValidationCallback = (_, _, _, _) => true },
    });

    public static StringContent Json(string s) => new(s, Encoding.UTF8, "application/json");

    public static string Offer(string fingerprint, string file = "a.bin", long size = 1) =>
        $$"""{"info":{"alias":"x","fingerprint":"{{fingerprint}}"},"files":{"a":{"id":"a","fileName":"{{file}}","size":{{size}},"fileType":"application/octet-stream"} } }""";

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public static async Task<bool> Until(Func<bool> done, int ms = 4000)
    {
        for (var end = Environment.TickCount64 + ms; Environment.TickCount64 < end; await Task.Delay(20)) if (done()) return true;
        return done();
    }
}

/// <summary>A plain HTTP receiver that answers whatever a test wants, like a LocalSend with encryption off.</summary>
sealed class FakeReceiver : IDisposable
{
    readonly HttpListener _listener = new();
    public int Port { get; } = Net.FreePort();
    public List<(string Path, byte[] Body)> Calls { get; } = [];

    public FakeReceiver(Func<HttpListenerRequest, byte[], (int Status, string? Body)> answer, string host = "127.0.0.1", int? port = null)
    {
        Port = port ?? Port;
        _listener.Prefixes.Add($"http://{host}:{Port}/");
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext x;
                try { x = await _listener.GetContextAsync(); } catch { return; }
                using var ms = new MemoryStream();
                await x.Request.InputStream.CopyToAsync(ms);
                lock (Calls) Calls.Add((x.Request.Url!.AbsolutePath, ms.ToArray()));
                var (status, body) = answer(x.Request, ms.ToArray());
                x.Response.StatusCode = status;
                if (status is 307 && body != null) { x.Response.RedirectLocation = body; body = null; }
                if (body != null) { x.Response.ContentType = "application/json"; x.Response.OutputStream.Write(Encoding.UTF8.GetBytes(body)); }
                try { x.Response.Close(); } catch { }
            }
        });
    }

    public Device Device(string alias = "Phone") => new() { Fingerprint = "X", Alias = alias, Ip = "127.0.0.1", Port = Port, Protocol = "http" };
    public void Dispose() => _listener.Close();
}
