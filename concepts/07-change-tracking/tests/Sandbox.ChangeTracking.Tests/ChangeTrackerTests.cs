namespace Sandbox.ChangeTracking.Tests
{
    /// <summary>The tracker on its own: states and change detection, no database involved.</summary>
    [TestClass]
    public class ChangeTrackerTests
    {
        private static ChangeTracker NewTracker() => new(TestModel.Build());

        private static Product Bolt() => new() { Id = 1, Name = "Bolt", Price = 5m };

        [TestMethod]
        public void Attach_TracksAsUnchanged()
        {
            var tracker = NewTracker();
            var bolt = Bolt();

            tracker.Attach(bolt);
            tracker.DetectChanges();

            Assert.AreEqual(EntityState.Unchanged, tracker.StateOf(bolt));
        }

        [TestMethod]
        public void UntrackedEntity_IsDetached()
        {
            Assert.AreEqual(EntityState.Detached, NewTracker().StateOf(Bolt()));
        }

        [TestMethod]
        public void DetectChanges_MarksModified_AndListsExactlyWhatChanged()
        {
            var tracker = NewTracker();
            var bolt = Bolt();
            var entry = tracker.Attach(bolt);

            bolt.Price = 6m;
            bolt.Category = Category.Tools;
            tracker.DetectChanges();

            Assert.AreEqual(EntityState.Modified, entry.State);
            var changes = entry.GetChanges();
            CollectionAssert.AreEqual(new[] { "Price", "Category" }, changes.Select(c => c.Column.Name).ToArray());
            Assert.AreEqual(5m, changes[0].Original);
            Assert.AreEqual(6m, changes[0].Current);
        }

        [TestMethod]
        public void DetectChanges_ChangeRevertedBeforeSaving_GoesBackToUnchanged()
        {
            var tracker = NewTracker();
            var bolt = Bolt();
            tracker.Attach(bolt);

            bolt.Price = 6m;
            tracker.DetectChanges();
            bolt.Price = 5m;
            tracker.DetectChanges();

            Assert.AreEqual(EntityState.Unchanged, tracker.StateOf(bolt));
        }

        [TestMethod]
        public void IgnoredAndReadOnlyProperties_AreNotTracked()
        {
            var tracker = NewTracker();
            var bolt = Bolt();
            tracker.Attach(bolt);

            bolt.Notes = "not a column";
            tracker.DetectChanges();

            Assert.AreEqual(EntityState.Unchanged, tracker.StateOf(bolt));
        }

        [TestMethod]
        public void Add_TracksAsAdded_AndIsNotAffectedByDetectChanges()
        {
            var tracker = NewTracker();
            var washer = new Product { Name = "Washer" };

            tracker.Add(washer);
            washer.Price = 1m;
            tracker.DetectChanges();

            Assert.AreEqual(EntityState.Added, tracker.StateOf(washer));
        }

        [TestMethod]
        public void Remove_TrackedEntity_MarksDeleted()
        {
            var tracker = NewTracker();
            var bolt = Bolt();
            tracker.Attach(bolt);

            tracker.Remove(bolt);

            Assert.AreEqual(EntityState.Deleted, tracker.StateOf(bolt));
        }

        [TestMethod]
        public void Remove_AddedEntity_ForgetsIt()
        {
            var tracker = NewTracker();
            var washer = new Product { Name = "Washer" };
            tracker.Add(washer);

            tracker.Remove(washer);

            Assert.AreEqual(EntityState.Detached, tracker.StateOf(washer));
            Assert.IsEmpty(tracker.Entries);
        }

        [TestMethod]
        public void Remove_UntrackedEntity_Throws()
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => NewTracker().Remove(Bolt()));
        }

        [TestMethod]
        public void IdentityMap_FindsTheTrackedInstanceByKey_WhateverTheKeysNumericType()
        {
            var tracker = NewTracker();
            var bolt = Bolt();
            tracker.Attach(bolt);

            Assert.AreSame(bolt, tracker.Find<Product>(1));
            Assert.AreSame(bolt, tracker.Find<Product>(1L));
            Assert.IsNull(tracker.Find<Product>(2));
        }

        [TestMethod]
        public void IdentityMap_RejectsASecondInstanceForTheSameRow()
        {
            var tracker = NewTracker();
            tracker.Attach(Bolt());

            Assert.ThrowsExactly<InvalidOperationException>(() => tracker.Attach(Bolt()));
        }

        [TestMethod]
        public void TrackingTheSameInstanceTwice_Throws()
        {
            var tracker = NewTracker();
            var bolt = Bolt();
            tracker.Attach(bolt);

            Assert.ThrowsExactly<InvalidOperationException>(() => tracker.Add(bolt));
        }

        [TestMethod]
        public void ChangingTheKeyOfATrackedEntity_IsRejected()
        {
            var tracker = NewTracker();
            var bolt = Bolt();
            tracker.Attach(bolt);

            bolt.Id = 99;

            Assert.ThrowsExactly<InvalidOperationException>(() => tracker.DetectChanges());
        }

        [TestMethod]
        public void UnmappedType_IsRejectedWithAHelpfulMessage()
        {
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => NewTracker().Add("a string"));

            StringAssert.Contains(exception.Message, "not part of the model");
        }

        [TestMethod]
        public void Clear_DetachesEverything()
        {
            var tracker = NewTracker();
            var bolt = Bolt();
            tracker.Attach(bolt);

            tracker.Clear();

            Assert.AreEqual(EntityState.Detached, tracker.StateOf(bolt));
            Assert.IsNull(tracker.Find<Product>(1));
        }
    }
}
