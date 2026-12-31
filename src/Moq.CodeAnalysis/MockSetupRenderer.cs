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
using Moq.Discovery;

namespace Moq.CodeAnalysis
{
    /// <summary>
    /// The generated source for the setup extensions of a single mocked type.
    /// </summary>
    record MockSetup(string HintName, string Source);

    /// <summary>
    /// The rendered setups for a compilation and whether any overload used
    /// <c>OverloadResolutionPriorityAttribute</c>.
    /// </summary>
    record MockSetupBatch(EquatableArray<MockSetup> Setups, bool NeedsOverloadResolutionPriority)
    {
        public static readonly MockSetupBatch Empty = new(EquatableArray<MockSetup>.Empty, false);
    }

    /// <summary>
    /// Identifies a mocked type by its documentation comment ID and the assembly
    /// that defines it, since the ID alone may match types in other assemblies.
    /// </summary>
    record MockedType(string Id, string Assembly);

    static class MockSetupRenderer
    {
        const string ClassName = "MockSetupExtensions";
        const string ExtensionDeclaration = "    [global::Microsoft.CodeAnalysis.Embedded]\n    static partial class ";
        // Bound the number of extension containers searched at each call site,
        // while allowing the compiler to bind unrelated contracts in parallel.
        const int ExtensionGroups = 64;
        const string Factory = "global::Moq.Sdk.SetupFactory";
        const string Setup = "global::Moq.ISetup";
        const string RecursiveSetup = "global::Moq.IRecursiveSetup";
        const string PropertySetup = "global::Moq.IPropertySetup";
        const string RecursivePropertySetup = "global::Moq.IRecursivePropertySetup";
        const string PropertyValue = "global::Moq.PropertyValue";
        const string Verification = "global::Moq.Verification";
        const string ArgType = "global::Moq.Arg";
        const string PredicateType = "global::System.Predicate";
        const string PriorityAttribute = "global::System.Runtime.CompilerServices.OverloadResolutionPriority";

        /// <summary>
        /// Maximum number of parameters supported by <see cref="Func{TResult}"/> and <see cref="Action"/>.
        /// </summary>
        const int MaxDelegateParameters = 16;

        static readonly SymbolDisplayFormat typeFormat = SymbolDisplayFormat.FullyQualifiedFormat
            .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        static readonly SymbolDisplayFormat keyFormat = SymbolDisplayFormat.FullyQualifiedFormat;

        static readonly SymbolDisplayFormat docFormat = SymbolDisplayFormat.CSharpShortErrorMessageFormat;

        /// <summary>
        /// Members of setups and verifications, instance or extension. A setup that is also a mock has
        /// them too, so <c>mock.Child.Once()</c> is a call to them and never to a <c>Once</c> of the child.
        /// </summary>
        static readonly HashSet<string> fluentNames = new(StringComparer.Ordinal)
        {
            "Get", "Set", "Returns", "ReturnsMany", "Then", "Loop", "Callback", "Throws", "Raises",
            "TransitionsTo", "WhenState",
            "Once", "Never", "AtLeastOnce", "AtMostOnce", "Exactly", "AtLeast", "AtMost", "Between", "Occurs", "Verifiable",
        };

        internal static bool IsFluentName(string name) => fluentNames.Contains(name);

        // A delegate-valued event wins invocation lookup over a same-named static extension.
        internal static string QualifiedEventName(IEventSymbol member)
        {
            var name = member.Name + "Event";
            while (!member.ContainingType.GetMembers(name).IsEmpty)
                name += "_";
            return name;
        }

        [ThreadStatic]
        static BuilderPool? threadBuilders;

        sealed class BuilderPool
        {
            public readonly StringBuilder Methods = new(2048);
            public readonly StringBuilder Setups = new(2048);
            public readonly StringBuilder Verifications = new(2048);
            public readonly StringBuilder Qualified = new(256);
            public readonly StringBuilder Delegates = new(256);
            public readonly StringBuilder Source = new(2048);
            public readonly StringBuilder Scratch = new(256);
        }

        static BuilderPool AcquireBuilders()
        {
            var pool = threadBuilders ??= new BuilderPool();
            ResetBuilder(pool.Methods, 2048);
            ResetBuilder(pool.Setups, 2048);
            ResetBuilder(pool.Verifications, 2048);
            ResetBuilder(pool.Qualified, 256);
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
            // The generator targets Roslyn 5.0, before the compiler exposed this option.
            static readonly System.Reflection.PropertyInfo? memorySafetyRulesVersion =
                typeof(CSharpCompilationOptions).GetProperty("MemorySafetyRulesVersion");

            readonly HashSet<INamedTypeSymbol> delegateInterfaces;
            readonly bool hasObsoleteDiagnosticId;
            readonly bool hasObsoleteUrlFormat;

            public RenderContext(Compilation compilation, INamedTypeSymbol mockType, bool indexers)
            {
                Compilation = compilation;
                Access = ChainCompilationIndex.Get(compilation).Access;
                MockNamespace = compilation.GetCompilationNamespace(mockType.ContainingNamespace)!;
                HasLocations = compilation.GetTypeByMetadataName("Moq.Sdk.SetupLocation") != null;
                HasUnaryCapture = compilation.GetTypeByMetadataName("Moq.Sdk.UnaryMethod`2") != null;
                HasTaskSetups = compilation.GetTypeByMetadataName("Moq.IRecursiveTaskSetup`3") != null;
                HasAnyArgs = compilation.GetTypeByMetadataName("Moq.AnyArgs") != null;
                UseUpdatedMemorySafetyRules = memorySafetyRulesVersion?.GetValue(compilation.Options) is { } version && (int)version >= 2;
                Indexers = indexers;
                Reserved = GetReserved(compilation, mockType);
                var obsoleteAttribute = compilation.GetTypeByMetadataName("System.ObsoleteAttribute");
                hasObsoleteDiagnosticId = HasAccessibleSettableProperty(obsoleteAttribute, "DiagnosticId");
                hasObsoleteUrlFormat = HasAccessibleSettableProperty(obsoleteAttribute, "UrlFormat");
                delegateInterfaces = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                var multicast = compilation.GetSpecialType(SpecialType.System_MulticastDelegate);
                if (multicast is not null)
                {
                    foreach (var iface in multicast.AllInterfaces)
                        delegateInterfaces.Add(iface);
                }
            }

            public Compilation Compilation { get; }

            public SetupAccess Access { get; }

            public bool HasLocations { get; }

            public bool HasUnaryCapture { get; }

            public bool HasTaskSetups { get; }

            public bool HasAnyArgs { get; }

            public bool UseUpdatedMemorySafetyRules { get; }

            public INamespaceSymbol MockNamespace { get; }

            public bool UseAliases { get; init; }

            public bool Indexers { get; }

            public HashSet<string> Reserved { get; }

            public ConcurrentDictionary<ITypeSymbol, string> TypeNames { get; } = new(SymbolEqualityComparer.IncludeNullability);

            public ConcurrentDictionary<ITypeSymbol, string> KeyNames { get; } = new(SymbolEqualityComparer.Default);

            public ConcurrentDictionary<ISymbol, string> DocNames { get; } = new(SymbolEqualityComparer.Default);

            public ConcurrentDictionary<IAssemblySymbol, string> AssemblyNames { get; } = new(SymbolEqualityComparer.Default);

            public ConcurrentDictionary<ITypeSymbol, bool> RecursiveTypes { get; } = new(SymbolEqualityComparer.Default);

            public ConcurrentDictionary<ITypeSymbol, ImmutableArray<string>> ObsoleteDiagnosticIds { get; } = new(SymbolEqualityComparer.Default);

            public bool SupportsObsoleteNamedArgument(string name) => name switch
            {
                "DiagnosticId" => hasObsoleteDiagnosticId,
                "UrlFormat" => hasObsoleteUrlFormat,
                _ => false,
            };

            public ImmutableArray<string> GetObsoleteDiagnosticIds(ITypeSymbol type)
            {
                if (FastSpecialType(type, includeNullability: false) is not null)
                    return ImmutableArray<string>.Empty;

                return ObsoleteDiagnosticIds.GetOrAdd(type, static t => CollectObsoleteDiagnosticIds(t));
            }

            /// <summary>
            /// Whether the setup of a member that returns <paramref name="type"/> is also a mock of it.
            /// </summary>
            public bool IsRecursive(ITypeSymbol type)
                => type is INamedTypeSymbol && RecursiveTypes.GetOrAdd(type, t => RecursiveResult.IsRecursive(t, Compilation, Access));

            /// <summary>
            /// Formats the type a member returns as the result of its setup. A setup that is also a mock needs a
            /// type that isn't nullable, so it loses that annotation, which the delegate of the setup keeps.
            /// </summary>
            public string FormatResult(ITypeSymbol type)
                => FormatType(IsRecursive(type) ? type.WithNullableAnnotation(NullableAnnotation.NotAnnotated) : type);

            /// <summary>
            /// Gets the result of the task a member returns, when the setup of the member navigates into a mock of it.
            /// </summary>
            public INamedTypeSymbol? RecursiveTaskResult(ITypeSymbol type)
                => HasTaskSetups && RecursiveResult.GetTaskResult(type) is INamedTypeSymbol result && IsRecursive(result)
                    ? (INamedTypeSymbol)result.WithNullableAnnotation(NullableAnnotation.NotAnnotated) : null;

            /// <summary>
            /// Formats the type a member returns as the type of its verification, whose recorded returns are never null.
            /// </summary>
            public string FormatVerified(ITypeSymbol type)
                => RecursiveTaskResult(type) is { } result
                    ? FormatType(((INamedTypeSymbol)type).ConstructedFrom.Construct(
                        ImmutableArray.Create<ITypeSymbol>(result), ImmutableArray.Create(NullableAnnotation.NotAnnotated)))
                    : FormatResult(type);

            public bool IsDelegateInterface(INamedTypeSymbol iface) => delegateInterfaces.Contains(iface);

            public string FormatType(ITypeSymbol type)
            {
                if (FastSpecialType(type, includeNullability: true) is { } special)
                    return special;

                return TypeNames.GetOrAdd(type, static t => t.ToDisplayString(typeFormat));
            }

            public string FormatKey(ITypeSymbol type)
            {
                if (type.TypeKind == TypeKind.Dynamic)
                    return "object";

                if (FastSpecialType(type, includeNullability: false) is { } special)
                    return special;

                return KeyNames.GetOrAdd(type, static t => t.ToDisplayString(keyFormat));
            }

            public string FormatDoc(ISymbol symbol)
                => DocNames.GetOrAdd(symbol, static s => s.ToDisplayString(docFormat));

            public string GetAssemblyName(IAssemblySymbol assembly)
                => AssemblyNames.GetOrAdd(assembly, static a => a.Identity.GetDisplayName());
        }

        public static MockSetupBatch RenderBatch(
            Compilation compilation,
            ImmutableArray<MockedType> mockedTypes,
            int languageVersion,
            CancellationToken cancellation)
        {
            if (mockedTypes.IsEmpty)
                return MockSetupBatch.Empty;

            if (compilation.GetTypeByMetadataName("Moq.IMock`1") is not { } mockType ||
                compilation.GetTypeByMetadataName("Moq.Sdk.SetupFactory") is null ||
                compilation.GetTypeByMetadataName("Moq.Verification`1") is null)
                return MockSetupBatch.Empty;

            var ctx = new RenderContext(compilation, mockType, languageVersion > MockSetupGenerator.ExtensionMembersVersion)
            {
                UseAliases = mockedTypes.Length > ExtensionGroups,
            };
            var rendered = new (MockSetup? Setup, bool NeedsPriority)[mockedTypes.Length];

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
            var needsPriority = false;
            for (var i = 0; i < rendered.Length; i++)
            {
                if (rendered[i].Setup is not null)
                {
                    count++;
                    if (rendered[i].NeedsPriority)
                        needsPriority = true;
                }
            }

            if (count == 0)
                return MockSetupBatch.Empty;

            var builder = ImmutableArray.CreateBuilder<MockSetup>(count);
            for (var i = 0; i < rendered.Length; i++)
            {
                if (rendered[i].Setup is { } setup)
                    builder.Add(setup);
            }

            return new MockSetupBatch(new EquatableArray<MockSetup>(builder.MoveToImmutable()), needsPriority);
        }

        static (MockSetup? Setup, bool NeedsPriority) RenderCore(RenderContext ctx, MockedType mocked, CancellationToken cancellation)
        {
            if (ResolveType(ctx, mocked) is not { } type ||
                !ctx.Compilation.IsSymbolAccessibleWithin(type, ctx.Compilation.Assembly))
                return (null, false);

            var name = GetSafeName(mocked.Id);
            var renderer = new TypeRenderer(ctx, type, name, cancellation);
            var source = renderer.Render(out var needsPriority);

            return source is null ? (null, false) : (new MockSetup($"{ClassName}.{name}.g.cs", source), needsPriority);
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

        enum MemberKind { Method, Property, Event }

        enum RenderItemKind : byte { Method, Property, Indexer, Event }

        readonly struct MethodPlan
        {
            public MethodPlan(IMethodSymbol method, string? cast, AttributeData? obsolete, bool hasParamsArray)
            {
                Method = method;
                Cast = cast;
                Obsolete = obsolete;
                HasParamsArray = hasParamsArray;
            }

            public IMethodSymbol Method { get; }
            public string? Cast { get; }
            public AttributeData? Obsolete { get; }
            public bool HasParamsArray { get; }
        }

        readonly struct IndexerPlan
        {
            public IndexerPlan(IPropertySymbol property, string? cast, AttributeData? obsolete, bool hasParamsArray)
            {
                Property = property;
                Cast = cast;
                Obsolete = obsolete;
                HasParamsArray = hasParamsArray;
            }

            public IPropertySymbol Property { get; }
            public string? Cast { get; }
            public AttributeData? Obsolete { get; }
            public bool HasParamsArray { get; }
        }

        readonly struct PropertyPlan
        {
            public PropertyPlan(IPropertySymbol property, string? cast, AttributeData? obsolete)
            {
                Property = property;
                Cast = cast;
                Obsolete = obsolete;
            }

            public IPropertySymbol Property { get; }
            public string? Cast { get; }
            public AttributeData? Obsolete { get; }
        }

        readonly struct EventPlan
        {
            public EventPlan(IEventSymbol @event, AttributeData? obsolete)
            {
                Event = @event;
                Obsolete = obsolete;
            }

            public IEventSymbol Event { get; }
            public AttributeData? Obsolete { get; }
        }

        /// <summary>
        /// The members of a declaring type to render as qualified members.
        /// </summary>
        sealed class MemberGroup
        {
            public MemberGroup(string receiverType, string className)
            {
                ReceiverType = receiverType;
                ClassName = className;
            }

            public string ReceiverType { get; }
            public string ClassName { get; }
            public List<MethodPlan> Methods { get; } = new(1);
            public List<PropertyPlan> Properties { get; } = new(1);
            public List<IndexerPlan> Indexers { get; } = new(0);
            public List<EventPlan> Events { get; } = new(0);
        }

        readonly struct RenderItem
        {
            public RenderItem(RenderItemKind kind, int index)
            {
                Kind = kind;
                Index = index;
            }

            public RenderItemKind Kind { get; }
            public int Index { get; }
        }

        struct TypeRenderer
        {
            readonly RenderContext ctx;
            readonly SetupAccess access;
            readonly INamedTypeSymbol type;
            readonly string typeName;
            readonly string delegatesClass;
            readonly string methodPrefix;
            readonly string extensionClass;
            readonly HashSet<string> reserved;
            readonly bool indexers;
            readonly CancellationToken cancellation;
            readonly Dictionary<string, MemberKind> names;
            readonly HashSet<string> delegateNames;
            readonly Dictionary<IMethodSymbol, string> setupArguments;
            readonly StringBuilder extensions;
            readonly StringBuilder setups;
            readonly StringBuilder verifications;
            readonly StringBuilder qualifiedMembers;
            readonly StringBuilder delegates;
            readonly StringBuilder source;
            readonly StringBuilder scratch;
            Dictionary<string, string>? aliases;
            HashSet<string>? parameterNames;
            StringBuilder? unaryFields;
            StringBuilder? accessors;
            Dictionary<IMethodSymbol, string>? accessorNames;
            SortedSet<string>? obsoleteDiagnosticIds;
            bool disableAllWarnings;
            int unaryIndex;
            string self;
            string file = "__file";
            string line = "__line";
            bool needsPriority;
            bool caller;
            readonly Dictionary<string, int> maxArity = new(StringComparer.Ordinal);

            // What is being rendered and where. Qualified members are static and take the mock as a parameter.
            StringBuilder members;
            HashSet<string> signatures;
            bool verify;
            bool qualified;

            public TypeRenderer(RenderContext ctx, INamedTypeSymbol type, string safeName, CancellationToken cancellation)
            {
                this.ctx = ctx;
                access = ctx.Access;
                this.type = type;
                typeName = ctx.FormatType(type);
                delegatesClass = safeName.Replace('.', '_').Replace('-', '_');
                var hash = Fnv1a(typeName);
                extensionClass = "MockSetup_" + (hash % ExtensionGroups).ToString(CultureInfo.InvariantCulture);
                methodPrefix = "__method_" + delegatesClass + "_" + hash.ToString("x8", CultureInfo.InvariantCulture) + "_";
                reserved = ctx.Reserved;
                indexers = ctx.Indexers;
                this.cancellation = cancellation;
                signatures = new HashSet<string>(StringComparer.Ordinal);
                names = new Dictionary<string, MemberKind>(StringComparer.Ordinal);
                delegateNames = new HashSet<string>(StringComparer.Ordinal);
                var pool = AcquireBuilders();
                setupArguments = new Dictionary<IMethodSymbol, string>(SymbolEqualityComparer.Default);
                extensions = pool.Methods;
                members = setups = pool.Setups;
                verifications = pool.Verifications;
                qualifiedMembers = pool.Qualified;
                delegates = pool.Delegates;
                source = pool.Source;
                scratch = pool.Scratch;
                self = "mock";
                obsoleteDiagnosticIds = null;
                disableAllWarnings = false;
                needsPriority = false;
                verify = false;
                qualified = false;
            }

            public string? Render(out bool usesPriority)
            {
                var rawMembers = access.Members(type);
                var candidates = new List<(ISymbol Member, AttributeData? Obsolete)>(rawMembers.Count);
                HashSet<string>? paramNames = null;

                for (var i = 0; i < rawMembers.Count; i++)
                {
                    var member = rawMembers[i];
                    var obsolete = FindObsolete(member);
                    if (IsObsoleteError(obsolete))
                        continue;

                    candidates.Add((member, obsolete));
                    CollectParameterNames(member, ref paramNames);
                }

                if (candidates.Count == 0)
                {
                    usesPriority = false;
                    return null;
                }

                RecordTypeObsolete(type);

                // The receiver parameter is in scope for all extension members, so it can't clash with any of their parameters.
                self = paramNames != null && paramNames.Contains("mock")
                    ? Escape(Unique("mock", paramNames))
                    : "mock";
                parameterNames = paramNames;
                if (paramNames != null)
                {
                    file = Unique(file, paramNames);
                    line = Unique(line, paramNames);
                }

                // Pass 1: filter, resolve member-kind precedence, and reserve main emitted signatures so
                // competing-member checks see every method on the type regardless of declaration order.
                var methods = new List<MethodPlan>();
                var properties = new List<PropertyPlan>();
                var indexersList = new List<IndexerPlan>();
                var eventsList = new List<EventPlan>();
                var items = new List<RenderItem>(candidates.Count);
                // Members that an extension can't reach, always or on a mock that is also a setup, by declaring type.
                SortedDictionary<string, MemberGroup>? unreachable = null;

                for (var i = 0; i < candidates.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var (member, obsolete) = candidates[i];

                    if (member is IEventSymbol ev)
                    {
                        var eventPlan = new EventPlan(ev, obsolete);
                        var eventReserved = TryReserve(eventPlan);
                        if (eventReserved)
                        {
                            items.Add(new RenderItem(RenderItemKind.Event, eventsList.Count));
                            eventsList.Add(eventPlan);
                        }

                        if (!eventReserved || IsFluentName(ev.Name))
                            GetGroup(ref unreachable, ev).Events.Add(eventPlan);
                        continue;
                    }

                    switch (member)
                    {
                        case IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.DelegateInvoke } method when IsSupportedMethod(method):
                            var methodPlan = new MethodPlan(method, GetCast(method), obsolete, HasParamsArray(method.Parameters));
                            RecordArity(method.Name, method.Parameters.Length, methodPlan.HasParamsArray);
                            var methodReserved = TryReserve(methodPlan);
                            if (methodReserved)
                            {
                                items.Add(new RenderItem(RenderItemKind.Method, methods.Count));
                                methods.Add(methodPlan);
                            }

                            if (!methodReserved || IsFluentName(method.Name))
                                GetGroup(ref unreachable, method).Methods.Add(methodPlan);
                            break;
                        case IPropertySymbol { IsIndexer: false } property when IsSupportedProperty(property, ref obsolete):
                            var propertyPlan = new PropertyPlan(property, GetCast(property), obsolete);
                            var propertyReserved = TryReserve(propertyPlan);
                            if (propertyReserved)
                            {
                                items.Add(new RenderItem(RenderItemKind.Property, properties.Count));
                                properties.Add(propertyPlan);
                            }

                            if (!propertyReserved || IsFluentName(property.Name))
                                GetGroup(ref unreachable, property).Properties.Add(propertyPlan);
                            break;
                        case IPropertySymbol { IsIndexer: true } property when IsSupportedProperty(property, ref obsolete):
                            var indexerPlan = new IndexerPlan(property, GetCast(property), obsolete, HasParamsArray(property.Parameters));
                            RecordArity(property.MetadataName, property.Parameters.Length, indexerPlan.HasParamsArray);
                            if (TryReserve(indexerPlan))
                            {
                                items.Add(new RenderItem(RenderItemKind.Indexer, indexersList.Count));
                                indexersList.Add(indexerPlan);
                            }
                            else
                            {
                                GetGroup(ref unreachable, property).Indexers.Add(indexerPlan);
                            }

                            break;
                    }
                }

                // Pass 2: emit main methods, whole-array params overloads, predicate forwarders,
                // properties and indexers, for setups and then for verifications.
                var reservedSignatures = signatures;
                for (var pass = 0; pass < 2; pass++)
                {
                    unaryIndex = 0;
                    verify = pass == 1;
                    signatures = new HashSet<string>(reservedSignatures, StringComparer.Ordinal);
                    for (var i = 0; i < items.Count; i++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var item = items[i];
                        switch (item.Kind)
                        {
                            case RenderItemKind.Method:
                                // Ordinary extension methods avoid synthetic extension-block members.
                                members = extensions;
                                RenderMethod(methods[item.Index], methods, indexersList);
                                break;
                            case RenderItemKind.Property:
                                members = verify ? verifications : setups;
                                RenderProperty(properties[item.Index]);
                                break;
                            case RenderItemKind.Indexer:
                                members = RendersIndexers ? (verify ? verifications : setups) : extensions;
                                RenderIndexer(indexersList[item.Index]);
                                break;
                            case RenderItemKind.Event:
                                members = verify ? verifications : setups;
                                RenderEvent(eventsList[item.Index]);
                                break;
                        }
                    }
                }

                if (unreachable != null)
                    RenderQualified(unreachable);

                if (extensions.Length == 0 && setups.Length == 0 && qualifiedMembers.Length == 0)
                {
                    usesPriority = false;
                    return null;
                }

                source
                    .Append("// <auto-generated/>\n")
                    .Append("#nullable enable\n");
                AppendPragmaWarningDisable(source);
                source
                    .Append('\n')
                    .Append("namespace Moq\n")
                    .Append("{\n");

                if (aliases != null)
                    foreach (var alias in aliases)
                        source.Append("    using ").Append(alias.Value).Append(" = ").Append(alias.Key).Append(";\n");

                source.Append(ExtensionDeclaration).Append(extensionClass).Append('\n')
                    .Append("    {\n");

                if (unaryFields != null)
                    source.Append(unaryFields).Append('\n');
                source.Append(accessors);
                source.Append(extensions);
                if (setups.Length > 0)
                    AppendExtension("global::Moq.IMock", setups);
                if (verifications.Length > 0)
                {
                    source.Append('\n');
                    AppendExtension(Verification, verifications);
                }

                source.Append("    }\n");

                if (delegates.Length > 0)
                {
                    source
                        .Append('\n')
                        .Append(ExtensionDeclaration).Append(ClassName).Append('\n')
                        .Append("    {\n")
                        .Append("        /// <summary>\n")
                        .Append("        /// Delegates for setting up members of <c>");
                    AppendEscapedXml(source, ctx.FormatDoc(type));
                    source
                        .Append("</c> that can't be represented with <c>Func</c> or <c>Action</c>.\n")
                        .Append("        /// </summary>\n")
                        .Append("        public static class ").Append(delegatesClass).Append('\n')
                        .Append("        {\n")
                        .Append(delegates)
                        .Append("        }\n")
                        .Append("    }\n");
                }

                if (qualifiedMembers.Length > 0)
                {
                    source.Append('\n')
                        .Append(qualifiedMembers);
                }

                usesPriority = needsPriority;
                return source
                    .Append("}\n")
                    .ToString();
            }

            void AppendExtension(string receiver, StringBuilder block)
            {
                TrimBlankLines(block);
                source
                    .Append("        extension(").Append(receiver).Append('<').Append(typeName).Append("> ").Append(self).Append(")\n")
                    .Append("        {\n")
                    .Append(block).Append('\n')
                    .Append("        }\n");
            }

            static void TrimBlankLines(StringBuilder sb)
            {
                while (sb.Length > 0 && sb[sb.Length - 1] == '\n')
                    sb.Length--;
            }

            MemberGroup GetGroup(ref SortedDictionary<string, MemberGroup>? groups, ISymbol member)
            {
                var receiverType = FormatType(member.ContainingType);
                if (!(groups ??= new SortedDictionary<string, MemberGroup>(StringComparer.Ordinal)).TryGetValue(receiverType, out var group))
                {
                    var key = member.ContainingType.ToDisplayString(keyFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted));
                    var className = ClassName + "_" + GetSafeName(key).Replace('.', '_').Replace('-', '_');
                    groups.Add(receiverType, group = new MemberGroup(receiverType, className));
                }

                return group;
            }

            void RenderQualified(SortedDictionary<string, MemberGroup> groups)
            {
                qualified = true;
                members = qualifiedMembers;
                foreach (var pair in groups)
                {
                    var group = pair.Value;
                    if (members.Length > 0)
                        members.Append('\n');
                    // A static extension member is also emitted as a method of its container. A fluent name has
                    // both forms with the same parameters, so they can't share the container.
                    members.Append(ExtensionDeclaration).Append(group.ClassName).Append('\n')
                        .Append("    {\n")
                        .Append("        extension(").Append(group.ReceiverType).Append(")\n")
                        .Append("        {\n");

                    for (var pass = 0; pass < 2; pass++)
                    {
                        verify = pass == 1;
                        signatures = new HashSet<string>(StringComparer.Ordinal);
                        for (var i = 0; i < group.Methods.Count; i++)
                            signatures.Add(BuildEmittedSignatureKey(group.Methods[i].Method));
                        for (var i = 0; i < group.Methods.Count; i++)
                            RenderMethod(group.Methods[i], group.Methods, group.Indexers);
                        for (var i = 0; i < group.Properties.Count; i++)
                            RenderProperty(group.Properties[i]);
                        for (var i = 0; i < group.Indexers.Count; i++)
                            RenderIndexer(group.Indexers[i]);
                        for (var i = 0; i < group.Events.Count; i++)
                            RenderEvent(group.Events[i]);
                    }

                    TrimBlankLines(members);
                    members.Append("\n        }\n")
                        .Append("    }\n");
                }

                qualified = false;
            }

            static bool IsSupportedMethod(IMethodSymbol method)
            {
                if (method.ReturnsByRef || method.ReturnsByRefReadonly || !IsSupported(method.ReturnType))
                    return false;

                var typeParams = method.TypeParameters;
                for (var i = 0; i < typeParams.Length; i++)
                {
                    if (typeParams[i].AllowsRefLikeType)
                        return false;
                }

                return AreSupported(method.Parameters);
            }

            bool IsSupportedProperty(IPropertySymbol property, ref AttributeData? obsolete)
            {
                if (!CanGet(property, out var getterObsolete) || property.ReturnsByRef || property.ReturnsByRefReadonly ||
                    property.Parameters.Length >= MaxDelegateParameters || !IsSupported(property.Type) || !AreSupported(property.Parameters))
                    return false;

                obsolete ??= getterObsolete ?? (CanSet(property, out var setterObsolete) ? setterObsolete : null);
                return true;
            }

            static bool AreSupported(ImmutableArray<IParameterSymbol> parameters)
            {
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (!IsSupported(parameters[i].Type))
                        return false;
                }

                return true;
            }

            bool TryReserve(MethodPlan plan)
            {
                var method = plan.Method;
                if (reserved.Contains(method.Name) ||
                    (names.TryGetValue(method.Name, out var kind) && kind != MemberKind.Method) ||
                    !signatures.Add(BuildEmittedSignatureKey(method)))
                    return false;

                names[method.Name] = MemberKind.Method;
                return true;
            }

            bool TryReserve(PropertyPlan plan)
            {
                var name = plan.Property.Name;
                if (reserved.Contains(name) || names.ContainsKey(name))
                    return false;

                names[name] = MemberKind.Property;
                return true;
            }

            bool TryReserve(EventPlan plan)
            {
                var name = plan.Event.Name;
                if (reserved.Contains(name) || names.ContainsKey(name))
                    return false;

                names[name] = MemberKind.Event;
                return true;
            }

            bool TryReserve(IndexerPlan plan)
            {
                var parameters = plan.Property.Parameters;
                if (indexers)
                    return signatures.Add(BuildEmittedIndexerSignatureKey("this[]", parameters, expandParams: plan.HasParamsArray));

                var name = plan.Property.MetadataName;
                if (reserved.Contains(name) ||
                    (names.TryGetValue(name, out var kind) && kind != MemberKind.Method) ||
                    !signatures.Add(BuildEmittedSignatureKey(name, 0, parameters, expandParams: plan.HasParamsArray, predSlot0: -1, predSlot1: -1)))
                    return false;

                names[name] = MemberKind.Method;
                return true;
            }

            string BuildEmittedSignatureKey(IMethodSymbol method)
                => BuildEmittedSignatureKey(method.Name, method.TypeParameters.Length, method.Parameters, expandParams: HasParamsArray(method.Parameters), predSlot0: -1, predSlot1: -1);

            /// <summary>
            /// Whether indexers are rendered as such, instead of as a method.
            /// </summary>
            bool RendersIndexers => indexers && !qualified;

            // On large compilations, bind repeated closed generic types once per
            // file. Method type parameters are out of scope in a using directive.
            string Alias(string type)
            {
                if (!ctx.UseAliases)
                    return type;

                aliases ??= new Dictionary<string, string>(StringComparer.Ordinal);
                if (aliases.TryGetValue(type, out var existing))
                    return existing;

                var name = "__MoqType" + aliases.Count.ToString(CultureInfo.InvariantCulture);
                while (names.ContainsKey(name) || parameterNames?.Contains(name) == true ||
                    ctx.MockNamespace.GetMembers(name).Any())
                    name += "_";
                aliases.Add(type, name);
                return name;
            }

            void AppendModifiers() => members.Append(qualified || members == extensions ? "            public static " : "            public ");

            void AppendReceiverParameter(bool hasParameters)
            {
                if (members == extensions)
                    members.Append("this ");
                else if (!qualified)
                    return;

                members.Append(Alias((verify ? Verification : "global::Moq.IMock") + "<" + typeName + ">")).Append(' ').Append(self);
                if (hasParameters)
                    members.Append(", ");
            }

            // Caller parameters on a shorter overload can consume arguments of a
            // longer one. A params family accepts unbounded arities, including
            // positional default literals that also fit the whole-array overload.
            void RecordArity(string name, int count, bool hasParams)
            {
                if (!maxArity.TryGetValue(name, out var previous) || hasParams || count > previous)
                    maxArity[name] = hasParams ? int.MaxValue : count;
            }

            void AppendCallerParameters()
            {
                if (caller)
                {
                    members.Append(", [global::System.Runtime.CompilerServices.CallerFilePath] string? ").Append(file).Append(" = null")
                        .Append(", [global::System.Runtime.CompilerServices.CallerLineNumber] int ").Append(line).Append(" = 0");
                }
            }

            void AppendCallerArguments()
            {
                if (caller)
                    members.Append(", ").Append(file).Append(": ").Append(file).Append(", ").Append(line).Append(": ").Append(line);
            }

            string LocationArgument
                => caller ? "new global::Moq.Sdk.SetupLocation(" + file + ", " + line + "), " : "";

            void RenderMethod(MethodPlan plan, List<MethodPlan> allMethods, List<IndexerPlan> allIndexers)
            {
                var method = plan.Method;
                var parameters = method.Parameters;

                // Exact fluent signatures (including GetTarget) must still bind as before.
                caller = ctx.HasLocations && !verify && maxArity[method.Name] == parameters.Length &&
                    (qualified || parameters.Length > 0 || (!fluentNames.Contains(method.Name) && method.Name != "GetTarget"));
                var typeParams = method.TypeParameters;
                var name = Escape(method.Name);
                var typeParameters = typeParams.Length == 0 ? "" : FormatTypeParameters(typeParams);
                var constraints = typeParams.Length == 0 ? "" : RenderConstraints(typeParams);
                var unary = !qualified && ctx.HasUnaryCapture && type.TypeKind == TypeKind.Interface && plan.Cast == null &&
                    !method.IsGenericMethod && !method.ReturnsVoid && method.ReturnType.IsValueType &&
                    parameters.Length == 1 && parameters[0] is { RefKind: RefKind.None, IsOptional: false, IsParams: false } &&
                    parameters[0].Type.TypeKind != TypeKind.Dynamic && CanUseStandardDelegate(parameters) &&
                    ctx.RecursiveTaskResult(method.ReturnType) == null;
                var priority = OverloadPriority(method, allMethods);
                var setup = GetReturnType(method, typeParameters, constraints, unary, out var capture);
                if (!method.IsGenericMethod)
                    setup = Alias(setup);

                // 1. Main method taking Arg<T> inputs (and params Arg<E>[] when applicable).
                EmitCapturedMethod(
                    method,
                    plan.Cast,
                    plan.Obsolete,
                    name,
                    typeParameters,
                    constraints,
                    setup,
                    capture,
                    priority,
                    unary,
                    expandParams: plan.HasParamsArray,
                    requireAllParameters: false);

                // 2. Whole-array Arg<E[]> overload for params E[] methods, with preceding arguments required.
                if (plan.HasParamsArray)
                {
                    var wholeArrayKey = BuildEmittedSignatureKey(method.Name, typeParams.Length, parameters, expandParams: false, predSlot0: -1, predSlot1: -1);
                    if (signatures.Add(wholeArrayKey))
                    {
                        EmitCapturedMethod(
                            method,
                            plan.Cast,
                            plan.Obsolete,
                            name,
                            typeParameters,
                            constraints,
                            setup,
                            capture,
                            priority,
                            unary: false,
                            expandParams: false,
                            requireAllParameters: true);
                    }
                }

                // 2b. Arg.AnyArgs() shortcut overload for unique-name non-generic methods with >= 2 matchable parameters.
                if (!qualified && ctx.HasAnyArgs && !method.IsGenericMethod && parameters.Length >= 2 &&
                    IsUniqueMethodName(method, allMethods) && AllAnyArgsCompatible(parameters))
                {
                    var anyArgsKey = method.Name + "`0(global::Moq.AnyArgs)";
                    if (signatures.Add(anyArgsKey))
                        EmitAnyArgsMethod(method, plan.Cast, plan.Obsolete, name, setup, capture);
                }

                // 3. Predicate<T> convenience forwarders for eligible ordinary by-value inputs.
                List<int>? eligible = null;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (IsSlotEligibleForPredicate(method, i, allMethods, allIndexers))
                        (eligible ??= new List<int>(2)).Add(i);
                }

                if (eligible == null || eligible.Count == 0)
                    return;

                for (var i = 0; i < eligible.Count; i++)
                {
                    var slot = eligible[i];
                    var predKey = BuildEmittedSignatureKey(method.Name, typeParams.Length, parameters, expandParams: plan.HasParamsArray, predSlot0: slot, predSlot1: -1);
                    if (signatures.Add(predKey))
                    {
                        EmitPredicateForwarder(
                            method,
                            plan.Obsolete,
                            name,
                            typeParameters,
                            constraints,
                            setup,
                            expandParams: plan.HasParamsArray,
                            predSlot0: slot,
                            predSlot1: -1,
                            priority: priority - 1);
                    }
                }

                if (eligible.Count == 2)
                {
                    var s0 = eligible[0];
                    var s1 = eligible[1];
                    if (!HasTypeParameterOnlyInSlots(method, s0, s1) &&
                        !HasCompetingDelegateAt(method, s0, lastPred: s1, allMethods, allIndexers) &&
                        !HasCompetingDelegateAt(method, s1, lastPred: s1, allMethods, allIndexers))
                    {
                        var pairKey = BuildEmittedSignatureKey(method.Name, typeParams.Length, parameters, expandParams: plan.HasParamsArray, predSlot0: s0, predSlot1: s1);
                        if (signatures.Add(pairKey))
                        {
                            EmitPredicateForwarder(
                                method,
                                plan.Obsolete,
                                name,
                                typeParameters,
                                constraints,
                                setup,
                                expandParams: plan.HasParamsArray,
                                predSlot0: s0,
                                predSlot1: s1,
                                priority: priority - 2);
                        }
                    }
                }
            }

            int OverloadPriority(IMethodSymbol method, List<MethodPlan> allMethods)
            {
                if (type.TypeKind == TypeKind.Class && access.Classify(method) == MemberAccess.Protected)
                {
                    // Existing overloads include predicate forwarders with priorities -1 and -2.
                    foreach (var plan in allMethods)
                        if (plan.Method.Name == method.Name && access.Classify(plan.Method) == MemberAccess.Direct)
                            return -3;
                }

                return 0;
            }

            bool IsUniqueMethodName(IMethodSymbol method, List<MethodPlan> allMethods)
            {
                foreach (var plan in allMethods)
                {
                    var other = plan.Method;
                    if (ReferenceEquals(other, method) || other.Name != method.Name)
                        continue;

                    // A newly visible overload must not remove a public AnyArgs shortcut.
                    if (!IsNewOverload(method, other))
                        return false;
                }

                return true;
            }

            bool IsNewOverload(IMethodSymbol method, IMethodSymbol other)
                => type.TypeKind == TypeKind.Class && access.Classify(method) == MemberAccess.Direct &&
                    access.Classify(other) == MemberAccess.Protected;

            static bool AllAnyArgsCompatible(ImmutableArray<IParameterSymbol> parameters)
            {
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].RefKind != RefKind.None)
                        return false;
                }

                return true;
            }

            void EmitAnyArgsMethod(
                IMethodSymbol method,
                string? cast,
                AttributeData? obsolete,
                string name,
                string setup,
                string capture)
            {
                var parameters = method.Parameters;
                AppendMethodDocs(method, obsolete);
                AppendModifiers();
                members.Append(setup).Append(' ').Append(name).Append('(');
                AppendReceiverParameter(hasParameters: true);
                members.Append("global::Moq.AnyArgs _)\n");
                members.Append("                => ").Append(capture).Append(verify ? "static " : "");
                AppendInvocation(method, "x", cast, name, "");
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        members.Append(", ");
                    members.Append("default(").Append(FormatType(parameters[i].Type)).Append(")!");
                }

                members.Append(')');
                for (var i = 0; i < parameters.Length; i++)
                {
                    var matcherType = parameters[i].Type.TypeKind == TypeKind.Dynamic ? "object" : FormatType(parameters[i].Type);
                    members.Append(", global::Moq.Sdk.AnyMatcher<").Append(matcherType).Append(">.Default");
                }

                members.Append(");\n\n");
            }

            void EmitCapturedMethod(
                IMethodSymbol method,
                string? cast,
                AttributeData? obsolete,
                string name,
                string typeParameters,
                string constraints,
                string setup,
                string capture,
                int priority,
                bool unary,
                bool expandParams,
                bool requireAllParameters)
            {
                var parameters = method.Parameters;
                AppendMethodDocs(method, obsolete);
                if (priority != 0)
                    AppendPriority(priority);
                AppendModifiers();
                members.Append(setup).Append(' ').Append(name).Append(typeParameters).Append('(');
                AppendReceiverParameter(hasParameters: parameters.Length > 0);
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        members.Append(", ");
                    var isParamsSlot = expandParams && i == parameters.Length - 1;
                    AppendSetupParameter(members, parameters[i], Escape(parameters[i].Name), withDefault: !requireAllParameters, isParamsArray: isParamsSlot);
                }

                AppendCallerParameters();
                members.Append(')').Append(constraints).Append('\n');

                if (unary)
                {
                    var input = parameters[0];
                    // Both passes visit ordinary methods in the same order. Share
                    // one strongly typed invoker across setup and verification.
                    var field = methodPrefix + (unaryIndex++).ToString(CultureInfo.InvariantCulture);
                    while (field == input.Name || names.ContainsKey(field))
                        field += "_";
                    if (!verify)
                    {
                        unaryFields ??= new StringBuilder();
                        var descriptor = Alias("global::Moq.Sdk.UnaryMethod<" + FormatType(input.Type) + ", " + FormatType(method.ReturnType) + ">");
                        unaryFields.Append("        static readonly ").Append(descriptor)
                            .Append(' ').Append(field).Append(" = new(typeof(").Append(Alias(typeName)).Append("), \"")
                            .Append(method.Name).Append("\", static (target, value) => ");
                        AppendCast(unaryFields, "target", Alias(typeName));
                        unaryFields.Append('.').Append(name).Append("(value));\n");
                    }
                    members.Append("                => ").Append(field).Append(verify ? ".Verify(" : ".Capture(")
                        .Append(self).Append(", ").Append(Escape(input.Name));
                    if (caller)
                        members.Append(", new global::Moq.Sdk.SetupLocation(").Append(file).Append(", ").Append(line).Append(')');
                    members.Append(");\n\n");
                    return;
                }

                if (parameters.Length == 0)
                {
                    members.Append("                => ").Append(capture).Append(LocationArgument).Append(verify ? "static " : "");
                    AppendInvocation(method, "x", cast, name, typeParameters);
                    members.Append("));\n\n");
                    return;
                }

                var used = CollectMethodLocalNames(parameters, method.TypeParameters);
                var locals = new string[parameters.Length];
                for (var i = 0; i < parameters.Length; i++)
                    locals[i] = Unique("__arg" + i.ToString(CultureInfo.InvariantCulture), used, suffix: true);

                members.Append("            {\n");
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].RefKind == RefKind.Out)
                        members.Append("                ").Append(Escape(parameters[i].Name)).Append(" = default!;\n");
                }

                for (var i = 0; i < parameters.Length; i++)
                {
                    var p = parameters[i];
                    var escaped = Escape(p.Name);
                    var isParamsSlot = expandParams && i == parameters.Length - 1;
                    AppendLocalValueExtraction(members, "                ", p, escaped, locals[i], isParamsSlot);
                }

                members.Append("                return ").Append(capture).Append(LocationArgument);
                AppendInvocation(method, Escape(Unique("x", used)), cast, name, typeParameters);
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        members.Append(", ");
                    AppendArgument(members, parameters[i], locals[i]);
                }

                members.Append(')');
                for (var i = 0; i < parameters.Length; i++)
                {
                    members.Append(", ");
                    var isParamsSlot = expandParams && i == parameters.Length - 1;
                    AppendMatcherExpression(members, parameters[i], Escape(parameters[i].Name), isParamsSlot);
                }

                members.Append(");\n")
                    .Append("            }\n\n");
            }

            /// <summary>
            /// Gets the type of the setup or verification of a method, and the start of the call that creates it.
            /// </summary>
            string GetReturnType(IMethodSymbol method, string typeParameters, string constraints, bool unary, out string capture)
            {
                if (verify)
                {
                    var result = method.ReturnsVoid ? null : FormatVerified(method.ReturnType);
                    capture = Factory + ".Verify<" + typeName + (result == null ? "" : ", " + result) + ">(" + self + ", \"" + method.Name + "\", ";
                    return result == null ? Verification : Verification + "<" + result + ">";
                }

                var recursive = !method.ReturnsVoid && ctx.IsRecursive(method.ReturnType);
                var signature = SetupArguments(method, typeParameters, constraints);
                if (!method.ReturnsVoid && ctx.RecursiveTaskResult(method.ReturnType) is { } taskResult)
                {
                    var taskArguments = "<" + signature + ", " + FormatType(taskResult) + ">";
                    capture = Factory + ".RecursiveTaskCapture" + taskArguments + "(" + self + ", ";
                    return "global::Moq.IRecursiveTaskSetup" + taskArguments;
                }

                var arguments = "<" + signature + ">";
                capture = Factory + (recursive ? ".RecursiveCapture" : ".Capture") + arguments + "(" + self + ", ";
                // Bind constant returns without considering the async and delegate
                // extension overloads. Keep their precedence for other result types.
                if (unary && (method.ReturnType.TypeKind == TypeKind.Enum ||
                    method.ReturnType.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Double))
                    return "global::Moq.IValueSetup" + arguments;

                return (recursive ? RecursiveSetup : Setup) + arguments;
            }

            /// <summary>
            /// Appends the start of the lambda that invokes a method. A verification invokes it
            /// on each of the mocks its path reached, so it takes the target.
            /// </summary>
            void AppendInvocation(IMethodSymbol method, string x, string? cast, string name, string typeParameters)
            {
                members.Append(verify ? x + " => " : "() => ");
                if (Accessor(method) is { } accessor)
                {
                    members.Append(accessor).Append(typeParameters).Append('(').Append(verify ? x : self + ".Object");
                    if (method.Parameters.Length != 0)
                        members.Append(", ");
                    return;
                }

                if (verify)
                    AppendCast(members, x, cast);
                else
                    AppendTarget(members, self, cast);
                members.Append('.').Append(name).Append(typeParameters).Append('(');
            }

            /// <summary>
            /// Gets the call to the accessor of a protected method. Qualified members share it from another container.
            /// </summary>
            string? Accessor(IMethodSymbol method)
            {
                if (type.TypeKind != TypeKind.Class || access.Classify(method) != MemberAccess.Protected)
                    return null;

                var call = DeclareAccessor(method);
                return qualified ? "global::Moq." + extensionClass + "." + call : call;
            }

            // One unbound entry point per slot. Identify captures a fresh invocation on every call.
            string DeclareAccessor(IMethodSymbol method)
            {
                accessorNames ??= new(SymbolEqualityComparer.Default);
                if (accessorNames.TryGetValue(method, out var existing))
                    return existing;

                var name = methodPrefix + accessorNames.Count.ToString(CultureInfo.InvariantCulture);
                while (names.ContainsKey(name) || parameterNames?.Contains(name) == true)
                    name += "_";
                accessors ??= new StringBuilder();
                var call = name;
                var indent = "        ";
                // UnsafeAccessor resolves type and method parameters by their original positions.
                if (method.ContainingType.IsGenericType)
                {
                    var owners = new Stack<INamedTypeSymbol>();
                    for (var owner = method.ContainingType; owner != null; owner = owner.ContainingType)
                        owners.Push(owner);

                    var parameters = owners.SelectMany(t => t.TypeParameters).ToImmutableArray();
                    var arguments = new List<string>(parameters.Length);
                    foreach (var owner in owners)
                    {
                        var typeArgs = owner.TypeArguments;
                        for (var i = 0; i < typeArgs.Length; i++)
                            arguments.Add(FormatType(typeArgs[i]));
                    }
                    accessors.Append(indent).Append("internal static class ").Append(name)
                        .Append(FormatTypeParameters(parameters)).Append(RenderConstraints(parameters)).Append("\n        {\n");
                    call += "<" + string.Join(", ", arguments) + ">.Invoke";
                    name = "Invoke";
                    indent += "    ";
                }
                accessorNames.Add(method, call);
                method = method.OriginalDefinition;
                accessors.Append(indent).Append("[global::System.Runtime.CompilerServices.UnsafeAccessor(")
                    .Append("global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"")
                    .Append(method.MetadataName).Append("\")]\n")
                    .Append(indent).Append(ctx.UseUpdatedMemorySafetyRules ? "internal static safe extern " : "internal static extern ")
                    .Append(FormatType(method.ReturnType)).Append(' ').Append(name);
                if (method.IsGenericMethod)
                    accessors.Append(FormatTypeParameters(method.TypeParameters));
                accessors.Append('(').Append(FormatType(method.ContainingType)).Append(" target");
                for (var i = 0; i < method.Parameters.Length; i++)
                {
                    accessors.Append(", ");
                    AppendRawParameter(accessors, method.Parameters[i], "arg" + i.ToString(CultureInfo.InvariantCulture), withDefault: false);
                }

                accessors.Append(')').Append(RenderConstraints(method.TypeParameters)).Append(";\n");
                if (method.ContainingType.IsGenericType)
                    accessors.Append("        }\n");
                accessors.Append('\n');
                return call;
            }

            void AppendPriority(int priority)
            {
                needsPriority = true;
                members.Append("            [").Append(ctx.UseAliases ? Alias(PriorityAttribute + "Attribute") : PriorityAttribute)
                    .Append('(').Append(priority.ToString(CultureInfo.InvariantCulture)).Append(")]\n");
            }

            void EmitPredicateForwarder(
                IMethodSymbol method,
                AttributeData? obsolete,
                string name,
                string typeParameters,
                string constraints,
                string setup,
                bool expandParams,
                int predSlot0,
                int predSlot1,
                int priority)
            {
                var parameters = method.Parameters;
                var lastPred = predSlot1 >= 0 ? predSlot1 : predSlot0;

                AppendMethodDocs(method, obsolete);
                AppendPriority(priority);
                AppendModifiers();
                members.Append(setup).Append(' ').Append(name).Append(typeParameters).Append('(');
                AppendReceiverParameter(hasParameters: true);
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        members.Append(", ");

                    var p = parameters[i];
                    var escaped = Escape(p.Name);
                    if (i == predSlot0 || i == predSlot1)
                    {
                        var predicate = PredicateType + "<" + FormatType(p.Type) + ">";
                        members.Append(method.IsGenericMethod ? predicate : Alias(predicate)).Append(' ').Append(escaped);
                    }
                    else
                    {
                        var isParamsSlot = expandParams && i == parameters.Length - 1;
                        AppendSetupParameter(members, p, escaped, withDefault: i > lastPred, isParamsArray: isParamsSlot);
                    }
                }

                AppendCallerParameters();
                members.Append(')').Append(constraints).Append('\n');
                members.Append("                => ");
                // Bind directly to this class's overloads instead of searching every extension container.
                if (!qualified && (name == self || name == file || name == line || parameters.Any(p => p.Name == method.Name)))
                    members.Append("global::Moq.").Append(extensionClass).Append('.');
                members.Append(name).Append(typeParameters).Append('(').Append(self).Append(", ");
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        members.Append(", ");

                    var p = parameters[i];
                    var escaped = Escape(p.Name);
                    if (i == predSlot0 || i == predSlot1)
                    {
                        var arg = ArgType + "<" + FormatType(p.Type) + ">";
                        members.Append(method.IsGenericMethod ? arg : Alias(arg)).Append(".Is(").Append(escaped).Append(')');
                    }
                    else
                    {
                        AppendArgument(members, p, escaped);
                    }
                }

                AppendCallerArguments();
                members.Append(");\n\n");
            }

            bool IsSlotEligibleForPredicate(IMethodSymbol method, int pos, List<MethodPlan> allMethods, List<IndexerPlan> allIndexers)
            {
                var p = method.Parameters[pos];
                if (p.RefKind != RefKind.None || p.IsParams)
                    return false;

                if (p.Type.SpecialType == SpecialType.System_Object ||
                    p.Type.TypeKind == TypeKind.Dynamic ||
                    IsDelegateType(p.Type))
                    return false;

                if (HasTypeParameterOnlyInSlots(method, pos, -1))
                    return false;

                if (HasCompetingDelegateAt(method, pos, lastPred: pos, allMethods, allIndexers))
                    return false;

                return true;
            }

            static bool HasTypeParameterOnlyInSlots(IMethodSymbol method, int slot0, int slot1)
            {
                if (method.TypeParameters.Length == 0)
                    return false;

                var parameters = method.Parameters;
                HashSet<ITypeParameterSymbol>? inSlots = null;
                CollectMethodTypeParameters(parameters[slot0].Type, ref inSlots);
                if (slot1 >= 0)
                    CollectMethodTypeParameters(parameters[slot1].Type, ref inSlots);

                if (inSlots == null || inSlots.Count == 0)
                    return false;

                HashSet<ITypeParameterSymbol>? outside = null;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i == slot0 || i == slot1)
                        continue;

                    CollectMethodTypeParameters(parameters[i].Type, ref outside);
                }

                foreach (var tp in inSlots)
                {
                    if (outside == null || !outside.Contains(tp))
                        return true;
                }

                return false;
            }

            static void CollectMethodTypeParameters(ITypeSymbol type, ref HashSet<ITypeParameterSymbol>? result)
            {
                switch (type)
                {
                    case ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } tp:
                        (result ??= new HashSet<ITypeParameterSymbol>(SymbolEqualityComparer.Default)).Add(tp);
                        break;
                    case IArrayTypeSymbol array:
                        CollectMethodTypeParameters(array.ElementType, ref result);
                        break;
                    case INamedTypeSymbol named:
                        var args = named.TypeArguments;
                        for (var i = 0; i < args.Length; i++)
                            CollectMethodTypeParameters(args[i], ref result);
                        if (named.ContainingType != null)
                            CollectMethodTypeParameters(named.ContainingType, ref result);
                        break;
                }
            }

            bool HasCompetingDelegateAt(
                IMethodSymbol method,
                int pos,
                int lastPred,
                List<MethodPlan> allMethods,
                List<IndexerPlan> allIndexers)
            {
                var sMin = Math.Max(lastPred + 1, GetRequiredParameterCount(method.Parameters));
                var sMax = HasParamsArray(method.Parameters) ? int.MaxValue : method.Parameters.Length;

                for (var i = 0; i < allMethods.Count; i++)
                {
                    var other = allMethods[i].Method;
                    if (ReferenceEquals(other, method) ||
                        !string.Equals(other.Name, method.Name, StringComparison.Ordinal) ||
                        other.TypeParameters.Length != method.TypeParameters.Length || IsNewOverload(method, other))
                        continue;

                    if (CompetingParametersAcceptDelegate(other.Parameters, pos, sMin, sMax))
                        return true;
                }

                // In C# 14 (non-indexer mode), indexers emit as methods named after their MetadataName (typically "Item").
                if (!RendersIndexers && method.TypeParameters.Length == 0)
                {
                    for (var i = 0; i < allIndexers.Count; i++)
                    {
                        var prop = allIndexers[i].Property;
                        if (string.Equals(prop.MetadataName, method.Name, StringComparison.Ordinal) &&
                            CompetingParametersAcceptDelegate(prop.Parameters, pos, sMin, sMax))
                            return true;
                    }
                }

                return false;
            }

            bool CompetingParametersAcceptDelegate(ImmutableArray<IParameterSymbol> otherParams, int pos, int sMin, int sMax)
            {
                var oMin = GetRequiredParameterCount(otherParams);
                var oHasParams = HasParamsArray(otherParams);
                var oMax = oHasParams ? int.MaxValue : otherParams.Length;

                if (sMin > oMax || oMin > sMax)
                    return false;

                if (pos < otherParams.Length)
                {
                    var op = otherParams[pos];
                    if (op.RefKind is RefKind.Ref or RefKind.Out)
                        return false;

                    if (IsParamsArray(op, out var elemType))
                        return AcceptsDelegateValue(elemType) || AcceptsDelegateValue(op.Type);

                    return AcceptsDelegateValue(op.Type);
                }

                if (oHasParams && IsParamsArray(otherParams[otherParams.Length - 1], out var tailElemType))
                    return AcceptsDelegateValue(tailElemType);

                return false;
            }

            bool AcceptsDelegateValue(ITypeSymbol type) => type switch
            {
                { TypeKind: TypeKind.Delegate } => true,
                { SpecialType: SpecialType.System_Delegate or SpecialType.System_MulticastDelegate or SpecialType.System_Object } => true,
                { TypeKind: TypeKind.Dynamic } => true,
                INamedTypeSymbol { TypeKind: TypeKind.Interface } iface => ctx.IsDelegateInterface(iface),
                ITypeParameterSymbol tp => CanTypeParameterAcceptDelegate(tp),
                _ => false,
            };

            bool CanTypeParameterAcceptDelegate(ITypeParameterSymbol tp)
            {
                if (tp.HasValueTypeConstraint || tp.HasUnmanagedTypeConstraint || tp.HasConstructorConstraint)
                    return false;

                var constraints = tp.ConstraintTypes;
                for (var i = 0; i < constraints.Length; i++)
                {
                    if (!AcceptsDelegateValue(constraints[i]))
                        return false;
                }

                return true;
            }

            static bool IsDelegateType(ITypeSymbol type)
                => type.TypeKind == TypeKind.Delegate ||
                   type.SpecialType is SpecialType.System_Delegate or SpecialType.System_MulticastDelegate;

            static int GetRequiredParameterCount(ImmutableArray<IParameterSymbol> parameters)
            {
                var required = 0;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (!parameters[i].IsOptional && !parameters[i].IsParams)
                        required++;
                }

                return required;
            }

            static bool HasParamsArray(ImmutableArray<IParameterSymbol> parameters)
                => parameters.Length > 0 && IsParamsArray(parameters[parameters.Length - 1], out _);

            static bool IsParamsArray(IParameterSymbol parameter, out ITypeSymbol elementType)
            {
                if (parameter.IsParams && parameter.Type is IArrayTypeSymbol { IsSZArray: true } array)
                {
                    elementType = array.ElementType;
                    return true;
                }

                elementType = null!;
                return false;
            }

            void RenderProperty(PropertyPlan plan)
            {
                var property = plan.Property;
                var value = FormatType(property.Type);
                var escapedName = Escape(property.Name);
                var getter = "global::System.Func<" + value + ">";
                RecordObsolete(FindObsolete(access.Getter(property)));
                var setter = CanSet(property, out var setterObsolete) ? "global::System.Action<" + value + ">" : null;
                if (setter != null)
                    RecordObsolete(setterObsolete);
                var assignable = IsAssignable(property);

                AppendDocs(property, verify ? "Verifies calls to the <c>" : "Sets up the <c>", "</c> property.", plan.Obsolete);
                AppendModifiers();
                members.Append(GetPropertyType(property, getter, setter, assignable, out var open))
                    .Append(' ').Append(escapedName);
                if (qualified)
                {
                    members.Append('(');
                    AppendReceiverParameter(hasParameters: false);
                    members.Append(')');
                }

                members.Append('\n')
                    .Append(assignable ? "            {\n                get => " : "                => ")
                    .Append(open).Append("static x => _ = ");
                AppendPropertyAccess(property, "x", plan.Cast);
                if (setter != null)
                {
                    members.Append(", static (x, value) => ");
                    AppendPropertyAccess(property, "x", plan.Cast, value: "value");
                }

                members.Append(assignable ? "));\n" : ");\n");
                if (assignable)
                {
                    members.Append("                set => ");
                    AppendAssign(getter, value);
                    members.Append('.').Append(escapedName).Append(", value.Value);\n")
                        .Append("            }\n");
                }

                members.Append('\n');
            }

            /// <summary>
            /// Whether the setup of the property can be assigned the value its getter returns. A property that
            /// returns a mock is navigated into instead, and an interface has no conversion to the wrapper.
            /// </summary>
            bool IsAssignable(IPropertySymbol property)
                => !verify && !qualified && property.Type.TypeKind != TypeKind.Interface && !ctx.IsRecursive(property.Type);

            void AppendAssign(string getter, string value)
                => members.Append(Factory).Append(".Assign<").Append(getter).Append(", ").Append(value).Append(">(").Append(self);

            /// <summary>
            /// Gets the type of the setup or verification of a property or indexer, and the start of the call that creates it.
            /// </summary>
            string GetPropertyType(IPropertySymbol property, string getter, string? setter, bool assignable, out string open)
            {
                var value = verify ? FormatVerified(property.Type) : FormatResult(property.Type);
                var target = ">(" + self + ", " + (property.IsIndexer ? LocationArgument : "") + "\"" + property.MetadataName + "\", ";
                if (verify)
                {
                    open = Factory + ".VerifyProperty<" + typeName + ", " + value + target;
                    return (setter == null ? "global::Moq.VerificationProperty<" : "global::Moq.WritableVerificationProperty<") + value + ">";
                }

                var taskResult = ctx.RecursiveTaskResult(property.Type);
                var recursive = taskResult != null || ctx.IsRecursive(property.Type);
                var arguments = getter + ", " + (setter == null ? "" : setter + ", ") + value +
                    (taskResult == null ? "" : ", " + FormatType(taskResult));
                var type = (taskResult != null
                    ? assignable ? "global::Moq.TaskPropertyValue" : "global::Moq.IRecursiveTaskPropertySetup"
                    : assignable ? PropertyValue : recursive ? RecursivePropertySetup : PropertySetup) + "<" + arguments + ">";
                open = (assignable ? "new " + type + "(" : "") + Factory +
                    (taskResult != null ? ".RecursiveTask" : recursive ? ".Recursive" : ".") + (property.IsIndexer ? "Indexer<" : "Property<") + typeName + ", " + arguments + target;
                return type;
            }

            void RenderIndexer(IndexerPlan plan)
            {
                var property = plan.Property;
                var parameters = property.Parameters;
                var name = property.MetadataName;
                caller = ctx.HasLocations && !verify && maxArity[name] == parameters.Length;
                var value = FormatType(property.Type);

                scratch.Clear();
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        scratch.Append(", ");
                    scratch.Append(FormatType(parameters[i].Type));
                }

                var keys = scratch.ToString();
                var getter = "global::System.Func<" + keys + ", " + value + ">";
                RecordObsolete(FindObsolete(access.Getter(property)));
                var setter = CanSet(property, out var setterObsolete) ? "global::System.Action<" + keys + ", " + value + ">" : null;
                if (setter != null)
                    RecordObsolete(setterObsolete);

                EmitIndexerMember(plan, name, getter, setter, value, expandParams: plan.HasParamsArray, requireAllParameters: false);

                if (plan.HasParamsArray)
                {
                    var wholeArrayKey = RendersIndexers
                        ? BuildEmittedIndexerSignatureKey("this[]", parameters, expandParams: false)
                        : BuildEmittedSignatureKey(name, 0, parameters, expandParams: false, predSlot0: -1, predSlot1: -1);
                    if (signatures.Add(wholeArrayKey))
                        EmitIndexerMember(plan, name, getter, setter, value, expandParams: false, requireAllParameters: true);
                }
            }

            void EmitIndexerMember(
                IndexerPlan plan,
                string name,
                string getter,
                string? setter,
                string value,
                bool expandParams,
                bool requireAllParameters)
            {
                var property = plan.Property;
                var parameters = property.Parameters;

                var used = new HashSet<string>(StringComparer.Ordinal) { self };
                for (var i = 0; i < parameters.Length; i++)
                    used.Add(parameters[i].Name);

                // The result of a method can't be assigned, and a key named value would clash with the one of the set accessor.
                var assignable = RendersIndexers && !used.Contains("value") && IsAssignable(property);
                var x = Escape(Unique("x", used));
                var v = Escape(Unique("value", used));
                var locals = new string[parameters.Length];
                for (var i = 0; i < parameters.Length; i++)
                    locals[i] = Unique("__arg" + i.ToString(CultureInfo.InvariantCulture), used, suffix: true);

                AppendDocs(property, verify ? "Verifies calls to the <c>" : "Sets up the <c>", "</c> indexer.", plan.Obsolete);
                AppendModifiers();
                members.Append(GetPropertyType(property, getter, setter, assignable, out var open)).Append(' ');
                if (RendersIndexers)
                {
                    members.Append("this[");
                }
                else
                {
                    members.Append(Escape(name)).Append('(');
                    AppendReceiverParameter(hasParameters: true);
                }

                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        members.Append(", ");
                    var isParamsSlot = expandParams && i == parameters.Length - 1;
                    AppendSetupParameter(members, parameters[i], Escape(parameters[i].Name), withDefault: !requireAllParameters, isParamsArray: isParamsSlot);
                }

                AppendCallerParameters();
                members.Append(RendersIndexers
                    ? "]\n            {\n                get\n                {\n"
                    : ")\n            {\n");

                var indent = RendersIndexers ? "                    " : "                ";
                for (var i = 0; i < parameters.Length; i++)
                {
                    var isParamsSlot = expandParams && i == parameters.Length - 1;
                    AppendLocalValueExtraction(members, indent, parameters[i], Escape(parameters[i].Name), locals[i], isParamsSlot);
                }

                members.Append(indent).Append("return ").Append(open).Append(x).Append(" => _ = ");
                AppendPropertyAccess(property, x, plan.Cast, locals);

                if (setter != null)
                {
                    members.Append(", (").Append(x).Append(", ").Append(v).Append(") => ");
                    AppendPropertyAccess(property, x, plan.Cast, locals, v);
                }

                for (var i = 0; i < parameters.Length; i++)
                {
                    members.Append(", ");
                    var isParamsSlot = expandParams && i == parameters.Length - 1;
                    AppendMatcherExpression(members, parameters[i], Escape(parameters[i].Name), isParamsSlot);
                }

                members.Append(assignable ? "));\n" : ");\n");
                if (RendersIndexers)
                    members.Append("                }\n");

                if (assignable)
                {
                    members.Append("                set => ");
                    AppendAssign(getter, value);
                    members.Append('[');
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0)
                            members.Append(", ");
                        AppendArgument(members, parameters[i], Escape(parameters[i].Name));
                    }

                    AppendCallerArguments();
                    members.Append("], value.Value);\n");
                }

                members.Append("            }\n\n");
            }

            void AppendPropertyAccess(IPropertySymbol property, string x, string? cast, string[]? keys = null, string? value = null)
            {
                var method = value == null ? access.Getter(property)! : access.Setter(property)!;
                var accessor = Accessor(method);
                if (accessor != null)
                    members.Append(accessor).Append('(').Append(x);
                else
                {
                    AppendCast(members, x, cast);
                    if (keys == null)
                        members.Append('.').Append(Escape(property.Name));
                    else
                        members.Append('[');
                }

                if (keys != null)
                {
                    for (var i = 0; i < keys.Length; i++)
                    {
                        if (i > 0 || accessor != null)
                            members.Append(", ");
                        AppendArgument(members, property.Parameters[i], keys[i]);
                    }
                    if (accessor == null)
                        members.Append(']');
                }

                if (value != null)
                    members.Append(accessor == null ? " = " : ", ").Append(value);
                if (accessor != null)
                    members.Append(')');
            }

            void RenderEvent(EventPlan plan)
            {
                var @event = plan.Event;
                var handler = FormatType(@event.Type);
                var handleType = Alias(verify ? "global::Moq.VerificationEvent<" + handler + ">" : GetEventHandleType(@event));
                var escapedName = Escape(@event.Name);

                AppendDocs(@event, verify ? "Verifies subscriptions and unsubscriptions to <c>" : "Gets the event handle for <c>", "</c>.", plan.Obsolete);
                AppendModifiers();
                members.Append(handleType).Append(' ').Append(qualified ? QualifiedEventName(@event) : escapedName);
                if (qualified)
                {
                    members.Append('(');
                    AppendReceiverParameter(hasParameters: false);
                    members.Append(")\n                ");
                }
                else
                    members.Append(' ');

                if (!verify)
                {
                    members.Append("=> new(").Append(self).Append(", \"").Append(@event.Name).Append("\");\n\n");
                    return;
                }

                RecordObsolete(FindObsolete(@event.AddMethod));
                RecordObsolete(FindObsolete(@event.RemoveMethod));
                members.Append("=> ").Append(Factory).Append(".VerifyEvent<").Append(typeName).Append(", ")
                    .Append(handler).Append(">(").Append(self).Append(", \"").Append(@event.Name).Append('"');
                AppendEventAccessor(@event.AddMethod!, escapedName, " += ");
                AppendEventAccessor(@event.RemoveMethod!, escapedName, " -= ");
                members.Append(");\n\n");
            }

            void AppendEventAccessor(IMethodSymbol method, string escapedName, string operation)
            {
                members.Append(", static (target, handler) => ");
                if (Accessor(method) is { } accessor)
                    members.Append(accessor).Append("(target, handler)");
                else
                {
                    AppendCast(members, "target", SymbolEqualityComparer.Default.Equals(method.ContainingType, type)
                        ? null : FormatType(method.ContainingType));
                    members.Append('.').Append(escapedName).Append(operation).Append("handler");
                }
            }

            string GetEventHandleType(IEventSymbol @event)
            {
                if (@event.Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke })
                {
                    var invokeParams = invoke.Parameters;
                    if (invokeParams.Length == 2 &&
                        invokeParams[0].RefKind == RefKind.None &&
                        invokeParams[0].Type.SpecialType == SpecialType.System_Object &&
                        invokeParams[1].RefKind == RefKind.None &&
                        IsSupported(invokeParams[1].Type))
                    {
                        if (ctx.FormatKey(invokeParams[1].Type) == "global::System.EventArgs")
                            return "global::Moq.MockEvent";

                        return "global::Moq.MockEvent<" + FormatType(invokeParams[1].Type) + ">";
                    }

                    if (invokeParams.Length <= 4)
                    {
                        var allSupported = true;
                        for (var i = 0; i < invokeParams.Length; i++)
                        {
                            if (invokeParams[i].RefKind != RefKind.None || !IsSupported(invokeParams[i].Type))
                            {
                                allSupported = false;
                                break;
                            }
                        }

                        if (allSupported)
                        {
                            if (invokeParams.Length == 0)
                                return "global::Moq.MockDelegateEvent";

                            scratch.Clear();
                            scratch.Append("global::Moq.MockDelegateEvent<");
                            for (var i = 0; i < invokeParams.Length; i++)
                            {
                                if (i > 0)
                                    scratch.Append(", ");
                                scratch.Append(FormatType(invokeParams[i].Type));
                            }

                            scratch.Append('>');
                            return scratch.ToString();
                        }
                    }
                }

                return "global::Moq.MockEvent";
            }

            /// <summary>
            /// Gets the type arguments for the setup of the method: a delegate matching its original signature,
            /// and the type it returns, if any.
            /// </summary>
            string SetupArguments(IMethodSymbol method, string typeParameters, string constraints)
            {
                if (setupArguments.TryGetValue(method, out var arguments))
                    return arguments;

                var result = method.ReturnsVoid ? null : FormatType(method.ReturnType);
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
                            scratch.Append(FormatType(parameters[i].Type));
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
                        .Append("            public delegate ").Append(FormatType(method.ReturnType)).Append(' ').Append(escaped).Append(typeParameters)
                        .Append('(');
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0)
                            delegates.Append(", ");
                        AppendRawParameter(delegates, parameters[i], Escape(parameters[i].Name), withDefault: false);
                    }

                    delegates.Append(')').Append(constraints).Append(";\n");

                    signature = "global::Moq." + ClassName + "." + delegatesClass + "." + escaped + typeParameters;
                }

                arguments = result == null ? signature : signature + ", " + FormatResult(method.ReturnType);
                setupArguments.Add(method, arguments);
                return arguments;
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

            HashSet<string> CollectMethodLocalNames(ImmutableArray<IParameterSymbol> parameters, ImmutableArray<ITypeParameterSymbol> typeParameters)
            {
                var used = new HashSet<string>(StringComparer.Ordinal) { self };
                for (var i = 0; i < parameters.Length; i++)
                    used.Add(parameters[i].Name);
                for (var i = 0; i < typeParameters.Length; i++)
                    used.Add(typeParameters[i].Name);

                return used;
            }

            void AppendLocalValueExtraction(
                StringBuilder sb,
                string indent,
                IParameterSymbol parameter,
                string paramName,
                string localName,
                bool isParamsArray)
            {
                if (parameter.RefKind == RefKind.Out)
                {
                    sb.Append(indent).Append(FormatType(parameter.Type)).Append(' ').Append(localName).Append(" = default!;\n");
                    return;
                }

                sb.Append(indent);
                if (parameter.Type.TypeKind == TypeKind.Dynamic && parameter.RefKind == RefKind.None)
                    sb.Append("object? ");
                else
                    sb.Append("var ");

                sb.Append(localName).Append(" = ").Append(Factory);
                if (isParamsArray)
                {
                    sb.Append(".ParamsValue(").Append(paramName).Append(");\n");
                }
                else if (HasNonNullExplicitDefault(parameter))
                {
                    sb.Append(".Value(").Append(paramName).Append(", ");
                    AppendDefault(sb, parameter);
                    sb.Append(");\n");
                }
                else
                {
                    sb.Append(".Value(").Append(paramName).Append(");\n");
                }
            }

            void AppendMatcherExpression(
                StringBuilder sb,
                IParameterSymbol parameter,
                string paramName,
                bool isParamsArray)
            {
                if (parameter.RefKind == RefKind.Out)
                {
                    sb.Append(Factory).Append(".Out<").Append(FormatType(parameter.Type)).Append(">()");
                }
                else if (isParamsArray)
                {
                    sb.Append(Factory).Append(".ParamsMatcher(").Append(paramName).Append(')');
                }
                else if (HasNonNullExplicitDefault(parameter))
                {
                    sb.Append(Factory).Append(".Matcher(").Append(paramName).Append(", ");
                    AppendDefault(sb, parameter);
                    sb.Append(')');
                }
                else
                {
                    sb.Append(Factory).Append(".Matcher(").Append(paramName).Append(')');
                }
            }

            static bool HasNonNullExplicitDefault(IParameterSymbol parameter)
                => parameter.HasExplicitDefaultValue && parameter.ExplicitDefaultValue is not null;

            void AppendMethodDocs(IMethodSymbol method, AttributeData? obsolete)
                => AppendDocs(method, verify ? "Verifies calls to <c>" : "Sets up <c>", "</c>.", obsolete);

            void AppendDocs(ISymbol member, string prefix, string suffix, AttributeData? obsolete)
            {
                members.Append("            /// <summary>\n")
                    .Append("            /// ").Append(prefix);
                AppendEscapedXml(members, ctx.FormatDoc(member));
                members.Append(suffix).Append('\n')
                    .Append("            /// </summary>\n");

                if (obsolete != null)
                {
                    RecordObsolete(obsolete);
                    members.Append("            [global::System.Obsolete(");
                    var wrote = false;
                    var args = obsolete.ConstructorArguments;
                    for (var i = 0; i < args.Length; i++)
                    {
                        if (wrote)
                            members.Append(", ");
                        members.Append(args[i].ToCSharpString());
                        wrote = true;
                    }

                    var named = obsolete.NamedArguments;
                    for (var i = 0; i < named.Length; i++)
                    {
                        var argument = named[i];
                        if (!ctx.SupportsObsoleteNamedArgument(argument.Key))
                            continue;

                        if (wrote)
                            members.Append(", ");
                        members.Append(argument.Key).Append(" = ").Append(argument.Value.ToCSharpString());
                        wrote = true;
                    }

                    members.Append(")]\n");
                }
            }

            // Members inherited from other types are invoked through a cast to avoid ambiguities and hiding.
            string? GetCast(ISymbol member)
                => type.TypeKind == TypeKind.Delegate || SymbolEqualityComparer.Default.Equals(member.ContainingType, type)
                    ? null
                    : FormatType(member.ContainingType);

            string FormatType(ITypeSymbol symbol)
            {
                RecordTypeObsolete(symbol);
                return ctx.FormatType(symbol);
            }

            string FormatResult(ITypeSymbol symbol)
            {
                RecordTypeObsolete(symbol);
                return ctx.FormatResult(symbol);
            }

            string FormatVerified(ITypeSymbol symbol)
            {
                RecordTypeObsolete(symbol);
                return ctx.FormatVerified(symbol);
            }

            void RecordObsolete(AttributeData? obsolete)
            {
                if (GetObsoleteDiagnosticId(obsolete) is { } id)
                    RecordObsoleteDiagnosticId(id);
            }

            void RecordTypeObsolete(ITypeSymbol symbol)
            {
                var ids = ctx.GetObsoleteDiagnosticIds(symbol);
                for (var i = 0; i < ids.Length; i++)
                    RecordObsoleteDiagnosticId(ids[i]);
            }

            void RecordObsoleteDiagnosticId(string id)
            {
                if (string.Equals(id, "CS0612", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(id, "CS0618", StringComparison.OrdinalIgnoreCase))
                    return;

                if (IsValidPragmaDiagnosticId(id))
                    (obsoleteDiagnosticIds ??= new SortedSet<string>(StringComparer.Ordinal)).Add(id);
                else
                    disableAllWarnings = true;
            }

            void AppendPragmaWarningDisable(StringBuilder sb)
            {
                if (disableAllWarnings)
                {
                    sb.Append("#pragma warning disable\n");
                    return;
                }

                sb.Append("#pragma warning disable CS0612, CS0618");
                if (obsoleteDiagnosticIds != null)
                {
                    foreach (var id in obsoleteDiagnosticIds)
                        sb.Append(", ").Append(id);
                }

                sb.Append('\n');
            }

            bool IsAccessible(ISymbol member) => access.Classify(member) != MemberAccess.None;

            bool CanGet(IPropertySymbol property, out AttributeData? obsolete)
            {
                if (access.Getter(property) is { } getter)
                {
                    obsolete = FindObsolete(getter);
                    return !IsObsoleteError(obsolete) && IsAccessible(getter);
                }

                obsolete = null;
                return false;
            }

            bool CanSet(IPropertySymbol property, out AttributeData? obsolete)
            {
                if (access.Setter(property) is { IsInitOnly: false } setter)
                {
                    obsolete = FindObsolete(setter);
                    return !IsObsoleteError(obsolete) && IsAccessible(setter);
                }

                obsolete = null;
                return false;
            }

            string BuildEmittedSignatureKey(
                string name,
                int arity,
                ImmutableArray<IParameterSymbol> parameters,
                bool expandParams,
                int predSlot0,
                int predSlot1)
            {
                scratch.Clear();
                scratch.Append(name).Append('`').Append(arity).Append('(');
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        scratch.Append(',');
                    var isParamsSlot = expandParams && i == parameters.Length - 1;
                    var isPred = i == predSlot0 || i == predSlot1;
                    AppendEmittedParameterKey(scratch, parameters[i], isParamsSlot, isPred);
                }

                scratch.Append(')');
                return scratch.ToString();
            }

            string BuildEmittedIndexerSignatureKey(
                string prefix,
                ImmutableArray<IParameterSymbol> parameters,
                bool expandParams)
            {
                scratch.Clear();
                scratch.Append(prefix).Append('(');
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                        scratch.Append(',');
                    var isParamsSlot = expandParams && i == parameters.Length - 1;
                    AppendEmittedParameterKey(scratch, parameters[i], isParamsSlot, isPredicate: false);
                }

                scratch.Append(')');
                return scratch.ToString();
            }

            void AppendEmittedParameterKey(StringBuilder sb, IParameterSymbol parameter, bool isParamsArray, bool isPredicate)
            {
                if (parameter.RefKind != RefKind.None)
                    sb.Append('&');

                if (parameter.RefKind == RefKind.Out)
                {
                    AppendTypeKey(sb, parameter.Type);
                }
                else if (isPredicate)
                {
                    sb.Append("global::System.Predicate<");
                    AppendTypeKey(sb, parameter.Type);
                    sb.Append('>');
                }
                else if (isParamsArray && parameter.Type is IArrayTypeSymbol { IsSZArray: true } array)
                {
                    sb.Append("global::Moq.Arg<");
                    AppendTypeKey(sb, array.ElementType);
                    sb.Append(">[]");
                }
                else
                {
                    sb.Append("global::Moq.Arg<");
                    AppendTypeKey(sb, parameter.Type);
                    sb.Append('>');
                }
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

                    // Substitution can turn "class, TEntity" into a base class constraint.
                    // It replaces the primary constraint and must precede any interfaces.
                    var constraintTypes = tp.ConstraintTypes;
                    var baseClass = constraintTypes.FirstOrDefault(static t => t.TypeKind == TypeKind.Class &&
                        t.SpecialType is not (SpecialType.System_Object or SpecialType.System_Enum or
                            SpecialType.System_Delegate or SpecialType.System_MulticastDelegate));
                    if (baseClass != null)
                        AppendConstraint(FormatType(baseClass));
                    else if (tp.HasReferenceTypeConstraint)
                        AppendConstraint(tp.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
                    else if (tp.HasUnmanagedTypeConstraint)
                        AppendConstraint("unmanaged");
                    else if (tp.HasValueTypeConstraint)
                        AppendConstraint("struct");
                    else if (tp.HasNotNullConstraint)
                        AppendConstraint("notnull");

                    for (var c = 0; c < constraintTypes.Length; c++)
                    {
                        var type = constraintTypes[c];
                        if (type.SpecialType != SpecialType.System_Object && !SymbolEqualityComparer.Default.Equals(type, baseClass))
                            AppendConstraint(FormatType(type));
                    }

                    if (tp.HasConstructorConstraint && !tp.HasValueTypeConstraint)
                        AppendConstraint("new()");

                    if (count == 0)
                        sb.Length = start;
                }

                return sb.Length == 0 ? "" : sb.ToString();
            }

            void AppendSetupParameter(StringBuilder sb, IParameterSymbol parameter, string name, bool withDefault, bool isParamsArray)
            {
                if (isParamsArray && parameter.Type is IArrayTypeSymbol { IsSZArray: true } array)
                {
                    sb.Append("params ").Append(ArgType).Append('<').Append(FormatType(array.ElementType)).Append(">[]");
                    if (parameter.Type.NullableAnnotation == NullableAnnotation.Annotated)
                        sb.Append('?');
                    sb.Append(' ').Append(name);
                    return;
                }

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

                if (parameter.RefKind == RefKind.Out)
                {
                    sb.Append(FormatType(parameter.Type)).Append(' ').Append(name);
                    return;
                }

                var arg = ArgType + "<" + FormatType(parameter.Type) + ">";
                sb.Append(parameter.ContainingSymbol is IMethodSymbol { IsGenericMethod: true } ? arg : Alias(arg)).Append(' ').Append(name);

                if (withDefault && parameter.HasExplicitDefaultValue)
                    sb.Append(" = default");
            }

            void AppendRawParameter(StringBuilder sb, IParameterSymbol parameter, string name, bool withDefault)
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

                sb.Append(FormatType(parameter.Type)).Append(' ').Append(name);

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

                var paramType = FormatType(parameter.Type);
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
            // would shadow or conflict with the extensions, as the ones every mock has do.
            var reserved = new HashSet<string>(StringComparer.Ordinal) { "Sdk", "Verify" };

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
            }
        }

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

        static string? GetObsoleteDiagnosticId(AttributeData? attribute)
        {
            if (attribute is null || IsObsoleteError(attribute))
                return null;

            var named = attribute.NamedArguments;
            for (var i = 0; i < named.Length; i++)
            {
                if (named[i].Key == "DiagnosticId" &&
                    named[i].Value.Value is string id &&
                    !string.IsNullOrEmpty(id))
                {
                    return id;
                }
            }

            return null;
        }

        static bool IsValidPragmaDiagnosticId(string id)
            => SyntaxFacts.IsValidIdentifier(id) && SyntaxFacts.GetKeywordKind(id) == SyntaxKind.None;

        static ImmutableArray<string> CollectObsoleteDiagnosticIds(ITypeSymbol type)
        {
            ImmutableArray<string>.Builder? ids = null;
            Collect(type, ref ids);
            return ids?.ToImmutable() ?? ImmutableArray<string>.Empty;

            static void Collect(ITypeSymbol current, ref ImmutableArray<string>.Builder? ids)
            {
                switch (current)
                {
                    case IArrayTypeSymbol array:
                        Collect(array.ElementType, ref ids);
                        break;
                    case IPointerTypeSymbol pointer:
                        Collect(pointer.PointedAtType, ref ids);
                        break;
                    case INamedTypeSymbol named:
                        if (GetObsoleteDiagnosticId(FindObsolete(named)) is { } id)
                            (ids ??= ImmutableArray.CreateBuilder<string>()).Add(id);

                        if (named.ContainingType != null)
                            Collect(named.ContainingType, ref ids);

                        if (named.IsGenericType)
                        {
                            var args = named.TypeArguments;
                            for (var i = 0; i < args.Length; i++)
                                Collect(args[i], ref ids);
                        }

                        break;
                }
            }
        }

        static bool HasAccessibleSettableProperty(INamedTypeSymbol? type, string name)
        {
            if (type == null)
                return false;

            var members = type.GetMembers(name);
            for (var i = 0; i < members.Length; i++)
            {
                if (members[i] is IPropertySymbol { SetMethod: { DeclaredAccessibility: Accessibility.Public } })
                    return true;
            }

            return false;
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
