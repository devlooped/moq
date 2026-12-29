using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Moq.CodeFixes
{
    /// <summary>
    /// Reports setups like <c>Setup(() =&gt; mock.Object.Add(1, 2))</c> that can use
    /// the generated typed setup instead, like <c>mock.Add(1, 2)</c>, translating safe
    /// queue-based matchers to <c>Arg&lt;T&gt;</c> or inline predicates when the whole
    /// chain rebinds cleanly.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class SimplifySetupAnalyzer : DiagnosticAnalyzer
    {
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
            => ImmutableArray.Create(MockDiagnostics.SimplifySetup);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (start.Compilation.GetTypeByMetadataName("Moq.Syntax") is null)
                    return;

                start.RegisterSyntaxNodeAction(Analyze, SyntaxKind.InvocationExpression);
            });
        }

        static void Analyze(SyntaxNodeAnalysisContext context)
        {
            var setup = (InvocationExpressionSyntax)context.Node;
            if (TryGetReplacement(setup, context.SemanticModel, context.CancellationToken) is { } replacement)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    MockDiagnostics.SimplifySetup,
                    setup.GetLocation(),
                    replacement.ToString()));
            }
        }

        /// <summary>
        /// Gets the typed setup that replaces the given static <c>Setup(() =&gt; ...)</c> invocation,
        /// if the member is invoked directly on the mocked object, any queue-based matchers can be
        /// safely translated, and the whole fluent chain rebinds to the matching generated typed setup.
        /// </summary>
        internal static ExpressionSyntax? TryGetReplacement(InvocationExpressionSyntax setup, SemanticModel semantic, CancellationToken cancellation)
        {
            if (setup.Expression is not IdentifierNameSyntax { Identifier.ValueText: "Setup" } ||
                setup.ArgumentList.Arguments.Count != 1 ||
                setup.ArgumentList.Arguments[0].Expression is not ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 0, ExpressionBody: { } body } ||
                semantic.GetSymbolInfo(setup, cancellation).Symbol is not IMethodSymbol { ContainingType: { Name: "Syntax", ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true } } })
                return null;

            // Changing the setup type is only safe when its value isn't consumed other than by fluent verbs.
            var chain = MockSyntax.GetFluentChain(setup);
            if (chain.Parent is not ExpressionStatementSyntax)
                return null;

            // Handlers for typed setups receive the member arguments rather than the argument collection.
            if (chain.DescendantNodes().OfType<LambdaExpressionSyntax>().Any(lambda => !setup.Span.Contains(lambda.Span) && lambda switch
            {
                SimpleLambdaExpressionSyntax => true,
                ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ParameterList.Parameters.Count > 0,
                _ => false,
            }))
                return null;

            var originalSymbol = semantic.GetSymbolInfo(body, cancellation).Symbol;
            if (originalSymbol is null)
                return null;

            foreach (var candidate in GetCandidates(body, originalSymbol, semantic, cancellation))
            {
                // Property and indexer handles on their own aren't valid statements.
                if (chain == setup && candidate is not InvocationExpressionSyntax)
                    continue;

                var candidateInfo = semantic.GetSpeculativeSymbolInfo(setup.SpanStart, candidate, SpeculativeBindingOption.BindAsExpression);
                if (candidateInfo.CandidateReason != CandidateReason.None ||
                    candidateInfo.Symbol is not { } reboundSymbol ||
                    !MockSyntax.IsTypedSetupCall(reboundSymbol) ||
                    !MatchesOriginalMember(reboundSymbol, originalSymbol))
                    continue;

                if (HasNullBoundToPredicate(candidate, reboundSymbol, semantic, setup.SpanStart))
                    continue;

                if (chain != setup)
                {
                    var chainInfo = semantic.GetSpeculativeSymbolInfo(chain.SpanStart, chain.ReplaceNode(setup, candidate), SpeculativeBindingOption.BindAsExpression);
                    if (chainInfo.CandidateReason != CandidateReason.None || chainInfo.Symbol == null)
                        continue;
                }

                return candidate.WithTriviaFrom(setup);
            }

            return null;
        }

        // A recursive rewrite is safe only if every intermediate member binds to
        // a generated setup for the same contract, including its overload.
        static bool TryGetReceiver(ExpressionSyntax expression, SemanticModel semantic,
            CancellationToken cancellation, out ExpressionSyntax receiver)
        {
            if (MockSyntax.IsMockObject(expression, semantic, cancellation, out receiver))
                return true;

            if (semantic.GetSymbolInfo(expression, cancellation).Symbol is not { } original ||
                semantic.GetTypeInfo(expression, cancellation).Type is not { } result)
                return false;

            foreach (var candidate in GetCandidates(expression, original, semantic, cancellation))
            {
                var info = semantic.GetSpeculativeSymbolInfo(expression.SpanStart, candidate, SpeculativeBindingOption.BindAsExpression);
                if (info.Symbol is not { } rebound || !MockSyntax.IsTypedSetupCall(rebound) ||
                    !MatchesOriginalMember(rebound, original) ||
                    HasNullBoundToPredicate(candidate, rebound, semantic, expression.SpanStart))
                    continue;

                var handle = semantic.GetSpeculativeTypeInfo(expression.SpanStart, candidate, SpeculativeBindingOption.BindAsExpression).Type;
                if (SymbolEqualityComparer.Default.Equals(MockSyntax.GetMockedType(handle), result))
                {
                    receiver = candidate;
                    return true;
                }
            }

            return false;
        }

        static IEnumerable<ExpressionSyntax> GetCandidates(
            ExpressionSyntax body,
            ISymbol originalSymbol,
            SemanticModel semantic,
            CancellationToken cancellation)
        {
            switch (body)
            {
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } invocation
                    when originalSymbol is IMethodSymbol &&
                         TryGetReceiver(access.Expression, semantic, cancellation, out var mock):
                    {
                        if (!TryTranslateArguments(invocation, invocation.ArgumentList.Arguments, allowInlinePredicate: true, semantic, cancellation, out var inlineArgs, out var explicitArgs))
                            yield break;

                        if (inlineArgs != null)
                        {
                            yield return invocation
                                .WithExpression(access.WithExpression(mock))
                                .WithArgumentList(invocation.ArgumentList.WithArguments(inlineArgs.Value));
                        }

                        if (explicitArgs != null)
                        {
                            yield return invocation
                                .WithExpression(access.WithExpression(mock))
                                .WithArgumentList(invocation.ArgumentList.WithArguments(explicitArgs.Value));
                        }

                        break;
                    }
                case MemberAccessExpressionSyntax access
                    when originalSymbol is IPropertySymbol { IsIndexer: false } &&
                         TryGetReceiver(access.Expression, semantic, cancellation, out var mock):
                    yield return access.WithExpression(mock);
                    break;
                case ElementAccessExpressionSyntax element
                    when originalSymbol is IPropertySymbol { IsIndexer: true } &&
                         TryGetReceiver(element.Expression, semantic, cancellation, out var mock):
                    {
                        if (!TryTranslateArguments(element, element.ArgumentList.Arguments, allowInlinePredicate: false, semantic, cancellation, out _, out var explicitArgs) ||
                            explicitArgs == null)
                            yield break;

                        // Indexers are generated as extension indexers or Item methods, depending on the language version.
                        yield return element
                            .WithExpression(mock)
                            .WithArgumentList(element.ArgumentList.WithArguments(explicitArgs.Value));
                        yield return InvocationExpression(
                            MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, mock, IdentifierName("Item")),
                            ArgumentList(explicitArgs.Value));
                        break;
                    }
            }
        }

        static bool TryTranslateArguments(
            ExpressionSyntax callSyntax,
            SeparatedSyntaxList<ArgumentSyntax> arguments,
            bool allowInlinePredicate,
            SemanticModel semantic,
            CancellationToken cancellation,
            out SeparatedSyntaxList<ArgumentSyntax>? inlineList,
            out SeparatedSyntaxList<ArgumentSyntax>? explicitList)
        {
            inlineList = null;
            explicitList = null;

            var operation = semantic.GetOperation(callSyntax, cancellation);
            var opArgs = operation switch
            {
                IInvocationOperation inv => inv.Arguments,
                IPropertyReferenceOperation prop => prop.Arguments,
                _ => default,
            };

            if (opArgs.IsDefault)
                return false;

            // Map each ArgumentSyntax to its target parameter and argument kind.
            var paramBySyntax = new Dictionary<SyntaxNode, (IParameterSymbol Parameter, ArgumentKind Kind)>(arguments.Count);
            for (var i = 0; i < opArgs.Length; i++)
            {
                var argOp = opArgs[i];
                if (argOp.Parameter == null || argOp.ArgumentKind == ArgumentKind.DefaultValue)
                    continue;

                if (argOp.ArgumentKind == ArgumentKind.ParamArray &&
                    argOp.Value is IArrayCreationOperation { IsImplicit: true, Initializer: { } init })
                {
                    foreach (var elem in init.ElementValues)
                    {
                        if (elem.Syntax.Parent is ArgumentSyntax argNode)
                            paramBySyntax[argNode] = (argOp.Parameter, ArgumentKind.ParamArray);
                    }
                }
                else
                {
                    paramBySyntax[argOp.Syntax] = (argOp.Parameter, argOp.ArgumentKind);
                }
            }

            var translatedNodes = new HashSet<SyntaxNode>();
            var inlineArgs = new ArgumentSyntax[arguments.Count];
            var explicitArgs = new ArgumentSyntax[arguments.Count];
            var anyInlineDiffers = false;

            for (var i = 0; i < arguments.Count; i++)
            {
                var arg = arguments[i];
                if (!paramBySyntax.TryGetValue(arg, out var binding))
                    return false;

                var param = binding.Parameter;
                var expr = UnwrapParensAndSuppress(arg.Expression);

                // Bare `default` in a typed setup means the declared default for optional parameters, not default(T).
                if (param.HasExplicitDefaultValue &&
                    HasNonDefaultExplicitValue(param) &&
                    expr is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.DefaultLiteralExpression })
                    return false;

                if (expr is InvocationExpressionSyntax matcherCall &&
                    semantic.GetSymbolInfo(matcherCall, cancellation).Symbol is IMethodSymbol matcherMethod &&
                    MockSyntax.IsQueueMatcher(matcherMethod))
                {
                    // Queue matchers cannot be translated safely for ref/out/in or expanded params slots.
                    if (param.RefKind != RefKind.None || binding.Kind == ArgumentKind.ParamArray)
                        return false;

                    if (matcherMethod.TypeArguments.Length != 1 ||
                        !SymbolEqualityComparer.Default.Equals(matcherMethod.TypeArguments[0], param.Type))
                        return false;

                    var argTypeSyntax = GetArgTypeSyntax(matcherCall, param.Type);
                    if (matcherMethod.Name == "Any" && matcherCall.ArgumentList.Arguments.Count == 0)
                    {
                        var replaced = MemberAccessExpression(
                            SyntaxKind.SimpleMemberAccessExpression,
                            argTypeSyntax,
                            IdentifierName("Any")).WithTriviaFrom(arg.Expression);
                        inlineArgs[i] = arg.WithExpression(replaced);
                        explicitArgs[i] = inlineArgs[i];
                        translatedNodes.Add(matcherCall);
                    }
                    else if (matcherMethod.Name == "Not" && matcherCall.ArgumentList.Arguments.Count == 1)
                    {
                        var valueArg = matcherCall.ArgumentList.Arguments[0];
                        if (ContainsQueueMatcher(valueArg.Expression, semantic, cancellation))
                            return false;

                        var replaced = InvocationExpression(
                            MemberAccessExpression(
                                SyntaxKind.SimpleMemberAccessExpression,
                                argTypeSyntax,
                                IdentifierName("Not")),
                            ArgumentList(SingletonSeparatedList(Argument(valueArg.Expression.WithoutTrivia()))))
                            .WithTriviaFrom(arg.Expression);
                        inlineArgs[i] = arg.WithExpression(replaced);
                        explicitArgs[i] = inlineArgs[i];
                        translatedNodes.Add(matcherCall);
                    }
                    else if (matcherMethod.Name is "Any" or "AnyWithType" && matcherCall.ArgumentList.Arguments.Count == 1)
                    {
                        var condExpr = matcherCall.ArgumentList.Arguments[0].Expression;
                        var unwrappedCond = UnwrapParensAndSuppress(condExpr);
                        if (unwrappedCond is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression } ||
                            ContainsQueueMatcher(condExpr, semantic, cancellation))
                            return false;

                        var explicitExpr = InvocationExpression(
                            MemberAccessExpression(
                                SyntaxKind.SimpleMemberAccessExpression,
                                argTypeSyntax,
                                IdentifierName(matcherMethod.Name == "AnyWithType" ? "IsWithType" : "Is")),
                            ArgumentList(SingletonSeparatedList(Argument(condExpr.WithoutTrivia()))))
                            .WithTriviaFrom(arg.Expression);
                        explicitArgs[i] = arg.WithExpression(explicitExpr);

                        if (matcherMethod.Name == "Any" && allowInlinePredicate && unwrappedCond is LambdaExpressionSyntax)
                        {
                            inlineArgs[i] = arg.WithExpression(condExpr.WithTriviaFrom(arg.Expression));
                            anyInlineDiffers = true;
                        }
                        else
                        {
                            inlineArgs[i] = explicitArgs[i];
                        }

                        translatedNodes.Add(matcherCall);
                    }
                    else
                    {
                        return false;
                    }
                }
                else
                {
                    inlineArgs[i] = arg;
                    explicitArgs[i] = arg;
                }
            }

            // Ensure no other queue-producing matcher lurks anywhere inside the call arguments.
            for (var i = 0; i < arguments.Count; i++)
            {
                foreach (var nested in arguments[i].Expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                {
                    if (translatedNodes.Contains(nested))
                        continue;

                    if (semantic.GetSymbolInfo(nested, cancellation).Symbol is IMethodSymbol nestedMethod &&
                        MockSyntax.IsQueueMatcher(nestedMethod))
                        return false;
                }
            }

            if (anyInlineDiffers)
                inlineList = RebuildList(arguments, inlineArgs);

            explicitList = RebuildList(arguments, explicitArgs);
            return true;
        }

        static SeparatedSyntaxList<ArgumentSyntax> RebuildList(
            SeparatedSyntaxList<ArgumentSyntax> original,
            ArgumentSyntax[] updated)
        {
            var nodesAndTokens = new List<SyntaxNodeOrToken>(original.Count * 2);
            for (var i = 0; i < updated.Length; i++)
            {
                if (i > 0)
                    nodesAndTokens.Add(original.GetSeparator(i - 1));
                nodesAndTokens.Add(updated[i]);
            }

            return SeparatedList<ArgumentSyntax>(nodesAndTokens);
        }

        static GenericNameSyntax GetArgTypeSyntax(InvocationExpressionSyntax matcherCall, ITypeSymbol fallbackType)
        {
            TypeSyntax? typeArg = matcherCall.Expression switch
            {
                GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } generic => generic.TypeArgumentList.Arguments[0].WithoutTrivia(),
                MemberAccessExpressionSyntax { Name: GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } generic } => generic.TypeArgumentList.Arguments[0].WithoutTrivia(),
                _ => null,
            };

            typeArg ??= ParseTypeName(fallbackType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));

            return GenericName(
                Identifier("Arg"),
                TypeArgumentList(SingletonSeparatedList(typeArg)));
        }

        static bool ContainsQueueMatcher(ExpressionSyntax expression, SemanticModel semantic, CancellationToken cancellation)
        {
            foreach (var inv in expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                if (semantic.GetSymbolInfo(inv, cancellation).Symbol is IMethodSymbol method &&
                    MockSyntax.IsQueueMatcher(method))
                    return true;
            }

            return false;
        }

        static bool MatchesOriginalMember(ISymbol rebound, ISymbol original)
        {
            switch (original)
            {
                case IPropertySymbol { IsIndexer: false } origProp:
                    return rebound is IPropertySymbol { IsIndexer: false } reboundProp &&
                           reboundProp.Name == origProp.Name;

                case IPropertySymbol { IsIndexer: true } origIndexer:
                    var reboundIndexerParams = rebound switch
                    {
                        IPropertySymbol { IsIndexer: true } rp => rp.Parameters,
                        IMethodSymbol rm => rm.Parameters,
                        _ => default,
                    };
                    return !reboundIndexerParams.IsDefault &&
                           ParametersMatch(reboundIndexerParams, origIndexer.Parameters);

                case IMethodSymbol origMethod:
                    return rebound is IMethodSymbol reboundMethod &&
                           reboundMethod.Name == origMethod.Name &&
                           reboundMethod.TypeParameters.Length == origMethod.TypeParameters.Length &&
                           ParametersMatch(reboundMethod.Parameters, origMethod.Parameters);

                default:
                    return false;
            }
        }

        static bool ParametersMatch(ImmutableArray<IParameterSymbol> generated, ImmutableArray<IParameterSymbol> original)
        {
            if (generated.Length != original.Length &&
                !(generated.Length == original.Length + 2 &&
                  generated[original.Length].GetAttributes().Any(a => a.AttributeClass?.Name == "CallerFilePathAttribute") &&
                  generated[original.Length + 1].GetAttributes().Any(a => a.AttributeClass?.Name == "CallerLineNumberAttribute")))
                return false;

            for (var i = 0; i < original.Length; i++)
            {
                var g = generated[i];
                var o = original[i];
                if (g.RefKind != o.RefKind)
                    return false;

                if (g.IsParams &&
                    g.Type is IArrayTypeSymbol { ElementType: INamedTypeSymbol argElem } &&
                    MockSyntax.IsArgType(argElem))
                {
                    if (o.Type is not IArrayTypeSymbol origArray ||
                        !SymbolEqualityComparer.Default.Equals(argElem.TypeArguments[0], origArray.ElementType))
                        return false;
                    continue;
                }

                var unwrapped = UnwrapGeneratedParameterType(g);
                if (!SymbolEqualityComparer.Default.Equals(unwrapped, o.Type))
                    return false;
            }

            return true;
        }

        static ITypeSymbol? UnwrapGeneratedParameterType(IParameterSymbol parameter)
        {
            if (parameter.RefKind == RefKind.Out)
                return parameter.Type;

            if (parameter.Type is INamedTypeSymbol named &&
                (MockSyntax.IsArgType(named) || MockSyntax.IsPredicateType(named)))
                return named.TypeArguments[0];

            return null;
        }

        static bool HasNullBoundToPredicate(ExpressionSyntax candidate, ISymbol reboundSymbol, SemanticModel semantic, int position)
        {
            if (reboundSymbol is not IMethodSymbol method || candidate is not InvocationExpressionSyntax invocation)
                return false;

            var hasPredicateParam = false;
            for (var i = 0; i < method.Parameters.Length; i++)
            {
                if (MockSyntax.IsPredicateType(method.Parameters[i].Type))
                {
                    hasPredicateParam = true;
                    break;
                }
            }

            if (!hasPredicateParam)
                return false;

            var args = invocation.ArgumentList.Arguments;
            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                IParameterSymbol? param = null;
                if (arg.NameColon is { Name.Identifier.ValueText: var paramName })
                {
                    param = method.Parameters.FirstOrDefault(p => p.Name == paramName);
                }
                else if (i < method.Parameters.Length)
                {
                    param = method.Parameters[i];
                }

                if (param != null && MockSyntax.IsPredicateType(param.Type))
                {
                    var expr = UnwrapParensAndSuppress(arg.Expression);
                    if (expr is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression })
                        return true;
                }
            }

            return false;
        }

        static bool HasNonDefaultExplicitValue(IParameterSymbol parameter)
        {
            var value = parameter.ExplicitDefaultValue;
            if (value == null)
                return false;

            if (parameter.Type.IsValueType)
            {
                return value switch
                {
                    bool b => b,
                    byte b => b != 0,
                    sbyte sb => sb != 0,
                    short s => s != 0,
                    ushort us => us != 0,
                    int i => i != 0,
                    uint ui => ui != 0,
                    long l => l != 0,
                    ulong ul => ul != 0,
                    char c => c != '\0',
                    float f => f != 0f,
                    double d => d != 0d,
                    decimal m => m != 0m,
                    _ => true,
                };
            }

            return true;
        }

        static ExpressionSyntax UnwrapParensAndSuppress(ExpressionSyntax expression)
        {
            while (true)
            {
                if (expression is ParenthesizedExpressionSyntax paren)
                    expression = paren.Expression;
                else if (expression is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } bang)
                    expression = bang.Operand;
                else
                    return expression;
            }
        }
    }
}
