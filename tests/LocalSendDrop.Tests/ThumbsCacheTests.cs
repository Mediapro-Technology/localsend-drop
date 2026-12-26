using LocalSendDrop;
using Xunit;

public class ThumbsCacheTests
{
    [Fact]
    public async Task Hundreds_of_files_with_no_preview_never_hang_the_cache()
    {
        // Review round 3 (2026-12-18): finished-but-empty entries looked "in flight", so eviction looped forever.
        var dir = Path.Combine(Path.GetTempPath(), "lsd-thumbs-" + Guid.NewGuid().ToString("N")[..8]);
        var run = Task.Run(async () =>
        {
            for (var i = 0; i < 400; i++) Thumbs.Preview(Path.Combine(dir, $"missing-{i}.xyz"), () => { });
            await Task.Delay(1500);   // let the loads finish as "no preview"
            for (var i = 400; i < 800; i++) Thumbs.Preview(Path.Combine(dir, $"missing-{i}.xyz"), () => { });
        });
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(20_000)));
        await run;
    }
}
