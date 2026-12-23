using System;
using System.Linq;
using System.Reflection;
using Moq;
using Moq.Sdk;
using Xunit;

[assembly: GenerateMock<IAssemblyRegistered>]
[assembly: GenerateMock<IAssemblyOnlyNoUsage>]
[assembly: GenerateMock<IM0, IM1, IM2, IM3, IM4, IM5, IM6, IM7, IM8, IM9, IM10, IM11, IM12, IM13, IM14, IM15, IM16>]

public class GenerateMockTests
{
    [Fact]
    public void SingleInterfaceAssemblyAttributeProducesCompiledProxyAndTypedSetup()
    {
        var instance = MockInitializer.CreateRegistered<IAssemblyRegistered>(
            typeof(GenerateMockTests).Assembly,
            MockBehavior.Loose,
            Array.Empty<Type>(),
            Array.Empty<object>());

        Assert.StartsWith(MockNaming.DefaultRootNamespace, instance.GetType().Namespace, StringComparison.Ordinal);
        Assert.IsAssignableFrom<IMocked>(instance);

        var mock = Mock.Get(instance);
        mock.Compute(7).Returns(49);

        Assert.Equal(49, instance.Compute(7));
        Verify.Called(mock).Compute(7).Once();
    }

    [Fact]
    public void AssemblyAttributeWithNoCodeUsageGeneratesCompiledProxyAndTypedSetup()
    {
        var assembly = typeof(GenerateMockTests).Assembly;
        var types = assembly.GetTypes();

        Assert.Contains(types, type =>
            typeof(IAssemblyOnlyNoUsage).IsAssignableFrom(type) &&
            typeof(IMocked).IsAssignableFrom(type) &&
            type.Namespace?.StartsWith(MockNaming.DefaultRootNamespace, StringComparison.Ordinal) == true);

        var mockInterface = typeof(IMock<>).MakeGenericType(typeof(IAssemblyOnlyNoUsage));
        var hasTypedSetupExtension = types
            .Where(type => type.Namespace == "Moq" &&
                (type.Name == "MockSetupExtensions" || type.Name.StartsWith("MockSetup_", StringComparison.Ordinal)))
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Any(method => method.Name == nameof(IAssemblyOnlyNoUsage.Ping) &&
                method.GetParameters() is { Length: > 0 } parameters &&
                parameters[0].ParameterType == mockInterface);

        Assert.True(hasTypedSetupExtension);
    }

    [Fact]
    public void SixteenAdditionalInterfacesAssemblyAttributeProducesCompiledProxyAndTypedSetups()
    {
        var additional = new[]
        {
            typeof(IM1), typeof(IM2), typeof(IM3), typeof(IM4),
            typeof(IM5), typeof(IM6), typeof(IM7), typeof(IM8),
            typeof(IM9), typeof(IM10), typeof(IM11), typeof(IM12),
            typeof(IM13), typeof(IM14), typeof(IM15), typeof(IM16),
        };

        var instance = MockInitializer.CreateRegistered<IM0>(
            typeof(GenerateMockTests).Assembly,
            MockBehavior.Loose,
            additional,
            Array.Empty<object>());

        Assert.StartsWith(MockNaming.DefaultRootNamespace, instance.GetType().Namespace, StringComparison.Ordinal);
        Assert.IsAssignableFrom<IMocked>(instance);
        foreach (var iface in additional)
            Assert.True(iface.IsInstanceOfType(instance), $"Proxy should implement {iface.Name}.");

        var mock0 = Mock.Get(instance);
        mock0.Get0().Returns(100);
        mock0.As<IM9>().Get9().Returns(109);
        mock0.As<IM10>().Get10().Returns(110);
        mock0.As<IM16>().Get16().Returns(116);

        Assert.Equal(100, instance.Get0());
        Assert.Equal(109, ((IM9)instance).Get9());
        Assert.Equal(110, ((IM10)instance).Get10());
        Assert.Equal(116, ((IM16)instance).Get16());
        Verify.Called(mock0.As<IM16>()).Get16().Once();
    }
}

public interface IAssemblyRegistered
{
    int Compute(int value);
}

public interface IAssemblyOnlyNoUsage
{
    int Ping(int id);
}

public interface IM0 { int Get0(); }
public interface IM1 { int Get1(); }
public interface IM2 { int Get2(); }
public interface IM3 { int Get3(); }
public interface IM4 { int Get4(); }
public interface IM5 { int Get5(); }
public interface IM6 { int Get6(); }
public interface IM7 { int Get7(); }
public interface IM8 { int Get8(); }
public interface IM9 { int Get9(); }
public interface IM10 { int Get10(); }
public interface IM11 { int Get11(); }
public interface IM12 { int Get12(); }
public interface IM13 { int Get13(); }
public interface IM14 { int Get14(); }
public interface IM15 { int Get15(); }
public interface IM16 { int Get16(); }
