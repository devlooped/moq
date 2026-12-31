using System;
using System.Threading.Tasks;
using Moq;
using Xunit;

public class TaskResultTests
{
    public interface IService
    {
        Task<int> CountAsync();
        ValueTask<int> ReadAsync(int id);
        Task<ICustomer> GetCustomerAsync(int id);
        ValueTask<ICustomer> FindAsync(int id);
        Task<int> Count { get; }
        Task<ICustomer> Customer { get; set; }
        ValueTask<ICustomer> this[int id] { get; }
    }

    public interface ICustomer
    {
        string Name { get; }
        void Save();
        ValueTask<IAddress> AddressAsync(int id);
    }

    public interface IAddress { string City { get; } }

    [Fact]
    public async Task AssignsCompletedResultsAlongsideReturnsAndThrows()
    {
        var mock = new Mock<IService>();
        mock.CountAsync().Result = 42;
        mock.ReadAsync(1).Result = 7;
        mock.ReadAsync(2).Returns(8);
        mock.ReadAsync(3).Throws<InvalidOperationException>();
        mock.Count.Result = 9;

        Assert.Equal(42, await mock.Object.CountAsync());
        Assert.Equal(7, await mock.Object.ReadAsync(1));
        Assert.Equal(8, await mock.Object.ReadAsync(2));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await mock.Object.ReadAsync(3));
        Assert.Equal(9, await mock.Object.Count);
        mock.Verify.CountAsync().Result.Once();
        mock.Verify.ReadAsync(1).Result.Once();
        mock.Verify.Count.Result.Once();
    }

    [Fact]
    public async Task ReusesChildrenAndVerifiesNestedCalls()
    {
        var mock = new Mock<IService>(MockBehavior.Strict);
        mock.GetCustomerAsync(1).Result.Name = "Alice";
        mock.GetCustomerAsync(Arg<int>.Equal(1)).Result.Save().Returns();
        mock.GetCustomerAsync(1).Result.AddressAsync(2).Result.City = "Paris";
        Assert.Empty(mock.Sdk.Invocations);

        var service = mock.Object;
        var customer = await service.GetCustomerAsync(1);
        Assert.Same(customer, await service.GetCustomerAsync(1));
        Assert.Equal("Alice", customer.Name);
        customer.Save();
        Assert.Equal("Paris", (await customer.AddressAsync(2)).City);

        mock.Verify.GetCustomerAsync(1).Result.Save().Once();
        mock.Verify.GetCustomerAsync(1).Result.AddressAsync(2).Result.City.Get().Once();
        mock.Verify.GetCustomerAsync(2).Result.Save().Never();
        Assert.Throws<InvalidOperationException>(() => mock.GetCustomerAsync(1).Returns(customer));
    }

    [Fact]
    public async Task ConfiguresInlineAndThroughPropertiesAndIndexers()
    {
        var service = Mock.Of<IService>(m => m.FindAsync(1).Result.Name = "Alice");
        Assert.Equal("Alice", (await service.FindAsync(1)).Name);

        var mock = new Mock<IService>();
        mock.Customer.Result.Name = "Bob";
#if CSHARP14
        mock.Item(1).Result.Save().Returns();
#else
        mock[1].Result.Save().Returns();
#endif
        Assert.Equal("Bob", (await mock.Object.Customer).Name);
        (await mock.Object[1]).Save();
        mock.Verify.Customer.Result.Name.Get().Once();
#if CSHARP14
        mock.Verify.Item(1).Result.Save().Once();
#else
        mock.Verify[1].Result.Save().Once();
#endif
    }

    [Fact]
    public async Task PreservesExplicitTasksAndFollowsHistoricalResults()
    {
        var mock = new Mock<IService>();
        var first = new Mock<ICustomer>();
        var second = new Mock<ICustomer>();
        var pending = new TaskCompletionSource<ICustomer>();
        mock.Customer = pending.Task;
        Assert.Same(pending.Task, mock.Object.Customer);
        mock.Verify.Customer.Result.Save().Never();
        pending.SetResult(first.Object);
        (await pending.Task).Save();
        mock.Verify.Customer.Result.Save().Once();

        mock.FindAsync(1).Returns(first.Object);
        await mock.Object.FindAsync(1);
        mock.FindAsync(1).Returns(() => second.Object);
        (await mock.Object.FindAsync(1)).Save();
        mock.Verify.FindAsync(1).Result.Save().Exactly(2);
        Assert.Throws<InvalidOperationException>(() => mock.FindAsync(1).Result.Save());
    }

    [Fact]
    public async Task NavigationStaysLazyAndSkipsKnownNullAndFaultedResults()
    {
        var mock = new Mock<IService>();
        _ = mock.Customer.Result;
        Assert.Empty(mock.Sdk.Setups);
        mock.FindAsync(1).Returns((ICustomer)null!);
        mock.FindAsync(2).Throws<InvalidOperationException>();
        Assert.Null(await mock.Object.FindAsync(1));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await mock.Object.FindAsync(2));
        mock.Verify.FindAsync(Arg<int>.Any).Result.Save().Never();
    }

    [Fact]
    public async Task DoesNotInspectAnExplicitValueTaskOrCompareItsResult()
    {
        var mock = new Mock<IService>();
        var value = new Customer();
        mock.FindAsync(1).Returns(new ValueTask<ICustomer>(value));
        Assert.Same(value, await mock.Object.FindAsync(1));
        mock.Verify.FindAsync(1).Once();
        var error = Assert.Throws<InvalidOperationException>(() => mock.Verify.FindAsync(1).Result.Save().Never());
        Assert.Contains("ValueTask", error.Message);
    }

    sealed class Customer : ICustomer
    {
        public string Name => "Eve";
        public void Save() { }
        public ValueTask<IAddress> AddressAsync(int id) => default;
        public override bool Equals(object? obj) => throw new Exception("Unexpected equality check");
        public override int GetHashCode() => 0;
    }
}
