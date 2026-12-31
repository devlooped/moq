using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using Xunit;

public class AsyncThrowsTests
{
    public interface IAsyncThrowsService
    {
        Task DoAsync();
        Task<string> ReadFormAsync(CancellationToken cancellationToken = default);
        Task<string> AuthenticateAsync(string username, string password);
        ValueTask DoValueAsync();
        ValueTask<string> GetTokenAsync(string scope, CancellationToken cancellationToken = default);
        Task<int> CountAsync { get; }
        ValueTask<int> VersionAsync { get; }
    }

    [Fact]
    public async Task TaskAndValueTaskThrowImmediatelyWhenRewrittenAndFaultWhenConfiguredWithThrows()
    {
        var immediate = new Mock<IAsyncThrowsService>(MockBehavior.Strict);
        var taskError = new InvalidOperationException("task-sync");
        var formError = new InvalidDataException("form-sync");
        var valueTaskError = new InvalidOperationException("valuetask-sync");
        var tokenError = new InvalidOperationException("token-sync");

        immediate.DoAsync().Returns(() => throw taskError);
        immediate.ReadFormAsync(Arg<CancellationToken>.Equal(default)).Returns(() => throw formError);
        immediate.DoValueAsync().Returns(() => throw valueTaskError);
        immediate.GetTokenAsync("api", Arg<CancellationToken>.Equal(default)).Returns(() => throw tokenError);
        immediate.CountAsync.Get().Returns(() => throw formError);
        immediate.VersionAsync.Get().Returns(() => throw tokenError);

        Assert.Same(taskError, Assert.Throws<InvalidOperationException>(() => { _ = immediate.Object.DoAsync(); }));
        Assert.Same(formError, Assert.Throws<InvalidDataException>(() => { _ = immediate.Object.ReadFormAsync(default); }));
        Assert.Same(valueTaskError, Assert.Throws<InvalidOperationException>(() => { _ = immediate.Object.DoValueAsync(); }));
        Assert.Same(tokenError, Assert.Throws<InvalidOperationException>(() => { _ = immediate.Object.GetTokenAsync("api", default); }));
        Assert.Same(formError, Assert.Throws<InvalidDataException>(() => { _ = immediate.Object.CountAsync; }));
        Assert.Same(tokenError, Assert.Throws<InvalidOperationException>(() => { _ = immediate.Object.VersionAsync; }));

        immediate.Verify.DoAsync().Once();
        immediate.Verify.ReadFormAsync(default).Once();
        immediate.Verify.DoValueAsync().Once();
        immediate.Verify.GetTokenAsync("api", default).Once();
        immediate.Verify.CountAsync.Get().Once();
        immediate.Verify.VersionAsync.Get().Once();
        immediate.VerifyAll();

        var faulted = new Mock<IAsyncThrowsService>(MockBehavior.Strict);
        faulted.DoAsync().Throws(taskError);
        faulted.ReadFormAsync(Arg<CancellationToken>.Equal(default)).Throws(formError);
        faulted.DoValueAsync().Throws(valueTaskError);
        faulted.GetTokenAsync("api", Arg<CancellationToken>.Equal(default)).Throws(tokenError);

        var t1 = faulted.Object.DoAsync();
        Assert.True(t1.IsFaulted);
        Assert.Same(taskError, await Assert.ThrowsAsync<InvalidOperationException>(async () => await t1));

        var t2 = faulted.Object.ReadFormAsync(default);
        Assert.True(t2.IsFaulted);
        Assert.Same(formError, await Assert.ThrowsAsync<InvalidDataException>(async () => await t2));

        var vt1 = faulted.Object.DoValueAsync();
        Assert.True(vt1.IsFaulted);
        Assert.Same(valueTaskError, await Assert.ThrowsAsync<InvalidOperationException>(async () => await vt1));

        var vt2 = faulted.Object.GetTokenAsync("api", default);
        Assert.True(vt2.IsFaulted);
        Assert.Same(tokenError, await Assert.ThrowsAsync<InvalidOperationException>(async () => await vt2));
    }

    [Fact]
    public void HoistedExceptionPreservesConstructionTimeAndIdentityAcrossInvocations()
    {
        var mock = new Mock<IAsyncThrowsService>();
        var constructions = 0;
        InvalidDataException CreateError() => new($"created-{++constructions}");

        {
            var moqException0 = CreateError();
            mock.ReadFormAsync(Arg<CancellationToken>.Any).Returns(() => throw moqException0);
        }

        // Constructed eagerly at setup time, before any invocation.
        Assert.Equal(1, constructions);

        var first = Assert.Throws<InvalidDataException>(() => { _ = mock.Object.ReadFormAsync(default); });
        var second = Assert.Throws<InvalidDataException>(() => { _ = mock.Object.ReadFormAsync(default); });

        Assert.Equal(1, constructions);
        Assert.Equal("created-1", first.Message);
        Assert.Same(first, second);
    }

    [Fact]
    public void HoistedReassignedLocalCapturesOriginalExceptionInstance()
    {
        var mock = new Mock<IAsyncThrowsService>();
        var first = new InvalidOperationException("first");
        var second = new InvalidOperationException("second");
        var current = first;

        {
            var moqException0 = current;
            mock.GetTokenAsync(Arg<string>.Any, Arg<CancellationToken>.Any).Returns(() => throw moqException0);
        }
        current = second;

        var thrown = Assert.Throws<InvalidOperationException>(() => { _ = mock.Object.GetTokenAsync("scope", default); });
        Assert.Same(first, thrown);
        Assert.NotSame(second, thrown);
    }

    [Fact]
    public async Task GenericAndFactoryThrowsConstructFreshExceptionsAtInvocationTime()
    {
        var mock = new Mock<IAsyncThrowsService>();
        var syncCalls = 0;
        var asyncCalls = 0;

        mock.ReadFormAsync(Arg<CancellationToken>.Any).Returns(() => throw new InvalidDataException());
        mock.GetTokenAsync("sync", Arg<CancellationToken>.Any)
            .Returns((scope, _) => throw new InvalidOperationException($"{scope}-{++syncCalls}"));
        mock.GetTokenAsync("async", Arg<CancellationToken>.Any)
            .Throws((scope, _) => new InvalidOperationException($"{scope}-{++asyncCalls}"));

        Assert.Equal(0, syncCalls);
        Assert.Equal(0, asyncCalls);

        var form1 = Assert.Throws<InvalidDataException>(() => { _ = mock.Object.ReadFormAsync(default); });
        var form2 = Assert.Throws<InvalidDataException>(() => { _ = mock.Object.ReadFormAsync(default); });
        Assert.NotSame(form1, form2);

        var sync1 = Assert.Throws<InvalidOperationException>(() => { _ = mock.Object.GetTokenAsync("sync", default); });
        var sync2 = Assert.Throws<InvalidOperationException>(() => { _ = mock.Object.GetTokenAsync("sync", default); });
        Assert.Equal("sync-1", sync1.Message);
        Assert.Equal("sync-2", sync2.Message);
        Assert.NotSame(sync1, sync2);

        var vt1 = mock.Object.GetTokenAsync("async", default);
        var vt2 = mock.Object.GetTokenAsync("async", default);
        Assert.True(vt1.IsFaulted);
        Assert.True(vt2.IsFaulted);
        var async1 = await Assert.ThrowsAsync<InvalidOperationException>(async () => await vt1);
        var async2 = await Assert.ThrowsAsync<InvalidOperationException>(async () => await vt2);
        Assert.Equal("async-1", async1.Message);
        Assert.Equal("async-2", async2.Message);
        Assert.NotSame(async1, async2);
    }

    [Fact]
    public async Task PreservesCallbackOrderForImmediateThrowsAndFaultedReturns()
    {
        var mock = new Mock<IAsyncThrowsService>();
        var log = new List<string>();
        var syncError = new InvalidOperationException("sync");
        var asyncError = new InvalidOperationException("async");

        mock.AuthenticateAsync("alice", "bad")
            .Callback(() => log.Add("before-sync-1"))
            .Callback((user, _) => log.Add($"before-sync-2:{user}"))
            .Returns(() => throw syncError);

        mock.GetTokenAsync("scope", Arg<CancellationToken>.Any)
            .Callback(() => log.Add("before-async"))
            .Throws(asyncError);

        var thrown = Assert.Throws<InvalidOperationException>(() => { _ = mock.Object.AuthenticateAsync("alice", "bad"); });
        Assert.Same(syncError, thrown);
        Assert.Equal(["before-sync-1", "before-sync-2:alice"], log);

        log.Clear();
        var vt = mock.Object.GetTokenAsync("scope", default);
        Assert.Equal(["before-async"], log);
        Assert.True(vt.IsFaulted);
        Assert.Same(asyncError, await Assert.ThrowsAsync<InvalidOperationException>(async () => await vt));
    }

    [Fact]
    public async Task SequencesDistinguishImmediateThrowsFromFaultedReturns()
    {
        var mock = new Mock<IAsyncThrowsService>();
        var syncTaskError = new InvalidDataException("sync-task");
        var asyncTaskError = new InvalidDataException("async-task");
        var syncValueError = new InvalidOperationException("sync-valuetask");
        var asyncValueError = new InvalidOperationException("async-valuetask");

        mock.ReadFormAsync(Arg<CancellationToken>.Any)
            .Returns("ok")
            .Then().Returns(() => throw syncTaskError)
            .Then().Throws(asyncTaskError);

        mock.GetTokenAsync("scope", Arg<CancellationToken>.Any)
            .Returns(() => throw syncValueError)
            .Then().Throws(asyncValueError)
            .Then().Returns("token");

        Assert.Equal("ok", await mock.Object.ReadFormAsync(default));
        Assert.Same(syncTaskError, Assert.Throws<InvalidDataException>(() => { _ = mock.Object.ReadFormAsync(default); }));
        var faultedTask = mock.Object.ReadFormAsync(default);
        Assert.True(faultedTask.IsFaulted);
        Assert.Same(asyncTaskError, await Assert.ThrowsAsync<InvalidDataException>(async () => await faultedTask));

        Assert.Same(syncValueError, Assert.Throws<InvalidOperationException>(() => { _ = mock.Object.GetTokenAsync("scope", default); }));
        var faultedValueTask = mock.Object.GetTokenAsync("scope", default);
        Assert.True(faultedValueTask.IsFaulted);
        Assert.Same(asyncValueError, await Assert.ThrowsAsync<InvalidOperationException>(async () => await faultedValueTask));
        Assert.Equal("token", await mock.Object.GetTokenAsync("scope", default));
    }
}
