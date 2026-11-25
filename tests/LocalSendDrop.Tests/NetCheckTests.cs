using LocalSendDrop;
using Xunit;

public class NetCheckTests
{
    [Fact]
    public void A_public_network_is_named_even_when_another_is_private()
    {
        // 2026-11-25: Ethernet Public + Wi-Fi Private gave no warning, and Ethernet discovery was blocked.
        var names = NetCheck.PublicNames([("Network 3", 0), ("HomeWiFi", 1)]);
        Assert.Equal(["Network 3"], names);
    }

    [Fact]
    public void Private_and_domain_networks_are_not_named()
    {
        Assert.Empty(NetCheck.PublicNames([("HomeWiFi", 1), ("corp.local", 2)]));
    }
}

public class NetCheckSecurityTests
{
    [Fact]
    public void The_elevated_script_carries_no_network_name()
    {
        // Security 2026-11-25: a hotspot named "a’; <cmd>; ’" must never reach the admin PowerShell.
        // The script is a constant that picks networks by category itself.
        Assert.DoesNotContain("-Name", NetCheck.PrivateScript);
        Assert.Contains("NetworkCategory -eq 'Public'", NetCheck.PrivateScript);
    }
}
