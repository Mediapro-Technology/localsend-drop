using LocalSendDrop;
using Xunit;

public class ServerIdleTests
{
    const long Start = 1_000_000;

    [Fact]
    public void An_accepted_transfer_with_nothing_sent_for_2_minutes_is_let_go()
    {
        // Review 2026-12-18: _session stayed set forever, so every later send got 409 until a restart.
        Assert.True(Server.IsIdle(uploading: false, reconnecting: false, Start, Start + Server.IdleLimitMs + 1));
    }

    [Fact]
    public void A_quiet_minute_is_not_idle_yet()
    {
        Assert.False(Server.IsIdle(false, false, Start, Start + 60_000));
    }

    [Fact]
    public void A_pending_reconnect_is_never_idle()
    {
        Assert.False(Server.IsIdle(uploading: false, reconnecting: true, Start, Start + Server.StallLimitMs * 10));
    }

    [Fact]
    public void An_open_upload_gets_longer_but_not_forever()
    {
        // Review round 1: a connection that died silently mid-file kept the PC busy for good.
        Assert.False(Server.IsIdle(uploading: true, reconnecting: false, Start, Start + Server.IdleLimitMs + 1));
        Assert.True(Server.IsIdle(uploading: true, reconnecting: false, Start, Start + Server.StallLimitMs + 1));
    }
}
