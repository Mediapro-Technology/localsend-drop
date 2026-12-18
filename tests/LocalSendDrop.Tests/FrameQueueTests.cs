using LocalSendDrop;
using Xunit;

public class FrameQueueTests
{
    /// <summary>A pipe whose other end never reads: every write waits forever.</summary>
    sealed class StuckStream : Stream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) =>
            new(Task.Delay(Timeout.Infinite, ct));
        public override void Write(byte[] buffer, int offset, int count) => Thread.Sleep(Timeout.Infinite);
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => 0; public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int c) => 0;
        public override long Seek(long o, SeekOrigin s) => 0;
        public override void SetLength(long v) { }
    }

    [Fact]
    public void A_peer_that_stops_reading_never_blocks_the_caller()
    {
        // Hang 2026-12-18: pipe writes were synchronous, so a peer that stopped reading froze the UI/hook thread.
        var broken = new ManualResetEventSlim();
        using var q = new FrameQueue(new StuckStream(), broken.Set);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var accepted = 0;
        for (var i = 0; i < 25_000; i++) if (q.Post([1, 2, 3])) accepted++;
        Assert.True(watch.ElapsedMilliseconds < 2000, $"posting took {watch.ElapsedMilliseconds} ms");
        Assert.InRange(accepted, 1, 20_000);          // gave up at the backlog limit
        Assert.True(broken.Wait(2000));               // and said so
        Assert.False(q.Post([1]));
    }

    [Fact]
    public async Task Frames_arrive_in_the_order_they_were_posted()
    {
        var sink = new MemoryStream();
        using var q = new FrameQueue(sink, () => { });
        for (byte i = 0; i < 50; i++) Assert.True(q.Post([i]));
        for (var t = 0; t < 100 && sink.Length < 50; t++) await Task.Delay(20);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => (byte)i), sink.ToArray());
    }

    [Fact]
    public async Task A_failed_write_reports_once_and_stops_accepting()
    {
        var broken = 0;
        var closed = new MemoryStream();
        closed.Dispose();                              // writing to it throws ObjectDisposedException
        using var q = new FrameQueue(closed, () => Interlocked.Increment(ref broken));
        q.Post([1]);
        for (var t = 0; t < 100 && Volatile.Read(ref broken) == 0; t++) await Task.Delay(20);
        Assert.Equal(1, broken);
        Assert.False(q.Post([2]));
        await Task.Delay(100);
        Assert.Equal(1, broken);
    }
}
