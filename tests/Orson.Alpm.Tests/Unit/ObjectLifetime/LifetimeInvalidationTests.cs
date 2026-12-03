using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.ObjectLifetime;

/// <summary>
/// End-to-end coverage of the invalidation sites the lifetime-token design specifies: releasing a loaded package,
/// disposing the handle, and committing a transaction must retire exactly the views issued under the affected token, and
/// every later read must answer <see cref="AlpmLifetimeException" /> instead of touching freed memory.
/// </summary>
/// <remarks>
/// Every test runs against an isolated throwaway root/dbpath (see <see cref="IsolatedAlpmEnvironment" />), so no
/// project container and no system database are involved.
/// </remarks>
[Collection("AlpmSessionSerial")]
public sealed class LifetimeInvalidationTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  private string PackageDirectory => _environment.PackageDirectory;

  private string Archive(string name, string? depend = null)
    => depend == null
      ? PackageArchive.Create(PackageDirectory, name)
      : PackageArchive.Create(PackageDirectory, new PackageSpec(name) { Depend = depend });

  private void Install(string name, string? depend = null)
  {
    using var transaction = _environment.AlpmSession.BeginTransaction();
    transaction.AddPackage(_environment.AlpmSession.LoadPackage(Archive(name, depend),
      full: true, SigLevel.UseDefault));
    transaction.Prepare();
    transaction.Commit();
  }

  [Fact]
  public void LoadedPackageDispose_InvalidatesTheViewsItIssued()
  {
    var pkg = _environment.AlpmSession.LoadPackage(Archive("orson-lifetime-dep", depend: "glibc"),
      full: true, SigLevel.UseDefault);

    var depends = pkg.Depends;
    var copied = depends.ToArray();
    Assert.Equal("glibc", copied[0].Name);
    var viewBeforeDispose = pkg.View;

    pkg.Dispose();

    // The wrapper itself reports retirement through ObjectDisposedException (its flag wins)...
    Assert.Throws<ObjectDisposedException>(() => pkg.Name);
    Assert.Throws<ObjectDisposedException>(() => pkg.View);
    Assert.Throws<ObjectDisposedException>(() => (PackageView)pkg);
    Assert.Throws<ObjectDisposedException>(() => pkg.ToSnapshot());

    // ...while a view or borrowed list issued before Dispose reports the release
    // through AlpmLifetimeException instead of reading the freed native memory.
    var viewThrown = Assert.Throws<AlpmLifetimeException>(() => viewBeforeDispose.Name);
    Assert.Equal("a loaded package", viewThrown.Target);
    Assert.Equal("LoadedPackage.Dispose()", viewThrown.InvalidatedBy);

    var thrown = Assert.Throws<AlpmLifetimeException>(depends.ToArray);
    Assert.Equal("a loaded package", thrown.Target);
    Assert.Equal("LoadedPackage.Dispose()", thrown.InvalidatedBy);

    // The materialized Depend snapshots are detached copies and outlive the package.
    Assert.Equal("glibc", copied[0].Name);
  }

  [Fact]
  public void HandOver_InvalidatesTheWrapperAndTheReturnedViewCarriesTheTransaction()
  {
    var pkg = _environment.AlpmSession.LoadPackage(Archive("orson-lifetime-handoff"),
      full: true, SigLevel.UseDefault);

    using var transaction = _environment.AlpmSession.BeginTransaction();
    var view = transaction.AddPackage(pkg);

    Assert.Equal("orson-lifetime-handoff", view.Name);

    // The wrapper is inert with the hand-over's own reason...
    Assert.False(pkg.OwnsPackage);
    Assert.Throws<ObjectDisposedException>(() => pkg.Name);
    Assert.Throws<ObjectDisposedException>(() => pkg.View);
    Assert.Throws<ObjectDisposedException>(() => (PackageView)pkg);
    Assert.Throws<ObjectDisposedException>(() => pkg.ToSnapshot());

    // ...and the view handed back is now guarded by the transaction: committing or releasing
    // the transaction retires it.
    transaction.Prepare();
    transaction.Commit();

    var thrown = Assert.Throws<AlpmLifetimeException>(() => view.Name);
    Assert.Equal("the transaction", thrown.Target);
    Assert.Equal("Transaction.Commit()", thrown.InvalidatedBy);
  }

  [Fact]
  public void Commit_InvalidatesLocalDatabasePackages_BeforeCallbacksExecute()
  {
    Install("orson-precommit-pkg");

    var localDb = _environment.AlpmSession.GetLocalDatabase();
    var preCommitViewOpt = localDb.GetPackage("orson-precommit-pkg");
    Assert.NotNull(preCommitViewOpt);
    var preCommitView = preCommitViewOpt.Value;

    bool callbackRan = false;
    bool preCommitViewWasStaleInCallback = false;

    _environment.AlpmSession.Callbacks.EventHandler = ev =>
    {
      if (ev is AlpmEvent.TransactionStart)
      {
        callbackRan = true;
        try
        {
          _ = preCommitView.Name;
        }
        catch (AlpmLifetimeException ex) when (ex.InvalidatedBy == "Transaction.Commit()")
        {
          preCommitViewWasStaleInCallback = true;
        }
      }
    };

    try
    {
      Install("orson-second-pkg");
      Assert.True(callbackRan, "TransactionStart event callback must have run.");
      Assert.True(preCommitViewWasStaleInCallback, "Pre-commit local view must be invalidated before callbacks execute.");
    }
    finally
    {
      _environment.AlpmSession.Callbacks.EventHandler = null;
    }
  }

  [Fact]
  public void HandleDispose_InvalidatesLocalDatabaseViews()
  {
    var cache = _environment.AlpmSession.GetLocalDatabase().LoadPackageCache();

    _environment.AlpmSession.Dispose();

    var thrown = Assert.Throws<AlpmLifetimeException>(() =>
    {
      foreach (var _ in cache)
      {
      }
    });
    Assert.Equal("the ALPM handle", thrown.Target);
    Assert.Equal("AlpmSession.Dispose()", thrown.InvalidatedBy);

    // The token chain also guards ToArray on a stale-but-empty list (null native pointer).
    Assert.Throws<AlpmLifetimeException>(cache.ToArray);
  }

  [Fact]
  public void Commit_RetiresTheLocalDatabaseViewsHeldAcrossIt()
  {
    Install("orson-lifetime-first");

    // A view obtained after the first commit, under the fresh token that commit issued.
    var localDb = _environment.AlpmSession.GetLocalDatabase();
    var heldOpt = localDb.GetPackage("orson-lifetime-first");
    Assert.NotNull(heldOpt);
    var held = heldOpt.Value;
    Assert.Equal("orson-lifetime-first", held.Name);

    // The second commit rewrites the local database caches again.
    Install("orson-lifetime-second");

    // The view held across the commit now reports the commit as its executioner...
    var thrown = Assert.Throws<AlpmLifetimeException>(() => held.Name);
    Assert.Equal("the local database", thrown.Target);
    Assert.Equal("Transaction.Commit()", thrown.InvalidatedBy);

    // ...as does the Database wrapper issued before the commit (same retired token)...
    Assert.Throws<AlpmLifetimeException>(() => localDb.Name);
    Assert.Throws<AlpmLifetimeException>(() => localDb.GetPackage("orson-lifetime-first"));

    // ...while a fresh GetLocalDatabase() starts over with a new token and answers normally.
    var fresh = _environment.AlpmSession.GetLocalDatabase();
    var reissuedOpt = fresh.GetPackage("orson-lifetime-first");
    Assert.NotNull(reissuedOpt);
    var reissued = reissuedOpt.Value;
    Assert.Equal("orson-lifetime-first", reissued.Name);
  }

  [Fact]
  public void Commit_DoesNotInvalidateSyncDatabases_OrTheirViews()
  {
    var dbpath = _environment.AlpmSession.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-sync", "pkg-sync", "sync-group");

    var syncDb = _environment.AlpmSession.RegisterSyncDatabase("repo-sync", SigLevel.UseDefault);
    var syncPkgOpt = syncDb.GetPackage("pkg-sync");
    Assert.NotNull(syncPkgOpt);
    var syncPkg = syncPkgOpt.Value;
    Assert.Equal("pkg-sync", syncPkg.Name);

    Install("orson-lifetime-commit-sync");

    // Sync database and views issued from it must remain valid across transaction commit
    Assert.Equal("repo-sync", syncDb.Name);
    Assert.Equal("pkg-sync", syncPkg.Name);
  }

  [Fact]
  public void SyncDatabaseUnregister_Succeeds_AndRetiresTheRetainedSyncDatabaseList()
  {
    var core = _environment.AlpmSession.RegisterSyncDatabase("core", SigLevel.UseDefault);
    var retained = _environment.AlpmSession.GetSyncDatabases();
    Assert.Single([.. retained]);

    // Unregister used to throw here, after alpm_db_unregister had already succeeded: the registry
    // clean-up read the validated pointer after the domain was invalidated, so the root bump below
    // it never ran and the retained list went on walking a freed node.
    core.Unregister();

    Assert.Throws<AlpmLifetimeException>(() => core.Name);

    // The list view is stamped with the sync database list domain, so it dies with the node the unregister freed.
    var thrown = Assert.Throws<AlpmLifetimeException>(retained.ToArray);
    Assert.Equal("the sync database list", thrown.Target);
    Assert.Equal("Database.Unregister()", thrown.InvalidatedBy);
  }

  [Fact]
  public void SyncDatabaseUnregister_LeavesOtherSyncDatabasesAndLocalDatabaseOperational()
  {
    var localDb = _environment.AlpmSession.GetLocalDatabase();
    var core = _environment.AlpmSession.RegisterSyncDatabase("core", SigLevel.UseDefault);
    var extra = _environment.AlpmSession.RegisterSyncDatabase("extra", SigLevel.UseDefault);

    Assert.Equal("local", localDb.Name);
    Assert.Equal("core", core.Name);
    Assert.Equal("extra", extra.Name);

    core.Unregister();

    Assert.Throws<AlpmLifetimeException>(() => core.Name);
    Assert.Equal("local", localDb.Name);
    Assert.Equal("extra", extra.Name);
  }

  [Fact]
  public void SyncDatabaseUnregister_FromOlderListWrapper_StillRetiresNewerSyncDatabaseList()
  {
    var core = _environment.AlpmSession.RegisterSyncDatabase("core", SigLevel.UseDefault);
    var extra = _environment.AlpmSession.RegisterSyncDatabase("extra", SigLevel.UseDefault);

    var firstList = _environment.AlpmSession.GetSyncDatabases();
    var coreFromFirstList = firstList.First(db => db.Name == "core");

    extra.Unregister();

    var secondList = _environment.AlpmSession.GetSyncDatabases();
    Assert.Single([.. secondList]);

    coreFromFirstList.Unregister();

    Assert.Throws<AlpmLifetimeException>(() => core.Name);
    var thrown = Assert.Throws<AlpmLifetimeException>(secondList.ToArray);
    Assert.Equal("the sync database list", thrown.Target);
    Assert.Equal("Database.Unregister()", thrown.InvalidatedBy);
  }

  [Fact]
  public void SyncDatabaseUpdate_RetiresPackageViews_WhileKeepingSiblingDatabaseWrappersAndServersAlive()
  {
    var dbpath = _environment.AlpmSession.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-upd", "pkg-upd", "grp-upd");

    var syncDb1 = _environment.AlpmSession.RegisterSyncDatabase("repo-upd", SigLevel.UseDefault);
    syncDb1.AddServer("https://example.invalid/$repo");
    syncDb1.AddCacheServer("https://cache.invalid/$repo");
    var servers = syncDb1.Servers;
    var cacheServers = syncDb1.CacheServers;

    var syncDb2 = _environment.AlpmSession.GetSyncDatabases().Single();
    var pkg = syncDb2.GetPackage("pkg-upd");
    Assert.NotNull(pkg);

    // TryUpdate invalidates the package-cache facet before attempting the download.
    _ = syncDb1.TryUpdate(force: false, out _, out _);

    var pkgThrown = Assert.Throws<AlpmLifetimeException>(() => pkg.Value.Name);
    Assert.Equal("the sync database repo-upd", pkgThrown.Target);
    Assert.Equal("Database.Update", pkgThrown.InvalidatedBy);

    Assert.Equal("repo-upd", syncDb1.Name);
    Assert.Equal("repo-upd", syncDb2.Name);
    Assert.Equal(["https://example.invalid/$repo"], servers.ToArray());
    Assert.Equal(["https://cache.invalid/$repo"], cacheServers.ToArray());
  }

  [Fact]
  public void UnregisterAllSyncDatabases_RetiresTheRetainedSyncDatabaseList()
  {
    _ = _environment.AlpmSession.RegisterSyncDatabase("core", SigLevel.UseDefault);
    _ = _environment.AlpmSession.RegisterSyncDatabase("extra", SigLevel.UseDefault);
    var retained = _environment.AlpmSession.GetSyncDatabases();
    Assert.Equal(2, retained.ToArray().Length);

    _environment.AlpmSession.UnregisterAllSyncDatabases();

    var thrown = Assert.Throws<AlpmLifetimeException>(retained.ToArray);
    Assert.Equal("the sync database list", thrown.Target);
    Assert.Equal("AlpmSession.UnregisterAllSyncDatabases()", thrown.InvalidatedBy);
  }

  [Fact]
  public void UnregisterAllSyncDatabases_RetiresSyncDatabasesAndTheirViews()
  {
    var dbpath = _environment.AlpmSession.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-unreg", "pkg-unreg", "grp-unreg");

    var syncDb = _environment.AlpmSession.RegisterSyncDatabase("repo-unreg", SigLevel.UseDefault);
    syncDb.AddServer("https://example.invalid/$repo");
    var servers = syncDb.Servers;
    var pkgOpt = syncDb.GetPackage("pkg-unreg");
    Assert.NotNull(pkgOpt);
    var pkg = pkgOpt.Value;

    _environment.AlpmSession.UnregisterAllSyncDatabases();

    var dbThrown = Assert.Throws<AlpmLifetimeException>(() => syncDb.Name);
    Assert.Equal("the sync database repo-unreg", dbThrown.Target);
    Assert.Equal("AlpmSession.UnregisterAllSyncDatabases()", dbThrown.InvalidatedBy);

    var pkgThrown = Assert.Throws<AlpmLifetimeException>(() => pkg.Name);
    Assert.Equal("the sync database repo-unreg", pkgThrown.Target);
    Assert.Equal("AlpmSession.UnregisterAllSyncDatabases()", pkgThrown.InvalidatedBy);

    var serversThrown = Assert.Throws<AlpmLifetimeException>(servers.ToArray);
    Assert.Equal("the server list", serversThrown.Target);
    Assert.Equal("AlpmSession.UnregisterAllSyncDatabases()", serversThrown.InvalidatedBy);
  }

  [Fact]
  public void UnregisterAllSyncDatabases_LeavesLocalDatabaseLoadedPackagesOptionsAndCallbacksOperational()
  {
    Install("orson-unreg-local");
    var localDb = _environment.AlpmSession.GetLocalDatabase();
    var localPkgOpt = localDb.GetPackage("orson-unreg-local");
    Assert.NotNull(localPkgOpt);
    var localPkg = localPkgOpt.Value;
    var localCache = localDb.LoadPackageCache();

    using var loadedPkg = _environment.AlpmSession.LoadPackage(Archive("orson-unreg-loaded", depend: "glibc"),
      full: true, SigLevel.UseDefault);
    var loadedDepends = loadedPkg.Depends;

    _environment.AlpmSession.Options.Architectures.Add("x86_64");
    using var archEnumerator = _environment.AlpmSession.Options.Architectures.GetEnumerator();
    Assert.True(archEnumerator.MoveNext());

    _ = _environment.AlpmSession.RegisterSyncDatabase("core", SigLevel.UseDefault);

    _environment.AlpmSession.UnregisterAllSyncDatabases();

    Assert.Equal("local", localDb.Name);
    Assert.Equal("orson-unreg-local", localPkg.Name);
    Assert.Single([.. localCache]);

    Assert.Equal("orson-unreg-loaded", loadedPkg.Name);
    Assert.Equal("glibc", loadedDepends.ToArray()[0].Name);

    Assert.Equal("x86_64", archEnumerator.Current);
    Assert.Contains("x86_64", _environment.AlpmSession.Options.Architectures);

    _environment.AlpmSession.Callbacks.EventHandler = _ => { };
    _environment.AlpmSession.Callbacks.EventHandler = null;

    var reregistered = _environment.AlpmSession.RegisterSyncDatabase("core", SigLevel.UseDefault);
    Assert.Equal("core", reregistered.Name);
    Assert.Single([.. _environment.AlpmSession.GetSyncDatabases()]);
  }

  [Fact]
  public void Enumerator_AdvancedPastInvalidation_ThrowsInsteadOfWalkingFreedNodes()
  {
    Install("orson-lifetime-enumerator");

    // Taken after the commit, so the cache view carries a live token.
    var cache = _environment.AlpmSession.GetLocalDatabase().LoadPackageCache();

    using var enumerator = cache.GetEnumerator();
    Assert.True(enumerator.MoveNext());

    // Materialize one element, so the enumerator now holds a native node to advance from.
    Assert.False(string.IsNullOrEmpty(enumerator.Current.Name));

    _environment.AlpmSession.Dispose();

    // Advancing dereferences the freed node's next pointer. Only Current re-validated the token, so
    // without a check in MoveNext this would end the loop silently instead of throwing.
    Assert.Throws<AlpmLifetimeException>(() => enumerator.MoveNext());
  }

  [Fact]
  public void FindGroupPackages_AcrossDatabases_InvalidatesUnregisteredDatabaseMembers()
  {
    var dbpath = _environment.AlpmSession.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-a", "pkg-a", "shared-group");
    PackageArchive.CreateSyncDatabase(dbpath, "repo-b", "pkg-b", "shared-group");

    var dbA = _environment.AlpmSession.RegisterSyncDatabase("repo-a", SigLevel.UseDefault);
    var dbB = _environment.AlpmSession.RegisterSyncDatabase("repo-b", SigLevel.UseDefault);

    var group = dbA.GetGroup("shared-group");
    Assert.NotNull(group);

    var syncDbs = _environment.AlpmSession.GetSyncDatabases();
    var packages = group.FindPackages(syncDbs);
    Assert.Equal(2, packages.Count);

    var pkgA = packages.First(p => p.Name == "pkg-a");
    var pkgB = packages.First(p => p.Name == "pkg-b");
    Assert.Equal("pkg-a", pkgA.Name);
    Assert.Equal("pkg-b", pkgB.Name);

    // Unregister repo-b: pkg-b's child domain is invalidated
    dbB.Unregister();

    Assert.Throws<AlpmLifetimeException>(() => pkgB.Name);
  }

  [Fact]
  public void TransactionAddedPackages_IsRetiredByAddPackage_WhileReturnedViewSurvives()
  {
    var first = _environment.AlpmSession.LoadPackage(Archive("orson-tx-add-1"), full: true, SigLevel.UseDefault);
    var second = _environment.AlpmSession.LoadPackage(Archive("orson-tx-add-2"), full: true, SigLevel.UseDefault);

    using var tx = _environment.AlpmSession.BeginTransaction();
    var emptyAdded = tx.AddedPackages;
    Assert.Empty(emptyAdded.ToArray());

    var firstView = tx.AddPackage(first);
    var emptyThrown = Assert.Throws<AlpmLifetimeException>(emptyAdded.ToArray);
    Assert.Equal("the transaction added-packages list", emptyThrown.Target);
    Assert.Equal("Transaction.AddPackage()", emptyThrown.InvalidatedBy);

    var oneAdded = tx.AddedPackages;
    Assert.Single(oneAdded.ToArray());

    _ = tx.AddPackage(second);
    Assert.Throws<AlpmLifetimeException>(oneAdded.ToArray);
    Assert.Equal("orson-tx-add-1", firstView.Name);
    Assert.Equal(2, tx.AddedPackages.ToArray().Length);
  }

  [Fact]
  public void TransactionRemovedPackages_IsRetiredByRemovePackage()
  {
    Install("orson-tx-remove-target");
    var installed = _environment.AlpmSession.GetLocalDatabase().GetPackage("orson-tx-remove-target");
    Assert.NotNull(installed);

    using var tx = _environment.AlpmSession.BeginTransaction();
    var beforeRemove = tx.RemovedPackages;
    Assert.Empty(beforeRemove.ToArray());

    tx.RemovePackage(installed.Value);

    var thrown = Assert.Throws<AlpmLifetimeException>(beforeRemove.ToArray);
    Assert.Equal("the transaction removed-packages list", thrown.Target);
    Assert.Equal("Transaction.RemovePackage()", thrown.InvalidatedBy);
    Assert.Single(tx.RemovedPackages.ToArray());
  }

  [Fact]
  public void TransactionLists_AreRetiredByPrepare_OnSuccessAndFailure()
  {
    Install("orson-tx-prep-remove");
    var installed = _environment.AlpmSession.GetLocalDatabase().GetPackage("orson-tx-prep-remove");
    Assert.NotNull(installed);

    using (var tx = _environment.AlpmSession.BeginTransaction())
    {
      var loaded = _environment.AlpmSession.LoadPackage(Archive("orson-tx-prep-add"), full: true, SigLevel.UseDefault);
      var directView = tx.AddPackage(loaded);
      tx.RemovePackage(installed.Value);

      var addedBefore = tx.AddedPackages;
      var removedBefore = tx.RemovedPackages;
      Assert.Single(addedBefore.ToArray());
      Assert.Single(removedBefore.ToArray());

      tx.Prepare();

      var addedThrown = Assert.Throws<AlpmLifetimeException>(addedBefore.ToArray);
      Assert.Equal("Transaction.Prepare()", addedThrown.InvalidatedBy);
      var removedThrown = Assert.Throws<AlpmLifetimeException>(removedBefore.ToArray);
      Assert.Equal("Transaction.Prepare()", removedThrown.InvalidatedBy);

      Assert.Equal("orson-tx-prep-add", directView.Name);
      Assert.Single(tx.AddedPackages.ToArray());
      Assert.Single(tx.RemovedPackages.ToArray());
    }

    using (var failingTx = _environment.AlpmSession.BeginTransaction())
    {
      var broken = _environment.AlpmSession.LoadPackage(
        Archive("orson-tx-prep-fail", depend: "missing-prepare-dep"),
        full: true,
        SigLevel.UseDefault);
      failingTx.AddPackage(broken);

      var addedBeforeFailure = failingTx.AddedPackages;
      Assert.False(failingTx.TryPrepare(out _));

      var thrown = Assert.Throws<AlpmLifetimeException>(addedBeforeFailure.ToArray);
      Assert.Equal("Transaction.Prepare()", thrown.InvalidatedBy);
    }
  }

  [Fact]
  public void TransactionAddedPackages_IsRetiredBySystemUpgrade()
  {
    Install("orson-tx-sysupg");
    var dbpath = _environment.AlpmSession.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-tx-sysupg", "orson-tx-sysupg", "grp", version: "2.0-1");
    _ = _environment.AlpmSession.RegisterSyncDatabase("repo-tx-sysupg", SigLevel.UseDefault);

    using var tx = _environment.AlpmSession.BeginTransaction();
    var beforeUpgrade = tx.AddedPackages;

    tx.SystemUpgrade();

    var thrown = Assert.Throws<AlpmLifetimeException>(beforeUpgrade.ToArray);
    Assert.Equal("Transaction.SystemUpgrade()", thrown.InvalidatedBy);
    var upgraded = Assert.Single(tx.AddedPackages.ToArray());
    Assert.Equal("orson-tx-sysupg", upgraded.Name);
  }

  [Fact]
  public void TransactionLists_CapturedInCallback_AreRetiredWhenCallbackReturns()
  {
    Install("orson-cb-dep");

    AlpmList<PackageView>? capturedInQuestion = null;
    AlpmList<PackageView>? capturedInResolveStart = null;
    var questionListWasStaleAtResolveDone = false;
    var eventListWasStaleAtResolveDone = false;

    using var tx = _environment.AlpmSession.BeginTransaction();
    tx.AddPackage(_environment.AlpmSession.LoadPackage(
      Archive("orson-cb-good", depend: "orson-cb-dep"),
      full: true,
      SigLevel.UseDefault));
    tx.AddPackage(_environment.AlpmSession.LoadPackage(
      Archive("orson-cb-broken", depend: "missing-cb-dep"),
      full: true,
      SigLevel.UseDefault));

    _environment.AlpmSession.Callbacks.OnRemoveUnresolvablePackages = (ref q) =>
    {
      capturedInQuestion = tx.AddedPackages;
      Assert.Equal(2, capturedInQuestion.ToArray().Length);
      q.Skip = true;
    };
    _environment.AlpmSession.Callbacks.EventHandler = ev =>
    {
      if (ev is AlpmEvent.ResolveDepsStart)
      {
        capturedInResolveStart = tx.AddedPackages;
      }
      else if (ev is AlpmEvent.ResolveDepsDone)
      {
        if (capturedInQuestion is not null)
        {
          try
          {
            _ = capturedInQuestion.ToArray();
          }
          catch (AlpmLifetimeException ex) when (ex.InvalidatedBy == "the callback returned")
          {
            questionListWasStaleAtResolveDone = true;
          }
        }

        if (capturedInResolveStart is not null)
        {
          try
          {
            _ = capturedInResolveStart.ToArray();
          }
          catch (AlpmLifetimeException ex) when (ex.InvalidatedBy == "the callback returned")
          {
            eventListWasStaleAtResolveDone = true;
          }
        }
      }
    };

    try
    {
      tx.Prepare();

      Assert.True(questionListWasStaleAtResolveDone);
      Assert.True(eventListWasStaleAtResolveDone);
      Assert.NotNull(capturedInQuestion);
      Assert.NotNull(capturedInResolveStart);
      Assert.Throws<AlpmLifetimeException>(capturedInQuestion.ToArray);
      Assert.Throws<AlpmLifetimeException>(capturedInResolveStart.ToArray);

      var surviving = Assert.Single(tx.AddedPackages.ToArray());
      Assert.Equal("orson-cb-good", surviving.Name);
    }
    finally
    {
      _environment.AlpmSession.Callbacks.EventHandler = null;
      _environment.AlpmSession.Callbacks.OnRemoveUnresolvablePackages = null;
    }
  }

  [Fact]
  public void TransactionLists_ThrowAlpmLifetimeException_AfterCommitBeforeDispose()
  {
    using var tx = _environment.AlpmSession.BeginTransaction();
    var loaded = _environment.AlpmSession.LoadPackage(Archive("orson-tx-post-commit"), full: true, SigLevel.UseDefault);
    tx.AddPackage(loaded);
    tx.Prepare();
    tx.Commit();

    var addedThrown = Assert.Throws<AlpmLifetimeException>(() => tx.AddedPackages);
    Assert.Equal("the transaction", addedThrown.Target);
    Assert.Equal("Transaction.Commit()", addedThrown.InvalidatedBy);

    var removedThrown = Assert.Throws<AlpmLifetimeException>(() => tx.RemovedPackages);
    Assert.Equal("the transaction", removedThrown.Target);
    Assert.Equal("Transaction.Commit()", removedThrown.InvalidatedBy);
  }

  [Fact]
  public void TransactionRemovedPackages_CapturedInLogCallback_DuringPrepare_IsRetiredWhenCallbackReturns()
  {
    Install("orson-log-dep-1");
    Install("orson-log-dep-2");
    Install("orson-log-app-1", depend: "orson-log-dep-1");
    Install("orson-log-app-2", depend: "orson-log-dep-2");

    var localDb = _environment.AlpmSession.GetLocalDatabase();
    using var tx = _environment.AlpmSession.BeginTransaction(TransactionFlags.Unneeded);
    tx.RemovePackage(localDb.GetPackage("orson-log-dep-1")!.Value);
    tx.RemovePackage(localDb.GetPackage("orson-log-dep-2")!.Value);

    AlpmList<PackageView>? capturedInFirstLog = null;
    var warningCount = 0;
    var staleAtSecondWarning = false;

    _environment.AlpmSession.Callbacks.LogHandler = (level, messageUtf8) =>
    {
      if (level != LogLevel.Warning || messageUtf8.IsEmpty) return;

      warningCount++;
      if (warningCount == 1)
      {
        capturedInFirstLog = tx.RemovedPackages;
        Assert.Single(capturedInFirstLog.ToArray());
      }
      else if (warningCount == 2 && capturedInFirstLog is not null)
      {
        try
        {
          _ = capturedInFirstLog.ToArray();
        }
        catch (AlpmLifetimeException ex) when (ex.InvalidatedBy == "the callback returned")
        {
          staleAtSecondWarning = true;
        }
      }
    };

    try
    {
      tx.Prepare();

      Assert.Equal(2, warningCount);
      Assert.True(staleAtSecondWarning);
      Assert.NotNull(capturedInFirstLog);
      Assert.Throws<AlpmLifetimeException>(capturedInFirstLog.ToArray);
      Assert.Empty(tx.RemovedPackages.ToArray());
    }
    finally
    {
      _environment.AlpmSession.Callbacks.LogHandler = null;
    }
  }

  [Fact]
  public void TransactionLists_StayAliveAcrossUnrelatedCallbacks_OutsidePrepareAndSystemUpgrade()
  {
    using var tx = _environment.AlpmSession.BeginTransaction();
    tx.AddPackage(_environment.AlpmSession.LoadPackage(
      Archive("orson-unrelated-cb"),
      full: true,
      SigLevel.UseDefault));

    var added = tx.AddedPackages;
    Assert.Single(added.ToArray());

    var sawEvent = false;
    var sawLog = false;
    var callbacks = _environment.AlpmSession.Callbacks;
    var previousLevels = callbacks.EnabledLogLevels;
    callbacks.EnabledLogLevels = LogLevel.Error | LogLevel.Warning | LogLevel.Debug;
    callbacks.EventHandler = _ => sawEvent = true;
    callbacks.LogHandler = (_, _) => sawLog = true;
    callbacks.FetchHandler = (_, _, _) => FetchResult.Error;

    try
    {
      _ = _environment.AlpmSession.TryFetchPackageUrls(
        ["http://127.0.0.1:1/orson-unrelated-1.0-1-x86_64.pkg.tar.zst"],
        out _,
        out _);

      Assert.True(sawEvent);
      Assert.True(sawLog);
      var surviving = Assert.Single(added.ToArray());
      Assert.Equal("orson-unrelated-cb", surviving.Name);
    }
    finally
    {
      callbacks.FetchHandler = null;
      callbacks.LogHandler = null;
      callbacks.EventHandler = null;
      callbacks.EnabledLogLevels = previousLevels;
    }
  }
}
