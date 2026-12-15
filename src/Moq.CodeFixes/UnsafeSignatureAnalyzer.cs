using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Moq.CodeFixes
{
    /// <summary>
    /// Reports when a mock generator signature uses a ref struct or pointer while
    /// compile-time stunts or unsafe blocks are off.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
    public class UnsafeSignatureAnalyzer : DiagnosticAnalyzer
    {
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
            => ImmutableArray.Create(MockDiagnostics.UnsafeSignature);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (CompileTimeStuntsAndUnsafe(start.Options.AnalyzerConfigOptionsProvider.GlobalOptions))
                    return;

                if (start.Compilation.GetTypeByMetadataName(typeof(MockGeneratorAttribute).FullName!) is not { } generator)
                    return;

                var isGeneratorCache = new ConcurrentDictionary<IMethodSymbol, bool>(SymbolEqualityComparer.Default);
                var unsafeMemberCache = new ConcurrentDictionary<INamedTypeSymbol, ISymbol?>(SymbolEqualityComparer.Default);

                bool IsGenerator(IMethodSymbol method) => isGeneratorCache.GetOrAdd(
                    method.OriginalDefinition,
                    def => HasGenerator(def, generator) ||
                        (def.MethodKind == MethodKind.Constructor && HasGenerator(def.ContainingType.OriginalDefinition, generator)));

                start.RegisterOperationAction(context =>
                {
                    var invocation = (IInvocationOperation)context.Operation;
                    var method = invocation.TargetMethod;
                    if (!method.TypeArguments.IsEmpty && IsGenerator(method))
                        AnalyzeTypes(context, method.TypeArguments, unsafeMemberCache);
                }, OperationKind.Invocation);

                start.RegisterOperationAction(context =>
                {
                    var creation = (IObjectCreationOperation)context.Operation;
                    if (creation.Constructor is { ContainingType.TypeArguments.IsEmpty: false } constructor && IsGenerator(constructor))
                        AnalyzeTypes(context, constructor.ContainingType.TypeArguments, unsafeMemberCache);
                }, OperationKind.ObjectCreation);
            });
        }

        static bool HasGenerator(ISymbol symbol, INamedTypeSymbol generator)
        {
            var attrs = symbol.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, generator))
                    return true;
            }

            return false;
        }

        static void AnalyzeTypes(
            OperationAnalysisContext context,
            ImmutableArray<ITypeSymbol> types,
            ConcurrentDictionary<INamedTypeSymbol, ISymbol?> unsafeMemberCache)
        {
            var assembly = context.Compilation.Assembly;
            for (var i = 0; i < types.Length; i++)
            {
                if (types[i] is not INamedTypeSymbol named || named.TypeKind == TypeKind.Error)
                    continue;

                if (unsafeMemberCache.GetOrAdd(named, type => UnsafeMember(type, assembly)) is not { } member)
                    continue;

                context.ReportDiagnostic(Diagnostic.Create(
                    MockDiagnostics.UnsafeSignature,
                    context.Operation.Syntax.GetLocation(),
                    member.ContainingType.Name,
                    member.Name));
                return;
            }
        }

        static bool CompileTimeStuntsAndUnsafe(AnalyzerConfigOptions options)
            => IsTrue(options, "build_property.EnableCompileTimeStunts") &&
               IsTrue(options, "build_property.AllowUnsafeBlocks");

        static bool IsTrue(AnalyzerConfigOptions options, string name)
            => options.TryGetValue(name, out var value) &&
               string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

        static ISymbol? UnsafeMember(INamedTypeSymbol type, IAssemblySymbol assembly)
        {
            if (type.TypeKind == TypeKind.Interface)
            {
                if (FindUnsafeInterfaceMember(type) is { } direct)
                    return direct;

                var allInterfaces = type.AllInterfaces;
                for (var i = 0; i < allInterfaces.Length; i++)
                {
                    if (FindUnsafeInterfaceMember(allInterfaces[i]) is { } inherited)
                        return inherited;
                }

                return null;
            }

            var overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            for (var current = type; current != null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
            {
                var members = current.GetMembers();
                for (var i = 0; i < members.Length; i++)
                {
                    var member = members[i];
                    if (Overridden(member) is ISymbol previous)
                        overridden.Add(previous);
                    if (overridden.Contains(member))
                        continue;
                    if (IsOverridable(member, assembly) && UsesUnsafe(member))
                        return member;
                }
            }

            var interfaces = type.AllInterfaces;
            for (var i = 0; i < interfaces.Length; i++)
            {
                var members = interfaces[i].GetMembers();
                for (var m = 0; m < members.Length; m++)
                {
                    var member = members[m];
                    if (!IsInterfaceMember(member) || !UsesUnsafe(member))
                        continue;

                    var implementation = type.FindImplementationForInterfaceMember(member);
                    if (implementation == null || implementation.ContainingType.TypeKind == TypeKind.Interface)
                        return member;
                }
            }

            return null;
        }

        static ISymbol? FindUnsafeInterfaceMember(INamedTypeSymbol iface)
        {
            var members = iface.GetMembers();
            for (var i = 0; i < members.Length; i++)
            {
                var member = members[i];
                if (IsInterfaceMember(member) && UsesUnsafe(member))
                    return member;
            }

            return null;
        }

        static bool IsOverridable(ISymbol member, IAssemblySymbol assembly)
            => IsCallable(member) &&
               !member.IsSealed &&
               (member.IsAbstract || member.IsVirtual || member.IsOverride) &&
               Accessible(member, assembly);

        static bool IsInterfaceMember(ISymbol member)
            => IsCallable(member) && !IsExplicit(member);

        static bool IsCallable(ISymbol member)
        {
            if (member.IsStatic || member.IsImplicitlyDeclared)
                return false;

            if (member is IMethodSymbol method)
                return method.MethodKind == MethodKind.Ordinary && method.CanBeReferencedByName;

            return member is IPropertySymbol or IEventSymbol;
        }

        static bool IsExplicit(ISymbol member) => member switch
        {
            IMethodSymbol method => method.ExplicitInterfaceImplementations.Length > 0,
            IPropertySymbol property => property.ExplicitInterfaceImplementations.Length > 0,
            IEventSymbol symbol => symbol.ExplicitInterfaceImplementations.Length > 0,
            _ => false,
        };

        static bool Accessible(ISymbol member, IAssemblySymbol assembly)
        {
            switch (member.DeclaredAccessibility)
            {
                case Accessibility.Public:
                case Accessibility.Protected:
                case Accessibility.ProtectedOrInternal:
                    return true;
                case Accessibility.Internal:
                    return member.ContainingAssembly.GivesAccessTo(assembly);
                case Accessibility.ProtectedAndInternal:
                    return SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, assembly);
                default:
                    return false;
            }
        }

        static ISymbol? Overridden(ISymbol member) => member switch
        {
            IMethodSymbol method => method.OverriddenMethod,
            IPropertySymbol property => property.OverriddenProperty,
            IEventSymbol symbol => symbol.OverriddenEvent,
            _ => null,
        };

        static bool UsesUnsafe(ISymbol member)
        {
            switch (member)
            {
                case IMethodSymbol method:
                    if (IsUnsafe(method.ReturnType))
                        return true;
                    return AnyUnsafe(method.Parameters);
                case IPropertySymbol property:
                    if (IsUnsafe(property.Type))
                        return true;
                    return AnyUnsafe(property.Parameters);
                case IEventSymbol symbol:
                    return IsUnsafe(symbol.Type);
                default:
                    return false;
            }
        }

        static bool AnyUnsafe(ImmutableArray<IParameterSymbol> parameters)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                if (IsUnsafe(parameters[i].Type))
                    return true;
            }

            return false;
        }

        static bool IsUnsafe(ITypeSymbol type)
        {
            if (type.IsRefLikeType || type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
                return true;

            if (type is IArrayTypeSymbol array)
                return IsUnsafe(array.ElementType);

            if (type is INamedTypeSymbol named)
            {
                var args = named.TypeArguments;
                for (var i = 0; i < args.Length; i++)
                {
                    if (IsUnsafe(args[i]))
                        return true;
                }
            }

            return false;
        }
    }
}
