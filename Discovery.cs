using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace LocalSendDrop;

/// <summary>
/// Finds LocalSend devices. We multicast an announcement; every LocalSend on the
/// network answers by calling POST /register on our <see cref="Server"/>. We also
/// answer other devices' announcements, which is how LocalSend itself finds peers.
/// </summary>
sealed class Discovery(Identity id) : IDisposable
{
    static readonly IPAddress Group = IPAddress.Parse("224.0.0.167");
    const int MulticastPort = 53317;

    readonly ConcurrentDictionary<string, Device> _devices = new();
    readonly CancellationTokenSource _stop = new();
    UdpClient? _udp;

    /// <summary>Port of our HTTPS server, set before <see cref="Start"/>.</summary>
    public int HttpPort { get; set; }
    public event Action? Changed;

    public IReadOnlyList<Device> Devices =>
        _devices.Values.OrderBy(d => d.Alias, StringComparer.CurrentCultureIgnoreCase).ToList();

    public void Start()
    {
        StartMulticast();
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    if (_udp is { } udp) Rejoin(udp, Group, LocalIPv4());
                    await AnnounceAsync();
                    await Task.Delay(TimeSpan.FromMinutes(5), _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Diag.Log($"announce loop: {e}");
                    try { await Task.Delay(30_000, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                }
            }
        });
    }

    public DeviceInfo OurInfo(bool? announce = null) => new()
    {
        Alias = id.Alias, DeviceModel = "Windows", DeviceType = "desktop",
        Fingerprint = id.Fingerprint, Port = HttpPort, Protocol = "https", Announce = announce,
    };

    // ---- multicast ----

    static List<IPAddress> LocalIPv4() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .ToList();

    void StartMulticast()
    {
        var udp = new UdpClient { ExclusiveAddressUse = false };
        // LocalSend on this PC also binds 53317 with SO_REUSEADDR, so we can share it.
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, MulticastPort));
        Rejoin(udp, Group, LocalIPv4());
        _udp = udp;
        // Wi-Fi reconnecting (sleep, roaming) loses the membership: without it this PC stops hearing
        // announcements, while its own still go out, so others see it only when it announces itself.
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;

        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try { r = await udp.ReceiveAsync(_stop.Token); }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { await Task.Delay(50).ConfigureAwait(false); continue; } // e.g. ICMP errors surfacing on Windows
                try { OnDatagram(r.Buffer, r.RemoteEndPoint.Address); }
                catch (Exception e) when (e is not OutOfMemoryException) { Diag.Log($"datagram from {r.RemoteEndPoint}: {e}"); }
            }
        });
    }

    int _rejoinPending;   // a burst of network events (a flapping adapter) makes one rejoin, not one each

    void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (_udp is not { } udp || Interlocked.Exchange(ref _rejoinPending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2000, _stop.Token).ConfigureAwait(false);   // let the new address settle
                Volatile.Write(ref _rejoinPending, 0);   // events from here on start a new round
                Rejoin(udp, Group, LocalIPv4());
                await AnnounceAsync();
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }   // closing
        });
    }

    /// <summary>Joins the group afresh on each interface (dropped first, so a stale membership is renewed). How many joined.</summary>
    internal static int Rejoin(UdpClient udp, IPAddress group, IEnumerable<IPAddress> ips)
    {
        var joined = 0;
        foreach (var ip in ips)
        {
            try { udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.DropMembership, new MulticastOption(group, ip)); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
            try { udp.JoinMulticastGroup(group, ip); joined++; } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        }
        return joined;
    }

    internal void OnDatagram(byte[] data, IPAddress from)
    {
        DeviceInfo? msg;
        try { msg = JsonSerializer.Deserialize<DeviceInfo>(data, Json.Options); }
        catch { return; }
        if (msg == null || string.IsNullOrEmpty(msg.Fingerprint) || IsUs(msg)) return;

        Check(msg, from);
    }

    const int MaxDevices = 1000, MaxChecks = 256, MaxChecksPerIp = 8;
    readonly HashSet<(string Ip, int Port, string Key)> _checking = [];
    readonly SemaphoreSlim _checks = new(32);

    /// <summary>
    /// Someone says a device is there. Answers with a register request and lists the device only if that
    /// succeeds, so everything shown is reachable and, over HTTPS, holds the certificate it's listed by.
    /// </summary>
    public void Check(DeviceInfo msg, IPAddress from)
    {
        if (!Usable(msg) || IsUs(msg)) return;
        var ip = Plain(from);
        var check = (ip.ToString(), msg.Port, Key(msg));
        lock (_checking)
            if (_checking.Count >= MaxChecks || _checking.Count(c => c.Ip == check.Item1) >= MaxChecksPerIp || !_checking.Add(check)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await _checks.WaitAsync(_stop.Token);
                try { await RegisterWithAsync(msg, ip); }
                finally { _checks.Release(); }
            }
            catch (OperationCanceledException) { }
            finally { lock (_checking) _checking.Remove(check); }
        });
    }

    async Task RegisterWithAsync(DeviceInfo msg, IPAddress ip)
    {
        var d = new Device { Fingerprint = msg.Fingerprint, Ip = ip.ToString(), Port = msg.Port, Protocol = msg.Protocol };
        try
        {
            using var client = LsHttp.Create(id, LsHttp.PinFor(d), TimeSpan.FromSeconds(5));
            var resp = await client.PostAsJsonAsync(d.BaseUrl + "/register", OurInfo(), Json.Options, _stop.Token);
            if (!resp.IsSuccessStatusCode) return;
            // What the device says about itself beats what was said about it.
            var answer = await ReadInfo(resp);
            if (answer is { Fingerprint.Length: > 0 } && !Same(answer.Fingerprint, msg.Fingerprint)) return;
            var info = new DeviceInfo
            {
                Alias = answer is { Alias.Length: > 0 } ? answer.Alias : msg.Alias,
                DeviceModel = answer?.DeviceModel ?? msg.DeviceModel, DeviceType = answer?.DeviceType ?? msg.DeviceType,
                Fingerprint = msg.Fingerprint, Port = msg.Port, Protocol = msg.Protocol,
            };
            // It only moves when it's gone from where it was.
            if (_devices.TryGetValue(Key(msg), out var known) && known.Root != d.Root && await AnswersAsync(known))
            {
                known.LastSeen = DateTime.UtcNow;
                return;
            }
            Upsert(info, ip);
        }
        catch { /* unreachable or wrong certificate: ignore */ }
    }

    /// <summary>The device still answers at the address it's listed at.</summary>
    async Task<bool> AnswersAsync(Device d)
    {
        try
        {
            using var client = LsHttp.Create(id, LsHttp.PinFor(d), TimeSpan.FromSeconds(3));
            var resp = await client.GetAsync(d.BaseUrl + "/info", _stop.Token);
            return resp.IsSuccessStatusCode && (d.Protocol == "https" || await ReadInfo(resp) is { } i && Same(Key("http", i.Fingerprint), d.Fingerprint));
        }
        catch { return false; }
    }

    async Task<DeviceInfo?> ReadInfo(HttpResponseMessage resp)
    {
        try { return await resp.Content.ReadFromJsonAsync<DeviceInfo>(Json.Options, _stop.Token); }
        catch (JsonException) { return null; }
    }

    static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    static IPAddress Plain(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    bool IsUs(DeviceInfo i) => Same(i.Fingerprint, id.Fingerprint);
    static bool Usable(DeviceInfo i) => i.Protocol is "http" or "https" && i.Port is > 0 and <= 65535 && i.Fingerprint is { Length: > 0 and <= 128 };

    /// <summary>
    /// What a device is listed by. Without encryption nothing proves its fingerprint, so it's a device of its
    /// own: it can't take the place of an encrypted one, or its nickname, notes or trust.
    /// </summary>
    static string Key(string protocol, string fingerprint) => protocol == "https" ? fingerprint.ToUpperInvariant() : "http:" + fingerprint;
    static string Key(DeviceInfo i) => Key(i.Protocol, i.Fingerprint);
    static string? Short(string? s) => s is { Length: > 100 } ? s[..100] : s;

    /// <summary>Asks every LocalSend device on the network to report in.</summary>
    public async Task AnnounceAsync()
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(OurInfo(announce: true), Json.Options);
        var target = new IPEndPoint(Group, MulticastPort);
        foreach (var delay in new[] { 0, 300, 1000 })
        {
            await Task.Delay(delay).ConfigureAwait(false);
            foreach (var ip in LocalIPv4())
            {
                try
                {
                    // One socket per interface so the announcement leaves every network.
                    using var s = new UdpClient(new IPEndPoint(ip, 0));
                    s.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, ip.GetAddressBytes());
                    s.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                    await s.SendAsync(payload, target);
                }
                catch (SocketException) { }
            }
        }
    }

    /// <summary>Announces, then drops devices that didn't answer within a few seconds.</summary>
    public async Task RefreshAsync()
    {
        var started = DateTime.UtcNow;
        await AnnounceAsync();
        await Task.Delay(3000);
        var stale = _devices.Values.Where(d => d.LastSeen < started).ToList();
        foreach (var d in stale) _devices.TryRemove(d.Fingerprint, out _);
        if (stale.Count > 0) Changed?.Invoke();
    }

    /// <summary>The listed device with this fingerprint, if it's the one at this address.</summary>
    public Device? KnownAt(string ip, string fingerprint) =>
        fingerprint.Length == 0 ? null : new[] { Key("https", fingerprint), Key("http", fingerprint) }
            .Select(k => _devices.GetValueOrDefault(k)).FirstOrDefault(d => d?.Ip == ip);

    /// <summary>Lists a device that showed it's there: see <see cref="Check"/>, or its own certificate.</summary>
    public void Upsert(DeviceInfo info, IPAddress ip)
    {
        if (!Usable(info) || IsUs(info)) return;
        var key = Key(info);
        if (_devices.Count >= MaxDevices && !_devices.ContainsKey(key)) return;
        var d = _devices.GetOrAdd(key, fp => new Device { Fingerprint = fp });
        d.Alias = Short(info.Alias) ?? "";
        d.DeviceModel = Short(info.DeviceModel);
        d.DeviceType = Short(info.DeviceType);
        d.Ip = Plain(ip).ToString();
        d.Port = info.Port;
        d.Protocol = info.Protocol;
        d.LastSeen = DateTime.UtcNow;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _stop.Cancel();
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        _udp?.Dispose();
    }
}
