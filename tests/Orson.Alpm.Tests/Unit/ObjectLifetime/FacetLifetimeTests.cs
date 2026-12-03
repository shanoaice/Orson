namespace Orson.Alpm.Tests.Unit.ObjectLifetime;

/// <summary>
/// Unit coverage of <see cref="ChildLifetime.Facet" /> and <see cref="ChildLifetime.InvalidateFacet" />: reissue after
/// retirement, cascade from the owner, isolation between the two facets, and refusal once the root is gone.
/// </summary>
public sealed class FacetLifetimeTests
{
  [Fact]
  public void Facet_AfterInvalidateFacet_ReissuesFreshDomain_AndOldStampStaysStale()
  {
    var root = Lifetime.CreateRoot(new object(), "the ALPM handle");
    var database = root.CreateChild("the sync database core");

    var first = database.Facet(LifetimeFacet.PackageCache, database.Target);
    var firstStamp = first.Capture();
    database.InvalidateFacet(LifetimeFacet.PackageCache, "Database.Update");

    Assert.False(first.IsAlive);
    var thrown = Assert.Throws<AlpmLifetimeException>(firstStamp.ThrowIfStale);
    Assert.Equal("the sync database core", thrown.Target);
    Assert.Equal("Database.Update", thrown.InvalidatedBy);

    var second = database.Facet(LifetimeFacet.PackageCache, database.Target);
    Assert.NotSame(first, second);
    Assert.True(second.IsAlive);
    second.Capture().ThrowIfStale();
  }

  [Fact]
  public void ParentInvalidate_CascadesToEveryIssuedFacet_AndRefusesToIssueAnother()
  {
    var root = Lifetime.CreateRoot(new object(), "the ALPM handle");
    var database = root.CreateChild("the sync database core");
    var packageFacet = database.Facet(LifetimeFacet.PackageCache, database.Target);
    var removedFacet = database.Facet(LifetimeFacet.TransactionRemovedPackages, "the transaction removed-packages list");
    var packageStamp = packageFacet.Capture();
    var removedStamp = removedFacet.Capture();

    database.Invalidate("Database.Unregister()");

    Assert.False(packageFacet.IsAlive);
    Assert.False(removedFacet.IsAlive);
    Assert.Throws<AlpmLifetimeException>(packageStamp.ThrowIfStale);
    Assert.Throws<AlpmLifetimeException>(removedStamp.ThrowIfStale);
    Assert.Throws<InvalidOperationException>(() =>
      database.Facet(LifetimeFacet.PackageCache, database.Target));
  }

  [Fact]
  public void InvalidateFacet_LeavesTheOtherFacetAlive()
  {
    var root = Lifetime.CreateRoot(new object(), "the ALPM handle");
    var transaction = root.CreateChild("the transaction");
    var packageFacet = transaction.Facet(LifetimeFacet.PackageCache, "the package cache");
    var removedFacet = transaction.Facet(LifetimeFacet.TransactionRemovedPackages,
      "the transaction removed-packages list");
    var packageStamp = packageFacet.Capture();
    var removedStamp = removedFacet.Capture();

    transaction.InvalidateFacet(LifetimeFacet.PackageCache, "Database.Update");

    Assert.False(packageFacet.IsAlive);
    Assert.Throws<AlpmLifetimeException>(packageStamp.ThrowIfStale);
    Assert.True(removedFacet.IsAlive);
    removedStamp.ThrowIfStale();
    Assert.True(transaction.IsAlive);
  }

  [Fact]
  public void Facet_AfterRootInvalidated_Throws_AndItsStampDies()
  {
    var root = Lifetime.CreateRoot(new object(), "the ALPM handle");
    var database = root.CreateChild("the sync database core");
    var facet = database.Facet(LifetimeFacet.PackageCache, database.Target);
    var stamp = facet.Capture();

    root.Invalidate("AlpmSession.Dispose()");

    Assert.False(facet.IsAlive);
    var thrown = Assert.Throws<AlpmLifetimeException>(stamp.ThrowIfStale);
    Assert.Equal("the ALPM handle", thrown.Target);
    Assert.Equal("AlpmSession.Dispose()", thrown.InvalidatedBy);
    Assert.Throws<InvalidOperationException>(() =>
      database.Facet(LifetimeFacet.PackageCache, database.Target));
  }

  [Fact]
  public void InvalidateFacet_WhenThatFacetWasNeverIssued_DoesNotInvalidateTheOwner()
  {
    var root = Lifetime.CreateRoot(new object(), "the ALPM handle");
    var database = root.CreateChild("the sync database core");
    var other = database.Facet(LifetimeFacet.TransactionRemovedPackages, "the transaction removed-packages list");

    database.InvalidateFacet(LifetimeFacet.PackageCache, "Database.Update");

    Assert.True(database.IsAlive);
    Assert.Null(database.InvalidatedBy);
    Assert.True(other.IsAlive);
    other.Capture().ThrowIfStale();
  }
}
