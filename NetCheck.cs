namespace LocalSendDrop;

/// <summary>
/// Windows marks new networks Public (an office Ethernet included), and on many PCs the
/// firewall is on for Public networks only. Our rules now open every profile, but a Public
/// network can still be locked down ("block all incoming"), so we name any Public network
/// and offer to make it Private.
/// </summary>
static class NetCheck
{
    /// <summary>Connected networks: name and category (0 Public, 1 Private, 2 Domain). Empty if Windows won't say.</summary>
    public static List<(string Name, int Category)> Connected()
    {
        var list = new List<(string, int)>();
        try
        {
            // INetworkListManager (netprofm).
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!;
            dynamic nlm = Activator.CreateInstance(type)!;
            foreach (dynamic network in nlm.GetNetworks(1)) // NLM_ENUM_NETWORK_CONNECTED
            {
                try { list.Add(((string)network.GetName(), (int)network.GetCategory())); }
                catch { }   // one adapter going away mustn't hide the others
            }
        }
        catch { }
        return list;
    }

    /// <summary>Names of the Public ones.</summary>
    public static List<string> PublicNames(IEnumerable<(string Name, int Category)> networks) =>
        networks.Where(n => n.Category == 0).Select(n => n.Name).Distinct().ToList();

    /// <summary>
    /// The elevated script that makes every network that is Public right now Private. It takes no
    /// input: network names are chosen by whoever runs the network (a hotspot can be named
    /// anything), so none of them may reach a script that runs as administrator.
    /// </summary>
    internal const string PrivateScript =
        "$ErrorActionPreference='Stop'; Get-NetConnectionProfile | Where-Object NetworkCategory -eq 'Public' | Set-NetConnectionProfile -NetworkCategory Private";

    /// <summary>Makes the Public networks Private (Windows asks for permission). Null when done, otherwise why not.</summary>
    public static async Task<string?> MakePrivateAsync()
    {
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(PrivateScript));
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
            { Verb = "runas", UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden });
            if (p == null) return "Windows didn't start it";
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? null : "Windows couldn't change it";
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return "you didn't allow it"; }
        catch (Exception e) { return e.Message; }   // runs from a click handler: never let it throw
    }

    /// <summary>Opens Windows Settings where the network profile (Public/Private) is changed.</summary>
    public static void OpenSettings() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true });
}
