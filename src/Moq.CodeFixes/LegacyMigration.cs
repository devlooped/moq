using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Moq.CodeFixes;

sealed partial class LegacyMigration
{
    static bool IsComment(SyntaxTrivia trivia) =>
        trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia;

    // Roslyn splits whitespace and comments between tokens at the first line break.
    // Copy both sides only when there is a comment, keeping compact output otherwise.
    static string? CommentsBefore(SyntaxToken token)
    {
        var trailing = token.GetPreviousToken().TrailingTrivia;
        var leading = token.LeadingTrivia;
        return trailing.Any(IsComment) || leading.Any(IsComment)
            ? trailing.ToFullString() + leading.ToFullString()
            : null;
    }

    static string Dot(MemberAccessExpressionSyntax access, string replacement = ".") =>
        $"{CommentsBefore(access.OperatorToken)}{replacement}{CommentsBefore(access.Name.Identifier)}";

    static string? ArgumentComments(ArgumentSyntax argument)
    {
        var before = CommentsBefore(argument.GetFirstToken());
        return argument.NameColon != null && CommentsBefore(argument.Expression.GetFirstToken()) is { } afterName
            ? before + afterName : before;
    }

    string ArgumentValue(ArgumentSyntax argument, string spacing) =>
        (ArgumentComments(argument) ?? spacing) + Visit(argument.Expression);

    // Only the immediate input of a typed setup or verification takes a descriptor.
    // A nested call inside that input still takes ordinary values.
    ArgumentSyntax VisitSlot(ArgumentSyntax argument) => argument.WithExpression(VisitSlot(argument.Expression));

    ExpressionSyntax VisitSlot(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax wrapped => wrapped.WithExpression(VisitSlot(wrapped.Expression)),
        PostfixUnaryExpressionSyntax suppressed when suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression)
            => suppressed.WithOperand(VisitSlot(suppressed.Operand)),
        InvocationExpressionSyntax call => (ExpressionSyntax)RewriteInvocation(call, matcherSlot: true)!,
        _ => (ExpressionSyntax)Visit(expression)!
    };

    string? OrdinaryArgument(InvocationExpressionSyntax call, SimpleNameSyntax name)
    {
        if (name is not GenericNameSyntax { Identifier.ValueText: "IsAny", TypeArgumentList.Arguments.Count: 1 } generic ||
            model.GetSymbolInfo(call, token).Symbol is not IMethodSymbol { ContainingType.Name: "It", Parameters.Length: 0 } ||
            call.Parent is not ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax invocation } ||
            model.GetSymbolInfo(invocation, token).Symbol is not IMethodSymbol original)
            return null;

        // A stored expression may be passed to Setup or Verify later.
        if (invocation.Ancestors().OfType<LambdaExpressionSyntax>().Any(lambda =>
            model.GetTypeInfo(lambda, token).ConvertedType is INamedTypeSymbol { Name: "Expression", Arity: 1 }))
            return null;

        // In Moq 4 IsAny<T>() evaluates to default(T) outside matcher capture.
        // A typed default can introduce constant conversions and change overloads.
        var value = SyntaxFactory.DefaultExpression(generic.TypeArgumentList.Arguments[0]);
        var candidate = invocation.ReplaceNode(call, value);
        var info = model.GetSpeculativeSymbolInfo(invocation.SpanStart, candidate, SpeculativeBindingOption.BindAsExpression);
        return SymbolEqualityComparer.Default.Equals(original, info.Symbol) ? value.ToString() : null;
    }

    string? Matcher(InvocationExpressionSyntax call, SimpleNameSyntax name)
    {
        var args = call.ArgumentList.Arguments;
        var method = model.GetSymbolInfo(call, token).Symbol as IMethodSymbol;
        var rawTypeSyntax = (name as GenericNameSyntax)?.TypeArgumentList.Arguments.FirstOrDefault();
        var type = rawTypeSyntax != null
            ? RewriteTypeText(rawTypeSyntax.ToString())
            : method != null ? FormatMigratedType(method.ReturnType) : null;
        if (method?.ContainingType.Name is "ItExpr" or "IProtectedMock" || type == null)
            return null;

        var first = args.FirstOrDefault()?.Expression;
        var arg = $"Arg<{type}>";
        var value = Fresh(call, "value");
        var slotType = GetUpcastSlotType(call);
        var targetArg = slotType != null ? $"Arg<{slotType}>" : arg;
        switch (name.Identifier.ValueText)
        {
            case "IsAny":
                if (slotType != null && model.GetTypeInfo(call, token).Type is { } actual)
                {
                    return actual.IsReferenceType
                        ? $"{targetArg}.Is({value} => {value} is null or {type})"
                        : $"{targetArg}.IsOfType<{type}>()";
                }
                return $"{arg}.Any";
            case "IsNotNull":
                if (slotType != null)
                    return $"{targetArg}.Is({value} => {value} is {type})";
                return $"{arg}.IsNotNull";
            case "Is" when args.Count == 1 && first is LambdaExpressionSyntax lambda:
                return PredicateMatcher(call.ArgumentList, lambda, type, slotType, value);
            case "Is" when args.Count == 2:
                if (slotType != null)
                    return $"{targetArg}.Is({value} => {value} is {type} {value}_t && {args[1].Expression}.Equals({value}_t, {first}))";
                return $"{arg}.Is({value} => {args[1].Expression}.Equals({value}, {first}))";
            case "Create" when first is LambdaExpressionSyntax createLambda:
                if (slotType != null)
                    return $"{targetArg}.Is({NarrowedPredicate(type, value, createLambda)})";
                return $"{arg}.From(new global::Moq.Sdk.ConditionalMatcher<{type}>({first}))";
            case "IsRegex":
                return args.Count == 1 ? $"Arg.Matches({first})"
                    : $"Arg.Matches(new global::System.Text.RegularExpressions.Regex{call.ArgumentList})";
            case "IsInRange" when args.Count == 3:
                if (args[2].Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Inclusive" })
                    return $"Arg.IsInRange({first}, {args[1].Expression})";
                if (args[2].Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Exclusive" })
                {
                    var comparer = $"global::System.Collections.Generic.Comparer<{type}>.Default";
                    return $"{arg}.Is({value} => {comparer}.Compare({value}, {first}) > 0 && {comparer}.Compare({value}, {args[1].Expression}) < 0)";
                }
                return null;
            case "IsIn":
            case "IsNotIn":
                var negate = name.Identifier.ValueText == "IsNotIn";
                if (slotType == null && method?.Parameters.FirstOrDefault()?.IsParams == true)
                    return $"{arg}.{(negate ? "NotIn" : "In")}{call.ArgumentList}";
                var comparison = args.Count == 2 ? $", {args[1].Expression}" : "";
                if (slotType != null)
                {
                    if (method?.Parameters.FirstOrDefault()?.IsParams == true)
                        return $"{targetArg}.Is({value} => {value} is {type} {value}_t && {(negate ? "!" : "")}global::System.Linq.Enumerable.Contains<{type}>(new {type}[] {{ {string.Join(", ", args.Select(a => a.Expression))} }}, {value}_t))";
                    return $"{targetArg}.Is({value} => {value} is {type} {value}_t && {(negate ? "!" : "")}global::System.Linq.Enumerable.Contains<{type}>({first}, {value}_t{comparison}))";
                }
                return $"{arg}.Is({value} => {(negate ? "!" : "")}global::System.Linq.Enumerable.Contains<{type}>({first}, {value}{comparison}))";
            default:
                return null;
        }
    }

    static readonly SymbolDisplayFormat QualifiedTypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    static string FormatMigratedType(ITypeSymbol type)
        => RewriteTypeText(type.ToDisplayString(QualifiedTypeFormat));

    static string RewriteTypeText(string text)
        => text
            .Replace("global::Moq.It.IsAnyType", "global::Moq.AnyType")
            .Replace("Moq.It.IsAnyType", "AnyType")
            .Replace("It.IsAnyType", "AnyType")
            .Replace("global::Moq.It.IsSubtype<", "global::Moq.Subtype<")
            .Replace("Moq.It.IsSubtype<", "Subtype<")
            .Replace("It.IsSubtype<", "Subtype<")
            .Replace("global::Moq.It.IsValueType", "global::Moq.AnyValueType")
            .Replace("Moq.It.IsValueType", "AnyValueType")
            .Replace("It.IsValueType", "AnyValueType");

    string? GetUpcastSlotType(InvocationExpressionSyntax call)
    {
        if (model.GetTypeInfo(call, token) is { Type: { } actual, ConvertedType: { } slot } &&
            slot.TypeKind != TypeKind.Error &&
            !SymbolEqualityComparer.Default.Equals(actual, slot) &&
            model.ClassifyConversion(call, slot) is { IsReference: true } or { IsBoxing: true })
        {
            return FormatMigratedType(slot);
        }
        return null;
    }

    static string PredicateMatcher(ArgumentListSyntax args, LambdaExpressionSyntax lambda, string type, string? slotType, string value)
    {
        var withType = lambda is ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 2 };
        var matcher = withType ? $"Arg<{type}>.IsWithType" : $"Arg<{slotType ?? type}>.Is";
        var predicate = withType || slotType == null ? lambda.ToString() : NarrowedPredicate(type, value, lambda);
        return $"{matcher}({ArgumentComments(args.Arguments[0])}{predicate}{CommentsBefore(args.CloseParenToken)})";
    }

    static string NarrowedPredicate(string actualType, string value, LambdaExpressionSyntax lambda)
    {
        var start = $"{value} => {value} is {actualType}";
        var paramName = lambda switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Parameter.Identifier.Text,
            ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } paren => paren.ParameterList.Parameters[0].Identifier.Text,
            _ => null
        };
        if (paramName != null && lambda.ExpressionBody != null)
        {
            if (lambda.ExpressionBody.IsKind(SyntaxKind.TrueLiteralExpression))
                return start;
            if (paramName == "_")
                return $"{start} && ({lambda.ExpressionBody})";
            return $"{start} {paramName} && ({lambda.ExpressionBody})";
        }
        return $"{start} {value}_t && ((global::System.Func<{actualType}, bool>)({lambda}))({value}_t)";
    }

    string? Assertion(SeparatedSyntaxList<ArgumentSyntax> args)
        => Assertion(args.Skip(1));

    string? Assertion(IEnumerable<ArgumentSyntax> arguments)
    {
        var operation = "AtLeastOnce";
        var values = new List<string>();
        ArgumentSyntax? times = null;
        ArgumentSyntax? message = null;
        foreach (var argument in arguments)
        {
            var expression = argument.Expression;
            var invocation = expression as InvocationExpressionSyntax;
            var count = invocation?.Expression ?? expression;
            var symbol = model.GetSymbolInfo(count, token).Symbol;
            if (symbol?.ContainingType?.Name == "Times" ||
                count is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Times" } })
            {
                operation = count.GetLastToken().ValueText;
                if (operation is not ("Once" or "Never" or "AtLeast" or "AtMost" or "AtMostOnce" or "AtLeastOnce" or "Exactly" or "Between"))
                    return null;

                if (invocation != null)
                    values.AddRange(invocation.ArgumentList.Arguments.Select(a => a.Expression.ToString()));

                if (operation == "Between" && values.Count == 3)
                {
                    if (values[2].EndsWith(".Exclusive", StringComparison.Ordinal))
                    {
                        values[0] = $"({values[0]}) + 1";
                        values[1] = $"({values[1]}) - 1";
                    }
                    else if (!values[2].EndsWith(".Inclusive", StringComparison.Ordinal))
                        return null;
                    values.RemoveAt(2);
                }
            }
            else if (expression is ConditionalExpressionSyntax cond &&
                TryExactTimesCount(cond.WhenTrue) is { } whenTrue &&
                TryExactTimesCount(cond.WhenFalse) is { } whenFalse)
            {
                operation = "Exactly";
                values.Add($"{cond.Condition} ? {whenTrue} : {whenFalse}");
            }
            else if (model.GetTypeInfo(expression, token).Type?.SpecialType == SpecialType.System_String ||
                argument.NameColon?.Name.Identifier.ValueText == "failMessage")
            {
                message = argument;
                continue;
            }
            else if (model.GetTypeInfo(expression, token).Type is { Name: "Times", ContainingNamespace.Name: "Moq" or "Sdk" } ||
                argument.NameColon?.Name.Identifier.ValueText == "times")
            {
                operation = "Occurs";
                values.Add(Visit(expression)!.ToString());
            }
            else if (model.GetTypeInfo(expression, token).Type is INamedTypeSymbol
            { Name: "Func", Arity: 1 } funcType &&
                funcType.TypeArguments.Length == 1 &&
                funcType.TypeArguments[0] is { Name: "Times", ContainingNamespace.Name: "Moq" or "Sdk" })
            {
                operation = "Occurs";
                values.Add($"{Visit(expression)}()");
            }
            else
                return null;

            times = argument;
        }

        var args = string.Join(", ", values);
        if (message != null)
        {
            var spacing = ArgumentComments(message) ?? (values.Count == 0 ? "" : " ");
            args += (values.Count == 0 ? "" : ",") + spacing + message.Expression;
        }
        return $"{AssertionComments(times, message)}.{operation}({args})";
    }

    static string? AssertionComments(ArgumentSyntax? times, ArgumentSyntax? message)
    {
        if (times == null)
            return null;

        var next = times.GetLastToken().GetNextToken();
        var comments = ArgumentComments(times) + CommentsBefore(next);
        // An inline comment after the comma belongs to the count. A following
        // failure message already carries it into the assertion via ArgumentComments.
        if (!next.IsKind(SyntaxKind.CommaToken) || !next.TrailingTrivia.Any(IsComment))
            return comments;

        var following = next.GetNextToken();
        if (following == message?.GetFirstToken())
            return comments;

        comments += next.TrailingTrivia.ToFullString();
        if (next.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia) &&
            following.LeadingTrivia.FirstOrDefault().IsKind(SyntaxKind.WhitespaceTrivia))
            comments += following.LeadingTrivia[0].ToFullString();
        return comments;
    }

    string? TryExactTimesCount(ExpressionSyntax expression)
    {
        var invocation = expression as InvocationExpressionSyntax;
        var count = invocation?.Expression ?? expression;
        var symbol = model.GetSymbolInfo(count, token).Symbol;
        if (symbol?.ContainingType?.Name != "Times" &&
            count is not MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Times" } })
            return null;

        return count.GetLastToken().ValueText switch
        {
            "Once" => "1",
            "Never" => "0",
            "Exactly" when invocation?.ArgumentList.Arguments.Count == 1 => invocation.ArgumentList.Arguments[0].Expression.ToString(),
            _ => null
        };
    }

    static bool IsOverridable(IMethodSymbol method) =>
        !method.IsSealed && (method.IsAbstract || method.IsVirtual || method.IsOverride);

    static ExpressionSyntax Unwrap(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax wrapped => Unwrap(wrapped.Expression),
        PostfixUnaryExpressionSyntax suppressed when suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression)
            => Unwrap(suppressed.Operand),
        _ => expression,
    };

    bool IsTaskResult(ExpressionSyntax expression) =>
        expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Result" } member &&
        model.GetSymbolInfo(member, token).Symbol is IPropertySymbol { ContainingType: { Arity: 1 } task } &&
        task.Name is "Task" or "ValueTask" &&
        SymbolEqualityComparer.Default.Equals(task.OriginalDefinition,
            model.Compilation.GetTypeByMetadataName($"System.Threading.Tasks.{task.Name}`1")) &&
        SymbolEqualityComparer.Default.Equals(task, model.GetTypeInfo(member.Expression, token).Type) &&
        model.GetSymbolInfo(Unwrap(member.Expression), token).Symbol switch
        {
            IMethodSymbol method => IsOverridable(method),
            IPropertySymbol { GetMethod: { } getter } => IsOverridable(getter),
            _ => false,
        };

    // Follow only the receiver spine rooted at the lambda parameter. Identifiers
    // inside predicates and captured values must retain their own bindings.
    string? Path(ExpressionSyntax body, string parameter, string receiver, bool terminal)
    {
        switch (Unwrap(body))
        {
            case IdentifierNameSyntax id when id.Identifier.Text == parameter && !terminal:
                return receiver;
            case AssignmentExpressionSyntax set when set.IsKind(SyntaxKind.SimpleAssignmentExpression):
                var property = Path(set.Left, parameter, receiver, false);
                return property == null ? null : $"{property}.Set({VisitSlot(set.Right)})";
            case MemberAccessExpressionSyntax member:
                // A terminal Result configures or counts the producing call. Only
                // keep Result when navigating to another member or assigning it.
                if (terminal && IsTaskResult(member))
                    return Path(member.Expression, parameter, receiver, true);
                var owner = Owner(member, member.Expression);
                return owner == null ? null : $"{owner}{Dot(member)}{RewriteTypeText(member.Name.ToString())}{(terminal ? ".Get()" : "")}";
            case ElementAccessExpressionSyntax indexer:
                var indexed = Owner(indexer, indexer.Expression);
                return indexed == null ? null : $"{indexed}.Item({string.Join(", ", indexer.ArgumentList.Arguments.Select(VisitSlot))}){(terminal ? ".Get()" : "")}";
            case InvocationExpressionSyntax call:
                if (call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax rootId, Name: var rootMember } &&
                    rootId.Identifier.Text == parameter && IsReservedMockMember(rootMember.Identifier.ValueText) &&
                    model.GetSymbolInfo(call, token).Symbol is IMethodSymbol { ContainingType: { } declaringType } collidingMethod)
                {
                    var qualifiedType = declaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    var methodName = RewriteTypeText(rootMember.ToString());
                    if (rootMember is IdentifierNameSyntax && collidingMethod.IsGenericMethod)
                    {
                        if (collidingMethod.TypeArguments.Any(t => !t.CanBeReferencedByName && t is not IArrayTypeSymbol))
                            return null;
                        methodName += $"<{string.Join(", ", collidingMethod.TypeArguments.Select(FormatMigratedType))}>";
                    }
                    var callArgs = Arguments(call).Arguments;
                    var allArgs = callArgs.Count == 0 ? receiver : $"{receiver}, {string.Join(", ", callArgs)}";
                    return $"{qualifiedType}.{methodName}({allArgs})";
                }
                var method = Path(call.Expression, parameter, receiver, false);
                if (method == null)
                    return null;
                if (call.Expression is IdentifierNameSyntax)
                    method += ".Invoke";
                if (call.Expression is MemberAccessExpressionSyntax { Name: IdentifierNameSyntax } &&
                    model.GetSymbolInfo(call, token).Symbol is IMethodSymbol { IsGenericMethod: true } generic)
                {
                    if (generic.TypeArguments.Any(t => !t.CanBeReferencedByName && t is not IArrayTypeSymbol))
                        return null;
                    method += $"<{string.Join(", ", generic.TypeArguments.Select(FormatMigratedType))}>";
                }
                return $"{method}{CommentsBefore(call.ArgumentList.OpenParenToken)}{Arguments(call)}";
            default:
                return null;
        }

        string? Owner(ExpressionSyntax access, ExpressionSyntax instance)
        {
            // Navigating a typed property also needs an interceptable getter.
            var target = Unwrap(instance);
            if (terminal && !CanSetupGetter(access) ||
                target is MemberAccessExpressionSyntax or ElementAccessExpressionSyntax && !CanSetupGetter(target))
                return null;
            return Path(target, parameter, receiver, false);
        }

        bool CanSetupGetter(ExpressionSyntax expression) => model.GetSymbolInfo(expression, token).Symbol switch
        {
            IPropertySymbol { GetMethod: { } getter } => IsOverridable(getter) || IsTaskResult(expression),
            // Keep syntax-based migration for contracts missing from the workspace.
            null when expression is MemberAccessExpressionSyntax member =>
                model.GetTypeInfo(member.Expression, token).Type?.TypeKind == TypeKind.Error,
            _ => false,
        };
    }

    ArgumentListSyntax Arguments(InvocationExpressionSyntax call)
    {
        var arguments = call.ArgumentList.Arguments;
        var overloaded = model.GetSymbolInfo(call, token).Symbol is IMethodSymbol method && model.GetMemberGroup(call.Expression, token)
            .OfType<IMethodSymbol>().Count(m => m.Parameters.Length == method.Parameters.Length) > 1;
        return call.ArgumentList.ReplaceNodes(arguments, (arg, _) => Argument(arg, overloaded));
    }

    ArgumentSyntax Argument(ArgumentSyntax node, bool overloaded)
    {
        if (node.RefKindKeyword.IsKind(SyntaxKind.OutKeyword))
            return node.WithExpression(SyntaxFactory.IdentifierName("_"));

        if (node.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || node.RefKindKeyword.IsKind(SyntaxKind.InKeyword))
        {
            var type = model.GetTypeInfo(node.Expression, token).Type?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (type == null)
                return (ArgumentSyntax)Reject(node);
            var local = Fresh(node, $"moqArg{locals.Count}");
            var value = IsRefAny(node.Expression) ? $"Arg<{type}>.Any" : $"Arg<{type}>.Equal({node.Expression})";
            locals.Add($"var {local} = {value};");
            return node.WithExpression(SyntaxFactory.IdentifierName(local));
        }
        var result = VisitSlot(node);
        // An int literal converts to both Arg<int> and Arg<long>. Preserve the
        // selected v4 overload, distinguish explicit null/default from omission,
        // and wrap interface/type-parameter slots where C# forbids user-defined
        // implicit conversions to Arg<T>.
        if (result.IsEquivalentTo(node) &&
            model.GetTypeInfo(node.Expression, token).ConvertedType is { TypeKind: not TypeKind.Error } converted &&
            (overloaded ||
             converted.TypeKind is TypeKind.Interface or TypeKind.TypeParameter ||
             model.ClassifyConversion(node.Expression, converted).IsUserDefined ||
             node.Expression.IsKind(SyntaxKind.NullLiteralExpression) ||
             node.Expression.IsKind(SyntaxKind.DefaultLiteralExpression) ||
             node.Expression is DefaultExpressionSyntax))
        {
            var type = FormatMigratedType(converted);
            var constant = SyntaxFactory.ParseExpression($"Arg<{type}>.Equal({node.Expression})");
            return node.WithExpression(constant.WithTriviaFrom(node.Expression));
        }
        return result;
    }

    static bool IsReservedMockMember(string name) => name is
        "Object" or "Behavior" or "DefaultValue" or "CallBase" or "Verify" or "As" or "OnCreated" or "Sdk" or
        "Equals" or "GetHashCode" or "ToString" or "GetType";

    bool IsRefAny(ExpressionSyntax expression) => expression is MemberAccessExpressionSyntax
    { Name.Identifier.ValueText: "IsAny" } member && Legacy(member.Name);

    string Fresh(SyntaxNode node, string basis)
    {
        var name = basis;
        while (!model.LookupSymbols(node.SpanStart, name: name).IsEmpty)
            name += "_";
        return name;
    }

    string? Setup(InvocationExpressionSyntax node, MemberAccessExpressionSyntax access, Stack<InvocationExpressionSyntax> steps)
    {
        var (parameter, body) = Lambda(node.ArgumentList.Arguments);
        if (body == null)
            return null;

        // Setup disappears, so its comments belong before the first typed member.
        var receiver = Visit(access.Expression) + Dot(access, "");
        var id = access.Name.Identifier.ValueText;
        if (id is "SetupAdd" or "SetupRemove")
        {
            if (body is not AssignmentExpressionSyntax subscription || steps.Count != 1 ||
                subscription.Right is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsAny" } })
                return null;
            var step = steps.Peek();
            if (step.Expression is not MemberAccessExpressionSyntax { Name: var stepName })
                return null;
            var ev = Path(subscription.Left, parameter, receiver, false);
            if (ev == null)
                return null;
            var hook = id == "SetupAdd" ? "OnSubscribe" : "OnUnsubscribe";
            var stepId = stepName.Identifier.ValueText;
            if (stepId == "Callback" && step.ArgumentList.Arguments.Count == 1)
            {
                var cbArg = step.ArgumentList.Arguments[0].Expression;
                var isZeroArg = cbArg is ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 0 };
                var isTypedOneArg = stepName is GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } ||
                    cbArg is ParenthesizedLambdaExpressionSyntax parenCb &&
                    parenCb.ParameterList.Parameters.Count == 1 &&
                    parenCb.ParameterList.Parameters[0].Type != null;
                if (!isZeroArg && !isTypedOneArg)
                    return null;
                var typeArgs = (stepName as GenericNameSyntax)?.TypeArgumentList?.ToString() ?? "";
                return ev + SetupStep(step, hook + typeArgs, step.ArgumentList.ToString());
            }
            if (stepId == "Throws")
            {
                if (step.ArgumentList.Arguments.Count == 1)
                {
                    var exExpr = ArgumentValue(step.ArgumentList.Arguments[0], " ");
                    return ev + SetupStep(step, hook, $"(() => throw{exExpr})");
                }
                if (step.ArgumentList.Arguments.Count == 0 && stepName is GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } genericThrows)
                    return ev + SetupStep(step, hook, $"(() => throw new {genericThrows.TypeArgumentList.Arguments[0]}())");
            }
            return null;
        }

        var path = Path(body, parameter, receiver, true);
        if (path == null)
            return null;

        var sequence = id == "SetupSequence";
        if (!sequence && steps.Count == 1 && steps.Peek().Parent is ExpressionStatementSyntax &&
            steps.Peek().Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Returns" } &&
            steps.Peek().ArgumentList.Arguments is { Count: 1 } assignment &&
            body is MemberAccessExpressionSyntax && model.GetConstantValue(assignment[0].Expression, token).HasValue &&
            model.GetTypeInfo(body, token).Type is { } type && (type.IsValueType || type.IsSealed) &&
            assignment[0].Expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression } &&
            !HasStepComments(steps.Peek()))
            return $"{Path(body, parameter, receiver, false)} = {assignment[0].Expression}";

        if (body is InvocationExpressionSyntax call && call.ArgumentList.Arguments.Any(IsBoundOut))
            return OutSetup(call, path, steps);

        var resultType = IsTaskResult(Unwrap(body)) ? model.GetTypeInfo(body, token).Type : null;
        return AppendSetupSteps(path, steps, sequence, resultType);
    }

    static bool HasStepComments(InvocationExpressionSyntax step)
    {
        var access = (MemberAccessExpressionSyntax)step.Expression;
        var span = TextSpan.FromBounds(access.Expression.Span.End, step.Span.End);
        return step.DescendantTrivia(span).Any(IsComment);
    }

    static string SetupStep(InvocationExpressionSyntax step, string name, string args, bool then = false)
    {
        var access = (MemberAccessExpressionSyntax)step.Expression;
        var separator = Dot(access, then ? ".Then()." : ".");
        return $"{separator}{name}{CommentsBefore(step.ArgumentList.OpenParenToken)}{args}";
    }

    string? AppendSetupSteps(string path, Stack<InvocationExpressionSyntax> steps, bool sequence, ITypeSymbol? taskResult = null)
    {
        var first = true;
        foreach (var step in steps)
        {
            var operation = ((MemberAccessExpressionSyntax)step.Expression).Name;
            var name = operation.Identifier.ValueText;
            var args = Visit(step.ArgumentList)!.ToString();
            if (name == "ReturnsAsync" && step.ArgumentList.Arguments.Count != 1)
                return null;
            if (name == "ThrowsAsync" && !(step.ArgumentList.Arguments.Count == 1 ||
                step.ArgumentList.Arguments.Count == 0 && operation is GenericNameSyntax))
                return null;

            // Typed setups already carry the delegate signature. Drop explicit input
            // types from Callback and Returns, but retain a cast for null/default.
            if (name == "Pass")
            {
                name = "Returns";
                args = "()";
            }
            else if (name is "Throws" or "ThrowsAsync" && sequence && operation is GenericNameSyntax genericThrows &&
                step.ArgumentList.Arguments.Count == 0)
            {
                name = "Throws";
                args = $"(() => new {genericThrows.TypeArgumentList.Arguments[0]}())";
            }
            else if (name == "ThrowsAsync")
                name = "Throws" + (operation as GenericNameSyntax)?.TypeArgumentList;
            else if (name is "Returns" or "ReturnsAsync")
            {
                name = "Returns";
                if (step.ArgumentList.Arguments is { Count: 1 } single &&
                    Unwrap(single[0].Expression).Kind() is SyntaxKind.NullLiteralExpression or SyntaxKind.DefaultLiteralExpression)
                {
                    // Removing a terminal .Result exposes both task and result overloads.
                    var cast = taskResult != null ? FormatMigratedType(taskResult) :
                        operation is GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } generic
                            ? generic.TypeArgumentList.Arguments[0].ToString() : null;
                    if (cast != null)
                        args = $"({ArgumentComments(single[0])}({cast}){single[0].Expression})";
                }
            }
            else if (name != "Callback")
                name = operation.ToString();

            path += SetupStep(step, name, args, sequence && !first);
            first = false;
        }
        return path;
    }

    bool IsBoundOut(ArgumentSyntax arg) => arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) &&
        arg.Expression is not DeclarationExpressionSyntax && arg.Expression.ToString() != "_" && !IsRefAny(arg.Expression);

    string? OutSetup(InvocationExpressionSyntax call, string path, Stack<InvocationExpressionSyntax> steps)
    {
        if (model.GetSymbolInfo(call, token).Symbol is not IMethodSymbol method ||
            method.Parameters.Length != call.ArgumentList.Arguments.Count ||
            call.ArgumentList.Arguments.Any(a => a.NameColon != null) ||
            steps.Count > 1 || method.ReturnsVoid != (steps.Count == 0))
            return null;

        var parameters = new List<string>();
        var assignments = new List<string>();
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var argument = call.ArgumentList.Arguments[i];
            var prefix = argument.RefKindKeyword.Text;
            var name = Fresh(call, $"moqParam{i}");
            parameters.Add($"{(prefix == "" ? "" : prefix + " ")}{method.Parameters[i].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)} {name}");
            if (prefix == "out")
            {
                if (!IsBoundOut(argument))
                    return null;
                if (IsDefinitelyUnassignedLocal(argument.Expression))
                {
                    assignments.Add($"{name} = default!;");
                }
                else
                {
                    var local = Fresh(call, $"moqOut{i}");
                    locals.Add($"var {local} = {argument.Expression};");
                    assignments.Add($"{name} = {local};");
                }
            }
        }

        if (!method.ReturnsVoid)
        {
            if (steps.Peek().Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Returns" } ||
                steps.Peek().ArgumentList.Arguments is not { Count: 1 } result ||
                result[0].Expression is LambdaExpressionSyntax)
                return null;
            if (result[0].Expression is LiteralExpressionSyntax)
            {
                assignments.Add($"return {result[0].Expression};");
            }
            else
            {
                var value = Fresh(call, "moqResult");
                locals.Add($"{method.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)} {value} = {result[0].Expression};");
                assignments.Add($"return {value};");
            }
        }
        var args = $"(({string.Join(", ", parameters)}) => {{ {string.Join(" ", assignments)} }})";
        return path + (method.ReturnsVoid ? ".Callback" + args : SetupStep(steps.Peek(), "Returns", args));
    }

    bool IsDefinitelyUnassignedLocal(ExpressionSyntax expression)
    {
        if (expression is not IdentifierNameSyntax id ||
            model.GetSymbolInfo(id, token).Symbol is not ILocalSymbol local ||
            local.DeclaringSyntaxReferences.Length == 0 ||
            local.DeclaringSyntaxReferences[0].GetSyntax(token) is not VariableDeclaratorSyntax { Initializer: null } decl ||
            decl.Ancestors().OfType<StatementSyntax>().FirstOrDefault() is not { } declStmt ||
            expression.Ancestors().OfType<StatementSyntax>().FirstOrDefault() is not { } useStmt ||
            declStmt.Parent is not BlockSyntax block || useStmt.Parent != block)
            return false;

        var declIndex = block.Statements.IndexOf(declStmt);
        var useIndex = block.Statements.IndexOf(useStmt);
        if (declIndex < 0 || useIndex <= declIndex)
            return false;
        if (useIndex == declIndex + 1)
            return true;

        var flow = model.AnalyzeDataFlow(block.Statements[declIndex + 1], block.Statements[useIndex - 1]);
        return flow?.Succeeded == true && !flow.WrittenInside.Contains(local);
    }

    string? Factory(InvocationExpressionSyntax call, MemberAccessExpressionSyntax access)
    {
        var args = call.ArgumentList.Arguments;
        var (parameter, body) = Lambda(args);
        var clauses = new List<string>();
        if (body == null || !Add(body))
            return null;

        var configuration = clauses.Count == 1 ? clauses[0] : $"{{ {string.Join(";", clauses)}; }}";
        var trailing = string.Concat(args.Skip(1).Select(a => $", {a}"));
        return $"{Visit(access.Expression)}{Dot(access)}Of{(access.Name as GenericNameSyntax)?.TypeArgumentList}({parameter} => {configuration}{trailing})";

        bool Add(ExpressionSyntax expression, string prefix = "")
        {
            if (expression is ParenthesizedExpressionSyntax wrapped)
                return Add(wrapped.Expression, prefix + CommentsBefore(wrapped.Expression.GetFirstToken()));
            if (expression is BinaryExpressionSyntax and && and.IsKind(SyntaxKind.LogicalAndExpression))
            {
                var comments = CommentsBefore(and.OperatorToken) + CommentsBefore(and.Right.GetFirstToken());
                return Add(and.Left, prefix) && Add(and.Right, comments.Length == 0 ? " " : comments);
            }

            ExpressionSyntax? right = null;
            var value = "true";
            if (expression is BinaryExpressionSyntax equal && equal.IsKind(SyntaxKind.EqualsExpression))
            {
                expression = equal.Left;
                if (equal.Right.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(i =>
                    i.Identifier.Text == parameter && model.GetSymbolInfo(i, token).Symbol is IParameterSymbol p &&
                    p.DeclaringSyntaxReferences.Any(r => args[0].Span.Contains(r.Span) && r.Span.Start < body!.SpanStart)))
                    return false;
                right = equal.Right;
                value = CommentsBefore(right.GetFirstToken()) + Visit(right);
            }
            else if (expression is PrefixUnaryExpressionSyntax negated && negated.IsKind(SyntaxKind.LogicalNotExpression))
            {
                value = "false";
                expression = negated.Operand;
            }

            var path = Path(expression, parameter, parameter, true);
            if (path != null)
            {
                // An equality can widen the result, and bare null/default could select
                // the overload that returns a task instead of wrapping the result.
                if (right != null && IsTaskResult(Unwrap(expression)) && model.GetTypeInfo(expression, token).Type is { } result)
                {
                    if (!model.ClassifyConversion(right, result).IsImplicit)
                        return false;
                    if (Unwrap(right).Kind() is SyntaxKind.NullLiteralExpression or SyntaxKind.DefaultLiteralExpression)
                        value = $"({FormatMigratedType(result)}){value}";
                }
                clauses.Add($"{prefix}{path}.Returns({value})");
                return true;
            }

            // Only the root object is available without invoking other getters.
            if (Unwrap(expression) is not MemberAccessExpressionSyntax member ||
                Unwrap(member.Expression) is not IdentifierNameSyntax root || root.Identifier.Text != parameter ||
                !CanAssign(member, right))
                return false;

            clauses.Add($"{prefix}{parameter}.Object{Dot(member)}{member.Name} = {value}");
            return true;
        }
    }

    bool CanAssign(MemberAccessExpressionSyntax member, ExpressionSyntax? value)
    {
        if (model.GetSymbolInfo(member, token).Symbol is not IPropertySymbol
            { IsStatic: false, GetMethod: { }, SetMethod: { IsInitOnly: false } setter } property ||
            IsOverridable(setter) || IsObsoleteError(setter))
            return false;

        if (model.GetEnclosingSymbol(member.SpanStart, token)?.ContainingType is not { } within ||
            !model.Compilation.IsSymbolAccessibleWithin(setter, within, model.GetTypeInfo(member.Expression, token).Type))
            return false;

        // Equality can widen the property value to a type that cannot be assigned back.
        return value == null ? property.Type.SpecialType == SpecialType.System_Boolean :
            model.ClassifyConversion(value, property.Type).IsImplicit;
    }

    bool TryGetProtectedReceiver(ExpressionSyntax expression, out ExpressionSyntax mockReceiver)
    {
        if (expression is InvocationExpressionSyntax
            {
                ArgumentList.Arguments.Count: 0,
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Protected" } protectedAccess
            } && Legacy(protectedAccess.Name))
        {
            mockReceiver = protectedAccess.Expression;
            return true;
        }
        mockReceiver = null!;
        return false;
    }

    INamedTypeSymbol? GetProtectedContractType(ExpressionSyntax mockReceiver)
        => model.GetTypeInfo(mockReceiver, token).Type is INamedTypeSymbol
        { Name: "Mock" or "IMock", Arity: >= 1, ContainingNamespace.Name: "Moq" } mockType &&
           mockType.TypeArguments[0] is INamedTypeSymbol { TypeKind: TypeKind.Class } contract
            ? contract : null;

    string? ProtectedSetup(InvocationExpressionSyntax head, MemberAccessExpressionSyntax access, ExpressionSyntax mockReceiver, Stack<InvocationExpressionSyntax> steps)
    {
        if (!supportsProtected || GetProtectedContractType(mockReceiver) is not { } contract)
            return null;

        var id = access.Name.Identifier.ValueText;
        var receiver = Visit(mockReceiver)!.ToString();
        if (!TryParseProtectedCall(head, id, out var memberName, out _, out _, out var callArgs))
            return null;

        var sequence = id == "SetupSequence";
        string path;
        if (id == "SetupGet" || (id is "Setup" or "SetupSequence" && access.Name is GenericNameSyntax && callArgs.Count == 0 &&
            ResolveOverridableProperty(contract, memberName, needGetter: true, needSetter: false) != null &&
            ResolveOverridableMethod(contract, memberName, callArgs, isGenericReturn: true, isVerify: false, out _) == null))
        {
            if (ResolveOverridableProperty(contract, memberName, needGetter: true, needSetter: false) is not { } prop)
                return null;

            if (!sequence && !IsReservedMockMember(memberName) && steps.Count == 1 && steps.Peek().Parent is ExpressionStatementSyntax &&
                steps.Peek().Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Returns" } &&
                steps.Peek().ArgumentList.Arguments is { Count: 1 } assignment &&
                model.GetConstantValue(assignment[0].Expression, token).HasValue &&
                (prop.Type.IsValueType || prop.Type.IsSealed) &&
                assignment[0].Expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression } &&
                !HasStepComments(steps.Peek()))
                return $"{receiver}.{memberName} = {assignment[0].Expression}";

            path = $"{FormatProtectedMember(contract, receiver, memberName, isVerify: false)}.Get()";
        }
        else if (id == "SetupSet")
        {
            if (callArgs.Count != 1 ||
                ResolveOverridableProperty(contract, memberName, needGetter: false, needSetter: true) is not { } prop ||
                ProtectedArgument(callArgs[0], prop.Type, overloaded: false) is not { } val)
                return null;

            path = $"{FormatProtectedMember(contract, receiver, memberName, isVerify: false)}.Set({val})";
        }
        else
        {
            if (ResolveOverridableMethod(contract, memberName, callArgs, isGenericReturn: access.Name is GenericNameSyntax, isVerify: false, out var overloaded) is not { } method)
                return null;

            if (FormatProtectedCall(contract, receiver, method, callArgs, overloaded, isVerify: false) is not { } setup)
                return null;
            path = setup;
        }

        return AppendSetupSteps(path, steps, sequence);
    }

    string? ProtectedVerify(InvocationExpressionSyntax call, MemberAccessExpressionSyntax access, ExpressionSyntax mockReceiver)
    {
        if (!supportsProtected || GetProtectedContractType(mockReceiver) is not { } contract)
            return null;

        var id = access.Name.Identifier.ValueText;
        var receiver = Visit(mockReceiver)!.ToString();
        if (!TryParseProtectedCall(call, id, out var memberName, out var timesArg, out var failMessageArg, out var callArgs))
            return null;

        var assertionArgs = new List<ArgumentSyntax>();
        if (timesArg != null)
            assertionArgs.Add(timesArg);
        if (failMessageArg != null)
            assertionArgs.Add(failMessageArg);
        var assertion = Assertion(assertionArgs);
        if (assertion == null)
            return null;

        if (id == "VerifyGet" || (id == "Verify" && access.Name is GenericNameSyntax && callArgs.Count == 0 &&
            ResolveOverridableProperty(contract, memberName, needGetter: true, needSetter: false) != null &&
            ResolveOverridableMethod(contract, memberName, callArgs, isGenericReturn: true, isVerify: true, out _) == null))
        {
            if (ResolveOverridableProperty(contract, memberName, needGetter: true, needSetter: false) == null)
                return null;
            return $"{FormatProtectedMember(contract, receiver, memberName, isVerify: true)}.Get(){assertion}";
        }

        if (id == "VerifySet")
        {
            if (callArgs.Count != 1 ||
                ResolveOverridableProperty(contract, memberName, needGetter: false, needSetter: true) is not { } prop ||
                ProtectedArgument(callArgs[0], prop.Type, overloaded: false) is not { } val)
                return null;
            return $"{FormatProtectedMember(contract, receiver, memberName, isVerify: true)}.Set({val}){assertion}";
        }

        if (ResolveOverridableMethod(contract, memberName, callArgs, isGenericReturn: access.Name is GenericNameSyntax, isVerify: true, out var overloaded) is not { } method)
            return null;

        var verification = FormatProtectedCall(contract, receiver, method, callArgs, overloaded, isVerify: true);
        return verification == null ? null : verification + assertion;
    }

    bool TryParseProtectedCall(
        InvocationExpressionSyntax call,
        string operation,
        out string memberName,
        out ArgumentSyntax? timesArg,
        out ArgumentSyntax? failMessageArg,
        out List<ExpressionSyntax> callArgs)
    {
        memberName = "";
        timesArg = null;
        failMessageArg = null;
        callArgs = [];

        var args = call.ArgumentList.Arguments;
        if (args.Count == 0)
            return false;

        var isVerify = operation is "Verify" or "VerifyGet" or "VerifySet";
        if (model.GetSymbolInfo(call, token).Symbol is IMethodSymbol method)
        {
            ExpressionSyntax? nameExpr = null;
            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                IParameterSymbol? param = null;
                if (arg.NameColon != null)
                {
                    var pname = arg.NameColon.Name.Identifier.ValueText;
                    param = method.Parameters.FirstOrDefault(p => p.Name == pname);
                }
                else if (i < method.Parameters.Length)
                {
                    param = method.Parameters[i];
                }
                else if (method.Parameters.Length > 0 && method.Parameters[method.Parameters.Length - 1].IsParams)
                {
                    param = method.Parameters[method.Parameters.Length - 1];
                }

                if (param == null)
                    return false;

                if (param.Name is "methodOrPropertyName" or "methodName" or "propertyName")
                    nameExpr = arg.Expression;
                else if (param.Name == "exactParameterMatch")
                    continue;
                else if (param.Name == "times")
                    timesArg = arg;
                else if (param.Name == "failMessage")
                    failMessageArg = arg;
                else if (param.Name == "value" || param.IsParams || param.Name == "args")
                    callArgs.Add(arg.Expression);
                else
                    return false;
            }

            if (nameExpr == null)
                return false;
            var constant = model.GetConstantValue(nameExpr, token);
            if (!constant.HasValue || constant.Value is not string s || string.IsNullOrEmpty(s))
                return false;
            memberName = s;
            return !isVerify || timesArg != null;
        }

        // Fallback when method symbol didn't bind (e.g. partial Moq 5 compilation).
        var fallbackName = model.GetConstantValue(args[0].Expression, token);
        if (!fallbackName.HasValue || fallbackName.Value is not string name || string.IsNullOrEmpty(name))
            return false;
        memberName = name;

        var start = 1;
        if (isVerify)
        {
            if (args.Count < 2)
                return false;
            timesArg = args[1];
            start = 2;
        }
        for (var i = start; i < args.Count; i++)
            callArgs.Add(args[i].Expression);
        return true;
    }

    string FormatProtectedMember(INamedTypeSymbol contract, string receiver, string memberName, bool isVerify)
    {
        var target = isVerify ? $"{receiver}.Verify" : receiver;
        return IsReservedMockMember(memberName)
            ? $"{FormatMigratedType(contract)}.{memberName}({target})"
            : $"{target}.{memberName}";
    }

    string? FormatProtectedCall(INamedTypeSymbol contract, string receiver, IMethodSymbol method,
        List<ExpressionSyntax> arguments, bool overloaded, bool isVerify)
    {
        var target = isVerify ? $"{receiver}.Verify" : receiver;
        var qualified = IsReservedMockMember(method.Name);
        var result = new StringBuilder(qualified
            ? $"{FormatMigratedType(contract)}.{method.Name}({target}"
            : $"{target}.{method.Name}(");
        for (var i = 0; i < arguments.Count; i++)
        {
            var expression = arguments[i];
            if (ProtectedArgument(expression, method.Parameters[i].Type, overloaded) is not { } text)
                return null;

            // Keep the original separators between retained arguments. The first
            // comma follows a removed argument, whose comment moves with it.
            var separator = expression.GetFirstToken().GetPreviousToken();
            if (i > 0)
                result.Append(separator.ToFullString());
            else
            {
                var newline = separator.TrailingTrivia.FirstOrDefault(t => t.IsKind(SyntaxKind.EndOfLineTrivia));
                if (qualified)
                    result.Append(newline == default ? ", " : ",");
                result.Append(newline.ToFullString());
            }
            result.Append(expression.GetLeadingTrivia().ToFullString())
                .Append(text)
                .Append(expression.GetTrailingTrivia().ToFullString());
            if (i == arguments.Count - 1)
                result.Append(expression.GetLastToken().GetNextToken().LeadingTrivia.ToFullString());
        }
        return result.Append(')').ToString();
    }

    IPropertySymbol? ResolveOverridableProperty(INamedTypeSymbol contract, string name, bool needGetter, bool needSetter)
    {
        IPropertySymbol? match = null;
        IMethodSymbol? getter = null;
        IMethodSymbol? setter = null;

        for (var current = contract; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            foreach (var prop in current.GetMembers(name).OfType<IPropertySymbol>())
            {
                if (prop.IsIndexer || prop.IsStatic || prop.ReturnsByRef || prop.ReturnsByRefReadonly)
                    continue;
                if (IsObsoleteError(prop))
                    return null;
                match ??= prop;
                if (getter == null && prop.GetMethod is { } g && IsOverridable(g))
                    getter = g;
                if (setter == null && prop.SetMethod is { IsInitOnly: false } s && IsOverridable(s))
                    setter = s;
            }
        }

        if (match == null || !CanNameType(match.ContainingType) || !CanNameType(match.Type))
            return null;
        if (needGetter && (getter == null || IsObsoleteError(getter) || !CanAccessProtected(getter)))
            return null;
        if (needSetter && (setter == null || IsObsoleteError(setter) || !CanAccessProtected(setter)))
            return null;
        return match;
    }

    IMethodSymbol? ResolveOverridableMethod(INamedTypeSymbol contract, string name, List<ExpressionSyntax> callArgs, bool isGenericReturn, bool isVerify, out bool overloaded)
    {
        overloaded = false;
        var candidates = new List<IMethodSymbol>();
        var overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

        for (var current = contract; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            foreach (var method in current.GetMembers(name).OfType<IMethodSymbol>())
            {
                if (method.MethodKind != MethodKind.Ordinary || method.IsStatic)
                    continue;
                if (method.OverriddenMethod != null)
                    overridden.Add(method.OverriddenMethod);
                if (overridden.Contains(method) || !IsOverridable(method))
                    continue;
                if (IsObsoleteError(method) || method.TypeParameters.Length > 0 || method.ReturnsByRef || method.ReturnsByRefReadonly)
                    continue;
                if (method.Parameters.Length != callArgs.Count)
                    continue;
                if (method.Parameters.Any(p => p.RefKind != RefKind.None))
                    continue;
                if (!CanAccessProtected(method) || !CanNameType(method.ContainingType) ||
                    !CanNameType(method.ReturnType) || method.Parameters.Any(p => !CanNameType(p.Type)))
                    continue;
                candidates.Add(method);
            }
        }

        if (candidates.Count == 0)
            return null;

        overloaded = candidates.Count > 1;
        var filtered = isVerify
            ? (isGenericReturn ? candidates.Where(m => !m.ReturnsVoid).ToList() : candidates)
            : candidates.Where(m => isGenericReturn ? !m.ReturnsVoid : m.ReturnsVoid).ToList();

        if (filtered.Count == 0)
            return null;
        if (filtered.Count == 1)
            return filtered[0];

        // Disambiguate overloads by matching extracted argument types.
        var argTypes = callArgs.Select(GetProtectedArgumentType).ToList();
        var exact = filtered.Where(m =>
        {
            for (var i = 0; i < m.Parameters.Length; i++)
            {
                if (argTypes[i] != null && !SymbolEqualityComparer.Default.Equals(argTypes[i], m.Parameters[i].Type))
                    return false;
            }
            return true;
        }).ToList();

        return exact.Count == 1 ? exact[0] : null;
    }

    ITypeSymbol? GetProtectedArgumentType(ExpressionSyntax expr)
    {
        if (expr is InvocationExpressionSyntax inv &&
            inv.Expression is MemberAccessExpressionSyntax { Name: var name } access &&
            access.Expression.ToString() is "ItExpr" or "Moq.Protected.ItExpr" or "It" or "Moq.It")
        {
            if (name is GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } gen)
                return model.GetTypeInfo(gen.TypeArgumentList.Arguments[0], token).Type;
            if (name.Identifier.ValueText == "IsRegex")
                return model.Compilation.GetSpecialType(SpecialType.System_String);
        }
        return model.GetTypeInfo(expr, token).Type;
    }

    string? ProtectedArgument(ExpressionSyntax expr, ITypeSymbol paramType, bool overloaded)
    {
        if (expr is InvocationExpressionSyntax inv &&
            inv.Expression is MemberAccessExpressionSyntax { Name: var name } access &&
            Legacy(name) &&
            (model.GetSymbolInfo(inv, token).Symbol?.ContainingType?.Name is "ItExpr" or "It" ||
             access.Expression.ToString() is "ItExpr" or "Moq.Protected.ItExpr" or "It" or "Moq.It"))
        {
            var args = inv.ArgumentList.Arguments;
            var rawTypeSyntax = (name as GenericNameSyntax)?.TypeArgumentList.Arguments.FirstOrDefault();
            var matchedSymbol = rawTypeSyntax != null ? model.GetTypeInfo(rawTypeSyntax, token).Type : null;
            var type = rawTypeSyntax != null
                ? RewriteTypeText(rawTypeSyntax.ToString())
                : FormatMigratedType(paramType);
            var paramTypeText = FormatMigratedType(paramType);
            var needsUpcast = matchedSymbol != null &&
                !SymbolEqualityComparer.Default.Equals(matchedSymbol, paramType) &&
                model.Compilation.ClassifyConversion(matchedSymbol, paramType) is { IsReference: true } or { IsBoxing: true };
            var arg = $"Arg<{type}>";
            var targetArg = needsUpcast ? $"Arg<{paramTypeText}>" : arg;
            var value = Fresh(inv, "value");
            var first = args.FirstOrDefault()?.Expression;

            switch (name.Identifier.ValueText)
            {
                case "IsAny":
                    if (needsUpcast && matchedSymbol != null)
                        return matchedSymbol.IsReferenceType
                            ? $"{targetArg}.Is({value} => {value} is null or {type})"
                            : $"{targetArg}.IsOfType<{type}>()";
                    return $"{arg}.Any";
                case "IsNull":
                    return $"Arg<{paramTypeText}>.Equal(null)";
                case "IsNotNull":
                    return needsUpcast ? $"{targetArg}.Is({value} => {value} is {type})" : $"{arg}.IsNotNull";
                case "Is" when args.Count == 1 && first is LambdaExpressionSyntax lambda:
                    return PredicateMatcher(inv.ArgumentList, lambda, type, needsUpcast ? paramTypeText : null, value);
                case "IsRegex":
                    return args.Count == 1 ? $"Arg.Matches({first})"
                        : $"Arg.Matches(new global::System.Text.RegularExpressions.Regex{inv.ArgumentList})";
                case "IsInRange" when args.Count == 3:
                    if (args[2].Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Inclusive" })
                        return $"Arg.IsInRange({first}, {args[1].Expression})";
                    if (args[2].Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Exclusive" })
                    {
                        var comparer = $"global::System.Collections.Generic.Comparer<{type}>.Default";
                        return $"{arg}.Is({value} => {comparer}.Compare({value}, {first}) > 0 && {comparer}.Compare({value}, {args[1].Expression}) < 0)";
                    }
                    return null;
                default:
                    return null;
            }
        }

        var visited = Visit(expr)!;
        var text = visited.ToString();
        if (overloaded ||
            paramType.TypeKind is TypeKind.Interface or TypeKind.TypeParameter ||
            model.ClassifyConversion(expr, paramType).IsUserDefined ||
            expr.IsKind(SyntaxKind.NullLiteralExpression) ||
            expr.IsKind(SyntaxKind.DefaultLiteralExpression) ||
            expr is DefaultExpressionSyntax)
            return $"Arg<{FormatMigratedType(paramType)}>.Equal({text})";

        return text;
    }

    bool CanAccessProtected(ISymbol member) => member.DeclaredAccessibility switch
    {
        Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
        Accessibility.Internal or Accessibility.ProtectedAndInternal =>
            SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, model.Compilation.Assembly) ||
            member.ContainingAssembly.GivesAccessTo(model.Compilation.Assembly),
        _ => false,
    };

    bool CanNameType(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Void)
            return true;
        if (type is IArrayTypeSymbol array)
            return CanNameType(array.ElementType);
        if (type is INamedTypeSymbol named)
        {
            if (!model.Compilation.IsSymbolAccessibleWithin(named, model.Compilation.Assembly))
                return false;
            foreach (var arg in named.TypeArguments)
            {
                if (!CanNameType(arg))
                    return false;
            }
            return true;
        }
        return type is ITypeParameterSymbol;
    }

    static bool IsObsoleteError(ISymbol member) => member.GetAttributes().Any(a =>
        a.AttributeClass?.Name == "ObsoleteAttribute" &&
        a.AttributeClass.ContainingNamespace.Name == "System" &&
        a.ConstructorArguments.Length >= 2 &&
        a.ConstructorArguments[1].Value is true);
}
