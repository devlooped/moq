using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using Microsoft.CodeAnalysis;

namespace Moq
{
    readonly struct GeneratorNames
    {
        public static readonly GeneratorNames Empty = new(ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);

        public GeneratorNames(ImmutableArray<string> methodNames, ImmutableArray<string> typeNames)
        {
            MethodNames = methodNames;
            TypeNames = typeNames;
        }

        public ImmutableArray<string> MethodNames { get; }

        public ImmutableArray<string> TypeNames { get; }
    }

    /// <summary>
    /// Scans referenced assemblies for methods and generic types/constructors annotated with
    /// the generator attribute, reading PE metadata directly and caching results per module MVID.
    /// </summary>
    static class GeneratorMetadataScanner
    {
        static readonly ConcurrentDictionary<(Guid Mvid, string AttrNamespace, string AttrName, bool IncludeInternals), GeneratorNames> peCache = new();

        public static void AddReferencedNames(
            Compilation compilation,
            INamedTypeSymbol generatorAttribute,
            HashSet<string> methodNames,
            HashSet<string> typeNames)
        {
            var attrAssembly = generatorAttribute.ContainingAssembly.Name;
            var attrNamespace = generatorAttribute.ContainingNamespace is { IsGlobalNamespace: false } ns
                ? ns.ToDisplayString()
                : string.Empty;
            var attrName = generatorAttribute.MetadataName;

            foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                var includeInternals = assembly.GivesAccessTo(compilation.Assembly);
                switch (compilation.GetMetadataReference(assembly))
                {
                    case PortableExecutableReference pe:
                        if (!TryAddFromPe(pe, attrAssembly, attrNamespace, attrName, includeInternals, methodNames, typeNames))
                            AddFromSymbols(assembly, generatorAttribute, includeInternals, methodNames, typeNames);
                        break;
                    case CompilationReference source:
                        if (source.Compilation.AssemblyName == attrAssembly ||
                            source.Compilation.ReferencedAssemblyNames.Any(identity => identity.Name == attrAssembly))
                        {
                            AddFromSymbols(assembly, generatorAttribute, includeInternals, methodNames, typeNames);
                        }
                        break;
                    default:
                        AddFromSymbols(assembly, generatorAttribute, includeInternals, methodNames, typeNames);
                        break;
                }
            }
        }

        static bool TryAddFromPe(
            PortableExecutableReference pe,
            string attrAssembly,
            string attrNamespace,
            string attrName,
            bool includeInternals,
            HashSet<string> methodNames,
            HashSet<string> typeNames)
        {
            if (pe.GetMetadata() is not AssemblyMetadata metadata)
                return false;

            foreach (var module in metadata.GetModules())
            {
                var reader = module.GetMetadataReader();
                var mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
                var cached = peCache.GetOrAdd(
                    (mvid, attrNamespace, attrName, includeInternals),
                    _ => ScanPeModule(reader, attrAssembly, attrNamespace, attrName, includeInternals));

                for (var i = 0; i < cached.MethodNames.Length; i++)
                    methodNames.Add(cached.MethodNames[i]);
                for (var i = 0; i < cached.TypeNames.Length; i++)
                    typeNames.Add(cached.TypeNames[i]);
            }

            return true;
        }

        static GeneratorNames ScanPeModule(
            MetadataReader reader,
            string attrAssembly,
            string attrNamespace,
            string attrName,
            bool includeInternals)
        {
            var referencesAttrAssembly = reader.IsAssembly &&
                reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, attrAssembly);
            if (!referencesAttrAssembly)
            {
                foreach (var handle in reader.AssemblyReferences)
                {
                    if (reader.StringComparer.Equals(reader.GetAssemblyReference(handle).Name, attrAssembly))
                    {
                        referencesAttrAssembly = true;
                        break;
                    }
                }
            }

            if (!referencesAttrAssembly)
                return GeneratorNames.Empty;

            HashSet<EntityHandle>? attributeTypes = null;
            foreach (var handle in reader.TypeReferences)
            {
                var typeRef = reader.GetTypeReference(handle);
                if (typeRef.ResolutionScope.Kind != HandleKind.TypeReference &&
                    reader.StringComparer.Equals(typeRef.Name, attrName) &&
                    reader.StringComparer.Equals(typeRef.Namespace, attrNamespace))
                {
                    (attributeTypes ??= new HashSet<EntityHandle>()).Add(handle);
                }
            }

            HashSet<EntityHandle>? ctorHandles = null;
            foreach (var handle in reader.TypeDefinitions)
            {
                var typeDef = reader.GetTypeDefinition(handle);
                if (!typeDef.IsNested &&
                    reader.StringComparer.Equals(typeDef.Name, attrName) &&
                    reader.StringComparer.Equals(typeDef.Namespace, attrNamespace))
                {
                    (attributeTypes ??= new HashSet<EntityHandle>()).Add(handle);
                    foreach (var methodHandle in typeDef.GetMethods())
                    {
                        var method = reader.GetMethodDefinition(methodHandle);
                        if (reader.StringComparer.Equals(method.Name, ".ctor"))
                            (ctorHandles ??= new HashSet<EntityHandle>()).Add(methodHandle);
                    }
                }
            }

            if (attributeTypes == null)
                return GeneratorNames.Empty;

            foreach (var handle in reader.MemberReferences)
            {
                var memberRef = reader.GetMemberReference(handle);
                if (attributeTypes.Contains(memberRef.Parent) &&
                    reader.StringComparer.Equals(memberRef.Name, ".ctor"))
                {
                    (ctorHandles ??= new HashSet<EntityHandle>()).Add(handle);
                }
            }

            if (ctorHandles == null)
                return GeneratorNames.Empty;

            HashSet<string>? methods = null;
            HashSet<string>? types = null;
            foreach (var caHandle in reader.CustomAttributes)
            {
                var ca = reader.GetCustomAttribute(caHandle);
                if (!ctorHandles.Contains(ca.Constructor))
                    continue;

                if (ca.Parent.Kind == HandleKind.MethodDefinition)
                {
                    var method = reader.GetMethodDefinition((MethodDefinitionHandle)ca.Parent);
                    if (!IsAccessibleMethod(reader, method, includeInternals))
                        continue;

                    if (reader.StringComparer.Equals(method.Name, ".ctor"))
                    {
                        var declaring = reader.GetTypeDefinition(method.GetDeclaringType());
                        if (declaring.GetGenericParameters().Count > 0)
                            (types ??= new HashSet<string>(StringComparer.Ordinal)).Add(StripArity(reader.GetString(declaring.Name)));
                    }
                    else
                    {
                        (methods ??= new HashSet<string>(StringComparer.Ordinal)).Add(reader.GetString(method.Name));
                    }
                }
                else if (ca.Parent.Kind == HandleKind.TypeDefinition)
                {
                    var typeHandle = (TypeDefinitionHandle)ca.Parent;
                    var typeDef = reader.GetTypeDefinition(typeHandle);
                    if (typeDef.GetGenericParameters().Count > 0 && IsAccessibleType(reader, typeHandle, includeInternals))
                        (types ??= new HashSet<string>(StringComparer.Ordinal)).Add(StripArity(reader.GetString(typeDef.Name)));
                }
            }

            return new GeneratorNames(
                methods == null ? ImmutableArray<string>.Empty : methods.ToImmutableArray(),
                types == null ? ImmutableArray<string>.Empty : types.ToImmutableArray());
        }

        static bool IsAccessibleMethod(MetadataReader reader, MethodDefinition method, bool includeInternals)
        {
            var access = method.Attributes & MethodAttributes.MemberAccessMask;
            if (access is not (MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem))
            {
                if (!includeInternals || access is not (MethodAttributes.Assembly or MethodAttributes.FamANDAssem))
                    return false;
            }

            return IsAccessibleType(reader, method.GetDeclaringType(), includeInternals);
        }

        static bool IsAccessibleType(MetadataReader reader, TypeDefinitionHandle typeHandle, bool includeInternals)
        {
            while (!typeHandle.IsNil)
            {
                var typeDef = reader.GetTypeDefinition(typeHandle);
                var vis = typeDef.Attributes & TypeAttributes.VisibilityMask;
                if (typeDef.IsNested)
                {
                    if (vis is not (TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem))
                    {
                        if (!includeInternals || vis is not (TypeAttributes.NestedAssembly or TypeAttributes.NestedFamANDAssem))
                            return false;
                    }

                    typeHandle = typeDef.GetDeclaringType();
                }
                else
                {
                    if (vis != TypeAttributes.Public && (!includeInternals || vis != TypeAttributes.NotPublic))
                        return false;
                    break;
                }
            }

            return true;
        }

        static void AddFromSymbols(
            IAssemblySymbol assembly,
            INamedTypeSymbol generatorAttribute,
            bool includeInternals,
            HashSet<string> methodNames,
            HashSet<string> typeNames)
        {
            var stack = new Stack<INamespaceOrTypeSymbol>();
            stack.Push(assembly.GlobalNamespace);
            while (stack.Count > 0)
            {
                foreach (var member in stack.Pop().GetMembers())
                {
                    switch (member)
                    {
                        case INamespaceSymbol space:
                            stack.Push(space);
                            break;
                        case INamedTypeSymbol type:
                            if (!IsAccessibleSymbol(type, includeInternals))
                                break;

                            stack.Push(type);
                            if (type.IsGenericType && HasAttribute(type, generatorAttribute))
                                typeNames.Add(type.Name);

                            foreach (var typeMember in type.GetMembers())
                            {
                                if (typeMember is not IMethodSymbol method || !IsAccessibleSymbol(method, includeInternals))
                                    continue;

                                if (method.MethodKind == MethodKind.Constructor)
                                {
                                    if (type.IsGenericType && HasAttribute(method, generatorAttribute))
                                        typeNames.Add(type.Name);
                                }
                                else if (HasAttribute(method, generatorAttribute))
                                {
                                    methodNames.Add(method.Name);
                                }
                            }

                            break;
                    }
                }
            }
        }

        static bool HasAttribute(ISymbol symbol, INamedTypeSymbol attributeClass)
        {
            var attrs = symbol.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, attributeClass))
                    return true;
            }

            return false;
        }

        static bool IsAccessibleSymbol(ISymbol symbol, bool includeInternals) => symbol.DeclaredAccessibility switch
        {
            Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
            Accessibility.Internal or Accessibility.ProtectedAndInternal => includeInternals,
            _ => false,
        };

        static string StripArity(string metadataName)
        {
            var tick = metadataName.IndexOf('`');
            return tick < 0 ? metadataName : metadataName.Substring(0, tick);
        }
    }
}
