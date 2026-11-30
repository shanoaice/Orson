using System.Runtime.CompilerServices;
using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.ObjectLifetime;

/// <summary>The two things that can happen when a caller drops a session without disposing it.</summary>
/// <remarks>
/// These tests read the reference graph rather than libalpm, and they need a session of their own: the class fixture keeps
/// its session reachable for the whole test, which would defeat the point.
/// <para>What they pin, in order of importance:</para>
/// <list type="number">
/// <item>
/// <description>
/// <b>A live view keeps the session alive.</b> A view holds a stamp, the stamp holds its domain, and the
/// domain holds the owner. That one-hop chain is what makes it impossible for the handle's finalizer to free the native
/// graph underneath a view that is still reading it. It is the primary guarantee, and it is stronger than any invalidation
/// could be.
/// </description>
/// </item>
/// <item>
/// <description>
/// <b>With no views left, the session is collected and the handle is released.</b> The SafeHandle's critical
/// finalizer runs <c>alpm_release</c>; before that it retires the root domain's stamps, so the release path never frees
/// memory that some wrapper could still validate against.
/// </description>
/// </item>
/// </list>
/// <para>
/// Both sessions are dropped without disposing them, so the workspace cannot be cleaned up through
/// <see cref="IsolatedAlpmEnvironment.Dispose" /> - the tests delete the directory themselves.
/// </para>
/// </remarks>
[Collection("AlpmSessionSerial")]
public sealed class LifetimeGcPathTests
{
  private static void CollectEverything()
  {
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    GC.WaitForPendingFinalizers();
  }

  [Fact]
  public void ALiveView_KeepsTheSessionAlive_SoTheGcPathCannotFreeUnderIt()
  {
    SafeAlpmHandle? capturedHandle = null;
    string? capturedWorkspace = null;
    try
    {
      var (view, handleRef, workspace) = CreateWithALiveView();
      capturedWorkspace = workspace;

      CollectEverything();

      // The caller dropped the session, but the view still reaches the handle through
      // view -> stamp -> domain -> owner, so nothing was finalized and nothing was freed.
      Assert.True(handleRef.TryGetTarget(out var handle), "a live view must keep the handle reachable");
      capturedHandle = handle;
      Assert.False(handle.IsClosed);
      Assert.False(handle.IsInvalid);
      Assert.Empty(view.ToArray()); // still usable, not merely non-crashing
    }
    finally
    {
      capturedHandle?.Dispose();
      if (capturedWorkspace != null) DeleteWorkspace(capturedWorkspace);
    }
  }

  [Fact]
  public void SessionWithoutViews_IsCollected_AndItsHandleIsReleased()
  {
    string? capturedWorkspace = null;
    try
    {
      var (session, workspace) = CreateWithoutViews();
      capturedWorkspace = workspace;

      CollectEverything();

      // Nothing holds the session, so its SafeAlpmHandle was finalized: ReleaseHandle retired the root
      // domain, ran alpm_release, and released the process lease without any manual reset.
      Assert.False(session.IsAlive, "the session should have been collected");

      using var reacquired = AlpmSession.Acquire(
        Path.Combine(capturedWorkspace, "root"),
        Path.Combine(capturedWorkspace, "var", "lib", "pacman"));
      Assert.False(reacquired.Disposed);
    }
    finally
    {
      if (capturedWorkspace != null) DeleteWorkspace(capturedWorkspace);
    }
  }

  /// <summary>
  /// Answers with a view the caller keeps, a weak handle on the session behind it, and the workspace to delete
  /// afterwards.
  /// </summary>
  [MethodImpl(MethodImplOptions.NoInlining)]
  private static (AlpmStringList View, WeakReference<SafeAlpmHandle> Handle, string Workspace) CreateWithALiveView()
  {
#pragma warning disable CA2000 // Intentionally abandoned to test whether a live view keeps SafeAlpmHandle rooted across GC.
    var environment = new IsolatedAlpmEnvironment();
#pragma warning restore CA2000

    // Stamped with the sync database's domain, whose root is the session.
    var syncDb = environment.AlpmSession.RegisterSyncDatabase("core", SigLevel.UseDefault);
    return (syncDb.Servers,
      new WeakReference<SafeAlpmHandle>(environment.AlpmSession.Handle),
      environment.WorkspaceRoot);
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static (WeakReference Session, string Workspace) CreateWithoutViews()
  {
#pragma warning disable CA2000 // Intentionally abandoned to exercise SafeAlpmHandle finalization without live views.
    var environment = new IsolatedAlpmEnvironment();
#pragma warning restore CA2000

    return (new WeakReference(environment.AlpmSession), environment.WorkspaceRoot);
  }

  private static void DeleteWorkspace(string workspace)
  {
    if (Directory.Exists(workspace)) Directory.Delete(workspace, recursive: true);
  }
}
