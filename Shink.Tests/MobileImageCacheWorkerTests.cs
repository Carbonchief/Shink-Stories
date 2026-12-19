using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Mobile.Services;

namespace Shink.Tests;

[TestClass]
public sealed class MobileImageCacheWorkerTests
{
    [TestMethod]
    public async Task RecreatedWindowAndActivationCanBothResumeTheSameCoverRequest()
    {
        var workers = new ImageCacheWorkers();
        await workers.Suspend();
        Assert.IsTrue(workers.GetOrStart("cover", (_, _) => throw new AssertFailedException()).IsCanceled);

        workers.Resume();
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = workers.GetOrStart("cover", (_, token) => release.Task.WaitAsync(token));
        workers.Resume();
        var second = workers.GetOrStart("cover", (_, _) => throw new AssertFailedException("Duplicate cover writer."));
        release.SetResult("saved");
        Assert.AreSame(first, second);
        Assert.AreEqual("saved", await first.WaitAsync(TimeSpan.FromSeconds(5)));
        await workers.Suspend();
    }

    [TestMethod]
    public async Task SameImageHasOneWriterAndSuspensionWaitsForFileCleanup()
    {
        var workers = new ImageCacheWorkers();
        var opened = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = 0;
        var path = Path.GetTempFileName();
        async Task<string?> WriteAsync(string key, CancellationToken token)
        {
            Interlocked.Increment(ref starts);
            using var file = File.Create(path);
            opened.SetResult(token);
            await release.Task;
            token.ThrowIfCancellationRequested();
            return key;
        }

        try
        {
            var requests = new Task<string?>[16];
            Parallel.For(0, requests.Length, i => requests[i] = workers.GetOrStart("cover", WriteAsync));
            var token = await opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(1, starts);
            Assert.IsTrue(requests.All(task => ReferenceEquals(requests[0], task)));

            var drain = workers.Suspend();
            Assert.IsTrue(token.IsCancellationRequested);
            Assert.IsFalse(drain.IsCompleted);
            Assert.AreSame(drain, workers.Suspend());
            Assert.IsTrue(workers.GetOrStart("another", WriteAsync).IsCanceled);
            release.SetResult();
            await drain.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(requests.All(task => task.IsCanceled));
            using var reopened = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.None);
        }
        finally
        {
            release.TrySetResult();
            await workers.Suspend().WaitAsync(TimeSpan.FromSeconds(10));
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task RapidResumeAndSecondStopWaitForTheOriginalWriter()
    {
        var workers = new ImageCacheWorkers();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = workers.GetOrStart("cover", async (_, token) =>
        {
            started.SetResult();
            await release.Task;
            token.ThrowIfCancellationRequested();
            return null;
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var firstDrain = workers.Suspend();
        workers.Resume();
        var intermediate = workers.GetOrStart("cover", (_, _) => throw new AssertFailedException("New writer overlapped cleanup."));
        var secondDrain = workers.Suspend();
        workers.Resume();
        var replacement = workers.GetOrStart("cover", (key, _) => Task.FromResult<string?>(key));
        Assert.IsFalse(firstDrain.IsCompleted);
        Assert.IsFalse(secondDrain.IsCompleted);
        Assert.IsFalse(replacement.IsCompleted);
        release.SetResult();
        await secondDrain.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsTrue(first.IsCanceled);
        Assert.IsTrue(intermediate.IsCanceled);
        Assert.AreEqual("cover", await replacement.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
