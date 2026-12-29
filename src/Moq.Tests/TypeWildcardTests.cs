using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using static Moq.Syntax;

public interface IGenericSink
{
    int Write<T>(T value);
    int Write<T>(T value, int tag);
    int Batch<T>(IEnumerable<T> items, Func<T, string> format);
    int Many<T>(params T[] items);
    int Identify<T, TKey>();
    int Struct<T>(T value) where T : struct;
}

public class TypeWildcardTests
{
    [Fact]
    public void TypedLogMatchesInternalStateAndClosedFormatter()
    {
        var logger = new Mock<ILogger>(MockBehavior.Strict);
        var calls = 0;
        logger.Log<AnyType>(LogLevel.Information, Arg.Any(),
            Arg<AnyType>.IsWithType((value, type) => type.Name == "FormattedLogValues" && !type.IsVisible &&
                value?.ToString() == "Found 42"),
            Arg.Any(), Arg.Any()).Callback(() => calls++);

        logger.Object.LogInformation("Found {Id}", 42);

        Assert.Equal(1, calls);
        logger.Verify.Log<AnyType>(LogLevel.Information, Arg.Any(),
            Arg.IsWithType<AnyType>((value, type) => value?.GetType() == type),
            Arg.IsNull(), Arg<Func<AnyType, Exception?, string>>.Any).Once();
        logger.Verify.Log<AnyType>(LogLevel.Information, Arg.Any(),
            Arg<AnyType>.IsWithType((value, _) => value?.ToString() == "Found 43"),
            Arg.Any(), Arg.Any()).Never();
    }

    [Fact]
    public void LambdaLogMatchesInternalValueType()
    {
        var logger = new Mock<ILogger>(MockBehavior.Strict);
        var calls = 0;
        Setup(() => logger.Object.Log<AnyType>(LogLevel.Warning, Any<EventId>(),
            Arg.AnyWithType<AnyType>((value, type) => !type.IsVisible && value?.ToString() == "Warning 1"),
            Any<Exception?>(), Any<Func<AnyType, Exception?, string>>())).Callback(() => calls++);

        logger.Object.LogWarning("Warning {Number}", 1);

        Assert.Equal(1, calls);
        Verify.Called(() => logger.Object.Log<AnyValueType>(LogLevel.Warning, Any<EventId>(),
            AnyWithType<AnyValueType>((value, type) => type.IsValueType && value?.ToString() == "Warning 1"),
            Any<Exception?>(), Any<Func<AnyValueType, Exception?, string>>()), 1);
    }

    [Fact]
    public void ClosedParameterTypeSurvivesNullAndDerivedValues()
    {
        var sink = new Mock<IGenericSink>();
        sink.Write<AnyType>(Arg<AnyType>.IsWithType((_, type) => type == typeof(object))).Returns(1);
        sink.Write<string>(Arg.Any()).Returns(2);

        Assert.Equal(1, sink.Object.Write<object>("derived"));
        Assert.Equal(1, sink.Object.Write<object?>(null));
        Assert.Equal(2, sink.Object.Write("exact"));
        Assert.Equal(0, sink.Object.Write(42));
        Assert.Equal(0, sink.Object.Write("overload", 1));
        sink.Verify.Write<AnyType>(Arg.Any()).Exactly(4);
        sink.Verify.Write<string>(Arg.Any()).Once();
        sink.Verify.Write<AnyType>(Arg.Not(Arg.IsWithType<AnyType>((_, type) => type == typeof(object)))).Exactly(2);
    }

    [Fact]
    public void FixedArgumentsAndPredicatesStillFilterWildcardCalls()
    {
        var sink = new Mock<IGenericSink>();
        sink.Write<Subtype<Exception>>(Arg.Any(), 7).Returns(1);
        sink.Write<int>(Arg<int>.IsWithType((value, type) => type == typeof(int) && Equals(value, 42)), 7).Returns(2);

        Assert.Equal(1, sink.Object.Write(new InvalidOperationException(), 7));
        Assert.Equal(0, sink.Object.Write(new InvalidOperationException(), 8));
        Assert.Equal(0, sink.Object.Write("text", 7));
        Assert.Equal(2, sink.Object.Write(42, 7));
        Assert.Equal(0, sink.Object.Write(41, 7));
        Verify.Called(() => sink.Object.Write(Any<AnyType>(), 7), 4);
    }

    [Fact]
    public void SubtypeMatchesDeclaredTypeIncludingBaseAndImplementations()
    {
        var sink = new Mock<IGenericSink>();
        Setup(() => sink.Object.Write(Any<Subtype<IComparable>>())).Returns(1);

        Assert.Equal(1, sink.Object.Write<IComparable>("base"));
        Assert.Equal(1, sink.Object.Write("text"));
        Assert.Equal(1, sink.Object.Write(1));
        Assert.Equal(0, sink.Object.Write<object>("text"));
        sink.Verify.Write<Subtype<IComparable>>(Arg.Any()).Exactly(3);
        Verify.Called(() => sink.Object.Write(Any<Subtype<IComparable>>()), 3);
    }

    [Fact]
    public void ValueTypeIncludesNullableAndSatisfiesStructConstraint()
    {
        var sink = new Mock<IGenericSink>();
        sink.Write<AnyValueType>(Arg.Any()).Returns(1);
        sink.Struct<AnyValueType>(Arg.Any()).Returns(2);

        Assert.Equal(1, sink.Object.Write(42));
        Assert.Equal(1, sink.Object.Write<int?>(null));
        Assert.Equal(0, sink.Object.Write("42"));
        Assert.Equal(2, sink.Object.Struct(DateTime.MinValue));
        sink.Verify.Write<AnyValueType>(Arg.Any()).Exactly(2);
        sink.Verify.Struct<AnyValueType>(Arg.Any()).Once();
    }

    [Fact]
    public void CompoundParametersUseTheClosedSignature()
    {
        var sink = new Mock<IGenericSink>();
        sink.Batch<AnyType>(Arg<IEnumerable<AnyType>>.IsWithType((value, type) =>
            value is int[] && type == typeof(IEnumerable<int>)), Arg.Any()).Returns(1);

        Assert.Equal(1, sink.Object.Batch(new[] { 1 }, i => i.ToString()));
        Assert.Equal(0, sink.Object.Batch(new[] { "a" }, s => s));
        Verify.Called(() => sink.Object.Batch(Any<IEnumerable<AnyType>>(), Any<Func<AnyType, string>>()), 2);
        sink.Verify.Batch<AnyValueType>(Arg.Any(), Arg.Any()).Once();
    }

    [Fact]
    public void NestedTypeArgumentsPreserveShapesAndFixedSlots()
    {
        var sink = new Mock<IGenericSink>();
        sink.Identify<Dictionary<string, AnyType[,]>, int>().Returns(1);
        Assert.Equal(1, sink.Object.Identify<Dictionary<string, bool[,]>, int>());
        Assert.Equal(0, sink.Object.Identify<Dictionary<string, bool[]>, int>());
        Assert.Equal(0, sink.Object.Identify<Dictionary<int, bool[,]>, int>());
        Assert.Equal(0, sink.Object.Identify<Dictionary<string, bool[,]>, long>());
        Assert.Equal(0, sink.Object.Identify<IDictionary<string, bool[,]>, int>());
        sink.Verify.Identify<Dictionary<string, AnyValueType[,]>, AnyType>().Exactly(2);
    }

    [Fact]
    public void ParamsApplyPredicatesPerElement()
    {
        var sink = new Mock<IGenericSink>();
        sink.Many<AnyType>(Arg.Any(), Arg<AnyType>.IsWithType((v, t) => t == typeof(int) && Equals(v, 2))).Returns(1);
        Assert.Equal(1, sink.Object.Many(1, 2));
        Assert.Equal(0, sink.Object.Many(1, 3));
        Assert.Equal(0, sink.Object.Many(1));
        sink.Verify.Many<AnyType>(Arg<AnyType[]>.Any).Exactly(3);
    }

    [Fact]
    public void NullConditionsKeepBindingAndFailBeforeCapture()
    {
        Assert.Throws<ArgumentNullException>(() => Arg<int>.Is(null!));
        Assert.Throws<ArgumentNullException>(() => Arg.Is<int>(null!));
        Assert.Throws<ArgumentNullException>(() => Arg.Any<int>(null!));
        Assert.Throws<ArgumentNullException>(() => Any<int>(null!));
        Assert.Throws<ArgumentNullException>(() => Arg<AnyType>.IsWithType(null!));
        Assert.Throws<ArgumentNullException>(() => AnyWithType<AnyType>(null!));
    }
}
