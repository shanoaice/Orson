using System.Runtime.InteropServices;
using Orson.Alpm.Bindings;
using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.Snapshots;

/// <summary>
/// Covers the event-union branches that carry copied payload fields rather than a null-checked package view.
/// The native structure is overwritten or freed before the assertion, so a payload that still reads its source fails.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed unsafe class AlpmEventUnionTests
{
  [Fact]
  public void FromUnion_RejectsAnUnknownEventType()
  {
    var native = stackalloc _alpm_event_t[1];
    native->type_ = (_alpm_event_type_t)uint.MaxValue;

    Assert.Throws<ArgumentException>(() => AlpmEvent.FromUnion(native, CreateLifetime()));
  }

  [Fact]
  public void FromUnion_CopiesDatabaseMissingName()
  {
    var name = NativeString.ToNative("core");
    var native = stackalloc _alpm_event_t[1];

    try
    {
      native->type_ = _alpm_event_type_t.ALPM_EVENT_DATABASE_MISSING;
      native->database_missing.dbname = name;

      var ev = Assert.IsType<AlpmEvent.DatabaseMissing>(AlpmEvent.FromUnion(native, CreateLifetime()));

      NativeMemory.Free(name);
      name = null;

      Assert.Equal("core", ev.DatabaseName);
    }
    finally
    {
      if (name != null) NativeMemory.Free(name);
    }
  }

  [Theory]
  [InlineData(1u, HookWhen.PreTransaction)]
  [InlineData(2u, HookWhen.PostTransaction)]
  public void FromUnion_MapsHookStartStages(uint when, HookWhen expected)
  {
    var native = stackalloc _alpm_event_t[1];
    native->type_ = _alpm_event_type_t.ALPM_EVENT_HOOK_START;
    native->hook.when = (_alpm_hook_when_t)when;

    var ev = Assert.IsType<AlpmEvent.HookStart>(AlpmEvent.FromUnion(native, CreateLifetime()));

    Assert.Equal(expected, ev.When);
  }

  [Theory]
  [InlineData(1u, HookWhen.PreTransaction)]
  [InlineData(2u, HookWhen.PostTransaction)]
  public void FromUnion_MapsHookDoneStages(uint when, HookWhen expected)
  {
    var native = stackalloc _alpm_event_t[1];
    native->type_ = _alpm_event_type_t.ALPM_EVENT_HOOK_DONE;
    native->hook.when = (_alpm_hook_when_t)when;

    var ev = Assert.IsType<AlpmEvent.HookDone>(AlpmEvent.FromUnion(native, CreateLifetime()));

    Assert.Equal(expected, ev.When);
  }

  [Fact]
  public void FromUnion_CopiesHookRunDoneFields()
  {
    var name = NativeString.ToNative("99-sync.hook");
    var description = NativeString.ToNative("Synchronize package databases");
    var native = stackalloc _alpm_event_t[1];

    try
    {
      native->type_ = _alpm_event_type_t.ALPM_EVENT_HOOK_RUN_DONE;
      native->hook_run.name = name;
      native->hook_run.desc = description;
      native->hook_run.position = 2;
      native->hook_run.total = 5;

      var ev = Assert.IsType<AlpmEvent.HookRunDone>(AlpmEvent.FromUnion(native, CreateLifetime()));

      NativeMemory.Free(name);
      name = null;
      NativeMemory.Free(description);
      description = null;

      Assert.Equal("99-sync.hook", ev.Name);
      Assert.Equal("Synchronize package databases", ev.Description);
      Assert.Equal(2, ev.Position);
      Assert.Equal(5, ev.Total);
    }
    finally
    {
      if (name != null) NativeMemory.Free(name);
      if (description != null) NativeMemory.Free(description);
    }
  }

  [Fact]
  public void FromUnion_CopiesPackageRetrieveStartCounts()
  {
    var native = stackalloc _alpm_event_t[1];
    native->type_ = _alpm_event_type_t.ALPM_EVENT_PKG_RETRIEVE_START;
    native->pkg_retrieve.num = 3;
    native->pkg_retrieve.total_size = new CLong(4096);

    var ev = Assert.IsType<AlpmEvent.PackageRetrieveStart>(AlpmEvent.FromUnion(native, CreateLifetime()));

    Assert.Equal(3, ev.PackageCount);
    Assert.Equal(4096, ev.TotalSize);
  }

  [Fact]
  public void FromUnion_CopiesPackageRetrieveDoneCounts()
  {
    var native = stackalloc _alpm_event_t[1];
    native->type_ = _alpm_event_type_t.ALPM_EVENT_PKG_RETRIEVE_DONE;
    native->pkg_retrieve.num = 3;
    native->pkg_retrieve.total_size = new CLong(4096);

    var ev = Assert.IsType<AlpmEvent.PackageRetrieveDone>(AlpmEvent.FromUnion(native, CreateLifetime()));

    Assert.Equal(3, ev.PackageCount);
    Assert.Equal(4096, ev.TotalSize);
  }

  [Fact]
  public void FromUnion_CopiesOptionalDependencyRemoval()
  {
    using var environment = new IsolatedAlpmEnvironment();
    var installed = environment.Install("orson-optdep");

    var name = NativeString.ToNative("orson-optional");
    var version = NativeString.ToNative("1.2.3");
    var description = NativeString.ToNative("Required for the optional feature");
    var dependency = stackalloc _alpm_depend_t[1];
    var native = stackalloc _alpm_event_t[1];

    try
    {
      dependency->name = name;
      dependency->version = version;
      dependency->desc = description;
      dependency->mod_ = _alpm_depmod_t.ALPM_DEP_MOD_GE;

      native->type_ = _alpm_event_type_t.ALPM_EVENT_OPTDEP_REMOVAL;
      native->optdep_removal.pkg = installed.BackingStruct;
      native->optdep_removal.optdep = dependency;

      var ev = Assert.IsType<AlpmEvent.OptionalDependencyRemoval>(
        AlpmEvent.FromUnion(native, CreateLifetime()));

      NativeMemory.Free(name);
      name = null;
      NativeMemory.Free(version);
      version = null;
      NativeMemory.Free(description);
      description = null;

      Assert.Equal("orson-optional", ev.OptionalDependency.Name);
      Assert.Equal("1.2.3", ev.OptionalDependency.Version);
      Assert.Equal("Required for the optional feature", ev.OptionalDependency.Description);
      Assert.Equal(DependencyComparison.GreaterOrEqual, ev.OptionalDependency.Depmod);
      Assert.Equal("orson-optdep", ev.Package.Name);
    }
    finally
    {
      if (name != null) NativeMemory.Free(name);
      if (version != null) NativeMemory.Free(version);
      if (description != null) NativeMemory.Free(description);
    }
  }

  private static ChildLifetime CreateLifetime()
    => Lifetime.CreateRoot(new object(), "test root").CreateChild("test callback");
}
