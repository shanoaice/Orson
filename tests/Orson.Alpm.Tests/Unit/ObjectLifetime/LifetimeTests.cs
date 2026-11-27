namespace Orson.Alpm.Tests.Unit.ObjectLifetime;

/// <summary>
/// Managed coverage of the lifetime domains and stamps: root anchoring, the two-level check, the
/// first-reason-wins invalidation, the handle registry's pointer deduplication, and the exception text callers see.
/// </summary>
/// <remarks>
/// No libalpm handle is needed: a domain is a managed object, and the "pointers" used with the registry are only
/// dictionary keys - nothing here dereferences them.
/// <para>
/// The old token tree returned a live ancestor for every descendant and walked the chain on each check. The domains
/// replace both with a counter: a stamp records the generations of its own resource and of the session, so a check is two
/// comparisons and one increment retires every stamp taken from the domain - including from a finalizer thread.
/// </para>
/// </remarks>
public sealed unsafe class LifetimeTests
{
  private static RootLifetime Root(string target = "the ALPM handle") => Lifetime.CreateRoot(new object(), target);

  [Fact]
  public void CreateRoot_StartsAliveWithItsTarget()
  {
    var domain = Root();

    Assert.True(domain.IsAlive);
    Assert.True(domain.IsRoot);
    Assert.IsType<RootLifetime>(domain);
    Assert.Equal(0, domain.Generation);
    Assert.Equal("the ALPM handle", domain.Target);
    Assert.Null(domain.InvalidatedBy);
  }

  [Fact]
  public void CreateChild_BelongsToTheRoot_AndAChildCannotCreateChildren()
  {
    var root = Root();
    var database = root.CreateChild("the local database");

    Assert.False(database.IsRoot);
    Assert.IsType<ChildLifetime>(database);
    // The hierarchy is exactly two levels, because a stamp only records those two. Building a third
    // would produce a domain that no stamp covers, so it is refused loudly.
    Assert.Throws<InvalidOperationException>(() => database.CreateChild("a view"));
  }

  [Fact]
  public void PackageViewFactory_RejectsRootLifetime()
  {
    var root = Root();
    Assert.Throws<InvalidOperationException>(() => PackageView.Factory(null, root));
  }

  [Fact]
  public void Stamp_IsSilentWhileTheDomainAndRootAreUnbumped()
  {
    var stamp = Root().CreateChild("the local database").Capture();

    stamp.ThrowIfStale(); // must not throw
  }

  [Fact]
  public void Stamp_DiesWhenItsOwnResourceIsInvalidated()
  {
    var root = Root();
    var database = root.CreateChild("the local database");
    var stamp = database.Capture();

    database.Invalidate("Database.Unregister()");

    var thrown = Assert.Throws<AlpmLifetimeException>(stamp.ThrowIfStale);
    Assert.Equal("the local database", thrown.Target);
    Assert.Equal("Database.Unregister()", thrown.InvalidatedBy);
    Assert.False(database.IsAlive);
    Assert.True(root.IsAlive); // a dead child cannot poison its ancestors
  }

  [Fact]
  public void Stamp_DiesWhenTheSessionIsInvalidated_EvenIfItsOwnResourceIsUntouched()
  {
    var root = Root();
    var database = root.CreateChild("the local database");
    var stamp = database.Capture();

    root.Invalidate("AlpmSession.Dispose()");

    // Nothing was pushed into the database domain: the stamp compares against the root's generation
    // and finds it changed. That is what lets a finalizer retire everything with one increment.
    var thrown = Assert.Throws<AlpmLifetimeException>(stamp.ThrowIfStale);
    Assert.Equal("the ALPM handle", thrown.Target);
    Assert.Equal("AlpmSession.Dispose()", thrown.InvalidatedBy);
    Assert.False(database.IsAlive);
  }

  [Fact]
  public void Stamp_IsUnaffectedByASiblingResource()
  {
    var root = Root();
    var core = root.CreateChild("the sync database core");
    var extra = root.CreateChild("the sync database extra");
    var extraStamp = extra.Capture();

    core.Invalidate("Database.Unregister()");

    // Per-resource granularity is preserved: retiring one database leaves its siblings alone.
    extraStamp.ThrowIfStale();
    Assert.True(extra.IsAlive);
  }

  [Fact]
  public void Stamp_StaysInvalidAcrossFurtherBumps()
  {
    var domain = Root().CreateChild("the local database");
    var stamp = domain.Capture();

    domain.Invalidate("Transaction.Commit()");
    domain.Invalidate("a later, unrelated reason");

    // Generations are monotonic: once a stamp is behind, it never becomes valid again.
    Assert.Throws<AlpmLifetimeException>(stamp.ThrowIfStale);
  }

  [Fact]
  public void Invalidate_IsIdempotent_AndKeepsTheFirstReason()
  {
    var domain = Root();
    var stamp = domain.Capture();

    domain.Invalidate("Transaction.Commit()");
    domain.Invalidate("a later, conflicting reason");

    Assert.False(domain.IsAlive);
    Assert.Equal("Transaction.Commit()", domain.InvalidatedBy);

    var thrown = Assert.Throws<AlpmLifetimeException>(stamp.ThrowIfStale);
    Assert.Equal("Transaction.Commit()", thrown.InvalidatedBy);
  }

  [Fact]
  public void SyncDatabaseRegistry_ReturnsTheSameDomainForTheSamePointer()
  {
    var owner = Root();
    var registry = new SyncDatabaseRegistry(owner);
    var handle = (Bindings._alpm_db_t*)0x1234; // only ever used as a dictionary key

    var first = registry.GetOrCreateDomain(handle, "core");
    var second = registry.GetOrCreateDomain(handle, "different-name");

    // Deduplicated: the first registration wins, target text included. Two wrappers for one native
    // database must share a domain, or invalidating one would leave the other's views alive.
    Assert.Same(first, second);
    Assert.Equal("the sync database core", first.Target);

    var other = registry.GetOrCreateDomain((Bindings._alpm_db_t*)0x5678, "extra");
    Assert.NotSame(first, other);
  }

  [Fact]
  public void SyncDatabaseRegistry_Unregister_RetiresDomainAndCurrentList_AndAllowsAddressReuse()
  {
    var owner = Root();
    var registry = new SyncDatabaseRegistry(owner);
    var handle = (Bindings._alpm_db_t*)0x1234;

    var firstDomain = registry.GetOrCreateDomain(handle, "core");
    var firstListStamp = registry.ListLifetime.Capture();

    // Simulate another unregister resetting the list domain and a fresh GetSyncDatabases() call.
    registry.InvalidateList("Database.Unregister()");
    var secondListStamp = registry.ListLifetime.Capture();

    registry.Unregister(handle, firstDomain);

    Assert.True(owner.IsAlive);
    Assert.False(firstDomain.IsAlive);
    Assert.Throws<AlpmLifetimeException>(firstListStamp.ThrowIfStale);
    Assert.Throws<AlpmLifetimeException>(secondListStamp.ThrowIfStale);

    var secondDomain = registry.GetOrCreateDomain(handle, "core");
    Assert.NotSame(firstDomain, secondDomain);
    Assert.True(secondDomain.IsAlive);
    secondDomain.Capture().ThrowIfStale();
  }

  [Fact]
  public void SyncDatabaseRegistry_InvalidateAll_RetiresEveryRegisteredDomainAndList_WithoutBumpingRoot()
  {
    var owner = Root();
    var registry = new SyncDatabaseRegistry(owner);
    var core = (Bindings._alpm_db_t*)0x1234;
    var extra = (Bindings._alpm_db_t*)0x5678;
    var coreDomain = registry.GetOrCreateDomain(core, "core");
    var extraDomain = registry.GetOrCreateDomain(extra, "extra");
    var listStamp = registry.ListLifetime.Capture();
    var localDomain = owner.CreateChild("the local database");
    var coreStamp = coreDomain.Capture();
    var localStamp = localDomain.Capture();

    registry.InvalidateAll("AlpmSession.UnregisterAllSyncDatabases()");

    // Only the sync-database domains and list domain are retired; the root and unregistered
    // child domains (such as the local database or option views) stay alive.
    Assert.True(owner.IsAlive);
    Assert.Null(owner.InvalidatedBy);
    Assert.False(coreDomain.IsAlive);
    Assert.False(extraDomain.IsAlive);
    Assert.True(localDomain.IsAlive);
    localStamp.ThrowIfStale();

    var thrown = Assert.Throws<AlpmLifetimeException>(coreStamp.ThrowIfStale);
    Assert.Equal("the sync database core", thrown.Target);
    Assert.Equal("AlpmSession.UnregisterAllSyncDatabases()", thrown.InvalidatedBy);

    var listThrown = Assert.Throws<AlpmLifetimeException>(listStamp.ThrowIfStale);
    Assert.Equal("the sync database list", listThrown.Target);
    Assert.Equal("AlpmSession.UnregisterAllSyncDatabases()", listThrown.InvalidatedBy);

    // The registry was cleared, so a recycled address starts over with a live domain.
    var fresh = registry.GetOrCreateDomain(core, "core");
    Assert.NotSame(coreDomain, fresh);
    Assert.Equal(0, fresh.Generation);
  }

  [Fact]
  public void SyncDatabaseRegistry_InvalidateAll_OnAnEmptyRegistry_LeavesTheRootAlive()
  {
    var owner = Root();
    var registry = new SyncDatabaseRegistry(owner);

    registry.InvalidateAll("AlpmSession.UnregisterAllSyncDatabases()");

    Assert.True(owner.IsAlive);
    Assert.Null(owner.InvalidatedBy);
  }

  [Fact]
  public void Exception_WithoutAReason_SaysTheTargetIsNoLongerValid()
  {
    var thrown = new AlpmLifetimeException("the local database", null);

    Assert.Equal("the local database", thrown.Target);
    Assert.Null(thrown.InvalidatedBy);
    Assert.StartsWith("the local database is no longer valid, so this object points into unmanaged memory",
      thrown.Message);
    Assert.Contains("call ToSnapshot() before releasing the owner", thrown.Message);
  }

  [Fact]
  public void Exception_WithAReason_NamesTheReleasingOperation()
  {
    var thrown = new AlpmLifetimeException("the local database", "Transaction.Commit()");

    Assert.Equal("Transaction.Commit()", thrown.InvalidatedBy);
    Assert.StartsWith("the local database was released by Transaction.Commit(), so this object points into unmanaged memory",
      thrown.Message);
  }
}
