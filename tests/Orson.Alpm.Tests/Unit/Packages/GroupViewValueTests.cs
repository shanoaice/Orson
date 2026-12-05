using System.Text;
using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.Packages;

/// <summary>
/// Pins the value semantics of <see cref="GroupView" />: a default value is inert, equality is pointer identity,
/// and the borrowed UTF-8 spans and member lists follow the database lifetime.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed class GroupViewValueTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  private AlpmSession Session => _environment.AlpmSession;

  [Fact]
  public void Default_ReadsThrow_AndToStringIsEmpty()
  {
    var view = default(GroupView);

    Assert.Throws<InvalidOperationException>(() => _ = view.Name);
    Assert.Throws<InvalidOperationException>(() => _ = view.NameUtf8);
    Assert.Throws<InvalidOperationException>(() => _ = view.Packages);
    Assert.Equal(string.Empty, view.ToString());
  }

  [Fact]
  public void Equality_UsesNativePointer_AndDefaultDoesNotThrow()
  {
    var dbpath = Session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-eq", "pkg-a", "grp-a");
    PackageArchive.CreateSyncDatabase(dbpath, "repo-eq-2", "pkg-b", "grp-b");

    var dbA = Session.RegisterSyncDatabase("repo-eq", SigLevel.None);
    var dbB = Session.RegisterSyncDatabase("repo-eq-2", SigLevel.None);

    var first = dbA.GetGroup("grp-a")!.Value;
    var second = dbA.GetGroup("grp-a")!.Value;
    var other = dbB.GetGroup("grp-b")!.Value;

    Assert.True(first.Equals(second));
    Assert.True(first.Equals((object)second));
    Assert.True(first == second);
    Assert.False(first != second);
    Assert.Equal(first.GetHashCode(), second.GetHashCode());

    Assert.False(first.Equals(other));
    Assert.False(first == other);
    Assert.True(first != other);

    var def = default(GroupView);
    Assert.True(def.Equals(default));
    Assert.False(def.Equals(first));
    Assert.Equal(0, def.GetHashCode());
  }

  [Fact]
  public void NameUtf8_AndPackages_ThrowAfterInvalidation()
  {
    var dbpath = Session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-utf8", "pkg-utf8", "grp-utf8");
    var db = Session.RegisterSyncDatabase("repo-utf8", SigLevel.None);

    var group = db.GetGroup("grp-utf8")!.Value;
    Assert.Equal(Encoding.UTF8.GetBytes("grp-utf8"), group.NameUtf8.ToArray());

    var packages = group.Packages;
    Assert.Equal("pkg-utf8", Assert.Single(packages).Name);

    db.Unregister();

    Assert.Throws<AlpmLifetimeException>(() => _ = group.Name);
    Assert.Throws<AlpmLifetimeException>(() => _ = group.NameUtf8.Length);
    Assert.Throws<AlpmLifetimeException>(() => _ = packages.Count);
  }

  [Fact]
  public void FindGroupPackages_EmptyDatabasesOrMissingGroup_ReturnsEmpty()
  {
    var dbpath = Session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-empty-grp", "pkg-1", "grp-1");
    var db = Session.RegisterSyncDatabase("repo-empty-grp", SigLevel.None);

    Assert.Empty(Session.FindGroupPackages([], "any"));
    Assert.Empty(Session.FindGroupPackages([db], "missing-group"));
  }
}
