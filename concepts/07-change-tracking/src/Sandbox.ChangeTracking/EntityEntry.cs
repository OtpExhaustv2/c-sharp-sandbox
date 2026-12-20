namespace Sandbox.ChangeTracking
{
    /// <summary>One column whose current value differs from the snapshot.</summary>
    public readonly record struct PropertyChange(ColumnMap Column, object? Original, object? Current)
    {
        public override string ToString() => $"{Column.Property.Name}: {Original ?? "null"} -> {Current ?? "null"}";
    }

    /// <summary>
    /// What the tracker knows about one entity instance: its state, and the snapshot of its
    /// column values taken when it was last known to match the database.
    /// </summary>
    public sealed class EntityEntry
    {
        internal EntityEntry(object entity, EntityMap map, EntityState state)
        {
            Entity = entity;
            Map = map;
            State = state;
        }

        public object Entity { get; }
        public EntityMap Map { get; }
        public EntityState State { get; internal set; }

        /// <summary>Position in tracking order; commands of the same kind are issued in that order.</summary>
        internal long Sequence { get; set; }

        /// <summary>
        /// Column values as of the last load or save; null for an Added entity, which has no
        /// database row to compare against yet.
        /// </summary>
        internal object?[]? Snapshot { get; set; }

        /// <summary>The key the row is known by in the database (the snapshot's, not a later edit).</summary>
        internal object? OriginalKey
            => Snapshot is null ? Map.Key.GetValue(Entity) : Snapshot[IndexOf(Map.Key)];

        /// <summary>Compares the entity to its snapshot, column by column.</summary>
        public IReadOnlyList<PropertyChange> GetChanges()
        {
            if (Snapshot is null)
                return [];

            var changes = new List<PropertyChange>();
            for (var i = 0; i < Map.Columns.Count; i++)
            {
                var current = Map.Columns[i].GetValue(Entity);
                if (!Equals(Snapshot[i], current))
                    changes.Add(new PropertyChange(Map.Columns[i], Snapshot[i], current));
            }

            return changes;
        }

        private int IndexOf(ColumnMap column)
        {
            for (var i = 0; i < Map.Columns.Count; i++)
                if (ReferenceEquals(Map.Columns[i], column))
                    return i;
            throw new InvalidOperationException($"Column '{column.Name}' is not part of {Map.ClrType.Name}.");
        }

        public override string ToString()
        {
            var changes = State == EntityState.Modified ? " (" + string.Join(", ", GetChanges()) + ")" : "";
            return $"{Map.ClrType.Name} {{{Map.Key.Property.Name}: {Map.Key.GetValue(Entity)}}} {State}{changes}";
        }
    }
}
