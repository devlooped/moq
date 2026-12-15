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
                "        global::Moq.Sdk.IMockRuntime global::Moq.Sdk.IMocked.Runtime => global::System.Threading.LazyInitializer.EnsureInitialized(ref this.mock, () => new global::Moq.Sdk.DefaultMockRuntime(this));\n")!;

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

            return node;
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