using System.Linq;
using Microsoft.CodeAnalysis;
using Moq.Discovery;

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
        public static bool IsRecursive(ITypeSymbol type, Compilation compilation, SetupAccess access)
        {
            if (type is not INamedTypeSymbol named || !compilation.IsSymbolAccessibleWithin(named, compilation.Assembly))
                return false;

            return named.TypeKind switch
            {
                TypeKind.Interface => CanImplement(named, compilation) && named.AllInterfaces.All(x => CanImplement(x, compilation)),
                TypeKind.Class => !named.IsSealed && !named.IsStatic && !IsExcluded(named) &&
                    access.HasAccessibleParameterlessConstructor(named) &&
                    (!named.IsAbstract || CanDerive(named, access)) &&
                    access.Proxy.GetOverridableMembers(named).Any(member => !OverridesObject(member)),
                _ => false,
            };
        }

        /// <summary>
        /// Gets the result of <paramref name="type"/> if it is a <c>Task&lt;TResult&gt;</c> or a <c>ValueTask&lt;TResult&gt;</c>.
        /// </summary>
        public static ITypeSymbol? GetTaskResult(ITypeSymbol type)
            => type is INamedTypeSymbol { Name: "Task" or "ValueTask", TypeArguments: { Length: 1 } arguments } named && IsInTasks(named)
                ? arguments[0] : null;

        static bool IsInTasks(INamedTypeSymbol type)
            => type is { ContainingType: null, ContainingNamespace: { Name: "Tasks", ContainingNamespace: { Name: "Threading", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } } };

        static bool IsExcluded(INamedTypeSymbol type)
        {
            if (type.SpecialType is SpecialType.System_Object or SpecialType.System_Delegate or SpecialType.System_MulticastDelegate or
                SpecialType.System_Array or SpecialType.System_Enum or SpecialType.System_ValueType)
                return true;

            // Tasks have their own Returns overloads, which take the result of the task.
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (current.Name == "Task" && IsInTasks(current))
                    return true;
            }

            return false;
        }

        static bool CanImplement(INamedTypeSymbol iface, Compilation compilation)
            => iface.GetMembers().All(x => !x.IsAbstract || (!x.IsStatic && compilation.IsSymbolAccessibleWithin(x, compilation.Assembly)));

        // An abstract member the proxy cannot implement prevents construction even when
        // other members are overridable. Stunts omits inaccessible members from its result.
        static bool CanDerive(INamedTypeSymbol type, SetupAccess access)
        {
            for (var current = type; current is { IsAbstract: true }; current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    if (member.IsAbstract && !member.IsStatic &&
                        member is IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol or IEventSymbol &&
                        !access.Proxy.CanOverride(member))
                        return false;
                }
            }

            return true;
        }

        static bool OverridesObject(ISymbol member)
        {
            var method = member as IMethodSymbol;
            while (method?.OverriddenMethod is { } overridden)
                method = overridden;

            return method?.ContainingType.SpecialType == SpecialType.System_Object;
        }
    }
}
