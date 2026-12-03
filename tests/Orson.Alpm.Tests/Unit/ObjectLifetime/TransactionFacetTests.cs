using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.ObjectLifetime;

/// <summary>
/// The transaction's two lists have different lifetime rules. <c>AddedPackages</c> resolves every element against its
/// owning database or transaction, while <c>RemovedPackages</c> uses one facet that retires around prepare, commit,
/// and disposal. These tests pin the per-element domains and the exception each shape reports.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed class TransactionFacetTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  private AlpmSession Session => _environment.AlpmSession;

  [Fact]
  public void AddedPackages_MixedOwners_RetireWithTheirOwningDatabase_WhileTheArraySurvives()
  {
    var dbA = RegisterRepository("repo-tx-a", "pkg-tx-a");
    dbA.AddServer("https://example.invalid");
    var packageA = dbA.GetPackage("pkg-tx-a");
    Assert.NotNull(packageA);

    using var transaction = Session.BeginTransaction();
    transaction.AddPackage(packageA.Value);
    using var loaded = Session.LoadPackage(
      PackageArchive.Create(_environment.PackageDirectory, "loaded-tx-package"),
      full: true,
      SigLevel.UseDefault);
    transaction.AddPackage(loaded);

    var added = transaction.AddedPackages;
    Assert.Equal(2, added.Count);
    var addedSync = added[0];
    var addedLoaded = added[1];
    Assert.Equal("pkg-tx-a", addedSync.Name);
    Assert.Equal("loaded-tx-package", addedLoaded.Name);

    // Update repo-a: only its element dies; the file-loaded element is owned by the transaction.
    Session.Callbacks.FetchHandler = (_, _, _) => FetchResult.UpToDate;
    Assert.False(dbA.Update());
    Session.Callbacks.FetchHandler = null;
    Assert.Throws<AlpmLifetimeException>(() => addedSync.Name);
    Assert.Equal("loaded-tx-package", addedLoaded.Name);
    Assert.Equal(2, added.Count);
  }

  [Fact]
  public void SessionDispose_WithLiveTransaction_RetiresElementsByOwningDomain()
  {
    var db = RegisterRepository("repo-session", "pkg-session");
    var syncPackage = db.GetPackage("pkg-session");
    Assert.NotNull(syncPackage);

    using var transaction = Session.BeginTransaction();
    transaction.AddPackage(syncPackage.Value);
    using var loaded = Session.LoadPackage(
      PackageArchive.Create(_environment.PackageDirectory, "loaded-session-package"),
      full: true,
      SigLevel.UseDefault);
    transaction.AddPackage(loaded);

    var added = transaction.AddedPackages;
    Assert.Equal(2, added.Count);
    var addedSync = added[0];
    var addedLoaded = added[1];
    Assert.Equal("pkg-session", addedSync.Name);
    Assert.Equal("loaded-session-package", addedLoaded.Name);

    Session.Dispose();

    // The session releases the transaction first: its file-loaded element names the transaction as the releaser.
    var loadedThrown = Assert.Throws<AlpmLifetimeException>(() => addedLoaded.Name);
    Assert.Equal("the transaction", loadedThrown.Target);
    Assert.Equal("Transaction.Dispose()", loadedThrown.InvalidatedBy);

    // The sync element is retired by the registry's child domain.
    var syncThrown = Assert.Throws<AlpmLifetimeException>(() => addedSync.Name);
    Assert.Equal("the sync database repo-session", syncThrown.Target);
    Assert.Equal("AlpmSession.Dispose()", syncThrown.InvalidatedBy);

    Assert.Equal(2, added.Count);
    Assert.True(transaction.IsReleased);
    Assert.Throws<ObjectDisposedException>(() => transaction.AddedPackages);
  }

  [Fact]
  public void RemovedPackages_DisposeRetiresTheSnapshotElements_WhileTheArraySurvives()
  {
    var installed = _environment.Install("removed-dispose-package");
    using var transaction = Session.BeginTransaction();
    transaction.RemovePackage(installed);

    var removed = transaction.RemovedPackages;
    Assert.Single(removed);

    transaction.Dispose();

    Assert.Single(removed);
    var thrown = Assert.Throws<AlpmLifetimeException>(() => removed[0].Name);
    Assert.Equal("the transaction removed-packages list", thrown.Target);
    Assert.Equal("Transaction.Dispose()", thrown.InvalidatedBy);
    Assert.Throws<ObjectDisposedException>(() => transaction.RemovedPackages);
  }

  [Fact]
  public void RemovedPackages_SessionDisposeRetiresTheElements_AndThePropertyThrowsObjectDisposed()
  {
    var installed = _environment.Install("removed-session-package");
    var transaction = Session.BeginTransaction();
    transaction.RemovePackage(installed);

    var removed = transaction.RemovedPackages;
    Assert.Single(removed);

    Session.Dispose();

    var thrown = Assert.Throws<AlpmLifetimeException>(() => removed[0].Name);
    Assert.Equal("the transaction removed-packages list", thrown.Target);
    Assert.Equal("Transaction.Dispose()", thrown.InvalidatedBy);
    Assert.True(transaction.IsReleased);
    Assert.Throws<ObjectDisposedException>(() => transaction.RemovedPackages);
  }

  [Fact]
  public void UnregisterAllSyncDatabases_WithCurrentTransaction_Throws_AndLeavesViewsReadable()
  {
    var db = RegisterRepository("repo-unregister-all", "pkg-unregister-all");
    var package = db.GetPackage("pkg-unregister-all");
    Assert.NotNull(package);

    using (Session.BeginTransaction())
    {
      Assert.Throws<InvalidOperationException>(() => Session.UnregisterAllSyncDatabases());

      Assert.Equal("repo-unregister-all", db.Name);
      Assert.Equal("pkg-unregister-all", package.Value.Name);
    }

    Session.UnregisterAllSyncDatabases();

    Assert.Throws<AlpmLifetimeException>(() => db.Name);
    Assert.Throws<AlpmLifetimeException>(() => package.Value.Name);
  }

  private SyncDatabase RegisterRepository(string repo, string package)
  {
    var sourceRoot = Path.Combine(_environment.WorkspaceRoot, "sources");
    PackageArchive.CreateSyncDatabase(sourceRoot, repo, package, "grp-" + package);
    var source = Path.Combine(sourceRoot, "sync", $"{repo}.db");
    var installed = Path.Combine(_environment.DatabasePath, "sync", $"{repo}.db");
    Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
    File.Copy(source, installed, overwrite: true);
    return Session.RegisterSyncDatabase(repo, SigLevel.None);
  }
}
