using Microsoft.CodeAnalysis;

namespace Moq.CodeFixes
{
    public static class MockDiagnostics
    {
        public static DiagnosticDescriptor LegacyApi { get; } = new(
            "MOQ100",
            "Migrate Moq 4 API",
            "'{0}' is obsolete in Moq 5. Apply the Moq code fix or run 'dnx dotnet-moq migrate' and review remaining usages (see the 'moq' skill in the Moq package){1}",
            "Migration",
            DiagnosticSeverity.Error,
            true);

        public static DiagnosticDescriptor PartialEmbeddedAttribute { get; } = new(
            "MOQ101",
            "EmbeddedAttribute must be partial",
            "Add 'partial' to Microsoft.CodeAnalysis.EmbeddedAttribute so it can share Moq 5's declaration",
            "Migration",
            DiagnosticSeverity.Error,
            true);

        public static DiagnosticDescriptor SimplifySetup { get; } = new DiagnosticDescriptor(
            "MOQ001",
            ThisAssembly.Strings.SimplifySetup.Title,
            Resources.SimplifySetup_Message,
            "Style",
            DiagnosticSeverity.Info,
            true,
            ThisAssembly.Strings.SimplifySetup.Description);

        public static DiagnosticDescriptor HiddenMember { get; } = new DiagnosticDescriptor(
            "MOQ002",
            ThisAssembly.Strings.HiddenMember.Title,
            Resources.HiddenMember_Message,
            "Usage",
            DiagnosticSeverity.Info,
            true,
            ThisAssembly.Strings.HiddenMember.Description);

        public static DiagnosticDescriptor UnsafeSignature { get; } = new DiagnosticDescriptor(
            "MOQ003",
            "Ref structs and pointers require compile-time stunts",
            "'{0}.{1}' uses a ref struct or pointer and requires compile-time stunts and AllowUnsafeBlocks",
            "Build",
            DiagnosticSeverity.Error,
            true,
            "Proxying ref structs and pointers generates unsafe code. EnableCompileTimeStunts and AllowUnsafeBlocks must both be true, or that code does not compile.");

        public static DiagnosticDescriptor HiddenRecursiveMember { get; } = new DiagnosticDescriptor(
            "MOQ009",
            "A fluent operation hides a child member",
            "'{0}' binds to a Moq operation. Call '{2}.{0}(...)' to select '{1}' explicitly",
            "Usage",
            DiagnosticSeverity.Warning,
            true);

        public static DiagnosticDescriptor LiveSetupAssignment { get; } = new DiagnosticDescriptor(
            "MOQ008",
            "Cannot assign a property setup to another setup",
            "Assign a constant value to '{0}' or configure the getter with Get().Returns(...)",
            "Usage",
            DiagnosticSeverity.Error,
            true);

        public static DiagnosticDescriptor DiscardedVerification { get; } = new DiagnosticDescriptor(
            "MOQ007",
            "Verification requires an assertion",
            "Finish the verification of '{0}' with Once(), Never(), Exactly(count) or AtLeastOnce()",
            "Usage",
            DiagnosticSeverity.Error,
            true);

        public static DiagnosticDescriptor QueueMatcherInTypedSetup { get; } = new DiagnosticDescriptor(
            "MOQ004",
            "Queue-based argument matcher in typed setup",
            "'{0}' queues an argument matcher that is ignored by typed setups; use Arg<T> or a predicate instead",
            "Usage",
            DiagnosticSeverity.Warning,
            true,
            "Typed setups bind matchers explicitly through Arg<T> and Predicate<T> parameters instead of reading the call queue.");

        public static DiagnosticDescriptor BoxedArgDescriptor { get; } = new DiagnosticDescriptor(
            "MOQ005",
            "Arg<T> descriptor is boxed as a literal value",
            "'{0}' is boxed to '{1}' and matched as a literal descriptor rather than matching values",
            "Usage",
            DiagnosticSeverity.Warning,
            true,
            "Passing an Arg<T> descriptor to an object, dynamic, or ValueType slot boxes the descriptor instead of matching values. Use Arg<object>.Any, Arg<object>.Is(...), or Arg<object>.From(...) instead.");

        public static DiagnosticDescriptor NullPredicateInTypedSetup { get; } = new DiagnosticDescriptor(
            "MOQ006",
            "Null literal bound to predicate parameter",
            "Null literal binds to a Predicate<T> parameter on '{0}' and will throw ArgumentNullException at run time",
            "Usage",
            DiagnosticSeverity.Warning,
            true,
            "A null literal bound to a Predicate<T> shorthand overload is rejected before capture. Pass an explicit Arg<T> value or default instead.");

        public static DiagnosticDescriptor AmbiguousQueueMatcher { get; } = new DiagnosticDescriptor(
            "MOQ013",
            "Ambiguous queue-based argument matcher",
            "Cannot tell which arguments of '{0}' are argument matchers because {1} share a compatible default value",
            "Usage",
            DiagnosticSeverity.Warning,
            true,
            "Queue-based matchers arrive at the mock as the default value of their type. Another explicitly supplied constant or default value with a compatible parameter type makes the call ambiguous or binds the matcher to the wrong parameter. Use a typed setup with Arg<T>, or use a condition matcher for the default value.");
    }
}
