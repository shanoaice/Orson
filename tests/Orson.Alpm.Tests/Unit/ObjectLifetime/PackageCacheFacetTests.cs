using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.ObjectLifetime;

/// <summary>
/// The package-cache facet is shared by every package and group view a sync database issues. These tests pin the
/// accessor shapes: some throw as a whole after the facet is retired, while managed snapshots stay readable and only
/// their borrowed elements retire. They also check that the facet is reissued, so a fresh read after an update works.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed class PackageCacheFacetTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  private AlpmSession Session => _environment.AlpmSession;

  [Fact]
  public void Update_RetiresAccessorShapes_AndKeepsSnapshotsAndFreshReads()
  {
    var sourceRoot = PrepareRepository("repo-update", "pkg-update", "grp-update");
    var db = Session.RegisterSyncDatabase("repo-update", SigLevel.None);
    db.AddServer("https://example.invalid");
    db.AddCacheServer("https://cache.invalid");

    var package = db.GetPackage("pkg-update");
    Assert.NotNull(package);
    var search = db.Search(["pkg-update"]);
    var packageCache = db.LoadPackageCache();
    var group = db.GetGroup("grp-update");
    Assert.NotNull(group);
    var groupPackages = group.Value.Packages;
    var groupCache = db.LoadGroupCache();
    var servers = db.Servers;
    var cacheServers = db.CacheServers;
    var snapshot = Session.GetSyncDatabases();

    Serve(sourceRoot);
    Assert.True(db.Update());

    var packageThrown = Assert.Throws<AlpmLifetimeException>(() => package.Value.Name);
    Assert.Equal("the sync database repo-update", packageThrown.Target);
    Assert.Equal("Database.Update", packageThrown.InvalidatedBy);

    // Search materialises an array of views: the array survives, its elements do not.
    Assert.Single(search);
    Assert.Throws<AlpmLifetimeException>(() => search[0].Name);

    // A borrowed list is itself stamped, so the list fails before an element is read.
    Assert.Throws<AlpmLifetimeException>(() => _ = packageCache.Count);
    Assert.Throws<AlpmLifetimeException>(() => packageCache.ToArray());

    Assert.Throws<AlpmLifetimeException>(() => _ = group.Value.Name);
    Assert.Throws<AlpmLifetimeException>(() => _ = group.Value.NameUtf8.Length);
    Assert.Throws<AlpmLifetimeException>(() => _ = group.Value.ToString());
    Assert.Throws<AlpmLifetimeException>(() => _ = group.Value.Packages);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupPackages.Count);
    Assert.Throws<AlpmLifetimeException>(() => groupPackages.ToArray());
    Assert.Throws<AlpmLifetimeException>(() => _ = groupCache.Count);

    // The database wrapper, server snapshots, and sync-database snapshot stay usable.
    Assert.Equal("repo-update", db.Name);
    Assert.Equal(["https://example.invalid"], servers);
    Assert.Equal(["https://cache.invalid"], cacheServers);
    Assert.Equal("repo-update", snapshot[0].Name);

    // The facet was reissued: a fresh read works again.
    var freshPackage = db.GetPackage("pkg-update");
    Assert.NotNull(freshPackage);
    Assert.Equal("pkg-update", freshPackage.Value.Name);
    var freshCache = db.LoadPackageCache();
    Assert.Equal("pkg-update", Assert.Single(freshCache).Name);
    var freshGroup = db.GetGroup("grp-update");
    Assert.NotNull(freshGroup);
    Assert.Equal("grp-update", freshGroup.Value.Name);
    Assert.Equal("pkg-update", Assert.Single(Assert.Single(db.LoadGroupCache()).Packages).Name);
    Assert.Equal("pkg-update", Assert.Single(db.Search(["pkg-update"])).Name);
    Assert.Equal(["https://example.invalid"], db.Servers);
    Assert.Equal(["https://cache.invalid"], db.CacheServers);
  }

  [Fact]
  public void Update_LeavesSiblingAndLocalPackageViewsReadable()
  {
    var sourceRoot = PrepareRepository("repo-a", "pkg-a", "grp-a");
    _ = PrepareRepository("repo-b", "pkg-b", "grp-b");

    var dbA = Session.RegisterSyncDatabase("repo-a", SigLevel.None);
    var dbB = Session.RegisterSyncDatabase("repo-b", SigLevel.None);
    dbA.AddServer("https://example.invalid");
    dbB.AddServer("https://example.invalid");

    var localPackage = _environment.Install("local-package");
    var packageA = dbA.GetPackage("pkg-a");
    var packageB = dbB.GetPackage("pkg-b");
    Assert.NotNull(packageA);
    Assert.NotNull(packageB);

    Serve(sourceRoot);
    Assert.True(dbA.Update());

    Assert.Throws<AlpmLifetimeException>(() => packageA.Value.Name);
    Assert.Equal("pkg-b", packageB.Value.Name);
    Assert.Equal("local-package", localPackage.Name);

    // UpdateDatabases below updates only repo-b, so the fresh repo-a view must survive it.
    var freshA = dbA.GetPackage("pkg-a");
    Assert.NotNull(freshA);

    Assert.True(Session.UpdateDatabases([dbB]));

    Assert.Equal("pkg-a", freshA.Value.Name);
    Assert.Throws<AlpmLifetimeException>(() => packageB.Value.Name);
    Assert.Equal("local-package", localPackage.Name);
    Assert.Equal("pkg-a", dbA.GetPackage("pkg-a")!.Value.Name);
    Assert.Equal("pkg-b", dbB.GetPackage("pkg-b")!.Value.Name);
  }

  [Fact]
  public void UpdateDatabases_InvalidatesEveryListedDatabase_AndLeavesUnlistedOnesReadable()
  {
    var sourceRoot = PrepareRepository("repo-list-a", "pkg-list-a", "grp-list-a");
    _ = PrepareRepository("repo-list-b", "pkg-list-b", "grp-list-b");
    _ = PrepareRepository("repo-list-c", "pkg-list-c", "grp-list-c");

    var dbA = Session.RegisterSyncDatabase("repo-list-a", SigLevel.None);
    var dbB = Session.RegisterSyncDatabase("repo-list-b", SigLevel.None);
    var dbC = Session.RegisterSyncDatabase("repo-list-c", SigLevel.None);
    dbA.AddServer("https://a.invalid");
    dbA.AddCacheServer("https://cache-a.invalid");
    dbB.AddServer("https://b.invalid");
    dbB.AddCacheServer("https://cache-b.invalid");
    dbC.AddServer("https://c.invalid");

    var packageA = dbA.GetPackage("pkg-list-a");
    var packageB = dbB.GetPackage("pkg-list-b");
    var packageC = dbC.GetPackage("pkg-list-c");
    Assert.NotNull(packageA);
    Assert.NotNull(packageB);
    Assert.NotNull(packageC);

    var searchA = dbA.Search(["pkg-list-a"]);
    var searchB = dbB.Search(["pkg-list-b"]);
    var packageCacheA = dbA.LoadPackageCache();
    var packageCacheB = dbB.LoadPackageCache();
    var groupA = dbA.GetGroup("grp-list-a");
    var groupB = dbB.GetGroup("grp-list-b");
    Assert.NotNull(groupA);
    Assert.NotNull(groupB);
    var groupPackagesA = groupA.Value.Packages;
    var groupPackagesB = groupB.Value.Packages;
    var groupCacheA = dbA.LoadGroupCache();
    var groupCacheB = dbB.LoadGroupCache();
    var serversA = dbA.Servers;
    var cacheServersA = dbA.CacheServers;
    var snapshot = Session.GetSyncDatabases();
    Assert.Equal(3, snapshot.Count);

    Serve(sourceRoot);
    Assert.True(Session.UpdateDatabases([dbA, dbB]));

    // Both listed databases lose every borrowed view...
    Assert.Throws<AlpmLifetimeException>(() => packageA.Value.Name);
    Assert.Throws<AlpmLifetimeException>(() => packageB.Value.Name);
    Assert.Single(searchA);
    Assert.Single(searchB);
    Assert.Throws<AlpmLifetimeException>(() => searchA[0].Name);
    Assert.Throws<AlpmLifetimeException>(() => searchB[0].Name);
    Assert.Throws<AlpmLifetimeException>(() => _ = packageCacheA.Count);
    Assert.Throws<AlpmLifetimeException>(() => _ = packageCacheB.Count);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupCacheA.Count);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupCacheB.Count);

    Assert.Throws<AlpmLifetimeException>(() => _ = groupA.Value.Name);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupA.Value.NameUtf8.Length);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupA.Value.ToString());
    Assert.Throws<AlpmLifetimeException>(() => _ = groupA.Value.Packages);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupPackagesA.Count);
    Assert.Throws<AlpmLifetimeException>(() => groupPackagesA.ToArray());

    Assert.Throws<AlpmLifetimeException>(() => _ = groupB.Value.Name);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupB.Value.NameUtf8.Length);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupB.Value.ToString());
    Assert.Throws<AlpmLifetimeException>(() => _ = groupB.Value.Packages);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupPackagesB.Count);
    Assert.Throws<AlpmLifetimeException>(() => groupPackagesB.ToArray());

    // The wrappers, the pre-read server snapshots, and the sync-database snapshot survive.
    Assert.Equal("repo-list-a", dbA.Name);
    Assert.Equal("repo-list-b", dbB.Name);
    Assert.Equal(["https://a.invalid"], serversA);
    Assert.Equal(["https://cache-a.invalid"], cacheServersA);
    Assert.Equal(["repo-list-a", "repo-list-b", "repo-list-c"], snapshot.Select(db => db.Name));

    // The unlisted database kept every borrowed shape it issued before the update.
    Assert.Equal("pkg-list-c", packageC.Value.Name);
    Assert.Equal("pkg-list-c", Assert.Single(dbC.Search(["pkg-list-c"])).Name);
    Assert.Equal("pkg-list-c", Assert.Single(dbC.LoadPackageCache()).Name);
    Assert.Equal("pkg-list-c", Assert.Single(dbC.GetGroup("grp-list-c")!.Value.Packages).Name);
    Assert.Equal("pkg-list-c", Assert.Single(Assert.Single(dbC.LoadGroupCache()).Packages).Name);

    // Every listed accessor was reissued against a fresh package-cache facet.
    Assert.Equal("pkg-list-a", dbA.GetPackage("pkg-list-a")!.Value.Name);
    Assert.Equal("pkg-list-a", Assert.Single(dbA.Search(["pkg-list-a"])).Name);
    Assert.Equal("pkg-list-a", Assert.Single(dbA.LoadPackageCache()).Name);
    Assert.Equal("pkg-list-a", Assert.Single(dbA.GetGroup("grp-list-a")!.Value.Packages).Name);
    Assert.Equal("pkg-list-a", Assert.Single(Assert.Single(dbA.LoadGroupCache()).Packages).Name);
    Assert.Equal(["https://a.invalid"], dbA.Servers);
    Assert.Equal(["https://cache-a.invalid"], dbA.CacheServers);

    Assert.Equal("pkg-list-b", dbB.GetPackage("pkg-list-b")!.Value.Name);
    Assert.Equal("pkg-list-b", Assert.Single(dbB.Search(["pkg-list-b"])).Name);
    Assert.Equal("pkg-list-b", Assert.Single(dbB.LoadPackageCache()).Name);
    Assert.Equal("pkg-list-b", Assert.Single(dbB.GetGroup("grp-list-b")!.Value.Packages).Name);
    Assert.Equal("pkg-list-b", Assert.Single(Assert.Single(dbB.LoadGroupCache()).Packages).Name);
  }


  [Fact]
  public void Unregister_RetiresAccessorShapes_AndKeepsPreReadSnapshots()
  {
    _ = PrepareRepository("repo-unregister", "pkg-unregister", "grp-unregister");
    var db = Session.RegisterSyncDatabase("repo-unregister", SigLevel.None);
    db.AddServer("https://example.invalid");
    db.AddCacheServer("https://cache.invalid");

    var package = db.GetPackage("pkg-unregister");
    Assert.NotNull(package);
    var search = db.Search(["pkg-unregister"]);
    var packageCache = db.LoadPackageCache();
    var group = db.GetGroup("grp-unregister");
    Assert.NotNull(group);
    var groupPackages = group.Value.Packages;
    var groupCache = db.LoadGroupCache();
    var servers = db.Servers;
    var cacheServers = db.CacheServers;
    var snapshot = Session.GetSyncDatabases();

    db.Unregister();

    var packageThrown = Assert.Throws<AlpmLifetimeException>(() => package.Value.Name);
    Assert.Equal("the sync database repo-unregister", packageThrown.Target);
    Assert.Equal("Database.Unregister()", packageThrown.InvalidatedBy);

    Assert.Throws<AlpmLifetimeException>(() => db.Name);
    Assert.Single(search);
    Assert.Throws<AlpmLifetimeException>(() => search[0].Name);
    Assert.Throws<AlpmLifetimeException>(() => _ = packageCache.Count);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupCache.Count);
    Assert.Throws<AlpmLifetimeException>(() => _ = group.Value.Name);
    Assert.Throws<AlpmLifetimeException>(() => _ = group.Value.NameUtf8.Length);
    Assert.Throws<AlpmLifetimeException>(() => _ = group.Value.ToString());
    Assert.Throws<AlpmLifetimeException>(() => _ = group.Value.Packages);
    Assert.Throws<AlpmLifetimeException>(() => _ = groupPackages.Count);
    Assert.Throws<AlpmLifetimeException>(() => groupPackages.ToArray());

    // These are copies taken before the unregister; the properties no longer work because the wrapper is dead.
    Assert.Equal(["https://example.invalid"], servers);
    Assert.Equal(["https://cache.invalid"], cacheServers);
    Assert.Throws<AlpmLifetimeException>(() => db.Servers);
    Assert.Throws<AlpmLifetimeException>(() => db.CacheServers);
    Assert.Throws<AlpmLifetimeException>(() => snapshot[0].Name);
    Assert.Throws<AlpmLifetimeException>(() => db.GetPackage("pkg-unregister"));
  }

  [Fact]
  public void Unregister_LeavesSiblingAndLocalPackageViewsReadable()
  {
    _ = PrepareRepository("repo-unreg-a", "pkg-unreg-a", "grp-unreg-a");
    _ = PrepareRepository("repo-unreg-b", "pkg-unreg-b", "grp-unreg-b");

    var dbA = Session.RegisterSyncDatabase("repo-unreg-a", SigLevel.None);
    var dbB = Session.RegisterSyncDatabase("repo-unreg-b", SigLevel.None);
    var localPackage = _environment.Install("local-unreg-package");
    var packageA = dbA.GetPackage("pkg-unreg-a");
    var packageB = dbB.GetPackage("pkg-unreg-b");
    Assert.NotNull(packageA);
    Assert.NotNull(packageB);

    dbA.Unregister();

    Assert.Throws<AlpmLifetimeException>(() => packageA.Value.Name);
    Assert.Equal("pkg-unreg-b", packageB.Value.Name);
    Assert.Equal("local-unreg-package", localPackage.Name);
    Assert.Equal("repo-unreg-b", dbB.Name);
    Assert.Equal("local", Session.GetLocalDatabase().Name);
  }

  [Fact]
  public void UpdateDatabases_AllUpToDate_ReturnsFalse_AndInvalidatesListedViews()
  {
    _ = PrepareRepository("repo-current-a", "pkg-current-a", "grp-current-a");
    _ = PrepareRepository("repo-current-b", "pkg-current-b", "grp-current-b");

    var dbA = Session.RegisterSyncDatabase("repo-current-a", SigLevel.None);
    var dbB = Session.RegisterSyncDatabase("repo-current-b", SigLevel.None);
    dbA.AddServer("https://example.invalid");
    dbB.AddServer("https://example.invalid");

    var packageA = dbA.GetPackage("pkg-current-a");
    var packageB = dbB.GetPackage("pkg-current-b");
    Assert.NotNull(packageA);
    Assert.NotNull(packageB);

    Session.Callbacks.FetchHandler = (_, _, _) => FetchResult.UpToDate;
    Assert.False(Session.UpdateDatabases([dbA, dbB]));

    Assert.Throws<AlpmLifetimeException>(() => packageA.Value.Name);
    Assert.Throws<AlpmLifetimeException>(() => packageB.Value.Name);
    Assert.Equal("repo-current-a", dbA.Name);
    Assert.Equal("repo-current-b", dbB.Name);
  }

  [Fact]
  public void FetchHandlerResult_MapsToUpdateReturnValue()
  {
    var sourceRoot = PrepareRepository("repo-fetch", "pkg-fetch", "grp-fetch");
    var db = Session.RegisterSyncDatabase("repo-fetch", SigLevel.None);
    db.AddServer("https://example.invalid");
    var package = db.GetPackage("pkg-fetch");
    Assert.NotNull(package);

    Serve(sourceRoot);
    Assert.True(db.Update());
    Assert.Throws<AlpmLifetimeException>(() => package.Value.Name);

    Session.Callbacks.FetchHandler = (_, _, _) => FetchResult.UpToDate;
    Assert.False(db.Update());

    var freshPackage = db.GetPackage("pkg-fetch");
    Assert.NotNull(freshPackage);
    Assert.Equal("pkg-fetch", freshPackage.Value.Name);

    Session.Callbacks.FetchHandler = (_, _, _) => FetchResult.Error;
    Assert.ThrowsAny<AlpmException>(() => db.Update());
    Assert.Throws<AlpmLifetimeException>(() => freshPackage.Value.Name);

    // The wrapper remains usable after a failed update.
    Assert.Equal("repo-fetch", db.Name);
  }

  [Fact]
  public void FetchHandlerError_InvalidatesEveryDatabasePassedToUpdateDatabases()
  {
    _ = PrepareRepository("repo-error-a", "pkg-error-a", "grp-error-a");
    _ = PrepareRepository("repo-error-b", "pkg-error-b", "grp-error-b");

    var dbA = Session.RegisterSyncDatabase("repo-error-a", SigLevel.None);
    var dbB = Session.RegisterSyncDatabase("repo-error-b", SigLevel.None);
    dbA.AddServer("https://example.invalid");
    dbB.AddServer("https://example.invalid");

    var packageA = dbA.GetPackage("pkg-error-a");
    var packageB = dbB.GetPackage("pkg-error-b");
    Assert.NotNull(packageA);
    Assert.NotNull(packageB);

    Session.Callbacks.FetchHandler = (_, _, _) => FetchResult.Error;
    Assert.ThrowsAny<AlpmException>(() => Session.UpdateDatabases([dbA, dbB]));

    Assert.Throws<AlpmLifetimeException>(() => packageA.Value.Name);
    Assert.Throws<AlpmLifetimeException>(() => packageB.Value.Name);
    Assert.Equal("repo-error-a", dbA.Name);
    Assert.Equal("repo-error-b", dbB.Name);
  }

  private string PrepareRepository(string repo, string package, string group)
  {
    var sourceRoot = Path.Combine(_environment.WorkspaceRoot, "sources");
    PackageArchive.CreateSyncDatabase(sourceRoot, repo, package, group);
    var source = Path.Combine(sourceRoot, "sync", $"{repo}.db");
    var installed = Path.Combine(_environment.DatabasePath, "sync", $"{repo}.db");
    Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
    File.Copy(source, installed, overwrite: true);
    return sourceRoot;
  }

  private void Serve(string sourceRoot)
  {
    Session.Callbacks.FetchHandler = (url, localPath, _) =>
    {
      var fileName = url[(url.LastIndexOf('/') + 1)..];
      var source = Path.Combine(sourceRoot, "sync", fileName);
      if (!File.Exists(source)) return FetchResult.Error;

      File.Copy(source, Path.Combine(localPath, fileName), overwrite: true);
      return FetchResult.Success;
    };
  }
}
