using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Moq.CodeAnalysis
{
    /// <summary>
    /// The generated source for the setup extensions of a single mocked type.
    /// </summary>
    record MockSetup(string HintName, string Source);

    /// <summary>
    /// Identifies a mocked type by its documentation comment ID and the assembly 
    /// that defines it, since the ID alone may match types in other assemblies.
    /// </summary>
    record MockedType(string Id, string Assembly);

    static class MockSetupRenderer
    {
        const string ClassName = "MockSetupExtensions";
        const string Factory = "global::Moq.Sdk.SetupFactory";
        const string Setup = "global::Moq.ISetup";
        const string PropertySetup = "global::Moq.IPropertySetup";

        /// <summary>
        /// Maximum number of parameters supported by <see cref="Func{TResult}"/> and <see cref="Action"/>.
        /// </summary>
        const int MaxDelegateParameters = 16;

        static readonly SymbolDisplayFormat typeFormat = SymbolDisplayFormat.FullyQualifiedFormat
            .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        static readonly SymbolDisplayFormat keyFormat = SymbolDisplayFormat.FullyQualifiedFormat;

        static readonly SymbolDisplayFormat docFormat = SymbolDisplayFormat.CSharpShortErrorMessageFormat;

        [ThreadStatic]
        static BuilderPool? threadBuilders;

        sealed class BuilderPool
        {
            public readonly StringBuilder Members = new(2048);
            public readonly StringBuilder Delegates = new(256);
            public readonly StringBuilder Source = new(2048);
            public readonly StringBuilder Scratch = new(256);
        }

        static BuilderPool AcquireBuilders()
        {
            var pool = threadBuilders ??= new BuilderPool();
            ResetBuilder(pool.Members, 2048);
            ResetBuilder(pool.Delegates, 256);
            ResetBuilder(pool.Source, 2048);
            ResetBuilder(pool.Scratch, 256);
            return pool;
        }

        static void ResetBuilder(StringBuilder sb, int defaultCapacity)
        {
            sb.Clear();
            if (sb.Capacity > 256 * 1024)
                sb.Capacity = defaultCapacity;
        }

        sealed class RenderContext
        {
            public RenderContext(Compilation compilation, INamedTypeSymbol mockType, bool indexers)
            {
                Compilation = compilation;
                Indexers = indexers;
                Reserved = GetReserved(compilation, mockType);
            }

            public Compilation Compilation { get; }

            public bool Indexers { get; }

            public HashSet<string> Reserved { get; }

            public ConcurrentDictionary<ITypeSymbol, string> TypeNames { get; } = new(SymbolEqualityComparer.IncludeNullability);

            public ConcurrentDictionary<ITypeSymbol, string> KeyNames { get; } = new(SymbolEqualityComparer.Default);

            public ConcurrentDictionary<ISymbol, string> DocNames { get; } = new(SymbolEqualityComparer.Default);

            public ConcurrentDictionary<IAssemblySymbol, string> AssemblyNames { get; } = new(SymbolEqualityComparer.Default);

            public string FormatType(ITypeSymbol type)
            {
                if (FastSpecialType(type, includeNullability: true) is { } special)
                    return special;

                return TypeNames.GetOrAdd(type, static t => t.ToDisplayString(typeFormat));
            }

            public string FormatKey(ITypeSymbol type)
            {
                if (FastSpecialType(type, includeNullability: false) is { } special)
                    return special;

                return KeyNames.GetOrAdd(type, static t => t.ToDisplayString(keyFormat));
            }

            public string FormatDoc(ISymbol symbol)
                => DocNames.GetOrAdd(symbol, static s => s.ToDisplayString(docFormat));

            public string GetAssemblyName(IAssemblySymbol assembly)
                => AssemblyNames.GetOrAdd(assembly, static a => a.Identity.GetDisplayName());
        }

        public static EquatableArray<MockSetup> RenderBatch(
            Compilation compilation,
            ImmutableArray<MockedType> mockedTypes,
            int languageVersion,
            CancellationToken cancellation)
        {
            if (mockedTypes.IsEmpty)
                return EquatableArray<MockSetup>.Empty;

            if (compilation.GetTypeByMetadataName("Moq.IMock`1") is not { } mockType ||
                compilation.GetTypeByMetadataName("Moq.Sdk.SetupFactory") is null)
                return EquatableArray<MockSetup>.Empty;

            var ctx = new RenderContext(compilation, mockType, languageVersion > MockSetupGenerator.ExtensionMembersVersion);
            var rendered = new MockSetup?[mockedTypes.Length];

            if (mockedTypes.Length >= 8)
            {
                var parallel = new ParallelOptions { CancellationToken = cancellation };
                Parallel.For(0, mockedTypes.Length, parallel, i =>
                    rendered[i] = RenderCore(ctx, mockedTypes[i], cancellation));
            }
            else
            {
                for (var i = 0; i < mockedTypes.Length; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    rendered[i] = RenderCore(ctx, mockedTypes[i], cancellation);
                }
            }

            var count = 0;
            for (var i = 0; i < rendered.Length; i++)
            {
                if (rendered[i] is not null)
                    count++;
            }

            if (count == 0)
                return EquatableArray<MockSetup>.Empty;

            var builder = ImmutableArray.CreateBuilder<MockSetup>(count);
            for (var i = 0; i < rendered.Length; i++)
            {
                if (rendered[i] is { } setup)
                    builder.Add(setup);
            }

            return new EquatableArray<MockSetup>(builder.MoveToImmutable());
        }

        public static MockSetup? Render(Compilation compilation, MockedType mocked, int languageVersion, CancellationToken cancellation)
        {
            if (compilation.GetTypeByMetadataName("Moq.IMock`1") is not { } mockType ||
                compilation.GetTypeByMetadataName("Moq.Sdk.SetupFactory") is null)
                return null;

            var ctx = new RenderContext(compilation, mockType, languageVersion > MockSetupGenerator.ExtensionMembersVersion);
            return RenderCore(ctx, mocked, cancellation);
        }

        static MockSetup? RenderCore(RenderContext ctx, MockedType mocked, CancellationToken cancellation)
        {
            if (ResolveType(ctx, mocked) is not { } type ||
                !ctx.Compilation.IsSymbolAccessibleWithin(type, ctx.Compilation.Assembly))
                return null;

            var name = GetSafeName(mocked.Id);
            var source = new TypeRenderer(ctx, type, name, cancellation).Render();

            return source is null ? null : new MockSetup($"{ClassName}.{name}.g.cs", source);
        }

        static INamedTypeSymbol? ResolveType(RenderContext ctx, MockedType mocked)
        {
            // Fast path: non-generic top-level types resolve in O(1) via GetTypeByMetadataName,
            // avoiding DocumentationCommentId's full symbol scan.
            if (mocked.Id.StartsWith("T:", StringComparison.Ordinal) && mocked.Id.IndexOf('{') < 0)
            {
                var metadataName = mocked.Id.Substring(2);
                if (ctx.Compilation.GetTypeByMetadataName(metadataName) is { } direct &&
                    ctx.GetAssemblyName(direct.ContainingAssembly) == mocked.Assembly)
                {
                    return direct;
                }
            }

            var symbols = DocumentationCommentId.GetSymbolsForReferenceId(mocked.Id, ctx.Compilation);
            for (var i = 0; i < symbols.Length; i++)
            {
                if (symbols[i] is INamedTypeSymbol named &&
                    ctx.GetAssemblyName(named.ContainingAssembly) == mocked.Assembly)
                {
                    return named;
                }
            }

            return null;
        }

        static string? FastSpecialType(ITypeSymbol type, bool includeNullability)
        {
            if (includeNullability && type.NullableAnnotation == NullableAnnotation.Annotated && type.IsReferenceType)
            {
                return type.SpecialType switch
                {
                    SpecialType.System_Object => "object?",
                    SpecialType.System_String => "string?",
                    _ => null,
                };
            }

            return type.SpecialType switch
            {
                SpecialType.System_Object => "object",
                SpecialType.System_Void => "void",
                SpecialType.System_Boolean => "bool",
                SpecialType.System_Char => "char",
                SpecialType.System_SByte => "sbyte",
                SpecialType.System_Byte => "byte",
                SpecialType.System_Int16 => "short",
                SpecialType.System_UInt16 => "ushort",
                SpecialType.System_Int32 => "int",
                SpecialType.System_UInt32 => "uint",
                SpecialType.System_Int64 => "long",
                SpecialType.System_UInt64 => "ulong",
                SpecialType.System_Decimal => "decimal",
                SpecialType.System_Single => "float",
                SpecialType.System_Double => "double",
                SpecialType.System_String => "string",
                _ => null,
            };
        }

        enum MemberKind { Method, Property }

        struct TypeRenderer
        {
            readonly RenderContext ctx;
            readonly Compilation compilation;
            readonly INamedTypeSymbol type;
            readonly string typeName;
            readonly string delegatesClass;
            readonly HashSet<string> reserved;
            readonly bool indexers;
            readonly CancellationToken cancellation;
            readonly HashSet<string> signatures;
            readonly Dictionary<string, MemberKind> names;
            readonly HashSet<string> delegateNames;
            readonly StringBuilder members;
            readonly StringBuilder delegates;
            readonly StringBuilder source;
            readonly StringBuilder scratch;
            string self;

            public TypeRenderer(RenderContext ctx, INamedTypeSymbol type, string safeName, CancellationToken cancellation)
            {
                this.ctx = ctx;
                compilation = ctx.Compilation;
                this.type = type;
                typeName = ctx.FormatType(type);
                delegatesClass = safeName.Replace('.', '_').Replace('-', '_');
                reserved = ctx.Reserved;
                indexers = ctx.Indexers;
                this.cancellation = cancellation;
                signatures = new HashSet<string>(StringComparer.Ordinal);
                names = new Dictionary<string, MemberKind>(StringComparer.Ordinal);
                delegateNames = new HashSet<string>(StringComparer.Ordinal);
                var pool = AcquireBuilders();
                members = pool.Members;
                delegates = pool.Delegates;
                source = pool.Source;
                scratch = pool.Scratch;
                self = "mock";
            }

            public string? Render()
            {
                var rawMembers = GetMembers(type);
                var candidates = new List<(ISymbol Member, AttributeData? Obsolete)>(rawMembers.Count);
                HashSet<string>? paramNames = null;

                for (var i = 0; i < rawMembers.Count; i++)
                {
                    var member = rawMembers[i];
                    if (member.IsStatic)
                        continue;
                    if (member.IsImplicitlyDeclared && member is not IMethodSymbol { MethodKind: MethodKind.DelegateInvoke })
                        continue;

                    var obsolete = FindObsolete(member);
                    if (IsObsoleteError(obsolete) || !IsAccessible(member))
                        continue;

                    candidates.Add((member, obsolete));
                    CollectParameterNames(member, ref paramNames);
                }

                if (candidates.Count == 0)
                    return null;

                // The receiver parameter is in scope for all extension members, so it can't clash with any of their parameters.
                self = paramNames != null && paramNames.Contains("mock")
                    ? Escape(Unique("mock", paramNames))
                    : "mock";

                List<(IEventSymbol Event, AttributeData? Obsolete)>? events = null;

                for (var i = 0; i < candidates.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var (member, obsolete) = candidates[i];

                    if (member is IEventSymbol ev)
                    {
                        (events ??= new List<(IEventSymbol, AttributeData?)>(2)).Add((ev, obsolete));
                        continue;
                    }

                    // Members inherited from other types are invoked through a cast to avoid ambiguities and hiding.
                    var cast = type.TypeKind == TypeKind.Delegate || SymbolEqualityComparer.Default.Equals(member.ContainingType, type)
                        ? null
                        : ctx.FormatType(member.ContainingType);

                    switch (member)
                    {
                        case IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.DelegateInvoke } method:
                            RenderMethod(method, cast, obsolete);
                            break;
                        case IPropertySymbol { IsIndexer: false } property:
                            RenderProperty(property, cast, obsolete);
                            break;
                        case IPropertySymbol { IsIndexer: true } property:
                            RenderIndexer(property, cast, obsolete);
                            break;
                    }
                }

                // Events are rendered last since their raise methods are skipped if they collide with other members.
                if (events != null)
                {
                    for (var i = 0; i < events.Count; i++)
                        RenderRaise(events[i].Event, events[i].Obsolete);
                }

                if (members.Length == 0)
                    return null;

                while (members.Length > 0 && members[members.Length - 1] == '\n')
                    members.Length--;

                source
                    .Append("// <auto-generated/>\n")
                    .Append("#nullable enable\n")
                    .Append("#pragma warning disable CS0612, CS0618\n")
                    .Append('\n')
                    .Append("namespace Moq\n")
                    .Append("{\n")
                    .Append("    static partial class ").Append(ClassName).Append('\n')
                    .Append("    {\n")
                    .Append("        extension(global::Moq.IMock<").Append(typeName).Append("> ").Append(self).Append(")\n")
                    .Append("        {\n")
                    .Append(members).Append('\n')
                    .Append("        }\n");

                if (delegates.Length > 0)
                {
                    source
                        .Append('\n')
                        .Append("        /// <summary>\n")
                        .Append("        /// Delegates for setting up members of <c>");
                    AppendEscapedXml(source, ctx.FormatDoc(type));
                    source
                        .Append("</c> that can't be represented with <c>Func</c> or <c>Action</c>.\n")
                        .Append("        /// </summary>\n")
                        .Append("        public static class ").Append(delegatesClass).Append('\n')
                        .Append("        {\n")
                        .Append(delegates)
                        .Append("        }\n");
                }

                return source
                    .Append("    }\n")
                    .Append("}\n")
                    .ToString();
            }

            void RenderMethod(IMethodSymbol method, string? cast, AttributeData? obsolete)
            {
                if (reserved.Contains(method.Name) ||
                    (names.TryGetValue(method.Name, out var kind) && kind != MemberKind.Method) ||
                    method.ReturnsByRef || method.ReturnsByRefReadonly)
                    return;

                var typeParams = method.TypeParameters;
                for (var i = 0; i < typeParams.Length; i++)
                {
                    if (typeParams[i].AllowsRefLikeType)
                        return;
                }

                if (!IsSupported(method.ReturnType))
                    return;

                var parameters = method.Parameters;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (!IsSupported(parameters[i].Type))
                        return;
                }

                var sigKey = BuildMethodSignatureKey(method.Name, typeParams.Length, parameters);
                if (!signatures.Add(sigKey))
                    return;

                names[method.Name] = MemberKind.Method;

                var name = Escape(method.Name);
                var typeParameters = typeParams.Length == 0 ? "" : FormatTypeParameters(typeParams);
                var constraints = typeParams.Length == 0 ? "" : RenderConstraints(typeParams);
                var setup = SetupType(method, typeParameters, constraints);

                AppendMethodDocs(method, obsolete);
                members.Append("            public ").Append(setup).Append(' ').Append(name).Append(typeParameters).Append('(');
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        members.Append(", ");
                    AppendParameter(members, parameters[i], Escape(parameters[i].Name), withDefault: true);
                }

                members.Append(')').Append(constraints).Append('\n');

                var typeArgumentsStart = Setup.Length + 1;
                var typeArgumentsLength = setup.Length - typeArgumentsStart;
                var hasRefOrOut = false;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].RefKind != RefKind.None)
                    {
                        hasRefOrOut = true;
                        break;
                    }
                }

                if (hasRefOrOut)
                {
                    var used = new HashSet<string>(StringComparer.Ordinal) { self };
                    for (var i = 0; i < parameters.Length; i++)
                        used.Add(parameters[i].Name);

                    var lambdaNames = new string[parameters.Length];
                    for (var i = 0; i < parameters.Length; i++)
                        lambdaNames[i] = Unique("moq", used, suffix: true);

                    members.Append("            {\n");
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (parameters[i].RefKind == RefKind.Out)
                            members.Append("                ").Append(Escape(parameters[i].Name)).Append(" = default!;\n");
                    }

                    members.Append("                return ").Append(Factory).Append(".Capture<")
                        .Append(setup, typeArgumentsStart, typeArgumentsLength).Append("((");
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0)
                            members.Append(", ");
                        AppendParameter(members, parameters[i], lambdaNames[i], withDefault: false);
                    }

                    members.Append(") => ");
                    AppendTarget(members, self, cast);
                    members.Append('.').Append(name).Append(typeParameters).Append('(');
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0)
                            members.Append(", ");
                        AppendArgument(members, parameters[i], lambdaNames[i]);
                    }

                    members.Append("), ");
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0)
                            members.Append(", ");
                        members.Append(Escape(parameters[i].Name));
                    }

                    members.Append(");\n")
                        .Append("            }\n");
                }
                else
                {
                    members.Append("                => ").Append(Factory).Append(".Capture<")
                        .Append(setup, typeArgumentsStart, typeArgumentsLength).Append("(() => ");
                    AppendTarget(members, self, cast);
                    members.Append('.').Append(name).Append(typeParameters).Append('(');
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0)
                            members.Append(", ");
                        AppendArgument(members, parameters[i], Escape(parameters[i].Name));
                    }

                    members.Append("));\n");
                }

                members.Append('\n');
            }

            void RenderProperty(IPropertySymbol property, string? cast, AttributeData? obsolete)
            {
                if (!CanGet(property, out var getterObsolete) || property.ReturnsByRef || property.ReturnsByRefReadonly ||
                    !IsSupported(property.Type) || reserved.Contains(property.Name) || names.ContainsKey(property.Name))
                    return;

                names[property.Name] = MemberKind.Property;

                var value = ctx.FormatType(property.Type);
                var escapedName = Escape(property.Name);
                var canSet = CanSet(property, out var setterObsolete);

                AppendDocs(property, "Sets up the <c>", "</c> property.", obsolete ?? getterObsolete ?? (canSet ? setterObsolete : null));
                if (canSet)
                {
                    members.Append("            public ").Append(PropertySetup)
                        .Append("<global::System.Func<").Append(value).Append(">, global::System.Action<").Append(value).Append(">, ").Append(value).Append("> ")
                        .Append(escapedName).Append('\n')
                        .Append("                => ").Append(Factory).Append(".Property<").Append(typeName)
                        .Append(", global::System.Func<").Append(value).Append(">, global::System.Action<").Append(value).Append(">, ").Append(value).Append(">(")
                        .Append(self).Append(", \"").Append(property.Name).Append("\", static x => _ = ");
                    AppendCast(members, "x", cast);
                    members.Append('.').Append(escapedName).Append(", static (x, value) => ");
                    AppendCast(members, "x", cast);
                    members.Append('.').Append(escapedName).Append(" = value);\n");
                }
                else
                {
                    members.Append("            public ").Append(PropertySetup)
                        .Append("<global::System.Func<").Append(value).Append(">, ").Append(value).Append("> ")
                        .Append(escapedName).Append('\n')
                        .Append("                => ").Append(Factory).Append(".Property<").Append(typeName)
                        .Append(", global::System.Func<").Append(value).Append(">, ").Append(value).Append(">(")
                        .Append(self).Append(", \"").Append(property.Name).Append("\", static x => _ = ");
                    AppendCast(members, "x", cast);
                    members.Append('.').Append(escapedName).Append(");\n");
                }

                members.Append('\n');
            }

            void RenderIndexer(IPropertySymbol property, string? cast, AttributeData? obsolete)
            {
                var name = property.MetadataName;
                var parameters = property.Parameters;
                if (!CanGet(property, out var getterObsolete) || property.ReturnsByRef || property.ReturnsByRefReadonly ||
                    parameters.Length >= MaxDelegateParameters || !IsSupported(property.Type))
                    return;

                for (var i = 0; i < parameters.Length; i++)
                {
                    if (!IsSupported(parameters[i].Type))
                        return;
                }

                if (indexers)
                {
                    if (!signatures.Add(BuildIndexerSignatureKey("this[]", parameters)))
                        return;
                }
                else if (reserved.Contains(name) ||
                    (names.TryGetValue(name, out var kind) && kind != MemberKind.Method) ||
                    !signatures.Add(BuildIndexerSignatureKey(name + "`0", parameters)))
                {
                    return;
                }
                else
                {
                    names[name] = MemberKind.Method;
                }

                var parameterNames = new HashSet<string>(StringComparer.Ordinal) { self };
                for (var i = 0; i < parameters.Length; i++)
                    parameterNames.Add(parameters[i].Name);

                var x = Escape(Unique("x", parameterNames));
                var v = Escape(Unique("value", parameterNames));

                var value = ctx.FormatType(property.Type);
                var canSet = CanSet(property, out var setterObsolete);

                scratch.Clear();
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        scratch.Append(", ");
                    scratch.Append(ctx.FormatType(parameters[i].Type));
                }

                var keys = scratch.ToString();
                var getter = "global::System.Func<" + keys + ", " + value + ">";
                var setter = canSet ? "global::System.Action<" + keys + ", " + value + ">" : null;

                AppendDocs(property, "Sets up the <c>", "</c> indexer.", obsolete ?? getterObsolete ?? (canSet ? setterObsolete : null));
                members.Append("            public ").Append(PropertySetup).Append('<').Append(getter);
                if (setter != null)
                    members.Append(", ").Append(setter);
                members.Append(", ").Append(value).Append("> ");

                if (indexers)
                {
                    members.Append("this[");
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0)
                            members.Append(", ");
                        AppendParameter(members, parameters[i], Escape(parameters[i].Name), withDefault: true);
                    }

                    members.Append(']');
                }
                else
                {
                    members.Append(Escape(name)).Append('(');
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0)
                            members.Append(", ");
                        AppendParameter(members, parameters[i], Escape(parameters[i].Name), withDefault: true);
                    }

                    members.Append(')');
                }

                members.Append('\n')
                    .Append("                => ").Append(Factory).Append(".Indexer<").Append(typeName).Append(", ").Append(getter);
                if (setter != null)
                    members.Append(", ").Append(setter);

                members.Append(", ").Append(value).Append(">(")
                    .Append(self).Append(", \"").Append(name).Append("\", ").Append(x).Append(" => _ = ");
                AppendIndexerAccess(members, x, cast, parameters);

                if (setter != null)
                {
                    members.Append(", (").Append(x).Append(", ").Append(v).Append(") => ");
                    AppendIndexerAccess(members, x, cast, parameters);
                    members.Append(" = ").Append(v);
                }

                members.Append(");\n\n");
            }

            void AppendIndexerAccess(StringBuilder sb, string x, string? cast, ImmutableArray<IParameterSymbol> parameters)
            {
                AppendCast(sb, x, cast);
                sb.Append('[');
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        sb.Append(", ");
                    AppendArgument(sb, parameters[i], Escape(parameters[i].Name));
                }

                sb.Append(']');
            }

            void RenderRaise(IEventSymbol @event, AttributeData? obsolete)
            {
                var name = "Raise" + @event.Name;
                if (@event.Type is not INamedTypeSymbol { DelegateInvokeMethod: { } invoke } handler ||
                    reserved.Contains(name) || names.ContainsKey(name))
                    return;

                var invokeParams = invoke.Parameters;
                for (var i = 0; i < invokeParams.Length; i++)
                {
                    if (invokeParams[i].RefKind != RefKind.None || !IsSupported(invokeParams[i].Type))
                        return;
                }

                names[name] = MemberKind.Method;

                // The delegate constraint on the handler type argument requires a non-nullable delegate.
                var handlerType = ctx.FormatType(handler.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
                var invocation = Factory + ".GetEventHandler<" + handlerType + ">(" + self + ", \"" + @event.Name + "\")?.Invoke";
                var parameters = new string[invokeParams.Length];
                var arguments = new string[invokeParams.Length];

                for (var i = 0; i < invokeParams.Length; i++)
                {
                    var escaped = Escape(invokeParams[i].Name);
                    arguments[i] = escaped;
                    scratch.Clear();
                    AppendParameter(scratch, invokeParams[i], escaped, withDefault: false);
                    parameters[i] = scratch.ToString();
                }

                if (invokeParams.Length == 2 && invokeParams[0].Type.SpecialType == SpecialType.System_Object)
                {
                    // Senders are nullable by convention, even for handlers from nullable-oblivious assemblies.
                    parameters[0] = "object? " + arguments[0];

                    if (ctx.FormatKey(invokeParams[1].Type) == "global::System.EventArgs")
                    {
                        AppendDocs(@event, "Raises the <c>", "</c> event with the mock as the sender and empty event arguments.", obsolete);
                        members.Append("            public void ").Append(name).Append("()\n")
                            .Append("                => ").Append(invocation).Append('(').Append(self).Append(".Object, global::System.EventArgs.Empty);\n\n");
                    }

                    AppendDocs(@event, "Raises the <c>", "</c> event with the mock as the sender.", obsolete);
                    members.Append("            public void ").Append(name).Append('(').Append(parameters[1]).Append(")\n")
                        .Append("                => ").Append(invocation).Append('(').Append(self).Append(".Object, ").Append(arguments[1]).Append(");\n\n");
                }

                AppendDocs(@event, "Raises the <c>", "</c> event.", obsolete);
                members.Append("            public void ").Append(name).Append('(');
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        members.Append(", ");
                    members.Append(parameters[i]);
                }

                members.Append(")\n")
                    .Append("                => ").Append(invocation).Append('(');
                for (var i = 0; i < arguments.Length; i++)
                {
                    if (i > 0)
                        members.Append(", ");
                    members.Append(arguments[i]);
                }

                members.Append(");\n\n");
            }

            /// <summary>
            /// Gets the setup type for the method, which is typed by a delegate matching its signature.
            /// </summary>
            string SetupType(IMethodSymbol method, string typeParameters, string constraints)
            {
                var result = method.ReturnsVoid ? null : ctx.FormatType(method.ReturnType);
                var parameters = method.Parameters;
                string signature;

                if (type.TypeKind == TypeKind.Delegate)
                {
                    signature = typeName;
                }
                else if (CanUseStandardDelegate(parameters))
                {
                    if (parameters.Length == 0 && result == null)
                    {
                        signature = "global::System.Action";
                    }
                    else
                    {
                        scratch.Clear();
                        scratch.Append(result == null ? "global::System.Action<" : "global::System.Func<");
                        for (var i = 0; i < parameters.Length; i++)
                        {
                            if (i > 0)
                                scratch.Append(", ");
                            scratch.Append(ctx.FormatType(parameters[i].Type));
                        }

                        if (result != null)
                        {
                            if (parameters.Length > 0)
                                scratch.Append(", ");
                            scratch.Append(result);
                        }

                        scratch.Append('>');
                        signature = scratch.ToString();
                    }
                }
                else
                {
                    var name = Unique(method.Name, delegateNames, suffix: true);
                    var escaped = Escape(name);
                    delegates.Append("            /// <summary>\n")
                        .Append("            /// Matches the signature of <c>");
                    AppendEscapedXml(delegates, ctx.FormatDoc(method));
                    delegates.Append("</c>.\n")
                        .Append("            /// </summary>\n")
                        .Append("            public delegate ").Append(result ?? "void").Append(' ').Append(escaped).Append(typeParameters)
                        .Append('(');
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0)
                            delegates.Append(", ");
                        AppendParameter(delegates, parameters[i], Escape(parameters[i].Name), withDefault: false);
                    }

                    delegates.Append(')').Append(constraints).Append(";\n");

                    signature = "global::Moq." + ClassName + "." + delegatesClass + "." + escaped + typeParameters;
                }

                return result == null
                    ? Setup + "<" + signature + ">"
                    : Setup + "<" + signature + ", " + result + ">";
            }

            static bool CanUseStandardDelegate(ImmutableArray<IParameterSymbol> parameters)
            {
                if (parameters.Length > MaxDelegateParameters)
                    return false;

                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].RefKind != RefKind.None || parameters[i].ScopedKind != ScopedKind.None)
                        return false;
                }

                return true;
            }

            void AppendMethodDocs(IMethodSymbol method, AttributeData? obsolete)
                => AppendDocs(method, "Sets up <c>", "</c>.", obsolete);

            void AppendDocs(ISymbol member, string prefix, string suffix, AttributeData? obsolete)
            {
                members.Append("            /// <summary>\n")
                    .Append("            /// ").Append(prefix);
                AppendEscapedXml(members, ctx.FormatDoc(member));
                members.Append(suffix).Append('\n')
                    .Append("            /// </summary>\n");

                if (obsolete != null)
                {
                    members.Append("            [global::System.Obsolete(");
                    var args = obsolete.ConstructorArguments;
                    for (var i = 0; i < args.Length; i++)
                    {
                        if (i > 0)
                            members.Append(", ");
                        members.Append(args[i].ToCSharpString());
                    }

                    members.Append(")]\n");
                }
            }

            bool IsAccessible(ISymbol member) => compilation.IsSymbolAccessibleWithin(member, compilation.Assembly);

            bool CanGet(IPropertySymbol property, out AttributeData? obsolete)
            {
                if (property.GetMethod is { } getter)
                {
                    obsolete = FindObsolete(getter);
                    return !IsObsoleteError(obsolete) && IsAccessible(getter);
                }

                obsolete = null;
                return false;
            }

            bool CanSet(IPropertySymbol property, out AttributeData? obsolete)
            {
                if (property.SetMethod is { IsInitOnly: false } setter)
                {
                    obsolete = FindObsolete(setter);
                    return !IsObsoleteError(obsolete) && IsAccessible(setter);
                }

                obsolete = null;
                return false;
            }

            string BuildMethodSignatureKey(string name, int arity, ImmutableArray<IParameterSymbol> parameters)
            {
                scratch.Clear();
                scratch.Append(name).Append('`').Append(arity).Append('(');
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        scratch.Append(',');
                    AppendParameterKey(scratch, parameters[i]);
                }

                scratch.Append(')');
                return scratch.ToString();
            }

            string BuildIndexerSignatureKey(string prefix, ImmutableArray<IParameterSymbol> parameters)
            {
                scratch.Clear();
                scratch.Append(prefix).Append('(');
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        scratch.Append(',');
                    AppendParameterKey(scratch, parameters[i]);
                }

                scratch.Append(')');
                return scratch.ToString();
            }

            void AppendParameterKey(StringBuilder sb, IParameterSymbol parameter)
            {
                if (parameter.RefKind != RefKind.None)
                    sb.Append('&');
                AppendTypeKey(sb, parameter.Type);
            }

            void AppendTypeKey(StringBuilder sb, ITypeSymbol symbol)
            {
                switch (symbol)
                {
                    case ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } parameter:
                        sb.Append("!!").Append(parameter.Ordinal);
                        break;
                    case IArrayTypeSymbol array:
                        AppendTypeKey(sb, array.ElementType);
                        sb.Append('[');
                        if (array.Rank > 1)
                            sb.Append(',', array.Rank - 1);
                        sb.Append(']');
                        break;
                    case INamedTypeSymbol { IsGenericType: true } named:
                        sb.Append(ctx.FormatKey(named.OriginalDefinition)).Append('<');
                        var args = named.TypeArguments;
                        for (var i = 0; i < args.Length; i++)
                        {
                            if (i > 0)
                                sb.Append(',');
                            AppendTypeKey(sb, args[i]);
                        }

                        sb.Append('>');
                        break;
                    default:
                        sb.Append(ctx.FormatKey(symbol));
                        break;
                }
            }

            string FormatTypeParameters(ImmutableArray<ITypeParameterSymbol> typeParameters)
            {
                scratch.Clear();
                scratch.Append('<');
                for (var i = 0; i < typeParameters.Length; i++)
                {
                    if (i > 0)
                        scratch.Append(", ");
                    scratch.Append(Escape(typeParameters[i].Name));
                }

                scratch.Append('>');
                return scratch.ToString();
            }

            string RenderConstraints(ImmutableArray<ITypeParameterSymbol> typeParameters)
            {
                var sb = scratch;
                sb.Clear();
                for (var i = 0; i < typeParameters.Length; i++)
                {
                    var tp = typeParameters[i];
                    var count = 0;
                    var start = sb.Length;

                    void AppendConstraint(string value)
                    {
                        if (count == 0)
                            sb.Append(" where ").Append(Escape(tp.Name)).Append(" : ");
                        else
                            sb.Append(", ");
                        sb.Append(value);
                        count++;
                    }

                    if (tp.HasReferenceTypeConstraint)
                        AppendConstraint(tp.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
                    else if (tp.HasUnmanagedTypeConstraint)
                        AppendConstraint("unmanaged");
                    else if (tp.HasValueTypeConstraint)
                        AppendConstraint("struct");
                    else if (tp.HasNotNullConstraint)
                        AppendConstraint("notnull");

                    var constraintTypes = tp.ConstraintTypes;
                    for (var c = 0; c < constraintTypes.Length; c++)
                        AppendConstraint(ctx.FormatType(constraintTypes[c]));

                    if (tp.HasConstructorConstraint && !tp.HasValueTypeConstraint)
                        AppendConstraint("new()");

                    if (count == 0)
                        sb.Length = start;
                }

                return sb.Length == 0 ? "" : sb.ToString();
            }

            void AppendParameter(StringBuilder sb, IParameterSymbol parameter, string name, bool withDefault)
            {
                if (parameter.IsParams)
                    sb.Append("params ");
                if (parameter.ScopedKind == ScopedKind.ScopedValue ||
                    (parameter.ScopedKind == ScopedKind.ScopedRef && parameter.RefKind != RefKind.Out))
                    sb.Append("scoped ");

                switch (parameter.RefKind)
                {
                    case RefKind.Ref:
                        sb.Append("ref ");
                        break;
                    case RefKind.Out:
                        sb.Append("out ");
                        break;
                    case RefKind.In:
                        sb.Append("in ");
                        break;
                    case RefKind.RefReadOnlyParameter:
                        sb.Append("ref readonly ");
                        break;
                }

                sb.Append(ctx.FormatType(parameter.Type)).Append(' ').Append(name);

                if (withDefault && parameter.HasExplicitDefaultValue)
                {
                    sb.Append(" = ");
                    AppendDefault(sb, parameter);
                }
            }

            void AppendDefault(StringBuilder sb, IParameterSymbol parameter)
            {
                var defaultValue = parameter.ExplicitDefaultValue;
                if (defaultValue is null)
                {
                    sb.Append("default");
                    return;
                }

                var paramType = ctx.FormatType(parameter.Type);
                sb.Append('(').Append(paramType).Append(")(");
                switch (defaultValue)
                {
                    case double d when double.IsNaN(d):
                        sb.Append("double.NaN");
                        break;
                    case double d when double.IsPositiveInfinity(d):
                        sb.Append("double.PositiveInfinity");
                        break;
                    case double d when double.IsNegativeInfinity(d):
                        sb.Append("double.NegativeInfinity");
                        break;
                    case float f when float.IsNaN(f):
                        sb.Append("float.NaN");
                        break;
                    case float f when float.IsPositiveInfinity(f):
                        sb.Append("float.PositiveInfinity");
                        break;
                    case float f when float.IsNegativeInfinity(f):
                        sb.Append("float.NegativeInfinity");
                        break;
                    default:
                        sb.Append(SymbolDisplay.FormatPrimitive(defaultValue, quoteStrings: true, useHexadecimalNumbers: false));
                        break;
                }

                sb.Append(')');
            }

            static void AppendTarget(StringBuilder sb, string self, string? cast)
            {
                if (cast is null)
                    sb.Append(self).Append(".Object");
                else
                    sb.Append("((").Append(cast).Append(')').Append(self).Append(".Object)");
            }

            static void AppendCast(StringBuilder sb, string target, string? cast)
            {
                if (cast is null)
                    sb.Append(target);
                else
                    sb.Append("((").Append(cast).Append(')').Append(target).Append(')');
            }

            static void AppendArgument(StringBuilder sb, IParameterSymbol parameter, string name)
            {
                switch (parameter.RefKind)
                {
                    case RefKind.Ref:
                        sb.Append("ref ");
                        break;
                    case RefKind.Out:
                        sb.Append("out ");
                        break;
                    case RefKind.In:
                    case RefKind.RefReadOnlyParameter:
                        sb.Append("in ");
                        break;
                }

                sb.Append(name);
            }
        }

        static HashSet<string> GetReserved(Compilation compilation, INamedTypeSymbol mockType)
        {
            // Members of IMock<T>, Mock<T> (including user-provided partial members) and object 
            // would shadow or conflict with the extensions.
            var reserved = new HashSet<string>(StringComparer.Ordinal) { "Sdk" };

            foreach (var name in mockType.MemberNames)
                reserved.Add(name);
            foreach (var iface in mockType.AllInterfaces)
            {
                foreach (var name in iface.MemberNames)
                    reserved.Add(name);
            }

            foreach (var name in compilation.GetSpecialType(SpecialType.System_Object).MemberNames)
                reserved.Add(name);

            for (var arity = 1; arity <= 9; arity++)
            {
                if (compilation.GetTypeByMetadataName("Moq.Mock`" + arity) is { } mock)
                {
                    var members = mock.GetMembers();
                    for (var i = 0; i < members.Length; i++)
                    {
                        if (members[i].CanBeReferencedByName)
                            reserved.Add(members[i].Name);
                    }
                }
            }

            return reserved;
        }

        static void CollectParameterNames(ISymbol member, ref HashSet<string>? names)
        {
            switch (member)
            {
                case IMethodSymbol method:
                    for (var i = 0; i < method.Parameters.Length; i++)
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(method.Parameters[i].Name);
                    for (var i = 0; i < method.TypeParameters.Length; i++)
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(method.TypeParameters[i].Name);
                    break;
                case IPropertySymbol property:
                    for (var i = 0; i < property.Parameters.Length; i++)
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(property.Parameters[i].Name);
                    break;
                case IEventSymbol { Type: INamedTypeSymbol { DelegateInvokeMethod: { } invoke } }:
                    for (var i = 0; i < invoke.Parameters.Length; i++)
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(invoke.Parameters[i].Name);
                    break;
            }
        }

        static List<ISymbol> GetMembers(INamedTypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Delegate)
                return type.DelegateInvokeMethod is { } invoke ? new List<ISymbol>(1) { invoke } : new List<ISymbol>(0);

            if (type.TypeKind == TypeKind.Interface)
            {
                var result = new List<ISymbol>();
                AddInterfaceMembers(type, result);
                var all = type.AllInterfaces;
                for (var i = 0; i < all.Length; i++)
                    AddInterfaceMembers(all[i], result);
                return result;
            }

            // Base members overridden further down the hierarchy (i.e. by a sealed override) 
            // dispatch to the override, so they can only be intercepted via the override itself.
            var members = new List<ISymbol>();
            var overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            for (var current = type; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
            {
                var currentMembers = current.GetMembers();
                for (var i = 0; i < currentMembers.Length; i++)
                {
                    var member = currentMembers[i];
                    if (GetOverridden(member) is { } overriddenMember)
                        overridden.Add(overriddenMember);

                    if (!overridden.Contains(member) && (member.IsAbstract || member.IsVirtual || member.IsOverride) && !member.IsSealed)
                        members.Add(member);
                }
            }

            return members;
        }

        static void AddInterfaceMembers(INamedTypeSymbol iface, List<ISymbol> target)
        {
            var members = iface.GetMembers();
            for (var i = 0; i < members.Length; i++)
            {
                var m = members[i];
                if (m.IsAbstract || m.IsVirtual)
                    target.Add(m);
            }
        }

        static ISymbol? GetOverridden(ISymbol member) => member switch
        {
            IMethodSymbol method => method.OverriddenMethod,
            IPropertySymbol property => property.OverriddenProperty,
            IEventSymbol @event => @event.OverriddenEvent,
            _ => null,
        };

        static bool IsObsoleteError(AttributeData? attribute) => attribute is not null &&
            attribute.ConstructorArguments.Length == 2 &&
            attribute.ConstructorArguments[1].Value is true;

        static AttributeData? FindObsolete(ISymbol? member)
        {
            if (member == null)
                return null;

            var attrs = member.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                if (attrs[i].AttributeClass is { Name: "ObsoleteAttribute", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } })
                    return attrs[i];
            }

            return null;
        }

        /// <summary>
        /// Whether the type can be used as a generic type argument of the setup and delegate types.
        /// </summary>
        static bool IsSupported(ITypeSymbol type) => type switch
        {
            IPointerTypeSymbol or IFunctionPointerTypeSymbol or IErrorTypeSymbol => false,
            { IsRefLikeType: true } => false,
            ITypeParameterSymbol { AllowsRefLikeType: true } => false,
            IArrayTypeSymbol array => IsSupported(array.ElementType),
            INamedTypeSymbol named => AllSupported(named.TypeArguments),
            _ => true,
        };

        static bool AllSupported(ImmutableArray<ITypeSymbol> types)
        {
            for (var i = 0; i < types.Length; i++)
            {
                if (!IsSupported(types[i]))
                    return false;
            }

            return true;
        }

        static string Unique(string name, HashSet<string> names, bool suffix = false)
        {
            var candidate = name;
            for (var i = 2; !names.Add(candidate); i++)
                candidate = suffix ? name + i.ToString(CultureInfo.InvariantCulture) : "_" + candidate;

            return candidate;
        }

        static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

        static void AppendEscapedXml(StringBuilder sb, string value)
        {
            var last = 0;
            for (var i = 0; i < value.Length; i++)
            {
                string? replacement = value[i] switch
                {
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '>' => "&gt;",
                    _ => null,
                };
                if (replacement != null)
                {
                    if (i > last)
                        sb.Append(value, last, i - last);
                    sb.Append(replacement);
                    last = i + 1;
                }
            }

            if (last == 0)
                sb.Append(value);
            else if (last < value.Length)
                sb.Append(value, last, value.Length - last);
        }

        static string GetSafeName(string typeId)
        {
            var name = typeId.StartsWith("T:", StringComparison.Ordinal) ? typeId.Substring(2) : typeId;
            var changed = false;
            var chars = new char[name.Length];
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (char.IsLetterOrDigit(c) || c is '.' or '_' or '-')
                {
                    chars[i] = c;
                }
                else
                {
                    chars[i] = '_';
                    changed = true;
                }
            }

            var safe = changed ? new string(chars) : name;

            // Sanitizing may map distinct types to the same name, so disambiguate with a stable hash.
            if (changed)
                safe += "." + Fnv1a(typeId).ToString("x8", CultureInfo.InvariantCulture);

            return safe;
        }

        static uint Fnv1a(string value)
        {
            var hash = 2166136261;
            foreach (var c in value)
                hash = (hash ^ c) * 16777619;

            return hash;
        }
    }
}
