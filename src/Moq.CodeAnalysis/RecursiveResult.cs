using System.Linq;
using Microsoft.CodeAnalysis;

namespace Moq.CodeAnalysis
{
    /// <summary>
    /// Decides which member results a setup can navigate into, because a mock of the
    /// result can be created without any argument.
    /// </summary>
    /// <remarks>
    /// The other results only have terminal setups. This depends only on symbols, so that everything
    /// that has to agree on the nested mocks can share it.
    /// </remarks>
    static class RecursiveResult
    {
        /// <summary>
        /// Whether <paramref name="type"/> is an interface or class that code in the assembly of
        /// <paramref name="compilation"/> can implement or inherit, and that has members to set up.
        /// </summary>
        public static bool IsRecursive(ITypeSymbol type, Compilation compilation)
        {
            if (type is not INamedTypeSymbol named || !compilation.IsSymbolAccessibleWithin(named, compilation.Assembly))
                return false;

            return named.TypeKind switch
            {
                TypeKind.Interface => CanImplement(named, compilation) && named.AllInterfaces.All(x => CanImplement(x, compilation)),
                TypeKind.Class => !named.IsSealed && !named.IsStatic && !IsExcluded(named) &&
                    named.InstanceConstructors.Any(x => x.Parameters.IsEmpty && IsInheritable(x, compilation)) &&
                    HasOverridableMembers(named, compilation),
                _ => false,
            };
        }

        static bool IsExcluded(INamedTypeSymbol type)
        {
            if (type.SpecialType is SpecialType.System_Object or SpecialType.System_Delegate or SpecialType.System_MulticastDelegate or
                SpecialType.System_Array or SpecialType.System_Enum or SpecialType.System_ValueType)
                return true;

            // Tasks have their own Returns overloads, which take the result of the task.
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (current is { Name: "Task", ContainingNamespace: { Name: "Tasks", ContainingNamespace: { Name: "Threading", ContainingNamespace.Name: "System" } } })
                    return true;
            }

            return false;
        }

        static bool CanImplement(INamedTypeSymbol iface, Compilation compilation)
            => iface.GetMembers().All(x => !x.IsAbstract || (!x.IsStatic && compilation.IsSymbolAccessibleWithin(x, compilation.Assembly)));

        static bool HasOverridableMembers(INamedTypeSymbol type, Compilation compilation)
        {
            var found = false;
            for (var current = type; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    if (member.IsStatic || member is not (IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol or IEventSymbol))
                        continue;

                    var inheritable = IsInheritable(member, compilation);
                    // An abstract member that can't be overridden makes the class impossible to inherit.
                    if (member.IsAbstract && !inheritable)
                        return false;

                    found |= inheritable && !member.IsSealed && (member.IsAbstract || member.IsVirtual || member.IsOverride) && !OverridesObject(member);
                }
            }

            return found;
        }

        static bool OverridesObject(ISymbol member)
        {
            var method = member as IMethodSymbol;
            while (method?.OverriddenMethod is { } overridden)
                method = overridden;

            return method?.ContainingType.SpecialType == SpecialType.System_Object;
        }

        static bool IsInheritable(ISymbol member, Compilation compilation) => member.DeclaredAccessibility switch
        {
            Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
            Accessibility.Internal or Accessibility.ProtectedAndInternal =>
                SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, compilation.Assembly) ||
                member.ContainingAssembly.GivesAccessTo(compilation.Assembly),
            _ => false,
        };
    }
}
