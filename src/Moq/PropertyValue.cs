using System;
using System.Runtime.CompilerServices;
using Moq.Sdk;

namespace Moq
{
    /// <summary>A live property setup on read or a constant getter value on assignment.</summary>
    public readonly struct PropertyValue<TGetter, TValue> : IPropertySetup<TGetter, TValue>
    {
        readonly IPropertySetup<TGetter, TValue>? property;
        readonly TValue value;

        /// <summary>Use default for the default value or supply an explicit property value.</summary>
        [Obsolete("Assign an explicit value such as new Version(1, 0). Target-typed new() creates the setup instead.", error: true)]
        public PropertyValue() => throw new NotSupportedException();

        /// <summary>Wraps the generated property setup.</summary>
        public PropertyValue(IPropertySetup<TGetter, TValue> property)
        {
            this.property = property ?? throw new ArgumentNullException(nameof(property));
            value = default!;
        }

        PropertyValue(TValue value)
        {
            this.value = value;
            property = null;
        }

        /// <summary>Creates a constant getter value.</summary>
        public static implicit operator PropertyValue<TGetter, TValue>(TValue value) => new(value);

        /// <summary>Compound assignment cannot read the current getter value.</summary>
        [Obsolete("Compound assignment is unsupported. Assign a constant getter value.", true)]
        public static PropertyValue<TGetter, TValue> operator +(PropertyValue<TGetter, TValue> left, TValue right) => throw new NotSupportedException();

        /// <summary>Gets the constant for assignment.</summary>
        public TValue Value => property == null ? value : throw new InvalidOperationException("Cannot assign a live property setup. Supply a constant value.");

        IPropertySetup<TGetter, TValue> Setup => property ?? throw new InvalidOperationException("A constant has no live property setup.");

        /// <inheritdoc/>
        public IMockSetup Sdk => Setup.Sdk;

        /// <inheritdoc/>
        public ISetup<TGetter, TValue> Get(SetupLocation source = default, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            => Setup.Get(source, file, line);
    }

    /// <summary>A live property setup on read or a constant getter value on assignment.</summary>
    public readonly struct PropertyValue<TGetter, TSetter, TValue> : IPropertySetup<TGetter, TSetter, TValue>
    {
        readonly IPropertySetup<TGetter, TSetter, TValue>? property;
        readonly TValue value;

        /// <summary>Use default for the default value or supply an explicit property value.</summary>
        [Obsolete("Assign an explicit value such as new Version(1, 0). Target-typed new() creates the setup instead.", error: true)]
        public PropertyValue() => throw new NotSupportedException();

        /// <summary>Wraps the generated property setup.</summary>
        public PropertyValue(IPropertySetup<TGetter, TSetter, TValue> property)
        {
            this.property = property ?? throw new ArgumentNullException(nameof(property));
            value = default!;
        }

        PropertyValue(TValue value)
        {
            this.value = value;
            property = null;
        }

        /// <summary>Creates a constant getter value.</summary>
        public static implicit operator PropertyValue<TGetter, TSetter, TValue>(TValue value) => new(value);

        /// <summary>Compound assignment cannot read the current getter value.</summary>
        [Obsolete("Compound assignment is unsupported. Assign a constant getter value.", true)]
        public static PropertyValue<TGetter, TSetter, TValue> operator +(PropertyValue<TGetter, TSetter, TValue> left, TValue right) => throw new NotSupportedException();

        /// <summary>Gets the constant for assignment.</summary>
        public TValue Value => property == null ? value : throw new InvalidOperationException("Cannot assign a live property setup. Supply a constant value.");

        IPropertySetup<TGetter, TSetter, TValue> Setup => property ?? throw new InvalidOperationException("A constant has no live property setup.");

        /// <inheritdoc/>
        public IMockSetup Sdk => Setup.Sdk;

        /// <inheritdoc/>
        public ISetup<TGetter, TValue> Get(SetupLocation source = default, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            => Setup.Get(source, file, line);

        /// <inheritdoc/>
        public ISetup<TSetter> Set(Arg<TValue> value, SetupLocation source = default, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            => Setup.Set(value, source, file, line);
    }
}

namespace Moq.Sdk
{
    public static partial class SetupFactory
    {
        /// <summary>Configures a constant return on a property getter.</summary>
        public static void Assign<TGetter, TValue>(IPropertySetup<TGetter, TValue> property, TValue value)
            => property.SetReturnValue((object?)value);
    }
}
