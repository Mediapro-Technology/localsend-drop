using System.Runtime.CompilerServices;
using Xunit;

/// <summary>The tests get settings, history and an identity of their own: the ones of whoever runs them are never read or written.</summary>
static class TestData
{
    [ModuleInitializer]
    internal static void Use()
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);   // as the app does, before anything is drawn
        var dir = Directory.CreateTempSubdirectory("lsdrop-tests-").FullName;
        Environment.SetEnvironmentVariable("LSDROP_DATA", dir);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(dir, true); } catch { } };
    }
}

/// <summary>Tests with real windows share the pretend screen and the look, so nothing else runs beside them.</summary>
[CollectionDefinition("windows", DisableParallelization = true)]
public class WindowsCollection;
