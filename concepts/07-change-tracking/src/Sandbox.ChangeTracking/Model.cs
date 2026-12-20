using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace Sandbox.ChangeTracking
{
    /// <summary>One property mapped to one column.</summary>
    public sealed class ColumnMap
    {
        internal ColumnMap(PropertyInfo property, string name)
        {
            Property = property;
            Name = name;
        }

        public PropertyInfo Property { get; }
        public string Name { get; }

        public object? GetValue(object entity) => Property.GetValue(entity);

        /// <summary>Sets the property from a database value, converting it to the property's type.</summary>
        internal void SetValue(object entity, object? databaseValue)
            => Property.SetValue(entity, ConvertFromDatabase(databaseValue));

        /// <summary>
        /// Providers do not all return the CLR type the property declares (SQLite hands back
        /// every integer as long, decimals as text...), so values are converted on the way in.
        /// </summary>
        internal object? ConvertFromDatabase(object? value)
        {
            if (value is null or DBNull)
                return null;

            var target = Nullable.GetUnderlyingType(Property.PropertyType) ?? Property.PropertyType;
            if (target.IsInstanceOfType(value))
                return value;
            if (target.IsEnum)
                return value is string name
                    ? Enum.Parse(target, name)
                    : Enum.ToObject(target, value);
            if (target == typeof(Guid))
                return Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);
            if (target == typeof(DateTime) && value is string text)
                return DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

            return Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
        }

        /// <summary>The value as sent in a command parameter (enums as their underlying number).</summary>
        internal object? GetParameterValue(object entity) => ToParameterValue(GetValue(entity));

        internal static object? ToParameterValue(object? value)
            => value is Enum
                ? Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture)
                : value;
    }

    /// <summary>How one entity type maps to one table: its key and its columns.</summary>
    public sealed class EntityMap
    {
        internal EntityMap(Type clrType, string table, ColumnMap key, bool keyIsGenerated, IReadOnlyList<ColumnMap> columns)
        {
            ClrType = clrType;
            Table = table;
            Key = key;
            KeyIsGenerated = keyIsGenerated;
            Columns = columns;
        }

        public Type ClrType { get; }
        public string Table { get; }
        public ColumnMap Key { get; }

        /// <summary>True when the database assigns the key on INSERT (identity / autoincrement).</summary>
        public bool KeyIsGenerated { get; }

        /// <summary>Every mapped column, key included, in declaration order.</summary>
        public IReadOnlyList<ColumnMap> Columns { get; }

        /// <summary>Copies the current column values: what change detection compares against later.</summary>
        internal object?[] TakeSnapshot(object entity)
        {
            var values = new object?[Columns.Count];
            for (var i = 0; i < values.Length; i++)
                values[i] = Columns[i].GetValue(entity);
            return values;
        }

        /// <summary>Builds an entity from a row read back as a column → value dictionary.</summary>
        internal object Materialize(IReadOnlyDictionary<string, object?> row)
        {
            var entity = Activator.CreateInstance(ClrType)!;
            foreach (var column in Columns)
                column.SetValue(entity, ReadColumn(row, column));
            return entity;
        }

        internal object? ReadColumn(IReadOnlyDictionary<string, object?> row, ColumnMap column)
        {
            if (row.TryGetValue(column.Name, out var value))
                return value;

            foreach (var pair in row)
                if (string.Equals(pair.Key, column.Name, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;

            throw new InvalidOperationException(
                $"The result set has no '{column.Name}' column, which {ClrType.Name}.{column.Property.Name} is mapped to.");
        }
    }

    /// <summary>The set of entity maps a unit of work knows about. Immutable once built.</summary>
    public sealed class Model
    {
        private readonly IReadOnlyDictionary<Type, EntityMap> _maps;

        internal Model(IReadOnlyDictionary<Type, EntityMap> maps) => _maps = maps;

        public EntityMap MapOf(Type type)
            => _maps.TryGetValue(type, out var map)
                ? map
                : throw new InvalidOperationException(
                    $"{type.Name} is not part of the model. Register it with ModelBuilder.Entity<{type.Name}>(...).");

        public EntityMap MapOf<T>() => MapOf(typeof(T));
    }

    /// <summary>Declares which types are entities, their table and their key.</summary>
    public sealed class ModelBuilder
    {
        private readonly Dictionary<Type, EntityMap> _maps = new();

        /// <summary>
        /// Maps <typeparamref name="T"/> to <paramref name="table"/>. Every public read/write
        /// property becomes a column named after it, unless <paramref name="configure"/> says otherwise.
        /// </summary>
        /// <param name="key">The key property, e.g. <c>p => p.Id</c>.</param>
        /// <param name="generatedKey">True when the database assigns the key on INSERT.</param>
        public ModelBuilder Entity<T>(
            string table,
            Expression<Func<T, object?>> key,
            bool generatedKey = false,
            Action<EntityMapBuilder<T>>? configure = null) where T : class, new()
        {
            var builder = new EntityMapBuilder<T>();
            configure?.Invoke(builder);

            var keyProperty = EntityMapBuilder<T>.PropertyOf(key);
            var columns = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetMethod is { IsPublic: true } && p.SetMethod is { IsPublic: true }
                            && p.GetIndexParameters().Length == 0
                            && !builder.Ignored.Contains(p))
                .Select(p => new ColumnMap(p, builder.ColumnNames.GetValueOrDefault(p, p.Name)))
                .ToArray();

            var keyColumn = columns.FirstOrDefault(c => c.Property == keyProperty)
                            ?? throw new ArgumentException(
                                $"{typeof(T).Name}.{keyProperty.Name} cannot be the key: it must be a public read/write property that is not ignored.",
                                nameof(key));

            _maps[typeof(T)] = new EntityMap(typeof(T), table, keyColumn, generatedKey, columns);
            return this;
        }

        public Model Build() => new(new Dictionary<Type, EntityMap>(_maps));
    }

    /// <summary>Per-entity overrides of the mapping conventions.</summary>
    public sealed class EntityMapBuilder<T>
    {
        internal HashSet<PropertyInfo> Ignored { get; } = new();
        internal Dictionary<PropertyInfo, string> ColumnNames { get; } = new();

        /// <summary>Maps a property to a column with a different name.</summary>
        public EntityMapBuilder<T> Column(Expression<Func<T, object?>> property, string name)
        {
            ColumnNames[PropertyOf(property)] = name;
            return this;
        }

        /// <summary>Keeps a read/write property out of the mapping.</summary>
        public EntityMapBuilder<T> Ignore(Expression<Func<T, object?>> property)
        {
            Ignored.Add(PropertyOf(property));
            return this;
        }

        internal static PropertyInfo PropertyOf(Expression<Func<T, object?>> expression)
        {
            // p => p.Id is typed object?, so value-type properties arrive wrapped in a Convert node.
            var body = expression.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert
                ? convert.Operand
                : expression.Body;

            return body is MemberExpression { Member: PropertyInfo property }
                ? typeof(T).GetProperty(property.Name)!
                : throw new ArgumentException($"'{expression}' is not a simple property access such as x => x.Id.");
        }
    }
}
