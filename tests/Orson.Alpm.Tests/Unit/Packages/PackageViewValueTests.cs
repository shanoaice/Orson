using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.Packages;

/// <summary>
/// Pins the value semantics of <see cref="PackageView" />: a default value is inert, equality is pointer identity,
/// and the borrowed UTF-8 spans follow the package lifetime.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed class PackageViewValueTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  private AlpmSession Session => _environment.AlpmSession;

  [Fact]
  public void Default_ReadsThrow_AndToStringIsEmpty()
  {
    var view = default(PackageView);

    Assert.Throws<InvalidOperationException>(() => _ = view.Name);
    Assert.Throws<InvalidOperationException>(() => _ = view.NameUtf8);
    Assert.Equal(string.Empty, view.ToString());
  }

  [Fact]
  public void Default_IsRejectedByPackageEntryPoints()
  {
    var invalid = default(PackageView);

    Assert.Throws<ArgumentException>(() => Session.CheckDependencies([invalid]));
    Assert.Throws<ArgumentException>(() => Session.CheckConflicts([invalid]));
    Assert.Throws<ArgumentException>(() => PackageView.FindSatisfier([invalid], "any-dependency"));

    using var transaction = Session.BeginTransaction();
    Assert.Throws<ArgumentException>(() => transaction.AddPackage(invalid));
    Assert.Throws<ArgumentException>(() => transaction.RemovePackage(invalid));
  }

  [Fact]
  public void Equality_UsesNativePointer_AndDefaultDoesNotThrow()
  {
    _environment.Install("view-equality-one");
    _environment.Install("view-equality-two");

    var local = Session.GetLocalDatabase();
    var one = local.GetPackage("view-equality-one");
    var oneAgain = local.GetPackage("view-equality-one");
    var two = local.GetPackage("view-equality-two");
    Assert.NotNull(one);
    Assert.NotNull(oneAgain);
    Assert.NotNull(two);

    var first = one.Value;
    var same = oneAgain.Value;
    var other = two.Value;

    Assert.True(first.Equals(same));
    Assert.True(first.Equals((object)same));
    Assert.True(first == same);
    Assert.False(first != same);
    Assert.Equal(first.GetHashCode(), same.GetHashCode());

    Assert.False(first.Equals(other));
    Assert.False(first == other);
    Assert.True(first != other);

    var none = default(PackageView);
    Assert.True(none.Equals(default(PackageView)));
    Assert.True(none.Equals((object)default(PackageView)));
    Assert.True(none == default);
    Assert.False(none.Equals(first));
    Assert.False(none == first);
    Assert.Equal(0, none.GetHashCode());
    Assert.Equal(string.Empty, none.ToString());
  }

  [Fact]
  public void Utf8Spans_ThrowAfterInvalidation_AndDescriptionIsEmptyWhenAbsent()
  {
    var dbpath = Session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-view-utf8", "pkg-view-utf8", "grp-view-utf8");
    var db = Session.RegisterSyncDatabase("repo-view-utf8", SigLevel.None);
    var package = db.GetPackage("pkg-view-utf8");
    Assert.NotNull(package);
    var view = package.Value;

    Assert.True(view.NameUtf8.SequenceEqual("pkg-view-utf8"u8));
    Assert.True(view.VersionUtf8.SequenceEqual("1.0-1"u8));
    Assert.True(view.DescriptionUtf8.IsEmpty);

    db.Unregister();

    var nameThrown = Assert.Throws<AlpmLifetimeException>(() => { _ = view.NameUtf8; });
    Assert.Equal("the sync database repo-view-utf8", nameThrown.Target);
    Assert.Equal("Database.Unregister()", nameThrown.InvalidatedBy);
    Assert.Throws<AlpmLifetimeException>(() => { _ = view.VersionUtf8; });
    Assert.Throws<AlpmLifetimeException>(() => { _ = view.DescriptionUtf8; });
  }
}
