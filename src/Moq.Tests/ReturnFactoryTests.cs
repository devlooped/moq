using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Moq;
using Xunit;

public class ReturnFactoryTests
{
    public interface IActivator
    {
        object CreateInstance(Type expectedBaseType, string implementationTypeName);
        object? Find(string name);
        Task<object> FindAsync();
        Task<object> FindAsync(string name);
        ValueTask<object> LookupAsync();
        ValueTask<object> LookupAsync(string name);
    }

    public interface IConnector
    {
        Task<IDisposable> OpenAsync();
        Task<IDisposable> ConnectAsync(IPAddress address, CancellationToken token);
        Task<string?> GetNameAsync();
        Task<string?> GetNameAsync(int id);
        ValueTask<string?> ReadNameAsync(int id);
    }

    sealed class Connection : IDisposable
    {
        public void Dispose() { }
    }

    public interface IDecryptor
    {
        XElement Decrypt(XElement input);
    }

    public interface IDeserializer
    {
        IDescriptor ImportFromXml(XElement input);
    }

    public interface IDescriptor { }

    [Fact]
    public void ReturnsExplicitTaskByReference()
    {
        var activator = new Mock<IActivator>(MockBehavior.Strict);
        var task = Task.FromResult(new object());
        activator.FindAsync().Returns(task);

        Assert.Same(task, activator.Object.FindAsync());
    }

    [Fact]
    public void ReturnsExplicitNullTask()
    {
        var activator = new Mock<IActivator>(MockBehavior.Strict);
        activator.FindAsync().Returns(default(Task<object>)!);

        Assert.Null(activator.Object.FindAsync());
    }

    [Fact]
    public async Task WrapsObjectResultsInTasks()
    {
        var activator = new Mock<IActivator>(MockBehavior.Strict);
        var result = new object();
        activator.FindAsync().Returns(result);
        Assert.Same(result, await activator.Object.FindAsync());

        object boxedTask = Task.FromResult(result);
        activator.FindAsync().Returns(boxedTask);
        Assert.Same(boxedTask, await activator.Object.FindAsync());

        activator.FindAsync().Returns(default(object)!);
        Assert.Null(await activator.Object.FindAsync());
    }

    [Fact]
    public async Task ReturnsExplicitValueTaskAndWrapsObjectResults()
    {
        var activator = new Mock<IActivator>(MockBehavior.Strict);
        var result = new object();
        activator.LookupAsync().Returns(new ValueTask<object>(result));
        Assert.Same(result, await activator.Object.LookupAsync());

        var other = new object();
        activator.LookupAsync().Returns(other);
        Assert.Same(other, await activator.Object.LookupAsync());
    }

    [Fact]
    public void NullableObjectDistinguishesFactoriesFromConstants()
    {
        var activator = new Mock<IActivator>(MockBehavior.Strict);
        Func<int> factory = () => 42;
        activator.Find("value").Returns(factory);
        activator.Find("delegate").Returns((object)factory);
        activator.Find("null").Returns(null);

        Assert.Equal(42, activator.Object.Find("value"));
        Assert.Same(factory, activator.Object.Find("delegate"));
        Assert.Null(activator.Object.Find("null"));
    }

    [Fact]
    public void ObjectFactoriesReturnFreshConfiguredMocksForEachMatchingCall()
    {
        var activator = new Mock<IActivator>();
        var descriptor = new Mock<IDescriptor>().Object;
        activator.CreateInstance(typeof(IDecryptor), "theDecryptor").Returns(() =>
        {
            var decryptor = new Mock<IDecryptor>();
            decryptor.Decrypt(Arg<XElement>.Any).Returns(input =>
            {
                Assert.True(XNode.DeepEquals(XElement.Parse("<node xmlns='private' />"), input));
                return XElement.Parse("<decryptedNode />");
            });
            return decryptor.Object;
        });
        activator.CreateInstance(typeof(IDeserializer), "theDeserializer").Returns(() =>
        {
            var deserializer = new Mock<IDeserializer>();
            deserializer.ImportFromXml(Arg<XElement>.Any).Returns(input =>
            {
                Assert.True(XNode.DeepEquals(XElement.Parse("<decryptedNode />"), input));
                return descriptor;
            });
            return deserializer.Object;
        });

        var instance = activator.Object.CreateInstance(typeof(IDecryptor), "theDecryptor");
        activator.Verify.CreateInstance(typeof(IDecryptor), "theDecryptor").Once();
        var decryptor = Assert.IsAssignableFrom<IDecryptor>(instance);
        var decrypted = decryptor.Decrypt(XElement.Parse("<node xmlns='private' />"));
        Assert.True(XNode.DeepEquals(XElement.Parse("<decryptedNode />"), decrypted));
        var deserializer = Assert.IsAssignableFrom<IDeserializer>(
            activator.Object.CreateInstance(typeof(IDeserializer), "theDeserializer"));
        Assert.Same(descriptor, deserializer.ImportFromXml(decrypted));
        var next = Assert.IsAssignableFrom<IDecryptor>(
            activator.Object.CreateInstance(typeof(IDecryptor), "theDecryptor"));
        Assert.NotSame(decryptor, next);
    }

    [Fact]
    public async Task PreservesPendingTasksWhenTaskImplementsResultType()
    {
        var connector = new Mock<IConnector>(MockBehavior.Strict);
        var attempts = new List<IPAddress>();
        var pending = new Dictionary<IPAddress, TaskCompletionSource<IDisposable>>();

        connector.ConnectAsync(Arg<IPAddress>.Any, Arg<CancellationToken>.Any).Returns((address, token) =>
        {
            attempts.Add(address);
            var tcs = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[address] = tcs;
            return tcs.Task;
        });

        var addresses = new[]
        {
            IPAddress.Parse("10.0.0.1"),
            IPAddress.Parse("10.0.0.2"),
            IPAddress.Parse("10.0.0.3"),
        };

        var tasks = new Task<IDisposable>[addresses.Length];
        for (var i = 0; i < addresses.Length; i++)
        {
            tasks[i] = connector.Object.ConnectAsync(addresses[i], CancellationToken.None);
            Assert.Same(pending[addresses[i]].Task, tasks[i]);
            Assert.False(tasks[i].IsCompleted);
        }

        Assert.Equal(addresses, attempts);

        var connections = new[] { new Connection(), new Connection(), new Connection() };
        for (var i = 0; i < addresses.Length; i++)
        {
            pending[addresses[i]].SetResult(connections[i]);
            Assert.Same(connections[i], await tasks[i]);
        }
    }

    [Fact]
    public async Task PreservesSuccessfulCanceledAndFaultedTaskHandlers()
    {
        var connector = new Mock<IConnector>(MockBehavior.Strict);
        var connection = new Connection();
        var succeeded = Task.FromResult<IDisposable>(connection);
        var canceledToken = new CancellationToken(canceled: true);
        var canceled = Task.FromCanceled<IDisposable>(canceledToken);
        var failure = new InvalidOperationException("connection failed");
        var faulted = Task.FromException<IDisposable>(failure);

        var successAddress = IPAddress.Parse("10.0.1.1");
        var cancelAddress = IPAddress.Parse("10.0.1.2");
        var faultAddress = IPAddress.Parse("10.0.1.3");

        connector.ConnectAsync(successAddress, Arg<CancellationToken>.Any).Returns((address, token) => succeeded);
        connector.ConnectAsync(cancelAddress, Arg<CancellationToken>.Any).Returns((address, token) => canceled);
        connector.ConnectAsync(faultAddress, Arg<CancellationToken>.Any).Returns((address, token) => faulted);

        var successTask = connector.Object.ConnectAsync(successAddress, CancellationToken.None);
        Assert.Same(succeeded, successTask);
        Assert.Same(connection, await successTask);

        var cancelTask = connector.Object.ConnectAsync(cancelAddress, CancellationToken.None);
        Assert.Same(canceled, cancelTask);
        Assert.True(cancelTask.IsCanceled);
        await Assert.ThrowsAsync<TaskCanceledException>(() => cancelTask);

        var faultTask = connector.Object.ConnectAsync(faultAddress, CancellationToken.None);
        Assert.Same(faulted, faultTask);
        Assert.True(faultTask.IsFaulted);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => faultTask);
        Assert.Same(failure, thrown);
    }

    [Fact]
    public async Task KeepsSupportForHandlersReturningOrdinaryResultWhenTaskImplementsResultType()
    {
        var connector = new Mock<IConnector>(MockBehavior.Strict);
        var connection = new Connection();
        var pending = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);

        var ordinaryAddress = IPAddress.Parse("10.0.2.1");
        var boxedAddress = IPAddress.Parse("10.0.2.2");
        var asyncAddress = IPAddress.Parse("10.0.2.3");
        var parameterlessAsyncAddress = IPAddress.Parse("10.0.2.4");

        connector.ConnectAsync(ordinaryAddress, Arg<CancellationToken>.Any).Returns((address, token) => connection);
        connector.ConnectAsync(boxedAddress, Arg<CancellationToken>.Any).Returns((address, token) => (IDisposable)pending.Task);
        connector.ConnectAsync(asyncAddress, Arg<CancellationToken>.Any).Returns(async (address, token) =>
        {
            await Task.Yield();
            return connection;
        });
        connector.ConnectAsync(parameterlessAsyncAddress, Arg<CancellationToken>.Any).Returns(async () =>
        {
            await Task.Yield();
            return (IDisposable)connection;
        });
        connector.OpenAsync().Returns(async () =>
        {
            await Task.Yield();
            return connection;
        });

        Assert.Same(connection, await connector.Object.ConnectAsync(ordinaryAddress, CancellationToken.None));

        var wrappedTask = connector.Object.ConnectAsync(boxedAddress, CancellationToken.None);
        Assert.True(wrappedTask.IsCompleted);
        Assert.Same(pending.Task, await wrappedTask);

        Assert.Same(connection, await connector.Object.ConnectAsync(asyncAddress, CancellationToken.None));
        Assert.Same(connection, await connector.Object.ConnectAsync(parameterlessAsyncAddress, CancellationToken.None));
        Assert.Same(connection, await connector.Object.OpenAsync());
    }

    [Fact]
    public async Task WrapsNullResultForParameterlessTaskMember()
    {
        var connector = new Mock<IConnector>(MockBehavior.Strict);
        connector.GetNameAsync().Returns(() => null);

        var task = connector.Object.GetNameAsync();
        Assert.NotNull(task);
        Assert.Null(await task);
    }

    [Fact]
    public async Task PreservesPendingTasksForParameterlessMethodGroupAndUntypedHandlers()
    {
        var connector = new Mock<IConnector>(MockBehavior.Strict);
        var openPending = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connectPending = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        var methodGroupPending = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        var syntaxPending = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<IDisposable> ConnectFromMethodGroup(IPAddress address, CancellationToken token) => methodGroupPending.Task;

        var parameterlessAddress = IPAddress.Parse("10.0.3.1");
        var methodGroupAddress = IPAddress.Parse("10.0.3.2");
        var syntaxAddress = IPAddress.Parse("10.0.3.3");

        connector.OpenAsync().Returns(() => openPending.Task);
        connector.ConnectAsync(parameterlessAddress, Arg<CancellationToken>.Any).Returns(() => connectPending.Task);
        connector.ConnectAsync(methodGroupAddress, Arg<CancellationToken>.Any).Returns(ConnectFromMethodGroup);
        Syntax.Setup(() => connector.Object.ConnectAsync(syntaxAddress, Arg.Any<CancellationToken>())).Returns(args => syntaxPending.Task);
        connector.GetNameAsync(1).Returns(() => null);
        connector.GetNameAsync(2).Returns(id => null);
        connector.ReadNameAsync(1).Returns(() => null);
        connector.ReadNameAsync(2).Returns(id => null);

        var openTask = connector.Object.OpenAsync();
        Assert.Same(openPending.Task, openTask);
        Assert.False(openTask.IsCompleted);

        var connectTask = connector.Object.ConnectAsync(parameterlessAddress, CancellationToken.None);
        Assert.Same(connectPending.Task, connectTask);
        Assert.False(connectTask.IsCompleted);

        var methodGroupTask = connector.Object.ConnectAsync(methodGroupAddress, CancellationToken.None);
        Assert.Same(methodGroupPending.Task, methodGroupTask);
        Assert.False(methodGroupTask.IsCompleted);

        var syntaxTask = connector.Object.ConnectAsync(syntaxAddress, CancellationToken.None);
        Assert.Same(syntaxPending.Task, syntaxTask);
        Assert.False(syntaxTask.IsCompleted);

        var connection = new Connection();
        openPending.SetResult(connection);
        connectPending.SetResult(connection);
        methodGroupPending.SetResult(connection);
        syntaxPending.SetResult(connection);

        Assert.Same(connection, await openTask);
        Assert.Same(connection, await connectTask);
        Assert.Same(connection, await methodGroupTask);
        Assert.Same(connection, await syntaxTask);

        var nullFromFactory = connector.Object.GetNameAsync(1);
        Assert.NotNull(nullFromFactory);
        Assert.Null(await nullFromFactory);

        var nullFromHandler = connector.Object.GetNameAsync(2);
        Assert.NotNull(nullFromHandler);
        Assert.Null(await nullFromHandler);

        Assert.Null(await connector.Object.ReadNameAsync(1));
        Assert.Null(await connector.Object.ReadNameAsync(2));

        connector.OpenAsync().Returns(() => connection);
        Assert.Same(connection, await connector.Object.OpenAsync());
    }

    [Fact]
    public async Task PreservesPendingObjectTaskAndValueTaskHandlers()
    {
        var activator = new Mock<IActivator>(MockBehavior.Strict);
        var pendingTask0 = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingTask1 = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingValueTask0 = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingValueTask1 = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new object();

        activator.FindAsync().Returns(() => pendingTask0.Task);
        activator.FindAsync("pending").Returns(name => pendingTask1.Task);
        activator.FindAsync("plain").Returns((string name) => result);
        activator.LookupAsync().Returns(() => new ValueTask<object>(pendingValueTask0.Task));
        activator.LookupAsync("pending").Returns(name => new ValueTask<object>(pendingValueTask1.Task));
        activator.LookupAsync("plain").Returns((string name) => result);
        activator.LookupAsync("canceled").Returns(name => new ValueTask<object>(Task.FromCanceled<object>(new CancellationToken(canceled: true))));
        var failure = new InvalidOperationException("lookup failed");
        activator.LookupAsync("faulted").Returns(name => new ValueTask<object>(Task.FromException<object>(failure)));

        var task0 = activator.Object.FindAsync();
        Assert.Same(pendingTask0.Task, task0);
        Assert.False(task0.IsCompleted);

        var task1 = activator.Object.FindAsync("pending");
        Assert.Same(pendingTask1.Task, task1);
        Assert.False(task1.IsCompleted);

        var valueTask0 = activator.Object.LookupAsync();
        Assert.False(valueTask0.IsCompleted);

        var valueTask1 = activator.Object.LookupAsync("pending");
        Assert.False(valueTask1.IsCompleted);

        pendingTask0.SetResult(result);
        pendingTask1.SetResult(result);
        pendingValueTask0.SetResult(result);
        pendingValueTask1.SetResult(result);

        Assert.Same(result, await task0);
        Assert.Same(result, await task1);
        Assert.Same(result, await activator.Object.FindAsync("plain"));
        Assert.Same(result, await valueTask0);
        Assert.Same(result, await valueTask1);
        Assert.Same(result, await activator.Object.LookupAsync("plain"));

        var canceledValueTask = activator.Object.LookupAsync("canceled");
        Assert.True(canceledValueTask.IsCanceled);
        await Assert.ThrowsAsync<TaskCanceledException>(() => canceledValueTask.AsTask());

        var faultedValueTask = activator.Object.LookupAsync("faulted");
        Assert.True(faultedValueTask.IsFaulted);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => faultedValueTask.AsTask());
        Assert.Same(failure, thrown);

        activator.FindAsync().Returns(() => result);
        activator.LookupAsync().Returns(() => result);
        Assert.Same(result, await activator.Object.FindAsync());
        Assert.Same(result, await activator.Object.LookupAsync());
    }
}
