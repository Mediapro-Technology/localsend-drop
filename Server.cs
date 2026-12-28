using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Logging;

namespace LocalSendDrop;

sealed record IncomingFile(string Id, string FileName, long Size, string? FileType, string? Preview, string? Thumbnail = null);

/// <summary>A transfer someone wants to send us; the UI accepts or declines it.</summary>
sealed class IncomingRequest
{
    public required string SessionId { get; init; }
    public required string SenderAlias { get; init; }
    public required string SenderIp { get; init; }
    public required string SenderFingerprint { get; init; }
    /// <summary>The fingerprint comes from the sender's own certificate, not just from what they say.</summary>
    public bool SenderProven { get; init; }
    public required List<IncomingFile> Files { get; init; }
    /// <summary>The sender's little mouth colour, if they use one.</summary>
    public Color? SenderCreature { get; init; }
    public long TotalSize => Files.Sum(f => f.Size);
    /// <summary>Files for a drag from a paired PC (its token): saved to <see cref="SaveRoot"/>, replacing the placeholders.</summary>
    public string? KvmDrop { get; init; }
    public string? SaveRoot { get; init; }
}

/// <summary>How much one device can make us hold. Files themselves go straight to disk and have no limit.</summary>
static class Limits
{
    public const int SmallBody = 64 * 1024, TransferList = 64 << 20;
    public const int Message = 1 << 20, Thumbnail = 100_000, Thumbnails = 8;
    public const int Files = 200_000;
    public const long TotalSize = 1L << 50;   // a petabyte
    public const int ConnectionsPerDevice = 64, Connections = 512, StreamsPerConnection = 8;
    static readonly TimeSpan BodyTime = TimeSpan.FromSeconds(60);

    public static long? BodyOf(HttpRequest r) =>
        r.Path.Equals("/api/localsend/v2/upload", StringComparison.OrdinalIgnoreCase) || r.Path.StartsWithSegments("/u") ? null
        : r.Path.Equals("/api/localsend/v2/prepare-upload", StringComparison.OrdinalIgnoreCase) ? TransferList : SmallBody;

    /// <summary>The request's JSON object; null if it isn't one. A body over the limit ends the request with 413.</summary>
    public static async Task<JsonElement?> ReadJson(HttpContext ctx)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        time.CancelAfter(BodyTime);
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonElement>(ctx.Request.Body, cancellationToken: time.Token);
            return body.ValueKind == JsonValueKind.Object ? body : null;
        }
        catch (Exception e) when (e is JsonException or IOException and not BadHttpRequestException or OperationCanceledException) { return null; }
    }

    public static string? Str(this JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static readonly Dictionary<string, int> Open = [];

    /// <summary>Closes a device's connections beyond its share, before any work is done for them.</summary>
    public static ConnectionDelegate PerDevice(ConnectionDelegate next) => async conn =>
    {
        var ip = (conn.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
        lock (Open)
        {
            var n = Open.GetValueOrDefault(ip);
            if (n < ConnectionsPerDevice) Open[ip] = n + 1;
            else { conn.Abort(); return; }
        }
        try { await next(conn); }
        finally { lock (Open) if (--Open[ip] == 0) Open.Remove(ip); }
    };

    static readonly HashSet<string> Reading = [];

    /// <summary>A long list of files is read one at a time per device. Null if its turn didn't come.</summary>
    public static async Task<IDisposable?> Turn(HttpContext ctx, string ip)
    {
        if (ctx.Request.ContentLength <= SmallBody) return new Release(null);
        for (var end = Environment.TickCount64 + (long)BodyTime.TotalMilliseconds; Environment.TickCount64 < end; await Task.Delay(50, ctx.RequestAborted))
            lock (Reading) if (Reading.Add(ip)) return new Release(ip);
        return null;
    }

    sealed class Release(string? ip) : IDisposable
    {
        public void Dispose() { if (ip != null) lock (Reading) Reading.Remove(ip); }
    }
}

/// <summary>When a transfer needs no question.</summary>
static class ReceiveRules
{
    /// <summary>Someone the user accepted before.</summary>
    public static bool Trusted(Settings s, IncomingRequest r) => MayRemember(r) && s.Trusted.Contains(r.SenderFingerprint);

    public static bool AutoAccept(Settings s, IncomingRequest r) => s.ReceiveMode == "all" || (s.ReceiveMode == "known" && Trusted(s, r));

    /// <summary>Accepting adds them to the ones accepted before.</summary>
    public static bool MayRemember(IncomingRequest r) => r.SenderProven && r.SenderFingerprint.Length > 0;

    /// <summary>A file we asked this device for.</summary>
    public static bool AskedFor(IncomingRequest r) => MayRemember(r) && FileRequests.Consume(r.SenderFingerprint);
}

/// <summary>
/// LocalSend v2 receiver (HTTPS, our own certificate), so the LocalSend app
/// isn't needed on this PC. Files are saved to Downloads, keeping folder structure.
/// </summary>
sealed class Server(Identity id, Discovery discovery) : IAsyncDisposable
{
    WebApplication? _app;
    Session? _session;
    readonly object _lock = new();

    public int Port { get; private set; }
    /// <summary>Tests listen on this PC only.</summary>
    internal IPAddress Listen { get; init; } = IPAddress.Any;
    public string SaveDir => Settings.Current.SaveDir is { Length: > 0 } dir ? dir : Settings.DefaultSaveDir;

    /// <summary>Asks the user; true = accept. Called on a background thread.</summary>
    public Func<IncomingRequest, CancellationToken, Task<bool>>? AskAccept;
    public event Action<string, long, long>? Progress;              // sessionId, received, total
    public event Action<string, List<string>>? Finished;            // sessionId, saved paths
    public event Action<string, string>? Failed;                    // sessionId, reason
    public event Action<string, string, string>? MessageReceived;   // alias, fingerprint, text
    /// <summary>Another LocalSend Drop PC asks us to send it a file.</summary>
    public event Action<FileRequest>? FileRequested;
    public event Action<string, string>? Waved;                     // alias, fingerprint
    public event Action<ScreenOffer>? ScreenOffered;
    /// <summary>A transfer ended: saved paths on success, or a reason on failure.</summary>
    public event Action<IncomingRequest, List<string>, string?>? Ended;

    /// <summary>True while a transfer is being asked about or received.</summary>
    public bool Busy { get { lock (_lock) return _session != null; } }

    sealed class Session
    {
        public required IncomingRequest Request;
        public required Dictionary<string, (IncomingFile File, string Token)> Files;
        public readonly HashSet<string> Done = [];
        public readonly List<string> Saved = [];
        public long Received;
        public HttpContext? Current;   // the upload in flight, aborted on cancel
        /// <summary>Files being written: where to, and how much has arrived (kept across reconnects).</summary>
        public readonly Dictionary<string, Partial> Partials = [];
        /// <summary>Running while we wait for a dropped sender to reconnect.</summary>
        public CancellationTokenSource? Grace;
    }

    sealed class Partial
    {
        public required string Target, Part;
        public long Written;
        public int Attempt;         // newest upload request for this file; older ones stand down
        public bool Writing;
    }

    /// <summary>Testing: LSDROP_TEST_DROP_AT=bytes makes the receiver cut the first upload there, once.</summary>
    static readonly long TestDropAt = long.TryParse(Environment.GetEnvironmentVariable("LSDROP_TEST_DROP_AT"), out var at) ? at : -1;
    static int _testDropped;

    /// <summary>How long a dropped transfer may take to reconnect before it's given up.</summary>
    static readonly TimeSpan ResumeWindow = TimeSpan.FromMinutes(2);

    /// <summary>The sender lost the connection; the transfer resumes if it comes back.</summary>
    public event Action<string>? Reconnecting;

    static int FreePort(int from = 53317)
    {
        for (var port = from; port < 53340; port++)
        {
            try
            {
                var probe = new TcpListener(IPAddress.Any, port) { ExclusiveAddressUse = true };
                probe.Start();
                probe.Stop();
                return port;
            }
            catch (SocketException) { }
        }
        throw new InvalidOperationException("No free port between 53317 and 53339.");
    }

    public async Task StartAsync()
    {
        Port = FreePort();
        // Plain HTTP for QR shares: phones open it in a browser without certificate warnings.
        QrShare.Port = FreePort(Math.Max(53330, Port + 1));
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Limits.MaxRequestBodySize = Limits.SmallBody;   // more where it's needed: see Limits.BodyOf
            o.Limits.MaxConcurrentConnections = Limits.Connections;
            o.Limits.Http2.MaxStreamsPerConnection = Limits.StreamsPerConnection;
            o.Limits.MinRequestBodyDataRate = null;   // slow phones on bad Wi-Fi
            o.Listen(Listen, QrShare.Port, l => l.Use(Limits.PerDevice));
            o.Listen(Listen, Port, l =>
            {
                l.Use(Limits.PerDevice);
                l.UseHttps(h =>
                {
                    h.ServerCertificate = id.Certificate;
                    // Newer LocalSend senders present a certificate, older ones don't.
                    h.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
                    h.ClientCertificateValidation = (_, _, _) => true;
                });
            });
        });
        var app = builder.Build();
        app.Use((ctx, next) =>
        {
            // The plain port is for QR pages in a phone's browser and nothing else.
            if (ctx.Request.IsHttps || ctx.Request.Path.StartsWithSegments("/s") || ctx.Request.Path.StartsWithSegments("/u")) return next(ctx);
            ctx.Response.StatusCode = 404;
            return Task.CompletedTask;
        });
        app.Use(async (ctx, next) =>
        {
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = Limits.BodyOf(ctx.Request);
            try { await next(ctx); }
            catch (BadHttpRequestException e) when (!ctx.Response.HasStarted) { ctx.Response.StatusCode = e.StatusCode; }
        });
        app.UseWebSockets();   // the mouse-and-keyboard link

        foreach (var v in new[] { "v1", "v2" })
        {
            app.MapGet($"/api/localsend/{v}/info", () =>
            {
                var ours = discovery.OurInfo();
                ours.LongMessages = true;
                return Results.Json(ours, Json.Options);
            });
            app.MapPost($"/api/localsend/{v}/register", (Func<HttpContext, Task<IResult>>)(ctx => Register(ctx)));
        }
        app.MapPost("/api/localsend/v2/prepare-upload", (Func<HttpContext, Task<IResult>>)(ctx => PrepareUpload(ctx)));
        app.MapPost("/api/localsend/v2/upload", (Func<HttpContext, Task<IResult>>)(ctx => Upload(ctx)));
        app.MapPost("/api/localsend/v2/cancel", (Func<HttpContext, IResult>)(ctx => Cancel(ctx)));
        app.MapGet("/s/{token}", (Func<string, IResult>)(token => QrShare.Page(token)));
        app.MapPost("/u/{token}", (Func<HttpContext, string, Task<IResult>>)((ctx, token) => QrShare.Receive(ctx, token, SaveAsync)));
        app.MapGet("/s/{token}/f/{index:int}", (Func<string, int, IResult>)((token, index) => QrShare.File(token, index)));
        app.MapGet("/s/{token}/all.zip", (Func<HttpContext, string, Task>)((ctx, token) => QrShare.All(ctx, token)));
        app.MapGet("/api/localsend-drop/v1/resume", (Func<HttpContext, IResult>)(ctx => ResumeOffset(ctx)));
        app.MapPost("/api/localsend-drop/v1/request", (Func<HttpContext, Task<IResult>>)(ctx => Request(ctx)));
        app.MapPost("/api/localsend-drop/v1/wave", (Func<HttpContext, Task<IResult>>)(ctx => Wave(ctx)));
        app.MapPost("/api/localsend-drop/v1/screen/offer", (Func<HttpContext, Task<IResult>>)(ctx => ScreenOffer(ctx)));
        app.MapGet("/api/localsend-drop/v1/screen", (Func<HttpContext, Task>)(ctx => ScreenShare.Stream(ctx)));
        app.MapPost("/api/localsend-drop/v1/kvm/pair", (Func<HttpContext, Task<IResult>>)(ctx => Pairing.HandlePair(ctx, id)));
        app.MapPost("/api/localsend-drop/v1/kvm/edge", (Func<HttpContext, Task<IResult>>)(ctx => Pairing.HandleEdge(ctx)));
        app.MapPost("/api/localsend-drop/v1/kvm/unpair", (Func<HttpContext, IResult>)(ctx => Pairing.HandleUnpair(ctx)));
        app.Map("/api/localsend-drop/v1/kvm", (Func<HttpContext, Task>)(ctx => KvmRemote.Accept(ctx)));

        await app.StartAsync();
        _app = app;
    }

    static string RemoteIp(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress ?? IPAddress.None;
        return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    }

    /// <summary>The fingerprint of the certificate they connected with; null if they have none.</summary>
    static string? Proven(HttpContext ctx) => ctx.Connection.ClientCertificate is { } cc ? Identity.FingerprintOf(cc) : null;

    async Task<IResult> Register(HttpContext ctx)
    {
        DeviceInfo? info = null;
        try { info = (await Limits.ReadJson(ctx))?.Deserialize<DeviceInfo>(Json.Options); } catch (JsonException) { }
        if (info != null)
        {
            var ip = IPAddress.Parse(RemoteIp(ctx));
            if (info.Protocol == "https" && string.Equals(Proven(ctx), info.Fingerprint, StringComparison.OrdinalIgnoreCase)) discovery.Upsert(info, ip);
            else discovery.Check(info, ip);
        }
        return Results.Json(discovery.OurInfo(), Json.Options);
    }

    /// <summary>LocalSend Drop extension: "please send me a file".</summary>
    async Task<IResult> Request(HttpContext ctx)
    {
        if (Proven(ctx) is not { } fingerprint) return Results.StatusCode(403);   // LocalSend Drop always shows its certificate
        if (await Limits.ReadJson(ctx) is not { } body) return Results.BadRequest();
        if (Quiet.Active) return Quiet.Refusal();
        var port = body.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : 53317;
        var note = body.Str("note");
        FileRequested?.Invoke(new FileRequest(body.Str("alias") ?? "Someone", fingerprint, RemoteIp(ctx), port,
            note is { Length: > 0 } ? note[..Math.Min(note.Length, 200)] : null));
        return Results.Ok();
    }

    async Task<IResult> Wave(HttpContext ctx)
    {
        if (Proven(ctx) is not { } fingerprint) return Results.StatusCode(403);
        if (await Limits.ReadJson(ctx) is not { } body) return Results.BadRequest();
        if (Quiet.Active) return Quiet.Refusal();
        var alias = body.Str("alias") ?? "Someone";
        Waved?.Invoke(alias[..Math.Min(alias.Length, 60)], fingerprint);
        return Results.Ok();
    }

    async Task<IResult> ScreenOffer(HttpContext ctx)
    {
        if (Proven(ctx) is not { } fingerprint) return Results.StatusCode(403);
        if (await Limits.ReadJson(ctx) is not { } body) return Results.BadRequest();
        if (Quiet.Active) return Quiet.Refusal();
        var token = body.Str("token");
        if (token is not { Length: > 16 }) return Results.BadRequest();
        var port = body.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : 53317;
        var alias = body.Str("alias") ?? "Someone";
        ScreenOffered?.Invoke(new ScreenOffer(alias[..Math.Min(alias.Length, 60)], fingerprint, RemoteIp(ctx), port, token));
        return Results.Ok();
    }

    static Color? ParseColor(string hex)
    {
        try { return ColorTranslator.FromHtml(hex); } catch { return null; }
    }

    async Task<IResult> PrepareUpload(HttpContext ctx)
    {
        JsonElement body;
        using (var turn = await Limits.Turn(ctx, RemoteIp(ctx)))
        {
            if (turn == null) return Results.StatusCode(409);
            if (await Limits.ReadJson(ctx) is not { } read) return Results.BadRequest();
            body = read;
        }

        var hasInfo = body.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object;
        var alias = (hasInfo ? info.Str("alias") : null) ?? "Someone";
        alias = alias[..Math.Min(alias.Length, 100)];
        // Only their certificate says who they are. Without one (older LocalSend) the claimed fingerprint
        // is a label, for a device already listed at that address; it's never trusted.
        var proven = Proven(ctx);
        var claimed = (hasInfo ? info.Str("fingerprint") : null) ?? "";
        var known = discovery.KnownAt(RemoteIp(ctx), proven ?? claimed)?.Fingerprint;
        var fingerprint = proven ?? known ?? "";
        var files = new List<IncomingFile>();
        var ids = new HashSet<string>();
        var thumbnails = 0;
        if (!body.TryGetProperty("files", out var filesEl) || filesEl.ValueKind != JsonValueKind.Object) return Results.BadRequest();
        foreach (var p in filesEl.EnumerateObject())
        {
            var f = p.Value;
            if (f.ValueKind != JsonValueKind.Object || !ids.Add(p.Name)) return Results.BadRequest();
            var thumbnail = f.Str("thumbnail") is { Length: <= Limits.Thumbnail } t && thumbnails++ < Limits.Thumbnails ? t : null;
            files.Add(new IncomingFile(
                p.Name,
                f.Str("fileName") ?? "file",
                f.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var size) ? size : 0,
                f.Str("fileType"),
                f.Str("preview"),
                thumbnail));
        }
        // Only a message uses the preview.
        if (files.Count > 1) files = [.. files.Select(f => f with { Preview = null })];
        if (files.Count == 0) return Results.BadRequest();
        if (files.Count > Limits.Files) return Results.StatusCode(413);
        var left = Limits.TotalSize;
        foreach (var f in files)
            if (f.Size < 0 || (left -= Math.Min(f.Size, Limits.TotalSize)) < 0) return Results.BadRequest();
        // Files for a drag from a paired PC: only the PC we're expecting them from, proven by its certificate.
        string? kvmDrop = null, saveRoot = null;
        if (hasInfo && info.Str("kvmDrop") is { Length: > 0 } dropToken)
        {
            if (proven == null || KvmDrag.StagingFor(dropToken, fingerprint) is not { } root) return Results.StatusCode(403);
            (kvmDrop, saveRoot) = (dropToken, root);
        }

        // A text message: show it, nothing to upload.
        if (files.Count == 1 && files[0].Preview != null && (files[0].FileType ?? "").StartsWith("text/"))
        {
            if (files[0].Preview!.Length > Limits.Message) return Results.StatusCode(413);
            MessageReceived?.Invoke(alias, known ?? fingerprint, files[0].Preview!);
            return Results.NoContent();
        }

        var request = new IncomingRequest
        {
            SessionId = Guid.NewGuid().ToString("N"),
            SenderAlias = alias,
            SenderIp = RemoteIp(ctx),
            SenderFingerprint = fingerprint,
            SenderProven = proven != null,
            Files = files,
            KvmDrop = kvmDrop,
            SaveRoot = saveRoot,
            SenderCreature = hasInfo && info.Str("creature") is { Length: 7 } hex && hex[0] == '#'
                ? ParseColor(hex) : null,
        };
        lock (_lock)
        {
            if (_session != null) return Results.StatusCode(409);
            _session = new Session { Request = request, Files = [] };  // reserve the slot while asking
        }

        var accepted = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            accepted = AskAccept != null && await AskAccept(request, timeout.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            accepted &= !ctx.RequestAborted.IsCancellationRequested;
            if (!accepted) lock (_lock) _session = null;
        }
        if (!accepted) return Results.StatusCode(403);

        var tokens = files.ToDictionary(f => f.Id, f => (f, Guid.NewGuid().ToString("N")));
        lock (_lock) _session = new Session { Request = request, Files = tokens };
        return Results.Json(new
        {
            sessionId = request.SessionId,
            files = tokens.ToDictionary(kv => kv.Key, kv => kv.Value.Item2),
        });
    }

    /// <summary>
    /// Receives one file. With ?offset=N (LocalSend Drop senders, after a dropped
    /// connection) it continues the partial file from byte N instead of starting over.
    /// </summary>
    async Task<IResult> Upload(HttpContext ctx)
    {
        var q = ctx.Request.Query;
        string sessionId = q["sessionId"]!, fileId = q["fileId"]!, token = q["token"]!;
        long.TryParse(q["offset"], out var offset);
        Session? s;
        IncomingFile file;
        Partial partial;
        int attempt;
        HttpContext? stale;
        lock (_lock)
        {
            s = _session;
            if (s == null || s.Request.SessionId != sessionId || s.Request.SenderIp != RemoteIp(ctx) ||
                !s.Files.TryGetValue(fileId ?? "", out var entry) || entry.Token != token || s.Done.Contains(fileId!))
                return Results.StatusCode(403);
            file = entry.File;
            if (!s.Partials.TryGetValue(fileId!, out partial!))
            {
                var target = SafeTarget(file.FileName, s.Request.SaveRoot);
                s.Partials[fileId!] = partial = new Partial { Target = target, Part = target + ".part" };
            }
            attempt = ++partial.Attempt;
            stale = partial.Writing ? s.Current : null;   // a half-dead earlier connection
            s.Current = ctx;
            s.Grace?.Cancel();
            s.Grace = null;
        }
        try { stale?.Abort(); } catch { }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(partial.Target)!);
            FileStream? fs = null;
            // The stale connection may still hold the file for a moment.
            for (var i = 0; fs == null; i++)
            {
                try { fs = new FileStream(partial.Part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1 << 16, true); }
                catch (IOException) when (i < 20) { await Task.Delay(150, ctx.RequestAborted); }
            }
            await using (fs)
            {
                offset = Math.Clamp(offset, 0, Math.Min(fs.Length, partial.Written));
                lock (_lock)
                {
                    s.Received -= partial.Written - offset;   // anything past the offset is sent again
                    partial.Written = offset;
                    partial.Writing = true;
                }
                fs.SetLength(offset);
                fs.Seek(offset, SeekOrigin.Begin);

                var buf = new byte[1 << 16];
                int n;
                long lastReport = 0;
                while ((n = await ctx.Request.Body.ReadAsync(buf, ctx.RequestAborted)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ctx.RequestAborted);
                    long received;
                    lock (_lock) { partial.Written += n; received = s.Received += n; }
                    if (TestDropAt > 0 && partial.Written > TestDropAt && Interlocked.Exchange(ref _testDropped, 1) == 0) ctx.Abort();
                    if (received - lastReport > 256 * 1024)
                    {
                        lastReport = received;
                        Progress?.Invoke(sessionId, received, s.Request.TotalSize);
                    }
                }
            }
            if (partial.Written < file.Size) throw new IOException("The connection closed before the file was complete");
            File.Move(partial.Part, partial.Target, overwrite: s.Request.KvmDrop != null);   // a drag's placeholder
        }
        catch (Exception ex)
        {
            bool superseded, alive;
            lock (_lock)
            {
                partial.Writing = false;
                superseded = partial.Attempt != attempt;   // a reconnect already took over
                alive = _session == s;
            }
            if (superseded || !alive) return Results.StatusCode(500);

            if (ex is OperationCanceledException or IOException or BadHttpRequestException)
            {
                // Keep what arrived and give the sender a couple of minutes to come back.
                var grace = new CancellationTokenSource();
                lock (_lock) { s.Grace?.Cancel(); s.Grace = grace; }
                Reconnecting?.Invoke(sessionId);
                _ = Task.Delay(ResumeWindow, grace.Token).ContinueWith(t =>
                {
                    if (!t.IsCanceled) End(s, "The connection was lost");
                }, TaskScheduler.Default);
            }
            else End(s, ex.Message);
            return Results.StatusCode(500);
        }

        bool all;
        lock (_lock)
        {
            partial.Writing = false;
            s.Partials.Remove(fileId!);
            s.Done.Add(fileId!);
            s.Saved.Add(partial.Target);
            all = s.Done.Count == s.Files.Count;
            if (all && _session == s) _session = null;
        }
        Progress?.Invoke(sessionId, s.Received, s.Request.TotalSize);
        if (all)
        {
            Finished?.Invoke(sessionId, s.Saved);
            Ended?.Invoke(s.Request, s.Saved, null);
        }
        return Results.Ok();
    }

    /// <summary>Saves a file uploaded from a phone's browser (QR inbox) into the save folder.</summary>
    async Task<string> SaveAsync(string name, Stream body, CancellationToken ct)
    {
        string target;
        lock (_lock) target = SafeTarget(name);
        var part = target + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            await using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                await body.CopyToAsync(fs, ct);
            File.Move(part, target);
            return target;
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }

    /// <summary>LocalSend Drop extension: how much of a file already arrived, to resume from.</summary>
    IResult ResumeOffset(HttpContext ctx)
    {
        var q = ctx.Request.Query;
        lock (_lock)
        {
            var s = _session;
            if (s == null || s.Request.SessionId != q["sessionId"] || s.Request.SenderIp != RemoteIp(ctx) ||
                !s.Files.TryGetValue(q["fileId"].ToString(), out var entry) || entry.Token != q["token"])
                return Results.NotFound();
            var written = s.Partials.TryGetValue(q["fileId"].ToString(), out var p) ? p.Written : 0;
            return Results.Json(new { offset = written });
        }
    }

    IResult Cancel(HttpContext ctx)
    {
        Session? s;
        lock (_lock) s = _session;
        if (s != null && s.Request.SessionId == ctx.Request.Query["sessionId"] && s.Request.SenderIp == RemoteIp(ctx))
            End(s, "Sender cancelled");
        return Results.Ok();
    }

    void End(Session s, string reason)
    {
        lock (_lock) { if (_session == s) _session = null; else return; }
        s.Grace?.Cancel();
        try { s.Current?.Abort(); } catch { }
        // Partial files are useless once the transfer is over.
        _ = Task.Run(async () =>
        {
            await Task.Delay(1000);
            foreach (var part in s.Partials.Values)
                try { File.Delete(part.Part); } catch { }
        });
        Failed?.Invoke(s.Request.SessionId, reason);
        if (s.Files.Count > 0) Ended?.Invoke(s.Request, s.Saved, reason);
    }

    /// <summary>Called by the UI when the user cancels a running receive.</summary>
    public void CancelCurrent()
    {
        Session? s;
        lock (_lock) s = _session;
        if (s != null) End(s, "Cancelled");
    }

    /// <summary>
    /// Maps a sender-supplied name like "Photos/2024/a.jpg" into SaveDir: invalid
    /// characters and ".." are stripped, and existing files are never overwritten.
    /// </summary>
    /// <summary>One file or folder name, made safe: invalid characters replaced, trailing dots and spaces gone.</summary>
    public static string CleanPart(string p)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(p.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return clean.Length > 0 && clean != "." && clean != ".." ? clean : "file";
    }

    /// <param name="into">A drag's staging folder: names are kept exactly, replacing its placeholders.</param>
    string SafeTarget(string name, string? into = null)
    {
        var parts = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.Trim().TrimEnd('.').Length > 0 && p != "." && p != "..")
            .Select(CleanPart)
            .ToList();
        if (parts.Count == 0) parts.Add("file");

        var root = Path.GetFullPath(into ?? SaveDir);
        var path = Path.GetFullPath(Path.Combine([root, .. parts]));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            path = Path.Combine(root, parts[^1]);

        if (into != null) return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; File.Exists(path) || File.Exists(path + ".part"); i++)
            path = Path.Combine(dir, $"{stem} ({i}){ext}");
        return path;
    }

    public async ValueTask DisposeAsync()
    {
        if (_app != null) await _app.DisposeAsync();
    }
}
