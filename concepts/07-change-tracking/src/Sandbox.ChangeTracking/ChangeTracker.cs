namespace Sandbox.ChangeTracking
{
    /// <summary>
    /// Remembers every entity loaded or registered during a unit of work, and works out what
    /// changed by comparing each one to the snapshot taken when it was last in sync with the
    /// database. It also acts as the identity map: one row is represented by at most one
    /// instance, so two lookups of the same key return the same object.
    /// </summary>
    public sealed class ChangeTracker
    {
        private readonly Model _model;

        // By reference: "is this very instance tracked?" must not depend on the entity's own Equals.
        private readonly Dictionary<object, EntityEntry> _entries = new(ReferenceEqualityComparer.Instance);

        // By key: the identity map. Added entities with a database-generated key join it once saved.
        private readonly Dictionary<(Type Type, object Key), EntityEntry> _identityMap = new();

        private long _nextSequence;

        public ChangeTracker(Model model) => _model = model;

        /// <summary>Tracked entries, in the order they started being tracked.</summary>
        public IReadOnlyList<EntityEntry> Entries => _entries.Values.OrderBy(e => e.Sequence).ToArray();

        /// <summary>The entry for this instance, or null when it is not tracked.</summary>
        public EntityEntry? Entry(object entity) => _entries.GetValueOrDefault(entity);

        /// <summary>The state of this instance; Detached when it is not tracked.</summary>
        public EntityState StateOf(object entity) => Entry(entity)?.State ?? EntityState.Detached;

        /// <summary>The tracked instance for this key, if any (the identity-map lookup).</summary>
        public T? Find<T>(object key) where T : class
            => _identityMap.TryGetValue((typeof(T), NormalizeKey(_model.MapOf<T>(), key)), out var entry)
                ? (T)entry.Entity
                : null;

        /// <summary>
        /// Starts tracking an entity that already exists in the database, as Unchanged.
        /// Its current values become the snapshot.
        /// </summary>
        public EntityEntry Attach(object entity)
        {
            var map = _model.MapOf(entity.GetType());
            EnsureNotTracked(entity);

            var entry = new EntityEntry(entity, map, EntityState.Unchanged) { Snapshot = map.TakeSnapshot(entity) };
            AddToIdentityMap(entry);
            entry.Sequence = _nextSequence++;
            _entries.Add(entity, entry);
            return entry;
        }

        /// <summary>Starts tracking a new entity: an INSERT will be issued on save.</summary>
        public EntityEntry Add(object entity)
        {
            var map = _model.MapOf(entity.GetType());
            EnsureNotTracked(entity);

            var entry = new EntityEntry(entity, map, EntityState.Added);
            if (!map.KeyIsGenerated)
                AddToIdentityMap(entry);
            entry.Sequence = _nextSequence++;
            _entries.Add(entity, entry);
            return entry;
        }

        /// <summary>
        /// Marks a tracked entity for deletion. An entity that was only Added is simply
        /// forgotten: it never reached the database, so there is nothing to delete.
        /// </summary>
        public void Remove(object entity)
        {
            var entry = Entry(entity)
                        ?? throw new InvalidOperationException(
                            $"This {entity.GetType().Name} is not tracked. Load it or Attach it before removing it.");

            if (entry.State == EntityState.Added)
                Detach(entry);
            else
                entry.State = EntityState.Deleted;
        }

        /// <summary>
        /// Compares every Unchanged or Modified entity to its snapshot and updates its state.
        /// This is the "snapshot" strategy: entities stay plain objects that know nothing about
        /// tracking, and the cost is paid here, once, right before saving.
        /// </summary>
        public void DetectChanges()
        {
            foreach (var entry in _entries.Values)
            {
                if (entry.State is not (EntityState.Unchanged or EntityState.Modified))
                    continue;

                var changes = entry.GetChanges();
                if (changes.Any(c => ReferenceEquals(c.Column, entry.Map.Key)))
                    throw new InvalidOperationException(
                        $"The key of a tracked {entry.Map.ClrType.Name} changed from {entry.OriginalKey} to " +
                        $"{entry.Map.Key.GetValue(entry.Entity)}. Keys are immutable: remove the entity and add a new one.");

                entry.State = changes.Count == 0 ? EntityState.Unchanged : EntityState.Modified;
            }
        }

        /// <summary>Stops tracking everything.</summary>
        public void Clear()
        {
            foreach (var entry in _entries.Values)
                entry.State = EntityState.Detached;
            _entries.Clear();
            _identityMap.Clear();
        }

        /// <summary>
        /// Called once the transaction has committed: the database now matches the entities, so
        /// snapshots are refreshed and states reset.
        /// </summary>
        internal void AcceptChanges(IEnumerable<EntityEntry> saved, IReadOnlyDictionary<EntityEntry, object> generatedKeys)
        {
            foreach (var entry in saved)
            {
                switch (entry.State)
                {
                    case EntityState.Added:
                        if (generatedKeys.TryGetValue(entry, out var key))
                        {
                            entry.Map.Key.SetValue(entry.Entity, key);
                            AddToIdentityMap(entry);
                        }
                        goto case EntityState.Modified;

                    case EntityState.Modified:
                        entry.Snapshot = entry.Map.TakeSnapshot(entry.Entity);
                        entry.State = EntityState.Unchanged;
                        break;

                    case EntityState.Deleted:
                        Detach(entry);
                        break;
                }
            }
        }

        private void Detach(EntityEntry entry)
        {
            _entries.Remove(entry.Entity);
            if (entry.OriginalKey is { } key && _identityMap.TryGetValue((entry.Map.ClrType, key), out var mapped)
                                             && ReferenceEquals(mapped, entry))
                _identityMap.Remove((entry.Map.ClrType, key));
            entry.State = EntityState.Detached;
        }

        private void AddToIdentityMap(EntityEntry entry)
        {
            var key = entry.Map.Key.GetValue(entry.Entity)
                      ?? throw new InvalidOperationException(
                          $"A {entry.Map.ClrType.Name} cannot be tracked with a null key.");

            if (!_identityMap.TryAdd((entry.Map.ClrType, key), entry))
                throw new InvalidOperationException(
                    $"Another {entry.Map.ClrType.Name} instance with key {key} is already tracked. " +
                    "A unit of work holds a single instance per row.");
        }

        private void EnsureNotTracked(object entity)
        {
            if (_entries.ContainsKey(entity))
                throw new InvalidOperationException($"This {entity.GetType().Name} is already tracked.");
        }

        /// <summary>Lets callers pass 1 or 1L for an int key: lookups use the key property's own type.</summary>
        internal static object NormalizeKey(EntityMap map, object key)
            => map.Key.ConvertFromDatabase(key)
               ?? throw new ArgumentNullException(nameof(key));
    }
}
