// =========================================================================
// Assembly-level test configuration.
//
// PARALLELISATION IS OFF DELIBERATELY. Four of the five snapshot probes run
// ALTER TABLE ... DROP CONSTRAINT inside their own transaction, which takes
// an ACCESS EXCLUSIVE lock on inv.stored_item or loc.slot and holds it until
// that transaction rolls back. xUnit runs test collections in parallel by
// default, so any other test transaction touching those tables would block
// behind the lock. The symptom would be an intermittent hang that reads as a
// flaky test and is in fact PostgreSQL locking correctly.
//
// This attribute lives in its own file because an assembly attribute may not
// follow a file-scoped namespace declaration, and every other file in this
// project uses one.
// =========================================================================

[assembly: CollectionBehavior(DisableTestParallelization = true)]
