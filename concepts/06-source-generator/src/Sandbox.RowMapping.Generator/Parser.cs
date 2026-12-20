using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sandbox.RowMapping.Generator
{
    /// <summary>
    /// Step 1 of the pipeline: turns a [GenerateRowMapper] type (syntax + symbols) into a
    /// <see cref="MapperModel"/>, or into diagnostics when the type cannot be mapped.
    /// </summary>
    internal static class Parser
    {
        private const string ColumnAttribute = "Sandbox.RowMapping.ColumnAttribute";
        private const string IgnoreColumnAttribute = "Sandbox.RowMapping.IgnoreColumnAttribute";

        private static readonly SymbolDisplayFormat FullyQualified = SymbolDisplayFormat.FullyQualifiedFormat;

        public static ParseResult Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
        {
            var syntax = (TypeDeclarationSyntax)context.TargetNode;
            var type = (INamedTypeSymbol)context.TargetSymbol;
            var location = LocationInfo.From(syntax.Identifier.GetLocation());

            ParseResult Fail(DiagnosticDescriptor descriptor)
                => new(null, new[] { new DiagnosticInfo(descriptor, location, type.Name) }.ToEquatableArray());

            if (type.IsGenericType || ContainingTypes(type).Any(t => t.IsGenericType))
                return Fail(Diagnostics.GenericTypeNotSupported);

            if (!IsPartial(syntax) || !syntax.Ancestors().OfType<TypeDeclarationSyntax>().All(IsPartial))
                return Fail(Diagnostics.MustBePartial);

            // Widest public constructor wins: for a positional record that is the primary one.
            var constructor = type.InstanceConstructors
                .Where(c => c.DeclaredAccessibility == Accessibility.Public && !IsCopyConstructor(c, type))
                .OrderByDescending(c => c.Parameters.Length)
                .FirstOrDefault();

            if (constructor is null)
                return Fail(Diagnostics.NoAccessibleConstructor);

            cancellationToken.ThrowIfCancellationRequested();

            var properties = type.GetMembers().OfType<IPropertySymbol>()
                .Where(p => !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public)
                .ToArray();

            var constructorColumns = constructor.Parameters
                .Select(parameter =>
                {
                    var property = properties.FirstOrDefault(
                        p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase));
                    var column = ColumnNameFrom(parameter)
                                 ?? (property is null ? null : ColumnNameFrom(property))
                                 ?? property?.Name
                                 ?? parameter.Name;
                    return new ColumnModel(parameter.Name, column, ReadExpressionFormat(parameter.Type));
                })
                .ToArray();

            var propertyColumns = properties
                .Where(p => p.SetMethod is { DeclaredAccessibility: Accessibility.Public }
                            && !constructor.Parameters.Any(
                                c => string.Equals(c.Name, p.Name, StringComparison.OrdinalIgnoreCase))
                            && !HasAttribute(p, IgnoreColumnAttribute))
                .Select(p => new ColumnModel(p.Name, ColumnNameFrom(p) ?? p.Name, ReadExpressionFormat(p.Type)))
                .ToArray();

            if (constructorColumns.Length == 0 && propertyColumns.Length == 0)
                return Fail(Diagnostics.NoMappableMembers);

            var model = new MapperModel(
                HintName: type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) + ".RowMapper.g.cs",
                Namespace: type.ContainingNamespace.IsGlobalNamespace ? null : type.ContainingNamespace.ToDisplayString(),
                ContainingTypeDeclarations: syntax.Ancestors().OfType<TypeDeclarationSyntax>().Reverse()
                    .Select(Declaration).ToEquatableArray(),
                TypeDeclaration: Declaration(syntax),
                TypeName: type.Name,
                ConstructorColumns: constructorColumns.ToEquatableArray(),
                PropertyColumns: propertyColumns.ToEquatableArray());

            return new ParseResult(model, default);
        }

        /// <summary>
        /// Picks how to read a column of the given CLR type. Known types use the reader's typed
        /// getter (no boxing); anything else falls back to <c>GetFieldValue&lt;T&gt;</c>. Nullable
        /// types get an <c>IsDBNull</c> check, non-nullable ones read straight through.
        /// </summary>
        private static string ReadExpressionFormat(ITypeSymbol type)
        {
            var isNullableValueType = type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            var valueType = isNullableValueType ? ((INamedTypeSymbol)type).TypeArguments[0] : type;
            var valueTypeName = valueType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualified);

            string read;
            if (valueType is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying })
                read = $"({valueTypeName}){TypedRead(underlying, underlying.ToDisplayString(FullyQualified))}";
            else
                read = TypedRead(valueType, valueTypeName);

            if (isNullableValueType)
                return $"reader.IsDBNull({{0}}) ? null : ({valueTypeName}?){read}";

            // Reference types: nullable unless the declaration explicitly says otherwise (string vs string?).
            if (type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated)
                return $"reader.IsDBNull({{0}}) ? null : {read}";

            return read;
        }

        private static string TypedRead(ITypeSymbol type, string typeName)
        {
            var getter = type.SpecialType switch
            {
                SpecialType.System_Boolean => "GetBoolean",
                SpecialType.System_Byte => "GetByte",
                SpecialType.System_Int16 => "GetInt16",
                SpecialType.System_Int32 => "GetInt32",
                SpecialType.System_Int64 => "GetInt64",
                SpecialType.System_Single => "GetFloat",
                SpecialType.System_Double => "GetDouble",
                SpecialType.System_Decimal => "GetDecimal",
                SpecialType.System_Char => "GetChar",
                SpecialType.System_String => "GetString",
                SpecialType.System_DateTime => "GetDateTime",
                _ => type.ToDisplayString() == "System.Guid" ? "GetGuid" : null,
            };

            return getter is null
                ? $"reader.GetFieldValue<{typeName}>({{0}})"
                : $"reader.{getter}({{0}})";
        }

        private static string? ColumnNameFrom(ISymbol symbol)
            => symbol.GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ColumnAttribute)
                ?.ConstructorArguments.FirstOrDefault().Value as string;

        private static bool HasAttribute(ISymbol symbol, string attributeName)
            => symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == attributeName);

        private static bool IsPartial(TypeDeclarationSyntax syntax)
            => syntax.Modifiers.Any(SyntaxKind.PartialKeyword);

        private static bool IsCopyConstructor(IMethodSymbol constructor, INamedTypeSymbol type)
            => constructor.Parameters.Length == 1
               && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type);

        private static IEnumerable<INamedTypeSymbol> ContainingTypes(INamedTypeSymbol type)
        {
            for (var current = type.ContainingType; current is not null; current = current.ContainingType)
                yield return current;
        }

        /// <summary>"partial record struct Point", "partial class Outer"... as needed to reopen the type.</summary>
        private static string Declaration(TypeDeclarationSyntax syntax)
        {
            var keyword = syntax is RecordDeclarationSyntax record
                ? ("record " + record.ClassOrStructKeyword.ValueText).TrimEnd()
                : syntax.Keyword.ValueText;
            return $"partial {keyword} {syntax.Identifier.ValueText}";
        }
    }
}
