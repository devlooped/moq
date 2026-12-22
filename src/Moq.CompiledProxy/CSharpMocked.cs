using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Moq.Sdk;
using Stunts;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Moq.Processors
{
    /// <summary>
    /// Generates the C# implementation of the mock interfaces.
    /// The rewrite only changes syntax, so the Stunts generation cache can store its output.
    /// </summary>
    [SyntaxOnlyProcessor]
    class CSharpMocked : ISyntaxProcessor
    {
        static readonly SimpleBaseTypeSyntax mockedBaseType =
            SimpleBaseType(ParseTypeName("global::Moq.Sdk.IMocked"));

        static readonly FieldDeclarationSyntax mockField =
            (FieldDeclarationSyntax)ParseMemberDeclaration(
                "        global::Moq.Sdk.IMockRuntime mock;\n")!;

        static readonly PropertyDeclarationSyntax runtimeProperty =
            (PropertyDeclarationSyntax)ParseMemberDeclaration(
                "        [global::System.Runtime.CompilerServices.CompilerGenerated]\n" +
                "        global::Moq.Sdk.IMockRuntime global::Moq.Sdk.IMocked.Runtime => global::Moq.Sdk.MockRuntime.GetOrCreate(this, ref this.mock);\n")!;

        public ProcessorPhase Phase => ProcessorPhase.Fixup;

        public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
            => syntax is CompilationUnitSyntax unit ? RewriteUnit(unit) : syntax;

        static CompilationUnitSyntax RewriteUnit(CompilationUnitSyntax unit)
        {
            var members = RewriteMembers(unit.Members);
            return members == unit.Members ? unit : unit.WithMembers(members);
        }

        static SyntaxList<MemberDeclarationSyntax> RewriteMembers(SyntaxList<MemberDeclarationSyntax> members)
        {
            MemberDeclarationSyntax[]? updated = null;
            for (var i = 0; i < members.Count; i++)
            {
                var member = members[i];
                var rewritten = RewriteMember(member);
                if (!ReferenceEquals(rewritten, member))
                {
                    if (updated == null)
                    {
                        updated = new MemberDeclarationSyntax[members.Count];
                        for (var j = 0; j < i; j++)
                            updated[j] = members[j];
                    }

                    updated[i] = rewritten;
                }
                else if (updated != null)
                {
                    updated[i] = member;
                }
            }

            return updated == null ? members : List(updated);
        }

        static MemberDeclarationSyntax RewriteMember(MemberDeclarationSyntax member) => member switch
        {
            BaseNamespaceDeclarationSyntax ns => RewriteNamespace(ns),
            TypeDeclarationSyntax type => RewriteType(type),
            _ => member,
        };

        static BaseNamespaceDeclarationSyntax RewriteNamespace(BaseNamespaceDeclarationSyntax ns)
        {
            var members = RewriteMembers(ns.Members);
            return members == ns.Members ? ns : ns.WithMembers(members);
        }

        static TypeDeclarationSyntax RewriteType(TypeDeclarationSyntax node)
        {
            // Only recurse into nested type declarations (used for inaccessible nested mocks),
            // avoiding walking every member body, statement, and token of the generated mock.
            var members = node.Members;
            var hasNestedType = false;
            for (var i = 0; i < members.Count; i++)
            {
                if (members[i] is TypeDeclarationSyntax)
                {
                    hasNestedType = true;
                    break;
                }
            }

            if (hasNestedType)
            {
                var rewritten = RewriteMembers(members);
                if (rewritten != members)
                    node = node.WithMembers(rewritten);
            }

            if (node is not (ClassDeclarationSyntax or RecordDeclarationSyntax) || node.BaseList == null)
                return node;

            if (!HasMockedBase(node.BaseList))
                node = (TypeDeclarationSyntax)node.AddBaseListTypes(mockedBaseType);

            var pipelineIndex = -1;
            var behaviorsIndex = -1;
            var hasMockField = false;
            var hasRuntimeProperty = false;

            members = node.Members;
            for (var i = 0; i < members.Count; i++)
            {
                switch (members[i])
                {
                    case FieldDeclarationSyntax field:
                        foreach (var variable in field.Declaration.Variables)
                        {
                            var name = variable.Identifier.ValueText;
                            if (name == "mock")
                                hasMockField = true;
                            else if (name == "pipeline" && pipelineIndex < 0)
                                pipelineIndex = i;
                        }

                        break;
                    case PropertyDeclarationSyntax prop:
                        var propName = prop.Identifier.ValueText;
                        if (propName == nameof(IMocked.Runtime))
                            hasRuntimeProperty = true;
                        else if (propName == nameof(IStunt.Behaviors) && behaviorsIndex < 0)
                            behaviorsIndex = i;
                        break;
                }
            }

            var added = (hasMockField ? 0 : 1) + (hasRuntimeProperty ? 0 : 1);
            if (added > 0)
            {
                var updated = new MemberDeclarationSyntax[members.Count + added];
                var mockInsert = pipelineIndex >= 0 ? pipelineIndex + 1 : 0;
                var runtimeInsert = behaviorsIndex >= 0 ? behaviorsIndex + 1 : members.Count;
                var write = 0;

                if (!hasMockField && mockInsert == 0)
                    updated[write++] = mockField;

                for (var i = 0; i < members.Count; i++)
                {
                    updated[write++] = members[i];
                    if (!hasMockField && mockInsert == i + 1)
                        updated[write++] = mockField;
                    if (!hasRuntimeProperty && runtimeInsert == i + 1 && behaviorsIndex >= 0)
                        updated[write++] = runtimeProperty;
                }

                if (!hasRuntimeProperty && behaviorsIndex < 0)
                    updated[write++] = runtimeProperty;

                node = node.WithMembers(List(updated));
            }

            return AddCompactStorage(node);
        }

        static TypeDeclarationSyntax AddCompactStorage(TypeDeclarationSyntax node)
        {
            var bases = node.BaseList!.Types;
            if (node is not ClassDeclarationSyntax || bases.Count != 3 ||
                bases[1].Type.ToString() != "IStunt" || bases[0].Type.ToString() == "object")
                return node;

            var contract = bases[0].Type.ToString();
            var members = node.Members.ToArray();
            var constructor = -1;
            var pipeline = -1;
            var runtime = -1;
            var slots = false;
            var canShare = true;
            for (var i = 0; i < members.Length; i++)
            {
                switch (members[i])
                {
                    case MethodDeclarationSyntax { Identifier.ValueText: "__pipeline" or "__compact" }:
                    case PropertyDeclarationSyntax { Identifier.ValueText: "__pipeline" or "__compact" }:
                    case EventDeclarationSyntax { Identifier.ValueText: "__pipeline" or "__compact" }:
                        return node;
                    case MethodDeclarationSyntax { Identifier.ValueText: "__MoqInvoke" or "__MoqMethods" }:
                    case PropertyDeclarationSyntax { Identifier.ValueText: "__MoqInvoke" or "__MoqMethods" }:
                    case EventDeclarationSyntax { Identifier.ValueText: "__MoqInvoke" or "__MoqMethods" }:
                        canShare = false;
                        break;
                    case FieldDeclarationSyntax field when field.Declaration.Variables[0].Identifier.ValueText == "__stunt_m":
                        slots = true;
                        break;
                    case ConstructorDeclarationSyntax ctor when !ctor.Modifiers.Any(SyntaxKind.StaticKeyword):
                        if (ctor.ParameterList.Parameters.Count != 0 || ctor.ExpressionBody == null || constructor >= 0)
                            return node;
                        constructor = i;
                        break;
                    case FieldDeclarationSyntax field when field.Declaration.Variables[0].Identifier.ValueText == "pipeline":
                        pipeline = i;
                        break;
                    case PropertyDeclarationSyntax property when property.Identifier.ValueText == "Runtime" && property.ExplicitInterfaceSpecifier != null:
                        runtime = i;
                        break;
                }
            }
            if (constructor < 0 || pipeline < 0 || runtime < 0)
                return node;

            var ctorNode = (ConstructorDeclarationSyntax)members[constructor];
            // Compact class proxies also use ExecuteConstructor, but explicitly call
            // base(). Only interface proxies can replace their base with Moq's.
            if (slots && ctorNode.Initializer != null)
                return node;

            if (canShare && slots && ctorNode.ExpressionBody!.Expression is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Expression: IdentifierNameSyntax { Identifier.ValueText: "StuntDispatch" },
                        Name.Identifier.ValueText: "ExecuteConstructor"
                    }
                })
                return ShareInterfaceProxy((ClassDeclarationSyntax)node, members, ctorNode, contract);

            members[pipeline] = ParseMemberDeclaration(
                $"        readonly BehaviorPipeline? __pipeline = global::Moq.MockInitializer.CreatePipeline<{node.Identifier}>(typeof({contract}));\n")!;
            var body = IfStatement(ParseExpression("this.__pipeline == null"),
                ParseStatement($"this.__compact = global::Moq.MockInitializer.CreateCompact(this, typeof({contract}));"),
                ElseClause(Block(ExpressionStatement(ctorNode.ExpressionBody!.Expression))));
            members[constructor] = ctorNode.WithExpressionBody(null).WithSemicolonToken(default)
                .WithBody(Block(body).WithTrailingTrivia(LineFeed));
            var propertyNode = (PropertyDeclarationSyntax)members[runtime];
            members[runtime] = propertyNode.WithExpressionBody(ArrowExpressionClause(
                BinaryExpression(SyntaxKind.CoalesceExpression, ParseExpression("this.__compact?.Runtime"), propertyNode.ExpressionBody!.Expression)));

            AddConstantDispatch(members);
            return ((ClassDeclarationSyntax)node).AddBaseListTypes(SimpleBaseType(ParseTypeName("global::Moq.ICompactMock")))
                .WithMembers(List(members))
                .AddMembers(
                    ParseMemberDeclaration("        readonly global::Moq.CompactMock? __compact;\n")!,
                    ParseMemberDeclaration("        global::Moq.CompactMock? global::Moq.ICompactMock.Compact => this.__compact;\n")!,
                    ParseMemberDeclaration("        BehaviorPipeline pipeline => this.__pipeline ?? this.__compact!.Pipeline;\n")!);
        }

        static ClassDeclarationSyntax ShareInterfaceProxy(ClassDeclarationSyntax node, MemberDeclarationSyntax[] members,
            ConstructorDeclarationSyntax ctor, string contract)
        {
            // Keep the Stunts forwarding table and every intercepted contract member.
            // Storage, the constructor pipeline and object overrides live on the base.
            AddConstantDispatch(members, shared: true);
            var retained = new List<MemberDeclarationSyntax>(members.Length);
            foreach (var member in members)
            {
                switch (member)
                {
                    case FieldDeclarationSyntax field when field.Declaration.Variables[0].Identifier.ValueText is "pipeline" or "mock":
                    case PropertyDeclarationSyntax { ExplicitInterfaceSpecifier: not null, Identifier.ValueText: "Behaviors" or "Runtime" } property
                        when property.ExplicitInterfaceSpecifier.Name.ToString() is "IStunt" or "global::Moq.Sdk.IMocked":
                    case MethodDeclarationSyntax { Identifier.ValueText: "Equals" or "GetHashCode" or "ToString" } method
                        when method.Modifiers.Any(SyntaxKind.OverrideKeyword):
                        break;
                    case ConstructorDeclarationSyntax when member == ctor:
                        retained.Add(ParseMemberDeclaration(
                            $"        public {node.Identifier}() : base(global::Moq.MockInitializer.CreatePipeline<{node.Identifier}>(typeof({contract})), typeof({contract})) {{ }}\n")!);
                        retained.Add(ParseMemberDeclaration(
                            "        protected override StuntMethod[] __MoqMethods => __stunt_m ??= __stunt_init();\n")!);
                        break;
                    default:
                        retained.Add(member);
                        break;
                }
            }
            var bases = SeparatedList<BaseTypeSyntax>(new BaseTypeSyntax[]
            {
                SimpleBaseType(ParseTypeName("global::Moq.Sdk.CompiledInterfaceMock")),
                node.BaseList!.Types[0],
            });
            return node.WithBaseList(BaseList(bases).WithTrailingTrivia(LineFeed)).WithMembers(List(retained));
        }

        static void AddConstantDispatch(MemberDeclarationSyntax[] members, bool shared = false)
        {
            for (var i = 0; i < members.Length; i++)
            {
                if (members[i] is not MethodDeclarationSyntax
                    {
                        TypeParameterList: null, ExplicitInterfaceSpecifier: null,
                        ParameterList.Parameters.Count: 1, ExpressionBody: { } body
                    } method || method.Modifiers.Any(SyntaxKind.OverrideKeyword) ||
                    method.ReturnType is RefTypeSyntax or PointerTypeSyntax or FunctionPointerTypeSyntax ||
                    method.ReturnType.ToString() is "void" or "dynamic")
                    continue;

                // Newer Stunts checks for a direct target before StuntDispatch.Execute.
                // Reading this.pipeline there would materialize every compact mock.
                // Match the dispatch arm so Moq can check its setups first.
                var expression = body.Expression;
                if (expression is ConditionalExpressionSyntax { Condition: IsPatternExpressionSyntax route } conditional &&
                    route.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DirectTarget" }
                        or InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetDirectTarget" } })
                    expression = conditional.WhenFalse;

                if (expression is not InvocationExpressionSyntax
                    { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "Execute" } execute } } call ||
                    execute.TypeArgumentList.Arguments.Count is not (1 or 2) ||
                    !AreEquivalent(execute.TypeArgumentList.Arguments[0], method.ReturnType))
                    continue;

                var parameter = method.ParameterList.Parameters[0];
                if (parameter.Type is null or PointerTypeSyntax or FunctionPointerTypeSyntax ||
                    parameter.Modifiers.Count != 0 || parameter.Type.ToString() == "dynamic")
                    continue;

                if (shared && execute.TypeArgumentList.Arguments.Count == 2 && call.ArgumentList.Arguments.Count == 5 &&
                    call.ArgumentList.Arguments[3].Expression is LiteralExpressionSyntax slot)
                {
                    var invoke = ParseExpression(
                        $"base.__MoqInvoke<{parameter.Type}, {method.ReturnType}>(\"{method.Identifier.ValueText}\", {slot}, {parameter.Identifier})");
                    members[i] = method.WithExpressionBody(body.WithExpression(invoke));
                    continue;
                }

                var result = parameter.Identifier.ValueText == "__result" ? "__value" : "__result";
                var condition = ParseExpression(
                    $"this.__compact?.TryInvoke<{parameter.Type}, {method.ReturnType}>(\"{method.Identifier.ValueText}\", {parameter.Identifier}, out var {result}) == true");
                var dispatch = ConditionalExpression(condition, IdentifierName(result), body.Expression);
                members[i] = method.WithExpressionBody(body.WithExpression(dispatch));
            }
        }

        static bool HasMockedBase(BaseListSyntax baseList)
        {
            foreach (var baseType in baseList.Types)
            {
                if (IsMockedTypeName(baseType.Type))
                    return true;
            }

            return false;
        }

        static bool IsMockedTypeName(TypeSyntax type) => type switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText == nameof(IMocked),
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText == nameof(IMocked),
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText == nameof(IMocked),
            _ => false,
        };
    }
}
