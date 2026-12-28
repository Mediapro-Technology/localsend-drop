using System.Net;
using LocalSendDrop;
using Xunit;

/// <summary>Only a sender's own certificate says who they are; what they write about themselves doesn't.</summary>
[Collection("network")]
public class SenderCheckTests
{
    static async Task<(IncomingRequest? Seen, HttpStatusCode Status)> Offer(HttpClient client, string fingerprint, bool plain = false)
    {
        var (server, discovery) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = discovery;
        IncomingRequest? seen = null;
        server.AskAccept = (r, _) => { seen = r; return Task.FromResult(false); };
        var root = plain ? $"http://127.0.0.1:{QrShare.Port}" : $"https://127.0.0.1:{server.Port}";
        var resp = await client.PostAsync(root + "/api/localsend/v2/prepare-upload", Net.Json(Net.Offer(fingerprint)));
        return (seen, resp.StatusCode);
    }

    static Settings Known(string fingerprint) => new() { ReceiveMode = "known", Trusted = [fingerprint] };

    [Fact]
    public async Task NoCertificate_IsAskedAbout_WhateverTheyClaim()
    {
        using var stranger = Net.Stranger();
        var (seen, _) = await Offer(stranger, "TRUSTED");
        Assert.NotNull(seen);
        Assert.False(ReceiveRules.AutoAccept(Known("TRUSTED"), seen));
        Assert.False(ReceiveRules.Trusted(Known("TRUSTED"), seen));
        Assert.Equal("", seen.SenderFingerprint);
    }

    [Fact]
    public async Task NoCertificate_DoesNotUseUpAFileRequest()
    {
        FileRequests.Remember("ASKED");
        using var stranger = Net.Stranger();
        var (seen, _) = await Offer(stranger, "ASKED");
        Assert.False(ReceiveRules.AskedFor(seen!));
        Assert.True(FileRequests.Consume("ASKED"));   // still there for the real one
    }

    [Fact]
    public async Task OwnCertificate_IsAcceptedAsBefore()
    {
        var friend = Net.Someone("friend");
        using var client = LsHttp.Create(friend, null, TimeSpan.FromSeconds(10));
        var (seen, _) = await Offer(client, "SOMEONE-ELSE");
        Assert.Equal(friend.Fingerprint, seen!.SenderFingerprint);   // the certificate counts, not the claim
        Assert.True(ReceiveRules.AutoAccept(Known(friend.Fingerprint), seen));
        Assert.False(ReceiveRules.AutoAccept(Known("SOMEONE-ELSE"), seen));
    }

    [Fact]
    public async Task PlainPort_OnlyServesQrPages()
    {
        using var stranger = Net.Stranger();
        var (seen, status) = await Offer(stranger, "TRUSTED", plain: true);
        Assert.Null(seen);
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Theory, InlineData("wave"), InlineData("request"), InlineData("screen/offer")]
    public async Task OurExtras_NeedACertificate(string what)
    {
        var (server, discovery) = await Net.Start(Net.Someone("me"));
        await using var _ = server;
        using var __ = discovery;
        var heard = 0;
        server.Waved += (_, _) => heard++;
        server.FileRequested += _ => heard++;
        server.ScreenOffered += _ => heard++;
        const string body = """{"alias":"x","fingerprint":"TRUSTED","port":1,"token":"0123456789abcdef0123"}""";
        var url = $"https://127.0.0.1:{server.Port}/api/localsend-drop/v1/{what}";
        using var stranger = Net.Stranger();
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsync(url, Net.Json(body))).StatusCode);
        Assert.Equal(0, heard);
        using var friend = LsHttp.Create(Net.Someone("friend"), null, TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, (await friend.PostAsync(url, Net.Json(body))).StatusCode);
        Assert.Equal(1, heard);
    }
}
