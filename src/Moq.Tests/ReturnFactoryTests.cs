using System;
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
        ValueTask<object> LookupAsync();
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
}
