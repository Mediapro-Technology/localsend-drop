using LocalSendDrop;
using Xunit;

public class DiagTests
{
    [Fact]
    public void A_hang_dump_is_a_real_memory_dump_and_only_the_newest_are_kept()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lsd-diag-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string? last = null;
            for (var i = 0; i < 4; i++)
            {
                last = Diag.DumpHang(dir);
                Assert.True(File.Exists(last), last);
                Thread.Sleep(1100);   // file names carry the second
            }
            Assert.Equal("MDMP", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(last!).AsSpan(0, 4)));
            Assert.Equal(3, Directory.GetFiles(dir, "*.dmp").Length);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
