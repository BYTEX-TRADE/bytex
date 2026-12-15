using System.Text;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Persistence;

namespace Bytex.Live.Tests;

// Why: NodeStore drops records in two places (when the queue is full at Append, and when the writer hits an IOException)
// and FlushAsync waits for queued records to land on disk. WriteLoop previously counted a failed multi-line batch as a
// single drop, and FlushAsync credited enqueue-time drops (which were never counted in _enqueued) against _enqueued,
// allowing FlushAsync to return before queued records were written.
public sealed class NodeStoreJournalDropTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bytex-store-drop-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class FailingBatchWriter : StringWriter
    {
        private readonly ManualResetEventSlim _firstEntered;
        private readonly ManualResetEventSlim _release;
        private bool _blocked;

        public FailingBatchWriter(ManualResetEventSlim firstEntered, ManualResetEventSlim release)
        {
            _firstEntered = firstEntered;
            _release = release;
        }

        public override void WriteLine(string? value)
        {
            if (!_blocked)
            {
                _blocked = true;
                _firstEntered.Set();
                _release.Wait(TimeSpan.FromSeconds(10));
            }

            base.WriteLine(value);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                throw new IOException("Simulated disk write failure on close");
            }
        }
    }

    private sealed class BlockingFirstBatchWriter : TextWriter
    {
        private readonly string _path;
        private readonly ManualResetEventSlim _firstEntered;
        private readonly ManualResetEventSlim _release;
        private readonly StringBuilder _buffer = new();

        public BlockingFirstBatchWriter(string path, ManualResetEventSlim firstEntered, ManualResetEventSlim release)
        {
            _path = path;
            _firstEntered = firstEntered;
            _release = release;
        }

        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value)
        {
            _firstEntered.Set();
            _release.Wait(TimeSpan.FromSeconds(10));
            _buffer.AppendLine(value);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                File.AppendAllText(_path, _buffer.ToString(), Encoding.UTF8);
            }

            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task Write_loop_failure_counts_every_record_in_the_failed_batch_as_dropped()
    {
        ManualResetEventSlim firstEntered = new(false);
        ManualResetEventSlim release = new(false);

        await using NodeStore store = new(
            new NodeStoreConfig { Directory = _directory },
            queueCapacity: 100,
            openWriter: _ => new FailingBatchWriter(firstEntered, release));

        // Hold the first write open while queuing 4 more records so all 5 drain in one batch and fail on close.
        store.Append(new JournalRecord(new UnixNanos(1_000_000_000L), "log", Message: "b0"));
        Assert.True(firstEntered.Wait(TimeSpan.FromSeconds(5)));

        for (int i = 1; i <= 4; i++)
        {
            store.Append(new JournalRecord(new UnixNanos(1_000_000_000L + i), "log", Message: $"b{i}"));
        }

        release.Set();
        await store.FlushAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(5, store.Dropped);
    }

    [Fact]
    public async Task Flush_waits_for_all_enqueued_records_even_when_earlier_records_were_dropped_on_enqueue()
    {
        ManualResetEventSlim firstBatchEntered = new(false);
        ManualResetEventSlim releaseFirstBatch = new(false);
        int writes = 0;

        await using NodeStore store = new(
            new NodeStoreConfig { Directory = _directory },
            queueCapacity: 2,
            openWriter: path =>
            {
                if (Interlocked.Increment(ref writes) == 1)
                {
                    return new BlockingFirstBatchWriter(path, firstBatchEntered, releaseFirstBatch);
                }

                return new StreamWriter(path, append: true, Encoding.UTF8);
            });

        // First record enters WriteLoop and blocks, freeing the capacity-2 queue.
        store.Append(new JournalRecord(new UnixNanos(1_000_000_000L), "log", Message: "r0"));
        Assert.True(firstBatchEntered.Wait(TimeSpan.FromSeconds(5)));

        // Fill capacity-2 queue and overflow it so _enqueueDropped > 0 while 2 records remain queued.
        for (int i = 1; i <= 5; i++)
        {
            store.Append(new JournalRecord(new UnixNanos(1_000_000_000L + i), "log", Message: $"r{i}"));
        }

        Assert.Equal(3, store.Dropped);

        // FlushAsync must not return early while the 2 queued records and first record are still unwritten.
        Task flush = store.FlushAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(50);
        Assert.False(flush.IsCompleted);

        releaseFirstBatch.Set();
        await flush;

        List<JournalRecord> records = store.Read().ToList();
        Assert.Equal(3, records.Count);
    }
}
