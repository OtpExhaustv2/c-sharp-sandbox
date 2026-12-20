using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Sandbox.RowMapping.Generator
{
    /// <summary>
    /// Incremental source generator: for every partial type marked [GenerateRowMapper], emits
    /// the static <c>ResolveOrdinals</c> / <c>FromRow</c> pair of <c>IRowMappable&lt;T&gt;</c>.
    ///
    /// The pipeline has two stages, and the boundary between them is what makes it incremental:
    ///   1. Parse  — syntax + symbols → an equatable <see cref="ParseResult"/> (cheap to compare);
    ///   2. Emit   — model → source text, re-run only when the model actually changed.
    /// Almost any edit can change symbols, so Parse re-runs often. What matters is that it then
    /// yields a model equal to the previous one, so Emit is skipped and the generated source is
    /// reused as is.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class RowMapperGenerator : IIncrementalGenerator
    {
        public const string AttributeMetadataName = "Sandbox.RowMapping.GenerateRowMapperAttribute";

        /// <summary>Name of the parse step, so tests can assert it was served from the cache.</summary>
        public const string ParseTrackingName = "Parse";

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var results = context.SyntaxProvider
                .ForAttributeWithMetadataName(
                    AttributeMetadataName,
                    predicate: static (node, _) => node is TypeDeclarationSyntax,
                    transform: static (attributeContext, cancellationToken) => Parser.Parse(attributeContext, cancellationToken))
                .WithTrackingName(ParseTrackingName);

            context.RegisterSourceOutput(results, static (production, result) =>
            {
                foreach (var diagnostic in result.Diagnostics)
                    production.ReportDiagnostic(diagnostic.ToDiagnostic());

                if (result.Model is { } model)
                    production.AddSource(model.HintName, SourceText.From(Emitter.Emit(model), Encoding.UTF8));
            });
        }
    }
}
