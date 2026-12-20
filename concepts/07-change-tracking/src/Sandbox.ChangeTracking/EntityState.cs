namespace Sandbox.ChangeTracking
{
    /// <summary>Where a tracked entity stands relative to its row in the database.</summary>
    public enum EntityState
    {
        /// <summary>No longer tracked (deleted and saved, or an added entity that was removed).</summary>
        Detached,

        /// <summary>Matches its row: nothing to write.</summary>
        Unchanged,

        /// <summary>New: an INSERT is pending.</summary>
        Added,

        /// <summary>At least one column differs from the snapshot: an UPDATE is pending.</summary>
        Modified,

        /// <summary>Marked for removal: a DELETE is pending.</summary>
        Deleted,
    }
}
