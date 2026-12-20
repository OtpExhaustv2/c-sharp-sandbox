using Microsoft.CodeAnalysis;

namespace Sandbox.RowMapping.Generator
{
    internal static class Diagnostics
    {
        private const string Category = "RowMapping";

        public static readonly DiagnosticDescriptor MustBePartial = new(
            "ROWMAP001",
            "Type must be partial",
            "'{0}' must be declared partial (along with its containing types) so a row mapper can be generated for it",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor NoMappableMembers = new(
            "ROWMAP002",
            "Nothing to map",
            "'{0}' has no constructor parameter and no public settable property to map, so no row mapper was generated",
            Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor GenericTypeNotSupported = new(
            "ROWMAP003",
            "Generic types are not supported",
            "'{0}' is generic or nested in a generic type, which the row mapper generator does not support",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor NoAccessibleConstructor = new(
            "ROWMAP004",
            "No accessible constructor",
            "'{0}' has no public constructor the generated row mapper could call",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
    }
}
