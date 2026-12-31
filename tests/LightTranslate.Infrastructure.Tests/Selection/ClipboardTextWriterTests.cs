using System.Runtime.InteropServices;
using LightTranslate.Infrastructure.Selection;

namespace LightTranslate.Infrastructure.Tests.Selection;

public sealed class ClipboardTextWriterTests
{
    private static ExternalException Busy() => new COMException("busy", unchecked((int)0x800401D0));

    [Fact]
    public async Task BusyClipboardRetriesAndWritesOriginalTextExactlyOnce()
    {
        var attempts = 0;
        var result = new List<string>();
        var waits = new List<int>();
        var writer = new ClipboardTextWriter(text =>
        {
            if (++attempts <= 2) throw Busy();
            result.Add(text);
        }, () => 27, delay => { waits.Add(delay); return Task.CompletedTask; });
        Assert.Equal(ClipboardWriteResult.Written, await writer.WriteAsync("图 2\nA ≥ B", () => true));
        Assert.Equal(["图 2\nA ≥ B"], result);
        Assert.Equal(2, waits.Count);
    }

    [Fact]
    public async Task AnotherApplicationCopiedSomethingDuringTheWait()
    {
        var writes = 0;
        uint sequence = 101;
        var writer = new ClipboardTextWriter(_ => { writes++; throw Busy(); }, () => sequence,
            _ => { sequence++; return Task.CompletedTask; });
        Assert.Equal(ClipboardWriteResult.Changed, await writer.WriteAsync("old", () => true));
        Assert.Equal(1, writes);
    }

    [Fact]
    public async Task ANewRequestInAnotherWindowSupersedesTheOlderOne()
    {
        var allow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<string>();
        var busy = true;
        var writer = new ClipboardTextWriter(text =>
        {
            if (busy) throw Busy();
            writes.Add(text);
        }, () => 77, _ => allow.Task);
        var first = writer.WriteAsync("old", () => true);
        busy = false;
        var second = await writer.WriteAsync("new", () => true);
        allow.SetResult();
        Assert.Equal(ClipboardWriteResult.Written, second);
        Assert.Equal(ClipboardWriteResult.Superseded, await first);
        Assert.Equal(["new"], writes);
    }

    [Fact]
    public async Task PhotoCopyAndTextCopyShareTheSameOrdering()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<string>();
        var writer = new ClipboardTextWriter(writes.Add, () => 45, _ => gate.Task);
        var busy = true;
        var photo = writer.WritePayloadAsync(() =>
        {
            if (busy) throw Busy();
            writes.Add("photo");
        }, () => true);
        busy = false;
        Assert.Equal(ClipboardWriteResult.Written, await writer.WriteAsync("newer", () => true));
        gate.SetResult();
        Assert.Equal(ClipboardWriteResult.Superseded, await photo);
        Assert.Equal(["newer"], writes);
    }

    [Fact]
    public async Task ClosedWindowOrReplacedSelectionCancelsTheRetry()
    {
        var writes = 0;
        var writer = new ClipboardTextWriter(_ => { writes++; throw Busy(); }, () => 1, _ => Task.CompletedTask);
        Assert.Equal(ClipboardWriteResult.Superseded, await writer.WriteAsync("old", () => false));
        Assert.Equal(1, writes);
    }

    [Theory]
    [InlineData(0, true, 1)]
    [InlineData(4, false, 1)]
    [InlineData(4, true, 5)]
    public async Task RetriesHaveAnUpperBoundAndRequireAKnownSequenceAndOpenFailure(
        int sequence, bool cannotOpen, int expectedAttempts)
    {
        var writes = 0;
        var writer = new ClipboardTextWriter(_ => { writes++; throw cannotOpen ? Busy() : new ExternalException(); },
            () => (uint)sequence, _ => Task.CompletedTask);
        Assert.Equal(ClipboardWriteResult.Busy, await writer.WriteAsync("test", () => true));
        Assert.Equal(expectedAttempts, writes);
    }
}
