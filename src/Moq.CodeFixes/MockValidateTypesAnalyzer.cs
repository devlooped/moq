using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Stunts.CodeAnalysis;

namespace Moq
{
    /// <summary>
    /// Analyzer that validates the used types for a mock generator method or constructor, 
    /// such as <c>Mock.Of&lt;T&gt;()</c> or <c>new Mock&lt;T, T1&gt;()</c>.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
    public class MockValidateTypesAnalyzer : DiagnosticAnalyzer
    {
        /// <inheritdoc />
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
            StuntDiagnostics.BaseTypeNotFirst,
            StuntDiagnostics.DuplicateBaseType,
            StuntDiagnostics.SealedBaseType,
            StuntDiagnostics.EnumType);

        /// <inheritdoc />
        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (start.Compilation.GetTypeByMetadataName(typeof(MockGeneratorAttribute).FullName!) is not { } generator)
                    return;

                var isGeneratorCache = new ConcurrentDictionary<IMethodSymbol, bool>(SymbolEqualityComparer.Default);

                bool IsGenerator(IMethodSymbol method) => isGeneratorCache.GetOrAdd(
                    method.OriginalDefinition,
                    def => HasGenerator(def, generator) ||
                        (def.MethodKind == MethodKind.Constructor && HasGenerator(def.ContainingType.OriginalDefinition, generator)));

                start.RegisterOperationAction(context =>
                {
                    var invocation = (IInvocationOperation)context.Operation;
                    var method = invocation.TargetMethod;
                    if (!method.TypeArguments.IsEmpty && IsGenerator(method))
                        Validate(context, method.TypeArguments);
                }, OperationKind.Invocation);

                start.RegisterOperationAction(context =>
                {
                    // For mock constructors, the mocked types are the type arguments of the created mock type.
                    var creation = (IObjectCreationOperation)context.Operation;
                    if (creation.Constructor is { ContainingType.TypeArguments.IsEmpty: false } constructor && IsGenerator(constructor))
                        Validate(context, constructor.ContainingType.TypeArguments);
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

        static void Validate(OperationAnalysisContext context, ImmutableArray<ITypeSymbol> types)
        {
            Location? location = null;
            ITypeSymbol? firstClass = null;
            var firstClassIndex = -1;
            var classCount = 0;

            for (var i = 0; i < types.Length; i++)
            {
                var type = types[i];
                if (type.TypeKind == TypeKind.Enum)
                {
                    location ??= context.Operation.Syntax.GetLocation();
                    context.ReportDiagnostic(Diagnostic.Create(StuntDiagnostics.EnumType, location, type.Name));
                }
                else if (type.TypeKind == TypeKind.Class)
                {
                    if (classCount == 0)
                    {
                        firstClass = type;
                        firstClassIndex = i;
                    }

                    classCount++;
                }
            }

            if (classCount > 1)
            {
                location ??= context.Operation.Syntax.GetLocation();
                context.ReportDiagnostic(Diagnostic.Create(StuntDiagnostics.DuplicateBaseType, location));
            }
            else if (classCount == 1)
            {
                if (firstClass!.IsSealed)
                {
                    location ??= context.Operation.Syntax.GetLocation();
                    context.ReportDiagnostic(Diagnostic.Create(StuntDiagnostics.SealedBaseType, location, firstClass.Name));
                }
                else if (firstClassIndex != 0)
                {
                    location ??= context.Operation.Syntax.GetLocation();
                    context.ReportDiagnostic(Diagnostic.Create(StuntDiagnostics.BaseTypeNotFirst, location, firstClass.Name));
                }
            }
        }
    }
}
