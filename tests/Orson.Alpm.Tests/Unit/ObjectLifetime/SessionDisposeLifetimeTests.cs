using System.Reflection;
using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.ObjectLifetime;

/// <summary>
/// Session teardown is driven by <c>_disposeStarted</c>: the first call releases the handle, and every later call is a
/// no-op. The managed accessors must keep throwing after the first call even though the second call does not run again.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed class SessionDisposeLifetimeTests
{
  [Fact]
  public void Dispose_Twice_IsNoOp_AndManagedAccessorsStayDisposed()
  {
    var environment = new IsolatedAlpmEnvironment();
    try
    {
      var session = environment.AlpmSession;
      session.Dispose();
      session.Dispose();

      Assert.Throws<ObjectDisposedException>(() => _ = session.Errno);
      Assert.Throws<ObjectDisposedException>(() => _ = session.Options);
      Assert.Throws<ObjectDisposedException>(() => _ = session.Callbacks);
      Assert.Throws<ObjectDisposedException>(() => _ = session.CurrentTransaction);
      Assert.Throws<ObjectDisposedException>(() => session.GetLocalDatabase());
      Assert.Throws<ObjectDisposedException>(() => session.GetSyncDatabases());
      Assert.Throws<ObjectDisposedException>(() => session.FindGroupPackages([], "any"));
      Assert.Throws<ObjectDisposedException>(() => session.UnregisterAllSyncDatabases());
    }
    finally
    {
      environment.Dispose();
    }
  }

  [Fact]
  public void Dispose_SweepsUndisposedLoadedPackages_AndWrapperDisposeIsSafe()
  {
    var environment = new IsolatedAlpmEnvironment();
    try
    {
      var session = environment.AlpmSession;
      var archive = PackageArchive.Create(environment.PackageDirectory, "swept-package");
      var loaded = session.LoadPackage(archive, full: true, SigLevel.UseDefault);

      var registry = typeof(AlpmSession)
        .GetField("_loadedPackages", BindingFlags.Instance | BindingFlags.NonPublic)!
        .GetValue(session)!;
      var pointers = (HashSet<nint>)typeof(LoadedPackageRegistry)
        .GetField("_loadedPackages", BindingFlags.Instance | BindingFlags.NonPublic)!
        .GetValue(registry)!;
      Assert.Single(pointers);

      session.Dispose();

      Assert.Empty(pointers);
      var thrown = Assert.Throws<AlpmLifetimeException>(() => loaded.Name);
      Assert.Equal("the ALPM handle", thrown.Target);
      Assert.Equal("AlpmSession.Dispose()", thrown.InvalidatedBy);

      loaded.Dispose();
      loaded.Dispose();
    }
    finally
    {
      environment.Dispose();
    }
  }
}
