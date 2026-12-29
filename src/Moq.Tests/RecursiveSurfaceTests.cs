using System.Linq;
using Moq;
using Moq.Sdk;
using Xunit;

public interface ICompany
{
    IDepartment Department(int id);
}

public interface IDepartment
{
    IManager Manager { get; }
}

public interface IManager
{
    string Name { get; }
    void Save();
}

public class RecursiveSurfaceTests
{
    public class RequiresConstructor
    {
        public RequiresConstructor(System.Action onCreated) => onCreated();
        public virtual void Run() { }
    }

    [Fact]
    public void VerificationNeverReconstructsTheProxy()
    {
        var created = 0;
        var mock = new Mock<RequiresConstructor>((System.Action)(() => created++));
        mock.Object.Run();

        mock.Verify.Run().Once();
        mock.Verify.Run().Exactly(1);

        Assert.Equal(1, created);
        Assert.Single(mock.Sdk.Invocations);
    }

    [Fact]
    public void BareStrictTerminalDoesNotConstructAChild()
    {
        var company = new Mock<ICompany>(MockBehavior.Strict);
        company.Department(1);
        Assert.Null(ReadDepartment(company.Object));
        company.Verify.Department(1).Once();
    }

    [Fact]
    public void NeverCannotPassWithMissingRecording()
    {
        var company = new Mock<ICompany>();
        var behaviors = company.Sdk.Behaviors;
        behaviors.Remove(behaviors.OfType<MockRecordingBehavior>().Single());
        Assert.Throws<System.InvalidOperationException>(() => company.Verify.Department(1).Never());
    }

    [Fact]
    public void VerificationDoesNotRepeatThrowingIntermediateCalls()
    {
        var company = new Mock<ICompany>();
        company.Department(1).Throws<System.IO.IOException>();
        Assert.Throws<System.IO.IOException>(() => ReadDepartment(company.Object));

        company.Verify.Department(1).Once();
        company.Verify.Department(1).Manager.Name.Get().Never();
        Assert.Single(company.Sdk.Invocations);
    }

    public interface ISettings
    {
        int Count { get; set; }
        string? Label { get; }
        IManager Manager { get; set; }
    }

    [Fact]
    public void PropertyInterfacesForwardTheGetterAndSetterCallSites()
    {
        var settings = new Mock<ISettings>();
        IPropertySetup<System.Func<int>, System.Action<int>, int> count = settings.Count;
        IRecursivePropertySetup<System.Func<IManager>, System.Action<IManager>, IManager> manager = settings.Manager;
        Assert.Empty(settings.Sdk.Setups);
#line 80 "PropertySetup.cs"
        count.Get();
        count.Set(4);
        manager.Get();
        manager.Set(Arg<IManager>.Any);
        count.Set(5, new SetupLocation("Helper.cs", 24));
#line default
        var failure = Assert.Throws<VerifyException>(() => settings.VerifyAll());
        Assert.Equal(5, failure.Setups.Length);
        Assert.Contains("Helper.cs:24", failure.Message);
        foreach (var line in new[] { 80, 81, 82, 83 })
            Assert.Contains($"PropertySetup.cs:{line}", failure.Message);
    }

    [Fact]
    public void ConstantAssignmentDoesNotInvokeOrConfigureTheSetter()
    {
        var settings = new Mock<ISettings>();
        var writes = 0;
        settings.Count.Set(Arg<int>.Any).Callback((int _) => writes++);
        settings.Count = 42;
        settings.Label = null;
        Assert.Empty(settings.Sdk.Invocations);

        settings.Object.Count = 7;
        Assert.Equal(1, writes);
        Assert.Equal(42, settings.Object.Count);
        Assert.Null(settings.Object.Label);
        settings.Verify.Count.Set(7).Once();
        settings.Count = default;
        Assert.Equal(0, settings.Object.Count);
    }

    [Fact]
    public void GeneratedSignaturesComposeWithThePublicHandles()
    {
        var company = new Mock<ICompany>();
        IRecursiveSetup<System.Func<int, IDepartment>, IDepartment> department = company.Department(1);
        IRecursivePropertySetup<System.Func<IManager>, IManager> manager = department.Manager;
        PropertyValue<System.Func<string>, string> name = manager.Name;
        Assert.Throws<System.InvalidOperationException>(() => { _ = name.Value; });
        name.Get().Returns("Alice");
        Assert.Equal("Alice", ReadName(ReadManager(company.Object, 1)));

        Verification<ICompany> root = company.Verify;
        Verification<IDepartment> path = root.Department(1);
        VerificationProperty<IManager> child = path.Manager;
        Verification<string> getter = child.Name.Get();
        getter.AtLeastOnce();
        Verification save = child.Save();
        save.Never();
    }

    // Keep actual calls behind contract parameters. Access through Mock.Object here
    // would let the compiled generator discover children without the setup chain.
    static IManager ReadManager(ICompany company, int id) => company.Department(id).Manager;
    static string ReadName(IManager manager) => manager.Name;
    static void Save(IManager manager) => manager.Save();

    [Fact]
    public void AssignsReadOnlyGetterAndReusesChildAcrossEquivalentMatchers()
    {
        var company = new Mock<ICompany>();
        company.Department(1).Manager.Name = "Alice";
        company.Department(2).Manager.Name.Get().Returns(() => "Eve");
        company.Department(Arg<int>.Equal(1)).Manager.Save().Throws<System.IO.IOException>();

        var manager = ReadManager(company.Object, 1);
        Assert.Equal("Alice", ReadName(manager));
        Assert.Equal("Eve", ReadName(ReadManager(company.Object, 2)));
        Assert.Throws<System.IO.IOException>(() => Save(manager));

        company.Verify.Department(1).Manager.Name.Get().Once();
        company.Verify.Department(Arg<int>.Any).Manager.Name.Get().Exactly(2);
        company.Verify.Department(1).Manager.Save().Once();
    }

    [Fact]
    public void EmptyPathDoesNotConfigureOrRecordAnything()
    {
        var company = new Mock<ICompany>();
        company.Verify.Department(1).Manager.Name.Get().Never();
        Assert.Throws<VerifyException>(() => company.Verify.Department(1).Manager.Name.Get().Once());
        Assert.Empty(company.Sdk.Invocations);
        Assert.Null(ReadDepartment(company.Object));
    }

    static IDepartment ReadDepartment(ICompany company) => company.Department(1);

    [Fact]
    public void FollowsHistoricalChildrenAndCountsSharedChildOnce()
    {
        var company = new Mock<ICompany>();
        var first = new Mock<IDepartment>();
        var second = new Mock<IDepartment>();
        first.Manager.Name = "First";
        second.Manager.Name = "Second";
        company.Department(1).Returns(first.Object);
        company.Department(2).Returns(first.Object);
        Assert.Equal("First", ReadName(ReadManager(company.Object, 1)));
        ReadManager(company.Object, 2);
        company.Department(1).Returns(second.Object);
        Assert.Equal("Second", ReadName(ReadManager(company.Object, 1)));

        company.Verify.Department(Arg<int>.Any).Manager.Name.Get().Exactly(2);
        company.Verify.Department(1).Manager.Name.Get().Exactly(2);
        company.Verify.Department(2).Manager.Name.Get().Once();
    }
}
