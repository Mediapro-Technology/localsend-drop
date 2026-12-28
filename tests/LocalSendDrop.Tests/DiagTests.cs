using System.Runtime.InteropServices;
using LocalSendDrop;
using Xunit;

public class DiagTests
{
    /// <summary>The app as built beside these tests: it writes the dump (this process is the test runner).</summary>
    static string App => Path.Combine(AppContext.BaseDirectory.Replace(@"tests\LocalSendDrop.Tests\bin\", @"bin\"), "LocalSendDrop.exe");

    [DllImport("kernel32.dll")] static extern IntPtr GetProcessHeap();
    [DllImport("kernel32.dll")] static extern bool HeapLock(IntPtr heap);
    [DllImport("kernel32.dll")] static extern bool HeapUnlock(IntPtr heap);
    [DllImport("ntdll.dll")] static extern int LdrLockLoaderLock(uint flags, IntPtr state, out nuint cookie);
    [DllImport("ntdll.dll")] static extern int LdrUnlockLoaderLock(uint flags, nuint cookie);

    [Fact]
    public void Recording_a_hang_works_while_other_threads_take_Windows_locks()
    {
        // Seen 2026-12-28: a process that dumps itself stops its other threads first. One of them held a lock at that
        // moment, which was then never let go, and the process hung for good. Here two threads hold the memory lock and
        // the library lock nearly all the time.
        var dir = Path.Combine(Path.GetTempPath(), "lsd-diag-" + Guid.NewGuid().ToString("N")[..8]);
        var stop = false;
        void Busy(Action take, Action letGo) => new Thread(() =>
        {
            while (!Volatile.Read(ref stop)) { take(); Thread.SpinWait(5000); letGo(); Thread.SpinWait(50); }
        }) { IsBackground = true }.Start();
        nuint cookie = 0;
        try
        {
            Diag.DumpHang(dir, App);   // so everything it needs is loaded
            Busy(() => HeapLock(GetProcessHeap()), () => HeapUnlock(GetProcessHeap()));
            Busy(() => LdrLockLoaderLock(0, 0, out cookie), () => LdrUnlockLoaderLock(0, cookie));
            Thread.Sleep(1100);        // file names carry the second
            var path = Diag.DumpHang(dir, App);
            Assert.True(File.Exists(path), path);
        }
        finally
        {
            Volatile.Write(ref stop, true);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void A_dump_never_writes_over_a_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "someone's work");
            using var p = System.Diagnostics.Process.Start(App, ["--dump", Environment.ProcessId.ToString(), file]);
            Assert.True(p.WaitForExit(20_000));
            Assert.NotEqual(0, p.ExitCode);
            Assert.Equal("someone's work", File.ReadAllText(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_hang_dump_is_a_real_memory_dump_and_only_the_newest_are_kept()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lsd-diag-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string? last = null;
            for (var i = 0; i < 4; i++)
            {
                last = Diag.DumpHang(dir, App);
                Assert.True(File.Exists(last), last);
                Thread.Sleep(1100);   // file names carry the second
            }
            Assert.Equal("MDMP", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(last!).AsSpan(0, 4)));
            Assert.Equal(3, Directory.GetFiles(dir, "*.dmp").Length);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
