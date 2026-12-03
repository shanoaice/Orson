using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.ObjectLifetime;

/// <summary>
/// <see cref="Database.Name" /> caches the native string, but the lifetime guard must still run on every read. The
/// cached-name path differs by database kind: a commit retires the local database wrapper, a sync database survives it,
/// and session disposal retires both with different exception targets.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed class DatabaseNameLifetimeTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  [Fact]
  public void Commit_RetiresCachedLocalName_ButKeepsCachedSyncName()
  {
    var session = _environment.AlpmSession;
    var local = session.GetLocalDatabase();
    Assert.Equal("local", local.Name); // warm the cached field

    var dbpath = session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-name", "pkg-name", "grp-name");
    var sync = session.RegisterSyncDatabase("repo-name", SigLevel.None);
    Assert.Equal("repo-name", sync.Name); // warm the cached field

    _environment.Install("name-commit-package");

    var thrown = Assert.Throws<AlpmLifetimeException>(() => local.Name);
    Assert.Equal("the local database", thrown.Target);
    Assert.Equal("Transaction.Commit()", thrown.InvalidatedBy);
    Assert.Equal("repo-name", sync.Name);
  }

  [Fact]
  public void SessionDispose_RetiresCachedLocalAndSyncNames_WithDifferentTargets()
  {
    var session = _environment.AlpmSession;
    var local = session.GetLocalDatabase();
    Assert.Equal("local", local.Name);

    var dbpath = session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-dispose-name", "pkg-dispose-name", "grp-dispose-name");
    var sync = session.RegisterSyncDatabase("repo-dispose-name", SigLevel.None);
    Assert.Equal("repo-dispose-name", sync.Name);

    session.Dispose();

    var localThrown = Assert.Throws<AlpmLifetimeException>(() => local.Name);
    Assert.Equal("the ALPM handle", localThrown.Target);
    Assert.Equal("AlpmSession.Dispose()", localThrown.InvalidatedBy);

    var syncThrown = Assert.Throws<AlpmLifetimeException>(() => sync.Name);
    Assert.Equal("the sync database repo-dispose-name", syncThrown.Target);
    Assert.Equal("AlpmSession.Dispose()", syncThrown.InvalidatedBy);
  }
}
