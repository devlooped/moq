using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Moq.CodeFixes;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LegacyApiAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [MockDiagnostics.LegacyApi];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (start.Compilation.GetTypeByMetadataName("Moq.It") != null)
                start.RegisterSyntaxNodeAction(Analyze, SyntaxKind.IdentifierName, SyntaxKind.GenericName,
                    SyntaxKind.ObjectCreationExpression, SyntaxKind.ImplicitObjectCreationExpression);
        });
    }

    static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var node = context.Node;
        var model = context.SemanticModel;
        var token = context.CancellationToken;
        if (node is BaseObjectCreationExpressionSyntax creation)
        {
            if (creation.ArgumentList?.Arguments.Count > 0 &&
                model.GetSymbolInfo(creation, token).Symbol is IMethodSymbol ctor &&
                (Marked(ctor) || IsV4(ctor) && ctor.ContainingType.Name == "Mock" &&
                    ctor.Parameters.FirstOrDefault()?.Type.Name == "Expression"))
                Report(creation.NewKeyword);
            return;
        }

        var name = (SimpleNameSyntax)node;
        // Report the member of a qualified expression once, not its type qualifier too.
        if (name.Parent is MemberAccessExpressionSyntax access && access.Expression == name ||
            name.Parent is QualifiedNameSyntax qualified && qualified.Left == name)
            return;

        if (name.Identifier.ValueText is "It" or "ItExpr" or "Times" or "Range" or "Match" or "Capture" or "Ref" &&
            name.Parent is MemberAccessExpressionSyntax { Parent: MemberAccessExpressionSyntax })
            return;

        if (IsLegacy(name, model, token))
            Report(name.Identifier);

        void Report(SyntaxToken identifier) => context.ReportDiagnostic(
            Diagnostic.Create(MockDiagnostics.LegacyApi, identifier.GetLocation(), identifier.ValueText,
                identifier.ValueText == "SetupSequence"
                    ? ". If no safe fix is available, migrate the whole sequence with Then() and check the member's default after the last step"
                    : ""));
    }

    internal static bool IsLegacy(SimpleNameSyntax name, SemanticModel model, CancellationToken token)
    {
        var id = name.Identifier.ValueText;
        // While Moq 4 is still referenced, Roslyn offers the Verify method
        // group even for a typed verification receiver or a stored path.
        // Only Verify(...) itself should reach the legacy overload checks.
        if (id == "Verify")
        {
            var callee = name.Parent is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax
                ? name.Parent : name;
            if (callee.Parent is not InvocationExpressionSyntax call || call.Expression != callee)
                return false;
        }
        if (id is not ("Setup" or "SetupGet" or "SetupSet" or "SetupSequence" or "SetupAdd" or "SetupRemove"
            or "SetupProperty" or "SetupAllProperties" or "When" or "InSequence" or "ReturnsAsync" or "ThrowsAsync"
            or "Verify" or "VerifyGet" or "VerifySet" or "VerifyAdd" or "VerifyRemove" or "Raise" or "RaiseAsync"
            or "SetReturnsDefault" or "Invocations" or "Protected" or "Of" or "OneOf" or "As"
            or "IsAny" or "Is" or "IsNull" or "IsNotNull" or "IsIn" or "IsNotIn" or "IsInRange" or "IsRegex"
            or "IsAnyType" or "IsValueType" or "IsSubtype" or "Create" or "With" or "In" or "CaptureMatch"
            or "MockSequence" or "Cyclic" or "Times" or "DefaultValue" or "Range" or "IProtectedMock"
            or "Inclusive" or "Exclusive" or "Empty" or "Mock" or "Custom" or "It" or "ItExpr" or "Match" or "Capture"
            or "Once" or "Never" or "AtLeast" or "AtMost" or "AtLeastOnce" or "AtMostOnce" or "Between" or "Exactly"
            or "Pass" or "Returns" or "Throws" or "LegacySequence" or "Ref"))
            return false;

        var info = model.GetSymbolInfo(name, token);
        // Mock<T> and IMock<T> expose a Verification<T> property named Verify.
        // Adding a method would hide that property on live chains. Diagnose any
        // attempt to invoke Verify(...) on Mock<T>/IMock<T> as MOQ100.
        if (id == "Verify" && name.Parent is MemberAccessExpressionSyntax
            { Parent: InvocationExpressionSyntax invocation } member && invocation.Expression == member &&
            info.Symbol is not IMethodSymbol &&
            IsMock(model.GetTypeInfo(member.Expression, token).Type))
            return true;

        // mock.Sdk.Invocations is the Moq 5 replacement. It has legacy candidates
        // when the mock does not bind.
        if (id == "Invocations" && name.Parent is MemberAccessExpressionSyntax
            { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Sdk" } })
            return false;

        // With a missing contract, Roslyn can still select the predicate overload
        // for an already migrated m => m.Id.Get().Returns(value). A real boolean
        // method named Returns on the contract still binds and must migrate.
        if (id == "Of" && name.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax factory } &&
            factory.ArgumentList.Arguments.FirstOrDefault()?.Expression is LambdaExpressionSyntax
            {
                Body: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax, Name.Identifier.ValueText: "Returns" },
                    ArgumentList.Arguments.Count: 1
                } returns
            } && model.GetSymbolInfo(returns, token).Symbol == null)
            return false;

        // Files without `using Moq;` still bound to Mock<T> instance methods in Moq 4,
        // but in Moq 5 the legacy compatibility members are extension methods in namespace Moq.
        if (info.Symbol == null && info.CandidateSymbols.IsEmpty &&
            name.Parent is MemberAccessExpressionSyntax missingMember &&
            missingMember.Name == name &&
            id is "Setup" or "SetupGet" or "SetupSet" or "SetupSequence" or "SetupAdd" or "SetupRemove"
                or "SetupProperty" or "SetupAllProperties" or "InSequence" or "When" or "Raise" or "RaiseAsync"
                or "VerifyGet" or "VerifySet" or "VerifyAdd" or "VerifyRemove" or "Invocations" or "SetReturnsDefault" &&
            IsMock(model.GetTypeInfo(missingMember.Expression, token).Type))
            return true;

        // Mock<T>.As<TInterface>() is a live Moq 5 API when the mocked contract
        // already implements TInterface (or when TInterface was requested at creation).
        if (id == "As" && name is GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } asGeneric &&
            name.Parent is MemberAccessExpressionSyntax asMember &&
            model.GetTypeInfo(asGeneric.TypeArgumentList.Arguments[0], token).Type is INamedTypeSymbol targetInterface)
        {
            if (asMember.Expression is ObjectCreationExpressionSyntax directCreation &&
                CreationIncludesInterface(directCreation, targetInterface, model, token))
                return false;

            if (InitializedWithInterface(asMember.Expression, targetInterface, model, token))
                return false;

            if (model.GetTypeInfo(asMember.Expression, token).Type is INamedTypeSymbol
                { Name: "Mock" or "IMock", Arity: >= 1, ContainingNamespace.Name: "Moq" } mockType)
            {
                if (ImplementsInterface(mockType, targetInterface))
                    return false;
                // Even after bumping to Moq 5, flag As<TInterface>() when the receiver is
                // directly created or locally initialized with new Mock<T>(...) omitting TInterface so the fixer can hoist it.
                if (targetInterface.TypeKind == TypeKind.Interface &&
                    (asMember.Expression is ObjectCreationExpressionSyntax || HasLocalMockCreation(asMember.Expression, model, token)))
                    return true;
            }
        }

        if (info.Symbol != null)
            return Legacy(info.Symbol);

        // A method group (Times.Once) or a partially bound outer call can still
        // identify the obsolete overloads. Never flag an unresolved live overload.
        return !info.CandidateSymbols.IsEmpty && info.CandidateSymbols.All(Legacy);

        bool Legacy(ISymbol symbol)
        {
            if (symbol is IMethodSymbol { ReducedFrom: { } original })
                symbol = original;

            if (Marked(symbol) || Marked(symbol.ContainingType))
                return true;

            if (!IsV4(symbol))
                return false;

            var owner = symbol.ContainingType?.Name;
            return symbol is INamedTypeSymbol && id is "It" or "ItExpr" or "Times" or "MockSequence" or "Range" or "DefaultValue" or "IProtectedMock" or "CaptureMatch"
                || owner is "It" or "ItExpr" or "Ref" or "Times" or "Range" or "Capture" or "Match" or "DefaultValue" or "MockSequence" or "IProtectedMock"
                || id is "ReturnsAsync" or "ThrowsAsync" or "Protected" or "InSequence" or "Pass"
                || owner is "Mock" or "IMock" or "MockRepository" or "ISetupConditionResult" && id switch
                {
                    "Of" => symbol is IMethodSymbol method && method.Parameters.FirstOrDefault()?.Type.Name == "Expression",
                    "DefaultValue" or "Mock" => false,
                    _ => true
                };
        }
    }

    // Moq 5 ships Mock<T> as source, which a project does not get when another one keeps the
    // build files of the package private. Roslyn then gives its mocks a non-generic Mock if there
    // is one, or else an error type, global unless its name is qualified.
    static bool IsMock(ITypeSymbol? type) => type is INamedTypeSymbol { Name: "Mock" or "IMock" } &&
        (type.ContainingNamespace?.Name == "Moq" ||
         type.TypeKind == TypeKind.Error && type.ContainingNamespace is null or { IsGlobalNamespace: true });

    static bool ImplementsInterface(INamedTypeSymbol mockType, INamedTypeSymbol targetInterface)
        => mockType.TypeArguments.Any(t =>
            SymbolEqualityComparer.Default.Equals(t, targetInterface) ||
            t.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, targetInterface)));

    static bool InitializedWithInterface(ExpressionSyntax receiver, INamedTypeSymbol targetInterface, SemanticModel model, CancellationToken token)
    {
        var symbol = model.GetSymbolInfo(receiver, token).Symbol;
        if (symbol is not (ILocalSymbol or IFieldSymbol))
            return false;

        foreach (var syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax(token) is VariableDeclaratorSyntax { Initializer.Value: ObjectCreationExpressionSyntax creation } &&
                syntaxRef.SyntaxTree == model.SyntaxTree &&
                CreationIncludesInterface(creation, targetInterface, model, token))
                return true;
        }
        return false;
    }

    static bool CreationIncludesInterface(ObjectCreationExpressionSyntax creation, INamedTypeSymbol targetInterface, SemanticModel model, CancellationToken token)
    {
        if (model.GetTypeInfo(creation, token).Type is INamedTypeSymbol
            { Name: "Mock", Arity: >= 1, ContainingNamespace.Name: "Moq" } createdMock &&
            ImplementsInterface(createdMock, targetInterface))
            return true;

        var mockGeneric = creation.Type switch
        {
            GenericNameSyntax { Identifier.ValueText: "Mock" } g => g,
            QualifiedNameSyntax { Right: GenericNameSyntax { Identifier.ValueText: "Mock" } g } => g,
            _ => null
        };
        if (mockGeneric == null)
            return false;

        foreach (var arg in mockGeneric.TypeArgumentList.Arguments)
        {
            if (model.GetTypeInfo(arg, token).Type is INamedTypeSymbol argType &&
                (SymbolEqualityComparer.Default.Equals(argType, targetInterface) ||
                 argType.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, targetInterface))))
                return true;
        }
        return false;
    }

    static bool HasLocalMockCreation(ExpressionSyntax receiver, SemanticModel model, CancellationToken token)
    {
        var symbol = model.GetSymbolInfo(receiver, token).Symbol;
        if (symbol is not (ILocalSymbol or IFieldSymbol))
            return false;

        foreach (var syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.SyntaxTree == model.SyntaxTree &&
                syntaxRef.GetSyntax(token) is VariableDeclaratorSyntax { Initializer.Value: ObjectCreationExpressionSyntax creation } &&
                model.GetTypeInfo(creation, token).Type is INamedTypeSymbol
                { Name: "Mock", Arity: >= 1, ContainingNamespace.Name: "Moq" })
                return true;
        }
        return false;
    }

    static bool IsV4(ISymbol symbol) => symbol.ContainingAssembly?.Identity is { Name: "Moq", Version.Major: 4 };

    static bool Marked(ISymbol? symbol) => symbol != null && symbol.GetAttributes().Any(
        a => a.AttributeClass is { Name: "LegacyApiAttribute", ContainingNamespace.Name: "Moq" });
}
