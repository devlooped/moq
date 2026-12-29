using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Stunts.CodeAnalysis;

namespace Moq.Discovery
{
    enum MemberAccess { None, Direct, Protected }

    sealed class SetupAccess
    {
        readonly Compilation compilation;
        readonly bool supportsProtected;

        public SetupAccess(Compilation compilation)
        {
            this.compilation = compilation;
            Proxy = compilation.GetTypeByMetadataName("Moq.Sdk.DynamicMockFactory") != null
                ? ProxyAssembly.DynamicProxy
                : ProxyAssembly.Compiled(compilation.Assembly);
            supportsProtected = compilation is CSharpCompilation cs &&
                (int)cs.LanguageVersion >= CodeAnalysis.MockSetupGenerator.ExtensionMembersVersion &&
                SupportsProtected(compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly.Identity,
                    compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.UnsafeAccessorAttribute") != null);
        }

        public ProxyAssembly Proxy { get; }

        public bool HasAccessibleParameterlessConstructor(INamedTypeSymbol type)
            => type.InstanceConstructors.Any(ctor => ctor.Parameters.IsEmpty && ctor.DeclaredAccessibility switch
            {
                Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
                Accessibility.Internal or Accessibility.ProtectedAndInternal => type.ContainingAssembly.GivesAccessTo(compilation.Assembly),
                _ => false,
            });

        internal static bool SupportsProtected(AssemblyIdentity core, bool hasAccessor)
            => hasAccessor && core.Name is "System.Runtime" or "System.Private.CoreLib" && core.Version.Major >= 10;

        public IMethodSymbol? Getter(IPropertySymbol property) => property.ContainingType.TypeKind == TypeKind.Class
            ? Proxy.GetOverridableGetter(property) : property.GetMethod;

        public IMethodSymbol? Setter(IPropertySymbol property) => property.ContainingType.TypeKind == TypeKind.Class
            ? Proxy.GetOverridableSetter(property) : property.SetMethod;

        // Stunts determines what the proxy intercepts. Only the setup code needs to name the signature.
        public MemberAccess Classify(ISymbol member)
        {
            if (CanName(member))
                return MemberAccess.Direct;

            if (!supportsProtected || member.ContainingType is not { TypeKind: TypeKind.Class } owner ||
                member.DeclaredAccessibility is not (Accessibility.Protected or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal) ||
                !CanName(owner))
                return MemberAccess.None;

            var visible = member switch
            {
                IMethodSymbol method => CanName(method.ReturnType) && method.Parameters.All(p => CanName(p.Type)) &&
                    method.TypeParameters.All(t => t.ConstraintTypes.All(CanName)),
                IEventSymbol ev => CanName(ev.Type),
                _ => false,
            };
            return visible ? MemberAccess.Protected : MemberAccess.None;
        }

        bool CanName(ISymbol symbol) => compilation.IsSymbolAccessibleWithin(symbol, compilation.Assembly);

        public List<ISymbol> Members(INamedTypeSymbol type)
        {
            var members = new List<ISymbol>();
            if (type.TypeKind == TypeKind.Delegate)
            {
                if (type.DelegateInvokeMethod is { } invoke && CanName(invoke))
                    members.Add(invoke);
                return members;
            }

            if (type.TypeKind == TypeKind.Interface)
            {
                AddInterface(type);
                foreach (var inherited in type.AllInterfaces)
                    AddInterface(inherited);
                return members;
            }

            // Reserve direct signatures first, preserving derived-to-base order in each group.
            List<ISymbol>? protectedMembers = null;
            foreach (var member in Proxy.GetOverridableMembers(type))
            {
                if (member.IsImplicitlyDeclared)
                    continue;

                var target = member is IPropertySymbol property ? Getter(property) : member;
                if (target == null)
                    continue;

                var access = Classify(target);
                if (access == MemberAccess.Direct)
                    members.Add(member);
                else if (access == MemberAccess.Protected)
                    (protectedMembers ??= new()).Add(member);
            }

            if (protectedMembers != null)
                members.AddRange(protectedMembers);
            return members;

            void AddInterface(INamedTypeSymbol contract)
            {
                foreach (var member in contract.GetMembers())
                {
                    if (!member.IsStatic && !member.IsImplicitlyDeclared && (member.IsAbstract || member.IsVirtual) &&
                        member is not IMethodSymbol { MethodKind: not MethodKind.Ordinary } && CanName(member))
                        members.Add(member);
                }
            }
        }
    }
}
