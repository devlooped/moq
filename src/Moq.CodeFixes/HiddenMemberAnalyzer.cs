using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Moq.CodeFixes
{
    /// <summary>
    /// Reports accesses like <c>mock.As()</c> that bind to a member of the mock itself, 
    /// rather than to the typed setup of the mocked type member with the same name.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class HiddenMemberAnalyzer : DiagnosticAnalyzer
    {
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
            => ImmutableArray.Create(MockDiagnostics.HiddenMember, MockDiagnostics.HiddenRecursiveMember);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (start.Compilation.GetTypeByMetadataName("Moq.IMock`1") is null)
                    return;

                var mockedTypeCache = new ConcurrentDictionary<ITypeSymbol, ITypeSymbol?>(SymbolEqualityComparer.Default);
                var memberCache = new ConcurrentDictionary<(ITypeSymbol Type, string Name), ISymbol?>(MemberKeyComparer.Instance);

                start.RegisterOperationAction(
                    ctx => AnalyzeInvocation(ctx, mockedTypeCache, memberCache),
                    OperationKind.Invocation);

                start.RegisterOperationAction(
                    ctx => AnalyzePropertyReference(ctx, mockedTypeCache, memberCache),
                    OperationKind.PropertyReference);

                start.RegisterOperationAction(
                    ctx => AnalyzeMemberReference(ctx, mockedTypeCache, memberCache),
                    OperationKind.MethodReference,
                    OperationKind.FieldReference,
                    OperationKind.EventReference);
            });
        }

        static void AnalyzeInvocation(
            OperationAnalysisContext context,
            ConcurrentDictionary<ITypeSymbol, ITypeSymbol?> mockedTypeCache,
            ConcurrentDictionary<(ITypeSymbol Type, string Name), ISymbol?> memberCache)
        {
            var invocation = (IInvocationOperation)context.Operation;
            if (invocation.Syntax is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } ||
                !access.IsKind(SyntaxKind.SimpleMemberAccessExpression))
                return;

            var method = invocation.TargetMethod;
            if (MockSyntax.IsGeneratedSetup(method))
                return;

            ITypeSymbol? receiverType;
            if (invocation.Instance != null)
            {
                receiverType = invocation.Instance.Type;
            }
            else if (method.IsExtensionMethod && invocation.Arguments.Length > 0)
            {
                var receiverOp = UnwrapImplicitConversion(invocation.Arguments[0].Value);
                if (!ReferenceEquals(UnwrapParens(receiverOp.Syntax), UnwrapParens(access.Expression)))
                    return;

                receiverType = receiverOp.Type;
            }
            else
            {
                return;
            }

            CheckHidden(context, access, receiverType, mockedTypeCache, memberCache);
        }

        static void AnalyzePropertyReference(
            OperationAnalysisContext context,
            ConcurrentDictionary<ITypeSymbol, ITypeSymbol?> mockedTypeCache,
            ConcurrentDictionary<(ITypeSymbol Type, string Name), ISymbol?> memberCache)
        {
            var propRef = (IPropertyReferenceOperation)context.Operation;
            if (propRef.Instance == null ||
                propRef.Syntax is not MemberAccessExpressionSyntax access ||
                !access.IsKind(SyntaxKind.SimpleMemberAccessExpression))
                return;

            var property = propRef.Property;
            if (property.Name == "Object" ||
                (property.Name is "Verify" or "Result" && MockSyntax.IsVerification(property.Type)) ||
                MockSyntax.IsGeneratedSetup(property) ||
                (access.Parent is AssignmentExpressionSyntax assignment && assignment.Left == access))
                return;

            CheckHidden(context, access, propRef.Instance.Type, mockedTypeCache, memberCache);
        }

        static void AnalyzeMemberReference(
            OperationAnalysisContext context,
            ConcurrentDictionary<ITypeSymbol, ITypeSymbol?> mockedTypeCache,
            ConcurrentDictionary<(ITypeSymbol Type, string Name), ISymbol?> memberCache)
        {
            var memberRef = (IMemberReferenceOperation)context.Operation;
            if (memberRef.Instance == null ||
                memberRef.Syntax is not MemberAccessExpressionSyntax access ||
                !access.IsKind(SyntaxKind.SimpleMemberAccessExpression))
                return;

            var symbol = memberRef.Member;
            if (symbol.Name == "Object" ||
                MockSyntax.IsGeneratedSetup(symbol) ||
                (access.Parent is AssignmentExpressionSyntax assignment && assignment.Left == access))
                return;

            CheckHidden(context, access, memberRef.Instance.Type, mockedTypeCache, memberCache);
        }

        static void CheckHidden(
            OperationAnalysisContext context,
            MemberAccessExpressionSyntax access,
            ITypeSymbol? receiverType,
            ConcurrentDictionary<ITypeSymbol, ITypeSymbol?> mockedTypeCache,
            ConcurrentDictionary<(ITypeSymbol Type, string Name), ISymbol?> memberCache)
        {
            if (receiverType == null ||
                receiverType.SpecialType != SpecialType.None ||
                access.Expression is PredefinedTypeSyntax)
                return;

            var mocked = mockedTypeCache.GetOrAdd(
                receiverType,
                static t => t is INamedTypeSymbol { Arity: 1 } named && MockSyntax.IsVerification(named)
                    ? named.TypeArguments[0]
                    : MockSyntax.GetMockedType(t));

            if (mocked == null)
                return;

            var name = access.Name.Identifier.ValueText;
            var member = memberCache.GetOrAdd(
                (mocked, name),
                static key => MockSyntax.FindMember(key.Type, key.Name));

            if (member == null)
                return;

            var isRecursive = MockSyntax.IsVerification(receiverType) || receiverType.Name is "IRecursiveSetup" or "IRecursivePropertySetup";
            var memberDisplay = member.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
            context.ReportDiagnostic(isRecursive
                ? Diagnostic.Create(
                    MockDiagnostics.HiddenRecursiveMember,
                    access.Name.GetLocation(),
                    name,
                    memberDisplay,
                    member.ContainingType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))
                : Diagnostic.Create(
                    MockDiagnostics.HiddenMember,
                    access.Name.GetLocation(),
                    name,
                    memberDisplay));
        }

        static IOperation UnwrapImplicitConversion(IOperation operation)
        {
            while (operation is IConversionOperation { IsImplicit: true } conv)
                operation = conv.Operand;

            return operation;
        }

        static SyntaxNode UnwrapParens(SyntaxNode node)
        {
            while (node is ParenthesizedExpressionSyntax paren)
                node = paren.Expression;

            return node;
        }

        sealed class MemberKeyComparer : IEqualityComparer<(ITypeSymbol Type, string Name)>
        {
            public static readonly MemberKeyComparer Instance = new();

            public bool Equals((ITypeSymbol Type, string Name) x, (ITypeSymbol Type, string Name) y)
                => StringComparer.Ordinal.Equals(x.Name, y.Name) &&
                   SymbolEqualityComparer.Default.Equals(x.Type, y.Type);

            public int GetHashCode((ITypeSymbol Type, string Name) obj)
                => unchecked((SymbolEqualityComparer.Default.GetHashCode(obj.Type) * 397) ^ StringComparer.Ordinal.GetHashCode(obj.Name));
        }
    }
}
