using System.Data.Common;
using System.Reflection;

namespace Sandbox.RowMapping
{
    /// <summary>
    /// The runtime-reflection way of doing what the generator does at compile time. It follows
    /// the same conventions (widest public constructor, then public settable properties,
    /// <see cref="ColumnAttribute"/>, <see cref="IgnoreColumnAttribute"/>) so both can be
    /// compared on the same types. Every value goes through <c>object</c>: value types are
    /// boxed, and construction goes through <see cref="ConstructorInfo.Invoke(object[])"/> and
    /// <see cref="PropertyInfo.SetValue(object, object)"/>.
    /// </summary>
    public static class ReflectionRowMapper<T>
    {
        private static readonly Plan CachedPlan = Plan.Build();

        /// <summary>Reads every remaining row and buffers them into a list.</summary>
        public static List<T> ReadAll(DbDataReader reader)
        {
            var plan = CachedPlan;
            var parameterOrdinals = plan.Parameters.Select(p => reader.GetOrdinal(p.Column)).ToArray();
            var propertyOrdinals = plan.Properties.Select(p => reader.GetOrdinal(p.Column)).ToArray();
            var rows = new List<T>();

            while (reader.Read())
            {
                var arguments = new object?[parameterOrdinals.Length];
                for (var i = 0; i < arguments.Length; i++)
                    arguments[i] = Read(reader, parameterOrdinals[i], plan.Parameters[i].Type);

                var instance = plan.Constructor is null
                    ? Activator.CreateInstance(typeof(T))!
                    : plan.Constructor.Invoke(arguments);

                for (var i = 0; i < propertyOrdinals.Length; i++)
                {
                    var property = plan.Properties[i];
                    property.Info.SetValue(instance, Read(reader, propertyOrdinals[i], property.Info.PropertyType));
                }

                rows.Add((T)instance);
            }

            return rows;
        }

        private static object? Read(DbDataReader reader, int ordinal, Type targetType)
        {
            if (reader.IsDBNull(ordinal))
                return null;

            var value = reader.GetValue(ordinal);
            var type = Nullable.GetUnderlyingType(targetType) ?? targetType;
            return type.IsEnum ? Enum.ToObject(type, value) : value;
        }

        private sealed record ParameterSlot(string Column, Type Type);

        private sealed record PropertySlot(string Column, PropertyInfo Info);

        private sealed record Plan(ConstructorInfo? Constructor, ParameterSlot[] Parameters, PropertySlot[] Properties)
        {
            public static Plan Build()
            {
                var type = typeof(T);
                var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.GetIndexParameters().Length == 0)
                    .ToArray();

                var constructor = type.GetConstructors()
                    .Where(c => !IsCopyConstructor(c))
                    .OrderByDescending(c => c.GetParameters().Length)
                    .FirstOrDefault();

                var parameters = (constructor?.GetParameters() ?? [])
                    .Select(p =>
                    {
                        var property = properties.FirstOrDefault(
                            x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase));
                        var column = p.GetCustomAttribute<ColumnAttribute>()?.Name
                                     ?? property?.GetCustomAttribute<ColumnAttribute>()?.Name
                                     ?? property?.Name
                                     ?? p.Name!;
                        return new ParameterSlot(column, p.ParameterType);
                    })
                    .ToArray();

                var constructorNames = (constructor?.GetParameters() ?? [])
                    .Select(p => p.Name!)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var settable = properties
                    .Where(p => p.SetMethod is { IsPublic: true }
                                && !constructorNames.Contains(p.Name)
                                && p.GetCustomAttribute<IgnoreColumnAttribute>() is null)
                    .Select(p => new PropertySlot(p.GetCustomAttribute<ColumnAttribute>()?.Name ?? p.Name, p))
                    .ToArray();

                return new Plan(constructor, parameters, settable);
            }

            private static bool IsCopyConstructor(ConstructorInfo constructor)
            {
                var parameters = constructor.GetParameters();
                return parameters.Length == 1 && parameters[0].ParameterType == typeof(T);
            }
        }
    }
}
