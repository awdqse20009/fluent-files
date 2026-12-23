using System.Collections.Concurrent;
using FluentFiles.Core.Abstractions;
using FluentFiles.Core.FileSystem;
using FluentFiles.Core.Operations;
using Xunit;

namespace FluentFiles.Core.Tests;

public class OperationQueueTests
{
    private static async Task<FileOperation> RunAsync(OperationQueue queue, FileOperationRequest request, int timeoutSeconds = 10)
    {
        var operation = queue.Enqueue(request);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
        return operation;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Условие не выполнилось вовремя.");
            }

            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Copy_SingleFile_CopiesContentAndReportsProgress()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Src");
        fs.AddDirectory(@"C:\Dst");
        fs.AddFile(@"C:\Src\a.txt", "hello");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\a.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal("hello", fs.GetText(@"C:\Dst\a.txt"));
        Assert.Equal(1, op.ItemsDone);
        Assert.Equal(1, op.ItemsTotal);
        Assert.Equal(5, op.BytesDone);
        Assert.Equal(5, op.BytesTotal);
        Assert.Equal(1.0, op.Progress, 3);
        Assert.Empty(fs.AllPaths.Where(p => p.Contains("~ff-")));
    }

    [Fact]
    public async Task Copy_Directory_CopiesRecursively()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\a.txt", "1234");
        fs.AddFile(@"C:\Src\Sub\b.txt", "12");
        fs.AddDirectory(@"C:\Src\Empty");
        fs.AddDirectory(@"C:\Dst");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.True(fs.DirectoryExists(@"C:\Dst\Src\Empty"));
        Assert.Equal("1234", fs.GetText(@"C:\Dst\Src\a.txt"));
        Assert.Equal("12", fs.GetText(@"C:\Dst\Src\Sub\b.txt"));
        Assert.Equal(6, op.BytesDone);
        Assert.Equal(5, op.ItemsTotal); // Src, a.txt, Sub, b.txt, Empty
        Assert.Equal(5, op.ItemsDone);
    }

    [Fact]
    public async Task Copy_Conflict_Replace_OverwritesTarget()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\a.txt", "new");
        fs.AddFile(@"C:\Dst\a.txt", "old");

        using var queue = new OperationQueue(fs, new AutoConflictResolver(ConflictDecision.Replace));
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\a.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal("new", fs.GetText(@"C:\Dst\a.txt"));
    }

    [Fact]
    public async Task Copy_Conflict_Skip_LeavesTargetUntouched()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\a.txt", "new");
        fs.AddFile(@"C:\Dst\a.txt", "old");

        using var queue = new OperationQueue(fs, new AutoConflictResolver(ConflictDecision.Skip));
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\a.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal("old", fs.GetText(@"C:\Dst\a.txt"));
        Assert.Equal(1, op.ItemsSkipped);
        Assert.Equal(0, op.ItemsDone);
    }

    [Fact]
    public async Task Copy_Conflict_Rename_CreatesUniqueName()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\report.txt", "new");
        fs.AddFile(@"C:\Dst\report.txt", "old");
        fs.AddFile(@"C:\Dst\report (1).txt", "older");

        using var queue = new OperationQueue(fs, new AutoConflictResolver(ConflictDecision.Rename));
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\report.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal("old", fs.GetText(@"C:\Dst\report.txt"));
        Assert.Equal("new", fs.GetText(@"C:\Dst\report (2).txt"));
    }

    [Fact]
    public async Task Copy_Conflict_Cancel_StopsOperationAndKeepsTarget()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\a.txt", "new");
        fs.AddFile(@"C:\Dst\a.txt", "old");

        using var queue = new OperationQueue(fs, new AutoConflictResolver(ConflictDecision.Cancel));
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\a.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Cancelled, op.State);
        Assert.Equal("old", fs.GetText(@"C:\Dst\a.txt"));
    }

    [Fact]
    public async Task Copy_Conflict_ApplyToAll_AsksResolverOnce()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\a.txt", "a-new");
        fs.AddFile(@"C:\Src\b.txt", "b-new");
        fs.AddFile(@"C:\Dst\a.txt", "a-old");
        fs.AddFile(@"C:\Dst\b.txt", "b-old");

        var resolver = new CountingResolver(new ConflictResolution(ConflictDecision.Replace, ApplyToAll: true));
        using var queue = new OperationQueue(fs, resolver);
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\a.txt", @"C:\Src\b.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal(1, resolver.Calls);
        Assert.Equal("a-new", fs.GetText(@"C:\Dst\a.txt"));
        Assert.Equal("b-new", fs.GetText(@"C:\Dst\b.txt"));
    }

    [Fact]
    public async Task Copy_DirectoryOverExisting_MergesWithPerFileConflicts()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\Docs\a.txt", "new-a");
        fs.AddFile(@"C:\Src\Docs\c.txt", "c");
        fs.AddFile(@"C:\Dst\Docs\a.txt", "old-a");
        fs.AddFile(@"C:\Dst\Docs\b.txt", "b");

        using var queue = new OperationQueue(fs, new AutoConflictResolver(ConflictDecision.Skip));
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\Docs" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal("old-a", fs.GetText(@"C:\Dst\Docs\a.txt"));
        Assert.Equal("b", fs.GetText(@"C:\Dst\Docs\b.txt"));
        Assert.Equal("c", fs.GetText(@"C:\Dst\Docs\c.txt"));
        Assert.Equal(1, op.ItemsSkipped);
    }

    [Fact]
    public async Task Move_SameVolume_MovesFileWithoutCopying()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\a.txt", "data");
        fs.AddDirectory(@"C:\Dst");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Move(new[] { @"C:\Src\a.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.False(fs.FileExists(@"C:\Src\a.txt"));
        Assert.Equal("data", fs.GetText(@"C:\Dst\a.txt"));
    }

    [Fact]
    public async Task Move_CrossVolume_CopiesThenDeletesSource()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\a.txt", "cross-volume");
        fs.AddDirectory(@"D:\Dst");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Move(new[] { @"C:\Src\a.txt" }, @"D:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.False(fs.FileExists(@"C:\Src\a.txt"));
        Assert.Equal("cross-volume", fs.GetText(@"D:\Dst\a.txt"));
        Assert.Empty(fs.AllPaths.Where(p => p.Contains("~ff-")));
    }

    [Fact]
    public async Task Move_Directory_SameVolume_UsesFastRename()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\Docs\a.txt", "a");
        fs.AddFile(@"C:\Src\Docs\Sub\b.txt", "b");
        fs.AddDirectory(@"C:\Dst");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Move(new[] { @"C:\Src\Docs" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.False(fs.DirectoryExists(@"C:\Src\Docs"));
        Assert.Equal("a", fs.GetText(@"C:\Dst\Docs\a.txt"));
        Assert.Equal("b", fs.GetText(@"C:\Dst\Docs\Sub\b.txt"));
        Assert.Equal(1, op.ItemsTotal);
        Assert.Equal(1, op.ItemsDone);
    }

    [Fact]
    public async Task Move_DirectoryIntoItself_FailsWithClearMessage()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Src\Docs\Sub");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Move(new[] { @"C:\Src\Docs" }, @"C:\Src\Docs\Sub"));

        Assert.Equal(FileOperationState.Failed, op.State);
        Assert.Contains("саму себя", op.ErrorMessage);
        Assert.True(fs.DirectoryExists(@"C:\Src\Docs"));
    }

    [Fact]
    public async Task Delete_Permanent_RemovesTreeAndReportsProgress()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\a.txt", "123");
        fs.AddFile(@"C:\Data\Sub\b.txt", "45");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Delete(new[] { @"C:\Data" }, toRecycleBin: false));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.False(fs.DirectoryExists(@"C:\Data"));
        Assert.Equal(4, op.ItemsDone); // Data, a.txt, Sub, b.txt
        Assert.Equal(5, op.BytesDone);
    }

    [Fact]
    public async Task Delete_ToRecycleBin_UsesRecycleBin()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\a.txt", "x");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Delete(new[] { @"C:\Data\a.txt" }, toRecycleBin: true));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.False(fs.FileExists(@"C:\Data\a.txt"));
        Assert.Equal(new[] { @"C:\Data\a.txt" }, fs.RecycleBin);
    }

    [Fact]
    public async Task Delete_ContinuesAfterFileInUse_AndReportsErrors()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\locked.txt", "locked");
        fs.AddFile(@"C:\Data\free.txt", "free");
        fs.DeleteFailure = path => path.EndsWith("locked.txt", StringComparison.OrdinalIgnoreCase)
            ? new IOException("The process cannot access the file because it is being used by another process.", unchecked((int)0x80070020))
            : null;

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Delete(new[] { @"C:\Data\locked.txt", @"C:\Data\free.txt" }, toRecycleBin: false));

        Assert.Equal(FileOperationState.CompletedWithErrors, op.State);
        Assert.Equal(1, op.ItemsFailed);
        Assert.Equal(1, op.ItemsDone);
        Assert.True(fs.FileExists(@"C:\Data\locked.txt"));
        Assert.False(fs.FileExists(@"C:\Data\free.txt"));
        var error = Assert.Single(op.Errors);
        Assert.Equal(@"C:\Data\locked.txt", error.Path);
        Assert.Contains("используется другой программой", error.Message);
    }

    [Fact]
    public async Task Copy_SharingViolationOnSource_IsMappedToFriendlyMessage()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\locked.txt", "locked");
        fs.AddFile(@"C:\Src\ok.txt", "ok");
        fs.AddDirectory(@"C:\Dst");
        fs.OpenReadFailure = path => path.EndsWith("locked.txt", StringComparison.OrdinalIgnoreCase)
            ? new IOException("sharing violation", unchecked((int)0x80070020))
            : null;

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\locked.txt", @"C:\Src\ok.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.CompletedWithErrors, op.State);
        Assert.Equal(1, op.ItemsFailed);
        Assert.False(fs.FileExists(@"C:\Dst\locked.txt"));
        Assert.Equal("ok", fs.GetText(@"C:\Dst\ok.txt"));
        Assert.Contains("используется другой программой", Assert.Single(op.Errors).Message);
    }

    [Fact]
    public async Task Copy_DiskFull_IsMappedToNoSpaceMessage_AndTempIsRemoved()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Src\a.txt", "data");
        fs.AddDirectory(@"C:\Dst");
        fs.CreateFileFailure = _ => new IOException("disk full", unchecked((int)0x80070070));

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\a.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.CompletedWithErrors, op.State);
        Assert.Contains("Недостаточно места", Assert.Single(op.Errors).Message);
        Assert.False(fs.FileExists(@"C:\Dst\a.txt"));
        Assert.Empty(fs.AllPaths.Where(p => p.Contains("~ff-")));
    }

    [Fact]
    public async Task Rename_Basic_RenamesFile()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\a.txt", "content");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Rename(@"C:\Data\a.txt", "b.txt"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.False(fs.FileExists(@"C:\Data\a.txt"));
        Assert.Equal("content", fs.GetText(@"C:\Data\b.txt"));
    }

    [Fact]
    public async Task Rename_InvalidName_IsRejected()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\a.txt", "content");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Rename(@"C:\Data\a.txt", "bad:name?.txt"));

        Assert.Equal(FileOperationState.CompletedWithErrors, op.State);
        Assert.Equal(1, op.ItemsFailed);
        Assert.True(fs.FileExists(@"C:\Data\a.txt"));
        Assert.Contains("символы", Assert.Single(op.Errors).Message);
    }

    [Fact]
    public async Task Rename_CaseOnly_WorksThroughTemporaryName()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\file.txt", "x");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.Rename(@"C:\Data\file.txt", "File.txt"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Contains(@"C:\Data\File.txt", fs.AllPaths);
        Assert.DoesNotContain(@"C:\Data\file.txt", fs.AllPaths);
        Assert.Equal("x", fs.GetText(@"C:\Data\File.txt"));
        Assert.Empty(fs.AllPaths.Where(p => p.Contains("~ff-")));
    }

    [Fact]
    public async Task Rename_SwapNames_UsesTwoPhaseAndKeepsBothFiles()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\a.txt", "A");
        fs.AddFile(@"C:\Data\b.txt", "B");

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = await RunAsync(queue, FileOperationRequest.RenameMany(
            new[] { @"C:\Data\a.txt", @"C:\Data\b.txt" },
            new[] { "b.txt", "a.txt" }));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal("B", fs.GetText(@"C:\Data\a.txt"));
        Assert.Equal("A", fs.GetText(@"C:\Data\b.txt"));
        Assert.Empty(fs.AllPaths.Where(p => p.Contains("~ff-")));
    }

    [Fact]
    public async Task Rename_Conflict_Rename_GeneratesUniqueName()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\a.txt", "A");
        fs.AddFile(@"C:\Data\b.txt", "B");

        using var queue = new OperationQueue(fs, new AutoConflictResolver(ConflictDecision.Rename));
        var op = await RunAsync(queue, FileOperationRequest.Rename(@"C:\Data\a.txt", "b.txt"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal("A", fs.GetText(@"C:\Data\b (1).txt"));
        Assert.Equal("B", fs.GetText(@"C:\Data\b.txt"));
        Assert.False(fs.FileExists(@"C:\Data\a.txt"));
    }

    [Fact]
    public async Task Rename_Conflict_Replace_OverwritesFile()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"C:\Data\a.txt", "A");
        fs.AddFile(@"C:\Data\b.txt", "B");

        using var queue = new OperationQueue(fs, new AutoConflictResolver(ConflictDecision.Replace));
        var op = await RunAsync(queue, FileOperationRequest.Rename(@"C:\Data\a.txt", "b.txt"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal("A", fs.GetText(@"C:\Data\b.txt"));
        Assert.False(fs.FileExists(@"C:\Data\a.txt"));
    }

    [Fact]
    public async Task Pause_And_Resume_StopAndContinueCopy()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Dst");
        var data = new byte[1024 * 1024];
        new Random(42).NextBytes(data);
        fs.AddFile(@"C:\Src\big.bin", data);
        var gate = new FirstReadGateStream(data);
        fs.OpenReadStreamFactory = _ => gate;

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = queue.Enqueue(FileOperationRequest.Copy(new[] { @"C:\Src\big.bin" }, @"C:\Dst"));

        await gate.FirstReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.Pause(op.Id);
        await WaitUntilAsync(() => op.State == FileOperationState.Paused);
        gate.Continue.TrySetResult();

        await Task.Delay(150);
        Assert.Equal(FileOperationState.Paused, op.State);
        Assert.Equal(0L, op.BytesDone);
        Assert.True(op.IsPaused);
        Assert.True(op.CanPause);
        Assert.True(op.CanCancel);

        queue.Resume(op.Id);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal(data, fs.GetBytes(@"C:\Dst\big.bin"));
        Assert.Empty(fs.AllPaths.Where(p => p.Contains("~ff-")));
    }

    [Fact]
    public async Task Cancel_DuringCopy_RemovesTempAndLeavesNoDestination()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Dst");
        var data = new byte[1024 * 1024];
        new Random(7).NextBytes(data);
        fs.AddFile(@"C:\Src\big.bin", data);
        var gate = new FirstReadGateStream(data);
        fs.OpenReadStreamFactory = _ => gate;

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var op = queue.Enqueue(FileOperationRequest.Copy(new[] { @"C:\Src\big.bin" }, @"C:\Dst"));

        await gate.FirstReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.Cancel(op.Id);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(FileOperationState.Cancelled, op.State);
        Assert.False(op.CanCancel);
        Assert.False(fs.FileExists(@"C:\Dst\big.bin"));
        Assert.Empty(fs.AllPaths.Where(p => p.Contains("~ff-")));
    }

    [Fact]
    public async Task Operations_AreExecutedSequentially_AndPendingCanBeCancelled()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Dst");
        var data = new byte[512 * 1024];
        fs.AddFile(@"C:\Src\first.bin", data);
        fs.AddFile(@"C:\Src\second.txt", "second");
        fs.AddFile(@"C:\Src\third.txt", "third");

        var gate = new FirstReadGateStream(data);
        fs.OpenReadStreamFactory = path => path.EndsWith("first.bin", StringComparison.OrdinalIgnoreCase) ? gate : null;

        using var queue = new OperationQueue(fs, new AutoConflictResolver());
        var first = queue.Enqueue(FileOperationRequest.Copy(new[] { @"C:\Src\first.bin" }, @"C:\Dst"));
        var second = queue.Enqueue(FileOperationRequest.Copy(new[] { @"C:\Src\second.txt" }, @"C:\Dst"));
        var third = queue.Enqueue(FileOperationRequest.Copy(new[] { @"C:\Src\third.txt" }, @"C:\Dst"));

        await gate.FirstReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(FileOperationState.Pending, second.State);

        queue.Cancel(third.Id);
        Assert.Equal(FileOperationState.Cancelled, third.State);

        gate.Continue.TrySetResult();
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(FileOperationState.Completed, first.State);
        Assert.Equal(FileOperationState.Completed, second.State);
        Assert.Equal(FileOperationState.Cancelled, third.State);
        Assert.Equal("second", fs.GetText(@"C:\Dst\second.txt"));
        Assert.False(fs.FileExists(@"C:\Dst\third.txt"));
        Assert.Equal(new[] { first.Id, second.Id, third.Id }, queue.Operations.Select(o => o.Id));
    }

    [Fact]
    public async Task Events_AreRaisedThroughDispatcher()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Dst");
        fs.AddFile(@"C:\Src\a.txt", "abc");
        var dispatcher = new RecordingDispatcher();
        var added = 0;
        var changed = 0;

        using var queue = new OperationQueue(fs, new AutoConflictResolver(), dispatcher: dispatcher);
        queue.OperationAdded += (_, _) => Interlocked.Increment(ref added);
        queue.OperationChanged += (_, _) => Interlocked.Increment(ref changed);

        var op = await RunAsync(queue, FileOperationRequest.Copy(new[] { @"C:\Src\a.txt" }, @"C:\Dst"));

        Assert.Equal(FileOperationState.Completed, op.State);
        Assert.Equal(1, added);
        Assert.True(changed >= 3);
        Assert.True(dispatcher.PostCount > 0);
    }

    private sealed class CountingResolver : IConflictResolver
    {
        private readonly ConflictResolution _resolution;
        private int _calls;

        public CountingResolver(ConflictResolution resolution)
        {
            _resolution = resolution;
        }

        public int Calls => _calls;

        public Task<ConflictResolution> ResolveAsync(ConflictInfo conflict, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(_resolution);
        }
    }

    private sealed class RecordingDispatcher : IDispatcher
    {
        private int _posts;

        public bool HasThreadAccess => false;

        public int PostCount => _posts;

        public void Post(Action action)
        {
            Interlocked.Increment(ref _posts);
            action();
        }
    }

    /// <summary>Поток, который задерживает первое чтение, пока тест не разрешит продолжение (или не отменит операцию).</summary>
    private sealed class FirstReadGateStream : Stream
    {
        private readonly MemoryStream _inner;
        private int _first = 1;

        public FirstReadGateStream(byte[] data)
        {
            _inner = new MemoryStream(data, writable: false);
        }

        public TaskCompletionSource FirstReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _first, 0) == 1)
            {
                FirstReadStarted.TrySetResult();
                await Continue.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Interlocked.Exchange(ref _first, 0) == 1)
            {
                FirstReadStarted.TrySetResult();
                Continue.Task.GetAwaiter().GetResult();
            }

            return _inner.Read(buffer, offset, count);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
