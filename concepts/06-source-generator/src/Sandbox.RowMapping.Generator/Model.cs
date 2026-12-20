using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Sandbox.RowMapping.Generator
{
    // Everything the emitter needs, extracted from the semantic model into plain equatable data.
    // The pipeline caches these values between keystrokes: they must not hold on to symbols,
    // syntax nodes or the compilation, which would both break equality and pin memory.

    /// <summary>The outcome of analysing one [GenerateRowMapper] type.</summary>
    internal sealed record ParseResult(MapperModel? Model, EquatableArray<DiagnosticInfo> Diagnostics);

    /// <summary>One type to generate a mapper for.</summary>
    internal sealed record MapperModel(
        string HintName,
        string? Namespace,
        EquatableArray<string> ContainingTypeDeclarations,
        string TypeDeclaration,
        string TypeName,
        EquatableArray<ColumnModel> ConstructorColumns,
        EquatableArray<ColumnModel> PropertyColumns);

    /// <summary>One column read: where it goes and the expression that reads it.</summary>
    /// <param name="MemberName">Constructor parameter or property receiving the value.</param>
    /// <param name="ColumnName">Column looked up in the reader.</param>
    /// <param name="ReadExpressionFormat">Read expression; <c>{0}</c> is the ordinal expression.</param>
    internal sealed record ColumnModel(string MemberName, string ColumnName, string ReadExpressionFormat);

    /// <summary>A diagnostic in cache-friendly form, turned back into a real one when reported.</summary>
    internal sealed record DiagnosticInfo(DiagnosticDescriptor Descriptor, LocationInfo? Location, string Argument)
    {
        public Diagnostic ToDiagnostic() => Diagnostic.Create(Descriptor, Location?.ToLocation(), Argument);
    }

    /// <summary>A <see cref="Location"/> without its reference to the syntax tree.</summary>
    internal sealed record LocationInfo(string FilePath, TextSpan TextSpan, LinePositionSpan LineSpan)
    {
        public Location ToLocation() => Location.Create(FilePath, TextSpan, LineSpan);

        public static LocationInfo? From(Location location)
            => location.SourceTree is null
                ? null
                : new LocationInfo(location.SourceTree.FilePath, location.SourceSpan, location.GetLineSpan().Span);
    }
}
