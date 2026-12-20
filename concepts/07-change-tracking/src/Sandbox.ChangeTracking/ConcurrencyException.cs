namespace Sandbox.ChangeTracking
{
    /// <summary>
    /// An UPDATE or DELETE did not hit exactly one row: the row was changed or removed by
    /// someone else since it was loaded. The whole save is rolled back.
    /// </summary>
    public sealed class ConcurrencyException : Exception
    {
        public ConcurrencyException(EntityEntry entry, int rowsAffected)
            : base($"Expected to affect 1 row for {entry.Map.ClrType.Name} with key {entry.OriginalKey}, " +
                   $"but {rowsAffected} were affected. The row was modified or deleted since it was loaded.")
        {
            Entry = entry;
        }

        public EntityEntry Entry { get; }
    }
}
