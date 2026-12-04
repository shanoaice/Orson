using System.Runtime.CompilerServices;
using Orson.Alpm.Interop;
using Orson.Alpm.Tests.Fixtures;
using static Orson.Alpm.Tests.Unit.Interop.TransientAlpmAllocatorTestHelpers;

namespace Orson.Alpm.Tests.Unit.Interop;

[Collection("AlpmSessionSerial")]
public sealed class TransientAlpmListAllocatorSessionTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  [Fact]
  public unsafe void TransientAlpmListBuilder_FromAlpmListPackageViews_PreservesCountOrderAndLinks()
  {
    _environment.Install("alpha-pkg");
    _environment.Install("beta-pkg");

    var cache = _environment.AlpmSession.GetLocalDatabase().LoadPackageCache();
    Assert.Equal(2, cache.Count);

    using var builder = new TransientAlpmListAllocator();
    var nativeList = builder.ConstructNative(cache);

    AssertValidList(nativeList, cache, Unsafe.AsPointer(in builder), expectStackNodes: true);
  }

  [Fact]
  public unsafe void TransientAlpmListBuilder_FromDatabaseList_PreservesCountOrderAndLinks()
  {
    var localDb = _environment.AlpmSession.GetLocalDatabase();
    var syncOne = _environment.AlpmSession.RegisterSyncDatabase("sync-one", SigLevel.None);
    var syncTwo = _environment.AlpmSession.RegisterSyncDatabase("sync-two", SigLevel.None);
    List<Database> databases = [localDb, syncOne, syncTwo];

    using var builder = new TransientAlpmListAllocator();
    var nativeList = builder.ConstructNative(databases);

    AssertValidList(nativeList, databases, Unsafe.AsPointer(in builder), expectStackNodes: true);
  }
}
