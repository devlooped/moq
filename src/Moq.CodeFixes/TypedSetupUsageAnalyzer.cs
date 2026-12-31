using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Moq.CodeFixes
{
    /// <summary>
    /// Reports misuse of explicit <c>Arg&lt;T&gt;</c> and <c>Predicate&lt;T&gt;</c> typed setup calls:
    /// direct queue-producing matchers (<c>MOQ004</c>), boxed <c>Arg&lt;T&gt;</c> descriptors (<c>MOQ005</c>),
    /// null predicate arguments (<c>MOQ006</c>), discarded verifications (<c>MOQ007</c>)
    /// and live property assignments (<c>MOQ008</c>).
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class TypedSetupUsageAnalyzer : DiagnosticAnalyzer
    {
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
            MockDiagnostics.DiscardedVerification,
            MockDiagnostics.LiveSetupAssignment,
            MockDiagnostics.QueueMatcherInTypedSetup,
            MockDiagnostics.BoxedArgDescriptor,
            MockDiagnostics.NullPredicateInTypedSetup);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (start.Compilation.GetTypeByMetadataName("Moq.Arg`1") is null)
                    return;

                start.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
                start.RegisterOperationAction(AnalyzePropertyReference, OperationKind.PropertyReference);
                start.RegisterOperationAction(AnalyzeAssignment, OperationKind.SimpleAssignment);
                start.RegisterOperationAction(AnalyzeConversion, OperationKind.Conversion);
            });
        }

        static void AnalyzeAssignment(OperationAnalysisContext context)
        {
            var assignment = (ISimpleAssignmentOperation)context.Operation;
            if (assignment.Target is IPropertyReferenceOperation target &&
                target.Type is INamedTypeSymbol { Name: "PropertyValue" or "TaskPropertyValue" } &&
                MockSyntax.IsGeneratedSetup(target.Property) &&
                UnwrapParens(assignment.Value) is IPropertyReferenceOperation source &&
                MockSyntax.IsGeneratedSetup(source.Property) &&
                SymbolEqualityComparer.Default.Equals(target.Type, source.Type))
            {
                context.ReportDiagnostic(Diagnostic.Create(MockDiagnostics.LiveSetupAssignment,
                    assignment.Syntax.GetLocation(), target.Property.Name));
            }
        }

        static void AnalyzeInvocation(OperationAnalysisContext context)
        {
            var invocation = (IInvocationOperation)context.Operation;
            var method = invocation.TargetMethod;
            var verification = MockSyntax.IsVerification(method.ReturnType);
            if (verification && (invocation.Parent is IExpressionStatementOperation ||
                invocation.Parent is ISimpleAssignmentOperation { Target: IDiscardOperation }))
            {
                context.ReportDiagnostic(Diagnostic.Create(MockDiagnostics.DiscardedVerification,
                    invocation.Syntax.GetLocation(), method.Name));
            }

            if (!verification && !MockSyntax.IsTypedSetupCall(method))
                return;

            var isGenerated = MockSyntax.IsGeneratedSetup(method);
            AnalyzeArguments(context, method, invocation.Arguments, checkNullPredicate: isGenerated);
        }

        static void AnalyzePropertyReference(OperationAnalysisContext context)
        {
            var propertyRef = (IPropertyReferenceOperation)context.Operation;
            var property = propertyRef.Property;
            var verification = MockSyntax.IsVerification(property.Type);
            if (verification && propertyRef.Parent is ISimpleAssignmentOperation { Target: IDiscardOperation })
                context.ReportDiagnostic(Diagnostic.Create(MockDiagnostics.DiscardedVerification,
                    propertyRef.Syntax.GetLocation(), property.Name));

            if (!property.IsIndexer || (!verification && !MockSyntax.IsTypedSetupCall(property)))
                return;

            AnalyzeArguments(context, property, propertyRef.Arguments, checkNullPredicate: false);
        }

        static void AnalyzeArguments(
            OperationAnalysisContext context,
            ISymbol target,
            ImmutableArray<IArgumentOperation> arguments,
            bool checkNullPredicate)
        {
            var start = target is IMethodSymbol { IsExtensionMethod: true } &&
                arguments.Length > 0 &&
                arguments[0].Parameter?.Ordinal == 0
                ? 1
                : 0;

            for (var i = start; i < arguments.Length; i++)
            {
                var argument = arguments[i];
                if (argument.ArgumentKind == ArgumentKind.DefaultValue)
                    continue;

                if (checkNullPredicate &&
                    argument.Parameter != null &&
                    MockSyntax.IsPredicateType(argument.Parameter.Type) &&
                    IsNullLiteral(argument.Value))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        MockDiagnostics.NullPredicateInTypedSetup,
                        argument.Syntax.GetLocation(),
                        target.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
                    continue;
                }

                // Expanded params Arg<E>[] arguments arrive as an implicit array creation.
                if (argument.ArgumentKind == ArgumentKind.ParamArray &&
                    argument.Value is IArrayCreationOperation { IsImplicit: true, Initializer: { } initializer })
                {
                    var elements = initializer.ElementValues;
                    for (var j = 0; j < elements.Length; j++)
                        CheckQueueMatcher(context, elements[j]);
                }
                else
                {
                    CheckQueueMatcher(context, argument.Value);
                }
            }
        }

        static void CheckQueueMatcher(OperationAnalysisContext context, IOperation value)
        {
            var unwrapped = UnwrapTransparent(value);
            if (unwrapped is IInvocationOperation invocation && MockSyntax.IsQueueMatcher(invocation.TargetMethod))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    MockDiagnostics.QueueMatcherInTypedSetup,
                    invocation.Syntax.GetLocation(),
                    invocation.TargetMethod.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
            }
        }

        static void AnalyzeConversion(OperationAnalysisContext context)
        {
            var conversion = (IConversionOperation)context.Operation;
            if (!conversion.IsImplicit || conversion.Type == null)
                return;

            // Case 1: implicit Arg<U> -> Arg<V> where Arg<U> boxes into V (e.g. object, dynamic, ValueType).
            if (conversion.Type is INamedTypeSymbol targetArg && MockSyntax.IsArgType(targetArg))
            {
                var source = conversion.Operand is IConversionOperation or IParenthesizedOperation
                    ? UnwrapBoxingOrParens(conversion.Operand, context.Compilation)
                    : conversion.Operand;
                if (source.Type is INamedTypeSymbol sourceArg && MockSyntax.IsArgType(sourceArg))
                {
                    var targetInner = targetArg.TypeArguments[0];
                    if (IsBoxing(context.Compilation, sourceArg, targetInner))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            MockDiagnostics.BoxedArgDescriptor,
                            conversion.Syntax.GetLocation(),
                            sourceArg.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                            targetInner.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
                    }
                }

                return;
            }

            // Case 2: direct implicit boxing of Arg<U> into object/dynamic/ValueType in Arg<T>.Equal/Not
            // or a mock/setup call (skip if already inside an outer Arg<V> implicit conversion handled by Case 1).
            if (conversion.Parent is IConversionOperation parentConv && MockSyntax.IsArgType(parentConv.Type))
                return;

            var inner = UnwrapParens(conversion.Operand);
            if (inner.Type is not INamedTypeSymbol boxedArg ||
                !MockSyntax.IsArgType(boxedArg) ||
                !IsBoxing(context.Compilation, boxedArg, conversion.Type))
                return;

            if (IsInArgOrMockCall(conversion))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    MockDiagnostics.BoxedArgDescriptor,
                    conversion.Syntax.GetLocation(),
                    boxedArg.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                    conversion.Type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
            }
        }

        static bool IsBoxing(Compilation compilation, ITypeSymbol? source, ITypeSymbol? target)
            => source != null && target != null && compilation.ClassifyConversion(source, target).IsBoxing;

        static bool IsInArgOrMockCall(IOperation operation)
        {
            for (var current = operation.Parent; current != null; current = current.Parent)
            {
                switch (current)
                {
                    case IInvocationOperation invocation:
                        var method = invocation.TargetMethod;
                        if (MockSyntax.IsArgType(method.ContainingType) && method.Name is "Equal" or "Not")
                            return true;
                        if (IsMockObjectReceiver(invocation.Instance))
                            return true;
                        if (method.ContainingType is { Name: "Syntax" or "Verify", ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true } })
                            return true;
                        return false;
                    case IPropertyReferenceOperation propertyRef:
                        if (IsMockObjectReceiver(propertyRef.Instance))
                            return true;
                        return false;
                    case IArgumentOperation:
                    case IArrayInitializerOperation:
                    case IArrayCreationOperation:
                    case IParenthesizedOperation:
                    case IConversionOperation:
                        continue;
                    default:
                        return false;
                }
            }

            return false;
        }

        static bool IsMockObjectReceiver(IOperation? instance)
            => instance is IPropertyReferenceOperation { Property.Name: "Object" } prop &&
               MockSyntax.GetMockedType(prop.Instance?.Type) != null;

        static bool IsNullLiteral(IOperation operation)
        {
            var current = UnwrapTransparent(operation);
            return current is ILiteralOperation { ConstantValue: { HasValue: true, Value: null } };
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

        static IOperation UnwrapBoxingOrParens(IOperation operation, Compilation compilation)
        {
            while (true)
            {
                switch (operation)
                {
                    case IParenthesizedOperation paren:
                        operation = paren.Operand;
                        break;
                    case IConversionOperation conv when IsBoxing(compilation, conv.Operand.Type, conv.Type):
                        operation = conv.Operand;
                        break;
                    default:
                        return operation;
                }
            }
        }

        static IOperation UnwrapParens(IOperation operation)
        {
            while (operation is IParenthesizedOperation paren)
                operation = paren.Operand;

            return operation;
        }
    }
}
