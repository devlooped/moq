using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Moq.CodeFixes
{
    /// <summary>
    /// Reports queue-based mock setups and verifications where an explicitly supplied constant
    /// or <see langword="default"/> argument could consume a queued matcher under the type and
    /// value checks of <c>MockSetup.Freeze</c> (<c>MOQ013</c>).
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AmbiguousQueueMatcherAnalyzer : DiagnosticAnalyzer
    {
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
            ImmutableArray.Create(MockDiagnostics.AmbiguousQueueMatcher);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (start.Compilation.GetTypeByMetadataName("Moq.Sdk.MockSetup") is null)
                    return;

                start.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
                start.RegisterOperationAction(AnalyzePropertyReference, OperationKind.PropertyReference);
            });
        }

        static void AnalyzeInvocation(OperationAnalysisContext context)
        {
            var invocation = (IInvocationOperation)context.Operation;
            var method = invocation.TargetMethod;

            if (invocation.Arguments.Length < 2 ||
                method.IsStatic ||
                invocation.Instance is null ||
                MockSyntax.IsGeneratedSetup(method) ||
                MockSyntax.IsTypedSetupCall(method) ||
                MockSyntax.IsVerification(method.ReturnType) ||
                IsMockOrVerificationReceiver(invocation.Instance.Type) ||
                !IsInterceptableMethod(method, invocation.Instance.Type))
                return;

            var slots = BuildSlots(invocation.Arguments, setterParameter: null, setterValue: null, out var hasMatcher);
            if (!hasMatcher || !IsInQueueCapturePath(invocation, invocation.Instance))
                return;

            ReportIfAmbiguous(context, method, slots, invocation.Syntax.GetLocation());
        }

        static void AnalyzePropertyReference(OperationAnalysisContext context)
        {
            var propertyRef = (IPropertyReferenceOperation)context.Operation;
            var property = propertyRef.Property;

            if (!property.IsIndexer ||
                property.IsStatic ||
                propertyRef.Instance is null ||
                MockSyntax.IsGeneratedSetup(property) ||
                MockSyntax.IsTypedSetupCall(property) ||
                MockSyntax.IsVerification(property.Type) ||
                IsMockOrVerificationReceiver(propertyRef.Instance.Type))
                return;

            var assignment = propertyRef.Parent as ISimpleAssignmentOperation;
            var isSetter = assignment != null && assignment.Target == propertyRef;
            var totalArgs = propertyRef.Arguments.Length + (isSetter ? 1 : 0);
            if (totalArgs < 2)
                return;

            var accessor = isSetter ? property.SetMethod : property.GetMethod;
            if (accessor is null || !IsInterceptableAccessor(property, accessor, propertyRef.Instance.Type))
                return;

            IParameterSymbol? setterParam = isSetter && accessor.Parameters.Length > 0
                ? accessor.Parameters[accessor.Parameters.Length - 1]
                : null;

            var slots = BuildSlots(propertyRef.Arguments, setterParam, isSetter ? assignment!.Value : null, out var hasMatcher);
            if (!hasMatcher)
                return;

            var anchor = isSetter ? (IOperation)assignment! : propertyRef;
            if (!IsInQueueCapturePath(anchor, propertyRef.Instance))
                return;

            ReportIfAmbiguous(context, property, slots, anchor.Syntax.GetLocation());
        }

        static ArgumentSlot[] BuildSlots(
            ImmutableArray<IArgumentOperation> arguments,
            IParameterSymbol? setterParameter,
            IOperation? setterValue,
            out bool hasMatcher)
        {
            hasMatcher = false;
            var count = arguments.Length + (setterParameter != null && setterValue != null ? 1 : 0);
            var slots = new ArgumentSlot[count];

            for (var i = 0; i < arguments.Length; i++)
            {
                var arg = arguments[i];
                var slot = CreateSlot(arg.Parameter, arg.Value, arg.ArgumentKind);
                if (!slot.MatcherTypes.IsEmpty)
                    hasMatcher = true;
                slots[i] = slot;
            }

            if (setterParameter != null && setterValue != null)
            {
                var slot = CreateSlot(setterParameter, setterValue, ArgumentKind.Explicit);
                if (!slot.MatcherTypes.IsEmpty)
                    hasMatcher = true;
                slots[arguments.Length] = slot;
            }

            return slots;
        }

        static ArgumentSlot CreateSlot(IParameterSymbol? parameter, IOperation value, ArgumentKind kind)
        {
            if (parameter is null || kind == ArgumentKind.DefaultValue || parameter.RefKind == RefKind.Out)
                return new ArgumentSlot(parameter, value, kind, isDirectMatcher: false, ImmutableArray<ITypeSymbol>.Empty);

            if (kind == ArgumentKind.ParamArray &&
                value is IArrayCreationOperation { IsImplicit: true, Initializer: { } initializer })
            {
                ImmutableArray<ITypeSymbol>.Builder? builder = null;
                var elements = initializer.ElementValues;
                for (var i = 0; i < elements.Length; i++)
                {
                    if (TryGetDirectQueueMatcherType(elements[i], out var matcherType))
                        (builder ??= ImmutableArray.CreateBuilder<ITypeSymbol>()).Add(matcherType);
                }

                return new ArgumentSlot(
                    parameter,
                    value,
                    kind,
                    isDirectMatcher: false,
                    builder?.ToImmutable() ?? ImmutableArray<ITypeSymbol>.Empty);
            }

            if (TryGetDirectQueueMatcherType(value, out var directMatcherType))
            {
                return new ArgumentSlot(
                    parameter,
                    value,
                    kind,
                    isDirectMatcher: true,
                    ImmutableArray.Create(directMatcherType));
            }

            return new ArgumentSlot(parameter, value, kind, isDirectMatcher: false, ImmutableArray<ITypeSymbol>.Empty);
        }

        static void ReportIfAmbiguous(
            OperationAnalysisContext context,
            ISymbol target,
            ArgumentSlot[] slots,
            Location location)
        {
            bool[]? ambiguous = null;

            for (var i = 0; i < slots.Length; i++)
            {
                var candidate = slots[i];
                if (candidate.Parameter is null ||
                    candidate.IsDirectMatcher ||
                    candidate.Kind != ArgumentKind.Explicit ||
                    candidate.Parameter.RefKind == RefKind.Out)
                    continue;

                if (!TryGetRuntimeDefault(candidate.Value, out var isNull, out var valueType))
                    continue;

                for (var j = 0; j < slots.Length; j++)
                {
                    if (i == j || slots[j].MatcherTypes.IsEmpty)
                        continue;

                    var matcherTypes = slots[j].MatcherTypes;
                    for (var m = 0; m < matcherTypes.Length; m++)
                    {
                        var matcherType = matcherTypes[m];
                        if (IsAssignableFrom(context.Compilation, candidate.Parameter.Type, matcherType) &&
                            MatchesRuntimeDefault(matcherType, isNull, valueType))
                        {
                            ambiguous ??= new bool[slots.Length];
                            ambiguous[i] = true;
                            ambiguous[j] = true;
                            break;
                        }
                    }
                }
            }

            if (ambiguous is null)
                return;

            var names = new List<(int Ordinal, string Name)>();
            for (var i = 0; i < slots.Length; i++)
            {
                if (ambiguous[i] && slots[i].Parameter is { } param)
                    names.Add((param.Ordinal, "'" + param.Name + "'"));
            }

            if (names.Count == 0)
                return;

            names.Sort((a, b) => a.Ordinal.CompareTo(b.Ordinal));

            context.ReportDiagnostic(Diagnostic.Create(
                MockDiagnostics.AmbiguousQueueMatcher,
                location,
                target.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                string.Join(", ", names.Select(x => x.Name))));
        }

        static bool TryGetDirectQueueMatcherType(IOperation value, out ITypeSymbol matcherType)
        {
            matcherType = null!;
            var unwrapped = UnwrapTransparent(value);
            if (unwrapped is not IInvocationOperation invocation ||
                !MockSyntax.IsQueueMatcher(invocation.TargetMethod))
                return false;

            var method = invocation.TargetMethod;
            if (method.Name == "Push" &&
                invocation.Arguments.Length == 1 &&
                TryGetKnownMatcherArgumentType(invocation.Arguments[0].Value, out var knownType))
            {
                matcherType = knownType;
                return true;
            }

            if (method.TypeArguments.Length == 1)
            {
                matcherType = method.TypeArguments[0];
                return matcherType.TypeKind != TypeKind.Error;
            }

            return false;
        }

        static bool TryGetKnownMatcherArgumentType(IOperation matcherExpression, out ITypeSymbol argumentType)
        {
            argumentType = null!;
            var unwrapped = UnwrapTransparent(matcherExpression);
            if (unwrapped.Type is INamedTypeSymbol
                {
                    Arity: 1,
                    Name: "AnyMatcher" or "ConditionalMatcher" or "NotMatcher",
                    ContainingNamespace:
                    {
                        Name: "Sdk",
                        ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true }
                    }
                } named &&
                named.TypeArguments[0].TypeKind != TypeKind.Error)
            {
                argumentType = named.TypeArguments[0];
                return true;
            }

            return false;
        }

        static bool IsAssignableFrom(Compilation compilation, ITypeSymbol targetType, ITypeSymbol sourceType)
        {
            if (targetType.TypeKind == TypeKind.Error || sourceType.TypeKind == TypeKind.Error)
                return false;

            if (SymbolEqualityComparer.Default.Equals(targetType, sourceType))
                return true;

            // Nullable<T> is assignable from T (and only T or Nullable<T>).
            if (TryGetNullableUnderlying(targetType) is { } targetUnderlying)
                return SymbolEqualityComparer.Default.Equals(targetUnderlying, sourceType);

            // Nullable<T> itself only derives from System.ValueType and System.Object, not T's interfaces.
            if (TryGetNullableUnderlying(sourceType) != null)
            {
                return targetType.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType ||
                       targetType.TypeKind == TypeKind.Dynamic;
            }

            var conversion = compilation.ClassifyConversion(sourceType, targetType);
            if (!conversion.Exists || !conversion.IsImplicit)
                return false;

            return conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing;
        }

        static bool TryGetRuntimeDefault(IOperation operation, out bool isNull, out ITypeSymbol? valueType)
        {
            isNull = false;
            valueType = null;

            while (operation is IParenthesizedOperation paren)
                operation = paren.Operand;

            if (operation is IDefaultValueOperation)
            {
                var type = operation.Type;
                if (type is null || type.TypeKind == TypeKind.Error)
                    return false;

                if (type.IsReferenceType || type.TypeKind == TypeKind.Dynamic || TryGetNullableUnderlying(type) != null)
                {
                    isNull = true;
                    return true;
                }

                valueType = type;
                return true;
            }

            if (operation.ConstantValue.HasValue)
            {
                var constant = operation.ConstantValue.Value;
                if (constant is null)
                {
                    isNull = true;
                    return true;
                }

                if (!IsZeroConstant(constant))
                    return false;

                var type = operation.Type;
                if (type is null || type.TypeKind == TypeKind.Error)
                    return false;

                valueType = TryGetNullableUnderlying(type) ?? type;
                return true;
            }

            if (operation is IConversionOperation conversion)
            {
                var csConversion = conversion.GetConversion();
                if (csConversion.IsUserDefined)
                    return false;

                if (csConversion.IsNullLiteral)
                {
                    isNull = true;
                    return true;
                }

                if (csConversion.IsDefaultLiteral)
                {
                    var type = conversion.Type;
                    if (type is null || type.TypeKind == TypeKind.Error)
                        return false;

                    if (type.IsReferenceType || type.TypeKind == TypeKind.Dynamic || TryGetNullableUnderlying(type) != null)
                    {
                        isNull = true;
                        return true;
                    }

                    valueType = type;
                    return true;
                }

                if (csConversion.IsBoxing ||
                    csConversion.IsReference ||
                    csConversion.IsIdentity)
                {
                    return TryGetRuntimeDefault(conversion.Operand, out isNull, out valueType);
                }

                if (csConversion.IsNullable)
                {
                    if (!TryGetRuntimeDefault(conversion.Operand, out var opIsNull, out _))
                        return false;

                    if (opIsNull)
                    {
                        if (TryGetNullableUnderlying(conversion.Type) != null)
                        {
                            isNull = true;
                            return true;
                        }

                        return false;
                    }

                    var targetType = TryGetNullableUnderlying(conversion.Type) ?? conversion.Type;
                    if (targetType is null || targetType.TypeKind == TypeKind.Error)
                        return false;

                    valueType = targetType;
                    return true;
                }

                if ((csConversion.IsNumeric || csConversion.IsEnumeration) &&
                    conversion.Type is { TypeKind: not TypeKind.Error } convertedType &&
                    TryGetRuntimeDefault(conversion.Operand, out var numIsNull, out _) &&
                    !numIsNull)
                {
                    valueType = convertedType;
                    return true;
                }
            }

            return false;
        }

        static bool MatchesRuntimeDefault(ITypeSymbol matcherType, bool isNull, ITypeSymbol? valueType)
        {
            if (isNull)
                return matcherType.IsReferenceType ||
                       matcherType.TypeKind == TypeKind.Dynamic ||
                       TryGetNullableUnderlying(matcherType) != null;

            return valueType != null && SymbolEqualityComparer.Default.Equals(valueType, matcherType);
        }

        static bool IsZeroConstant(object value) => value switch
        {
            bool b => !b,
            byte b => b == 0,
            sbyte sb => sb == 0,
            short s => s == 0,
            ushort us => us == 0,
            int i => i == 0,
            uint ui => ui == 0,
            long l => l == 0,
            ulong ul => ul == 0,
            char c => c == '\0',
            float f => f == 0f,
            double d => d == 0d,
            decimal m => m == 0m,
            _ => false,
        };

        static ITypeSymbol? TryGetNullableUnderlying(ITypeSymbol? type)
            => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } named
                ? named.TypeArguments[0]
                : null;

        static bool IsMockOrVerificationReceiver(ITypeSymbol? type)
            => type != null && (MockSyntax.GetMockedType(type) != null || MockSyntax.IsVerification(type));

        static bool IsInterceptableMethod(IMethodSymbol method, ITypeSymbol? receiverType)
        {
            if (method.MethodKind == MethodKind.DelegateInvoke)
                return true;

            if (method.MethodKind != MethodKind.Ordinary)
                return false;

            if (receiverType != null && (receiverType.IsValueType || (receiverType.TypeKind == TypeKind.Class && receiverType.IsSealed)))
                return false;

            return method.ContainingType.TypeKind switch
            {
                TypeKind.Interface or TypeKind.TypeParameter => true,
                TypeKind.Class => !method.ContainingType.IsSealed && !method.IsSealed && (method.IsVirtual || method.IsAbstract || method.IsOverride),
                _ => false,
            };
        }

        static bool IsInterceptableAccessor(IPropertySymbol property, IMethodSymbol accessor, ITypeSymbol? receiverType)
        {
            if (receiverType != null && (receiverType.IsValueType || (receiverType.TypeKind == TypeKind.Class && receiverType.IsSealed)))
                return false;

            return property.ContainingType.TypeKind switch
            {
                TypeKind.Interface or TypeKind.TypeParameter => true,
                TypeKind.Class => !property.ContainingType.IsSealed && !accessor.IsSealed && (accessor.IsVirtual || accessor.IsAbstract || accessor.IsOverride),
                _ => false,
            };
        }

        static bool IsInQueueCapturePath(IOperation operation, IOperation instance)
        {
            if (IsFromMockObject(instance))
                return true;

            var child = operation;
            for (var parent = operation.Parent; parent != null; child = parent, parent = parent.Parent)
            {
                switch (parent)
                {
                    case IBlockOperation block:
                        if (PrecedingUsingCreatesSetupScope(block.Operations, child))
                            return true;
                        break;
                    case ISwitchCaseOperation switchCase:
                        if (PrecedingUsingCreatesSetupScope(switchCase.Body, child))
                            return true;
                        break;
                    case IUsingOperation usingOp:
                        if (child == usingOp.Body && IsSetupScopeResource(usingOp.Resources))
                            return true;
                        break;
                    case IAnonymousFunctionOperation lambda:
                        return IsQueueCaptureLambda(lambda);
                    case ILocalFunctionOperation:
                        return false;
                    case IInvocationOperation invocation:
                        if (IsSetupRefDelegateArgument(invocation, child))
                            return true;
                        break;
                }
            }

            return false;
        }

        static bool IsFromMockObject(IOperation? instance)
        {
            while (instance != null)
            {
                switch (instance)
                {
                    case IParenthesizedOperation paren:
                        instance = paren.Operand;
                        break;
                    case IConversionOperation conv:
                        instance = conv.Operand;
                        break;
                    case IPropertyReferenceOperation prop:
                        if (prop.Property.Name == "Object" && MockSyntax.GetMockedType(prop.Instance?.Type) != null)
                            return true;
                        instance = prop.Instance;
                        break;
                    case IInvocationOperation inv:
                        instance = inv.Instance;
                        break;
                    default:
                        return false;
                }
            }

            return false;
        }

        static bool PrecedingUsingCreatesSetupScope(ImmutableArray<IOperation> statements, IOperation currentStatement)
        {
            for (var i = 0; i < statements.Length; i++)
            {
                var statement = statements[i];
                if (statement == currentStatement)
                    return false;

                if (statement is IUsingDeclarationOperation usingDecl && IsSetupScopeResource(usingDecl.DeclarationGroup))
                    return true;
            }

            return false;
        }

        static bool IsSetupScopeResource(IOperation? resource)
        {
            if (resource is null)
                return false;

            if (resource is IVariableDeclarationGroupOperation group)
            {
                for (var i = 0; i < group.Declarations.Length; i++)
                {
                    var decl = group.Declarations[i];
                    if (decl.Initializer != null && IsSetupScopeExpression(decl.Initializer.Value))
                        return true;

                    for (var j = 0; j < decl.Declarators.Length; j++)
                    {
                        if (decl.Declarators[j].Initializer is { } init && IsSetupScopeExpression(init.Value))
                            return true;
                    }
                }

                return false;
            }

            return IsSetupScopeExpression(resource);
        }

        static bool IsSetupScopeExpression(IOperation expression)
        {
            var unwrapped = UnwrapTransparent(expression);
            if (unwrapped.Type is INamedTypeSymbol
                {
                    Name: "SetupScope",
                    Arity: 0,
                    ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true }
                })
                return true;

            return unwrapped is IInvocationOperation
            {
                TargetMethod:
                {
                    Name: "Setup",
                    Parameters.IsEmpty: true,
                    ContainingType:
                    {
                        Name: "Syntax",
                        Arity: 0,
                        ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true }
                    }
                }
            };
        }

        static bool IsQueueCaptureLambda(IAnonymousFunctionOperation lambda)
        {
            var current = lambda.Parent;
            while (current is IDelegateCreationOperation or IConversionOperation or IParenthesizedOperation)
                current = current.Parent;

            if (current is not IArgumentOperation { Parameter.Ordinal: 0, Parent: IInvocationOperation invocation })
                return false;

            return IsQueueCaptureMethod(invocation.TargetMethod);
        }

        static bool IsSetupRefDelegateArgument(IInvocationOperation invocation, IOperation child)
            => child is IArgumentOperation { Parameter.Ordinal: 0 } &&
               invocation.TargetMethod is
               {
                   Name: "SetupRef",
                   ContainingType:
                   {
                       Name: "Syntax",
                       Arity: 0,
                       ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true }
                   }
               };

        static bool IsQueueCaptureMethod(IMethodSymbol method)
        {
            if (method.ContainingType is not { Arity: 0 } type)
                return false;

            if (type.ContainingNamespace is { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true })
            {
                return (type.Name == "Syntax" && method.Name is "Setup" or "SetupRef") ||
                       (type.Name == "Verify" && method.Name is "Called" or "NotCalled" or "Calls");
            }

            return type.Name == "MockRuntime" &&
                   method.Name == "InvocationsFor" &&
                   type.ContainingNamespace is
                   {
                       Name: "Sdk",
                       ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true }
                   };
        }

        static IOperation UnwrapTransparent(IOperation operation)
        {
            while (true)
            {
                switch (operation)
                {
                    case IConversionOperation conv:
                        operation = conv.Operand;
                        break;
                    case IParenthesizedOperation paren:
                        operation = paren.Operand;
                        break;
                    default:
                        return operation;
                }
            }
        }

        readonly struct ArgumentSlot
        {
            public ArgumentSlot(
                IParameterSymbol? parameter,
                IOperation value,
                ArgumentKind kind,
                bool isDirectMatcher,
                ImmutableArray<ITypeSymbol> matcherTypes)
            {
                Parameter = parameter;
                Value = value;
                Kind = kind;
                IsDirectMatcher = isDirectMatcher;
                MatcherTypes = matcherTypes;
            }

            public IParameterSymbol? Parameter { get; }
            public IOperation Value { get; }
            public ArgumentKind Kind { get; }
            public bool IsDirectMatcher { get; }
            public ImmutableArray<ITypeSymbol> MatcherTypes { get; }
        }
    }
}
