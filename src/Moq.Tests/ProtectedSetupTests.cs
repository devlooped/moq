#if NET10_0_OR_GREATER
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using Xunit;

public class ProtectedSetupTests
{
    public abstract class Handler : HttpMessageHandler
    {
        protected abstract override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken);
    }

    [Fact]
    public async Task CapturesProtectedSendAsyncOnBaseAndDerivedHandlers()
    {
        using var request = new HttpRequestMessage();
        using var response = new HttpResponseMessage();
        var handler = new Mock<HttpMessageHandler>();
        handler.SendAsync(request, CancellationToken.None).Returns(Task.FromResult(response));
        using var invoker = new HttpMessageInvoker(handler.Object);
        Assert.Same(response, await invoker.SendAsync(request, CancellationToken.None));
        handler.Verify.SendAsync(request, CancellationToken.None).Once();

        var derived = new Mock<Handler>();
        derived.SendAsync(request, CancellationToken.None).Returns(Task.FromResult(response));
        using var derivedInvoker = new HttpMessageInvoker(derived.Object);
        Assert.Same(response, await derivedInvoker.SendAsync(request, CancellationToken.None));
        derived.Verify.SendAsync(request, CancellationToken.None).Once();
    }

    public abstract class Catalog
    {
        public string Find(int id) => Load(id);
        protected abstract string Load(int id);
    }

    [Fact]
    public void FindCallsLoad()
    {
        var mock = new Mock<Catalog>();
        mock.Load(Arg<int>.Any).Returns("sample");
        Assert.Empty(mock.Sdk.Invocations);

        Assert.Equal("sample", mock.Object.Find(7));
        mock.Verify.Load(7).Once();
        Assert.Single(mock.Sdk.Invocations);
    }

    public abstract class Store : Catalog
    {
        protected override string Load(int id) => throw new InvalidOperationException();
        protected virtual int Combine(int x, int y) => throw new InvalidOperationException();
        protected abstract int Verify(int id);
        public string Read(int id) => Load(Combine(id, Verify(id)));

        public abstract int Value { get; protected set; }
        public abstract int Other { protected get; set; }
        protected abstract int this[int key] { get; set; }
        public int Update(int key)
        {
            Value = key;
            Other = Value;
            this[key] = Other;
            return this[key];
        }

        protected abstract event EventHandler Changed;
        public void Subscribe(EventHandler handler) => Changed += handler;
        public void Unsubscribe(EventHandler handler) => Changed -= handler;

        protected abstract IEntry Entry(int id);
        public int Lookup(int id) => Entry(id).Read();
    }

    public interface IEntry
    {
        int Read();
    }

    [Fact]
    public void StrictCaptureSkipsBaseAndCallbacks()
    {
        var mock = new Mock<Store>(MockBehavior.Strict);
        mock.Verify.Load(1).Never();
        var calls = 0;
        mock.Load(id => id > 0).Callback((int id) => calls++).Returns("ok");
        mock.Combine(Arg.AnyArgs()).Returns(2);
        Store.Verify(mock, 1).Returns(3);
        mock.Verify.Load(2).Never();
        Assert.Equal(0, calls);
        Assert.Empty(mock.Sdk.Invocations);

        Assert.Equal("ok", mock.Object.Read(1));
        mock.Verify.Load(2).Once();
        mock.Verify.Combine(Arg.AnyArgs()).Once();
        Store.Verify(mock.Verify, 1).Once();
        Assert.Equal(1, calls);
        Assert.Equal(3, mock.Sdk.Invocations.Count);
    }

    [Fact]
    public void CapturesEachAccessorIndependently()
    {
        var mock = new Mock<Store>(MockBehavior.Strict);
        _ = mock.Value;
        Assert.Empty(mock.Sdk.Setups);
        mock.Value = 2;
        mock.Value.Set(1);
        mock.Other = 3;
        mock.Other.Set(2);
#if CSHARP14
        var item = mock.Item(1);
#else
        var item = mock[1];
#endif
        item.Get().Returns(4);
        item.Set(3);
        Assert.Empty(mock.Sdk.Invocations);

        Assert.Equal(4, mock.Object.Update(1));
        mock.Verify.Value.Get().Once();
        mock.Verify.Value.Set(1).Once();
        mock.Verify.Other.Get().Once();
        mock.Verify.Other.Set(2).Once();
#if CSHARP14
        var verified = mock.Verify.Item(1);
#else
        var verified = mock.Verify[1];
#endif
        verified.Get().Once();
        verified.Set(3).Once();
        Assert.Equal(6, mock.Sdk.Invocations.Count);
    }

    public class Inventory
    {
        public virtual int Count { get; protected set; }
        protected virtual int this[int id] { get => throw new InvalidOperationException(); set => throw new InvalidOperationException(); }

        public int Update(int id)
        {
            Count = id;
            this[id] = Count;
            return this[id];
        }
    }

    public class PartialInventory : Inventory
    {
        public override int Count => throw new InvalidOperationException();
        protected override int this[int id] { set => throw new InvalidOperationException(); }
    }

    [Fact]
    public void CapturesAccessorsInheritedByPartialOverrides()
    {
        var mock = new Mock<PartialInventory>(MockBehavior.Strict);
        mock.Count.Set(3);
        mock.Count = 4;
#if CSHARP14
        var item = mock.Item(3);
#else
        var item = mock[3];
#endif
        item.Set(4);
        item.Get().Returns(5);
        Assert.Empty(mock.Sdk.Invocations);

        Assert.Equal(5, mock.Object.Update(3));
        mock.Verify.Count.Set(3).Once();
        mock.Verify.Count.Get().Once();
#if CSHARP14
        var verified = mock.Verify.Item(3);
#else
        var verified = mock.Verify[3];
#endif
        verified.Set(4).Once();
        verified.Get().Once();
        Assert.Equal(4, mock.Sdk.Invocations.Count);
    }

    [Fact]
    public void RaisesOnlyWhileSubscribed()
    {
        var mock = new Mock<Store>();
        var calls = 0;
        EventHandler handler = (_, _) => calls++;
        mock.Changed.OnSubscribe<EventHandler>(h => Assert.Same(handler, h));
        mock.Verify.Changed.Add().Never();
        mock.Object.Subscribe(handler);
        mock.Changed.Raise();
        mock.Object.Unsubscribe(handler);
        mock.Verify.Changed.Add(handler).Once();
        mock.Verify.Changed.Remove().Once();
        mock.Changed.Raise();
        Assert.Equal(1, calls);
    }

    [Fact]
    public void VerificationFollowsRecordedChildrenWithoutCreatingAny()
    {
        var mock = new Mock<Store>(MockBehavior.Strict);
        mock.Verify.Entry(1).Read().Never();
        Assert.Empty(mock.Sdk.Setups);
        mock.Entry(1).Read().Returns(42);
        Assert.Empty(mock.Sdk.Invocations);

        Assert.Equal(42, mock.Object.Lookup(1));
        mock.Verify.Entry(1).Read().Once();
        mock.Verify.Entry(2).Read().Never();
        Assert.Single(mock.Sdk.Invocations);
        Assert.Single(mock.Sdk.Setups);
    }

    public abstract class Box<T> where T : class
    {
        protected abstract T Transform<TArg>(T value, TArg arg) where TArg : struct;
        public T Read(T value) => Transform(value, 7);
    }

    [Fact]
    public void PreservesDeclaringAndMethodTypeParameters()
    {
        var mock = new Mock<Box<string>>();
        mock.Transform<int>("input", 7).Returns("output");
        Assert.Equal("output", mock.Object.Read("input"));
        mock.Verify.Transform<int>("input", 7).Once();
    }

    public abstract class Cache<T> where T : class
    {
        public virtual void Set(string key, T value) => throw new InvalidOperationException();
        protected abstract T Get(string key);
        public T Update(string key, T value)
        {
            Set(key, value);
            return Get(key);
        }
    }

    [Fact]
    public void FluentNamesHaveExtensionAndQualifiedForms()
    {
        var mock = new Mock<Cache<string>, IDisposable>(MockBehavior.Strict);
        mock.Set("a", "1");
        Cache<string>.Set(mock, "b", value => value == "2");
        mock.Get("a").Returns("first");
        Cache<string>.Get(mock, "b").Returns("second");
        Assert.Empty(mock.Sdk.Invocations);

        Assert.Equal("first", mock.Object.Update("a", "1"));
        Assert.Equal("second", mock.Object.Update("b", "2"));
        mock.Verify.Set("b", "2").Once();
        Cache<string>.Set(mock.Verify, "a", "1").Once();
        mock.Verify.Get("b").Once();
        Cache<string>.Get(mock.Verify, "a").Once();
        Assert.Equal(4, mock.Sdk.Invocations.Count);
    }
}
#endif
