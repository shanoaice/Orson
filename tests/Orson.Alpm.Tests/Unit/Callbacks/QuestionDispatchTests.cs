using System.Runtime.InteropServices;
using Orson.Alpm.Bindings;
using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.Callbacks;

/// <summary>
/// Verifies the end-to-end question callback dispatch pipeline:
/// native <c>alpm_cb_question</c> function pointer → <c>QuestionAgent</c> unmanaged thunk →
/// <see cref="WeakGCHandle{T}" /> resolution → typed <c>AlpmCallbacks.On*</c> delegate routing →
/// package lifetime domain resolution → in-place native answer write-back → exception shielding.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed unsafe class QuestionDispatchTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  private AlpmSession Session => _environment.AlpmSession;
  private AlpmCallbacks Callbacks => Session.Callbacks;
  private string PackageDirectory => _environment.PackageDirectory;

  private delegate* unmanaged[Cdecl]<void*, _alpm_question_t*, void> QuestionCb
    => NativeMethods.alpm_option_get_questioncb(Session.Handle);

  private void* QuestionCtx
    => NativeMethods.alpm_option_get_questioncb_ctx(Session.Handle);

  // =========================================================================
  // 1. Dispatch & Write-Back Matrix
  // =========================================================================

  [Fact]
  public void Dispatch_InstallIgnorePackage_RoutesAndWritesBack()
  {
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_INSTALL_IGNOREPKG
    };
    native.install_ignorepkg.install = 0;
    native.install_ignorepkg.pkg = null;

    var invoked = false;
    Callbacks.OnInstallIgnorePackage = (ref q) =>
    {
      invoked = true;
      q.Install = true;
    };

    QuestionCb(QuestionCtx, &native);

    Assert.True(invoked);
    Assert.Equal(1, native.install_ignorepkg.install);
  }

  [Fact]
  public void Dispatch_ReplacePackage_RoutesAndWritesBack()
  {
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_REPLACE_PKG
    };
    native.replace.replace = 0;
    native.replace.newpkg = null;
    native.replace.oldpkg = null;
    native.replace.newdb = null;

    var invoked = false;
    Callbacks.OnReplacePackage = (ref q) =>
    {
      invoked = true;
      q.Replace = true;
    };

    QuestionCb(QuestionCtx, &native);

    Assert.True(invoked);
    Assert.Equal(1, native.replace.replace);
  }

  [Fact]
  public void Dispatch_PackageConflict_RoutesAndWritesBack()
  {
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_CONFLICT_PKG
    };
    native.conflict.remove = 0;
    native.conflict.conflict = null;

    var invoked = false;
    Callbacks.OnPackageConflict = (ref q) =>
    {
      invoked = true;
      q.Remove = true;
    };

    QuestionCb(QuestionCtx, &native);

    Assert.True(invoked);
    Assert.Equal(1, native.conflict.remove);
  }

  [Fact]
  public void Dispatch_CorruptedPackage_RoutesAndWritesBack()
  {
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_CORRUPTED_PKG
    };
    native.corrupted.remove = 0;
    native.corrupted.filepath = null;
    native.corrupted.reason = _alpm_errno_t.ALPM_ERR_OK;

    var invoked = false;
    Callbacks.OnCorruptedPackage = (ref q) =>
    {
      invoked = true;
      q.Remove = true;
    };

    QuestionCb(QuestionCtx, &native);

    Assert.True(invoked);
    Assert.Equal(1, native.corrupted.remove);
  }

  [Fact]
  public void Dispatch_RemoveUnresolvablePackages_RoutesAndWritesBack()
  {
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_REMOVE_PKGS
    };
    native.remove_pkgs.skip = 0;
    native.remove_pkgs.packages = null;

    var invoked = false;
    Callbacks.OnRemoveUnresolvablePackages = (ref q) =>
    {
      invoked = true;
      q.Skip = true;
    };

    QuestionCb(QuestionCtx, &native);

    Assert.True(invoked);
    Assert.Equal(1, native.remove_pkgs.skip);
  }

  [Fact]
  public void Dispatch_SelectProvider_RoutesAndWritesBack()
  {
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_SELECT_PROVIDER
    };
    native.select_provider.use_index = 0;
    native.select_provider.providers = null;
    native.select_provider.depend = null;

    var invoked = false;
    Callbacks.OnSelectProvider = (ref q) =>
    {
      invoked = true;
      q.UseIndex = 2;
    };

    QuestionCb(QuestionCtx, &native);

    Assert.True(invoked);
    Assert.Equal(2, native.select_provider.use_index);
  }

  [Fact]
  public void Dispatch_ImportKey_RoutesAndWritesBack()
  {
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_IMPORT_KEY
    };
    native.import_key.import = 0;
    native.import_key.uid = null;
    native.import_key.fingerprint = null;

    var invoked = false;
    Callbacks.OnImportKey = (ref q) =>
    {
      invoked = true;
      q.Import = true;
    };

    QuestionCb(QuestionCtx, &native);

    Assert.True(invoked);
    Assert.Equal(1, native.import_key.import);
  }

  // =========================================================================
  // 2. Unset Handler Behavior (No-Op)
  // =========================================================================

  [Fact]
  public void Dispatch_WhenHandlerUnset_KeepsDefaultAnswer()
  {
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_INSTALL_IGNOREPKG
    };
    native.install_ignorepkg.install = 0;
    native.install_ignorepkg.pkg = null;

    Callbacks.OnInstallIgnorePackage = null;

    QuestionCb(QuestionCtx, &native);

    Assert.Equal(0, native.install_ignorepkg.install);
  }

  // =========================================================================
  // 3. Lifetime Domain Resolution
  // =========================================================================

  [Fact]
  public void Dispatch_ResolvesFallbackLifetime_WhenPackageHasNoDatabase()
  {
    using var loaded = Load("orson-dispatch-fallback-pkg", file: "usr/bin/probe");
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_INSTALL_IGNOREPKG
    };
    native.install_ignorepkg.install = 0;
    native.install_ignorepkg.pkg = loaded.BackingStruct;

    PackageView? observedPackage = null;
    Callbacks.OnInstallIgnorePackage = (ref q) => observedPackage = q.Package;

    QuestionCb(QuestionCtx, &native);

    Assert.NotNull(observedPackage);
    Assert.Equal("orson-dispatch-fallback-pkg", observedPackage.Value.Name);
  }

  [Fact]
  public void Dispatch_ResolvesTransactionLifetime_WhenTransactionIsActive()
  {
    var tx = Session.BeginTransaction();
    using var loaded = Load("orson-dispatch-tx-pkg", file: "usr/bin/probe");

    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_INSTALL_IGNOREPKG
    };
    native.install_ignorepkg.install = 0;
    native.install_ignorepkg.pkg = loaded.BackingStruct;

    PackageView? observedPackage = null;
    Callbacks.OnInstallIgnorePackage = (ref q) => observedPackage = q.Package;

    QuestionCb(QuestionCtx, &native);

    Assert.NotNull(observedPackage);
    Assert.Equal("orson-dispatch-tx-pkg", observedPackage.Value.Name);

    // Disposing transaction invalidates its lifetime domain; accessing the package view now throws
    tx.Dispose();

    Assert.Throws<AlpmLifetimeException>(() => observedPackage.Value.Name);
  }

  [Fact]
  public void Dispatch_OutsidePrepareAndSystemUpgrade_LeavesTransactionListsAlive()
  {
    using var tx = Session.BeginTransaction();
    tx.AddPackage(Load("orson-question-outside-prepare", file: "usr/bin/probe"));
    var added = tx.AddedPackages;
    Assert.Single(added.ToArray());

    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_INSTALL_IGNOREPKG
    };
    native.install_ignorepkg.install = 0;
    native.install_ignorepkg.pkg = null;

    var invoked = false;
    Callbacks.OnInstallIgnorePackage = (ref q) =>
    {
      invoked = true;
      q.Install = false;
    };

    QuestionCb(QuestionCtx, &native);

    Assert.True(invoked);
    var surviving = Assert.Single(added.ToArray());
    Assert.Equal("orson-question-outside-prepare", surviving.Name);
  }

  // =========================================================================
  // 4. Exception Shielding & Defensive Handling
  // =========================================================================

  [Fact]
  public void Dispatch_CatchesUserHandlerException_AndReportsToObserver()
  {
    Exception? observed = null;
    Callbacks.HandlerException = ex => observed = ex;

    Callbacks.OnInstallIgnorePackage = (ref _) =>
      throw new InvalidOperationException("handler failure");

    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_INSTALL_IGNOREPKG
    };
    native.install_ignorepkg.install = 0;
    native.install_ignorepkg.pkg = null;

    // Must not crash or propagate out of native thunk
    QuestionCb(QuestionCtx, &native);

    Assert.NotNull(observed);
    Assert.IsType<InvalidOperationException>(observed);
    Assert.Equal("handler failure", observed.Message);
  }

  [Fact]
  public void Dispatch_UnknownQuestionType_ReportsNotImplementedException()
  {
    Exception? observed = null;
    Callbacks.HandlerException = ex => observed = ex;

    var native = new _alpm_question_t
    {
      type_ = (_alpm_question_type_t)9999
    };

    // Must not crash or propagate out of native thunk
    QuestionCb(QuestionCtx, &native);

    Assert.NotNull(observed);
    Assert.IsType<NotImplementedException>(observed);
  }

  [Fact]
  public void Dispatch_PackageConflict_NestedCallback_IsolatesOuterFrame()
  {
    using var pkg1 = Load("orson-nested-conflict-1", file: "usr/bin/probe1");
    using var pkg2 = Load("orson-nested-conflict-2", file: "usr/bin/probe2");

    var nativeConflict = new _alpm_conflict_t
    {
      package1 = pkg1.BackingStruct,
      package2 = pkg2.BackingStruct,
      reason = null
    };
    var native = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_CONFLICT_PKG
    };
    native.conflict.conflict = &nativeConflict;
    native.conflict.remove = 0;

    PackageView? outer = null;
    PackageView? inner = null;
    var depth = 0;
    var address = (nint)(&native);

    Callbacks.OnPackageConflict = (ref q) =>
    {
      if (depth++ == 0)
      {
        outer = q.Package1;
        Assert.Equal("orson-nested-conflict-1", outer.Value.Name);

        QuestionCb(QuestionCtx, (_alpm_question_t*)address);

        Assert.Equal("orson-nested-conflict-1", outer.Value.Name);
      }
      else
      {
        inner = q.Package2;
        Assert.Equal("orson-nested-conflict-2", inner.Value.Name);
      }
    };

    QuestionCb(QuestionCtx, &native);

    Assert.NotNull(outer);
    Assert.NotNull(inner);
    var outerThrown = Assert.Throws<AlpmLifetimeException>(() => outer.Value.Name);
    Assert.Equal("the ALPM question callback", outerThrown.Target);
    var innerThrown = Assert.Throws<AlpmLifetimeException>(() => inner.Value.Name);
    Assert.Equal("a nested ALPM question callback", innerThrown.Target);
  }


  [Fact]
  public void Dispatch_RemoveUnresolvablePackages_ResolvesEachElementDomainAndPreservesOrder()
  {
    var local = _environment.Install("orson-question-local");
    var dbpath = Session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-question", "pkg-question", "grp-question");
    var db = Session.RegisterSyncDatabase("repo-question", SigLevel.None);
    var syncPackage = db.GetPackage("pkg-question");
    Assert.NotNull(syncPackage);
    using var loaded = Load("orson-question-loaded", file: "usr/bin/probe");

    _alpm_list_t* packages = null;
    packages = NativeMethods.alpm_list_add(packages, local.BackingStruct);
    packages = NativeMethods.alpm_list_add(packages, syncPackage.Value.BackingStruct);
    packages = NativeMethods.alpm_list_add(packages, null);
    packages = NativeMethods.alpm_list_add(packages, loaded.BackingStruct);

    try
    {
      var native = new _alpm_question_t
      {
        type_ = _alpm_question_type_t.ALPM_QUESTION_REMOVE_PKGS
      };
      native.remove_pkgs.packages = packages;

      IReadOnlyList<PackageView>? captured = null;
      Callbacks.OnRemoveUnresolvablePackages = (ref q) =>
      {
        captured = q.Packages;
        Assert.Equal(
          ["orson-question-local", "pkg-question", "orson-question-loaded"],
          q.Packages.Select(package => package.Name));
        q.Skip = true;
      };

      QuestionCb(QuestionCtx, &native);

      Assert.NotNull(captured);
      Assert.Equal(3, captured.Count);
      Assert.Equal("orson-question-local", captured[0].Name);
      Assert.Equal("pkg-question", captured[1].Name);
      Assert.Equal("orson-question-loaded", captured[2].Name);

      db.Unregister();

      Assert.Throws<AlpmLifetimeException>(() => captured[1].Name);
      Assert.Equal("orson-question-local", captured[0].Name);
      Assert.Equal("orson-question-loaded", captured[2].Name);
    }
    finally
    {
      Callbacks.OnRemoveUnresolvablePackages = null;
      NativeMethods.alpm_list_free(packages);
    }
  }

  [Fact]
  public void Dispatch_SelectProvider_ResolvesEachElementDomainAndPreservesOrder()
  {
    var local = _environment.Install("orson-provider-local");
    var dbpath = Session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-provider", "pkg-provider", "grp-provider");
    var db = Session.RegisterSyncDatabase("repo-provider", SigLevel.None);
    var syncPackage = db.GetPackage("pkg-provider");
    Assert.NotNull(syncPackage);
    using var loaded = Load("orson-provider-loaded", file: "usr/bin/probe");

    _alpm_list_t* providers = null;
    providers = NativeMethods.alpm_list_add(providers, local.BackingStruct);
    providers = NativeMethods.alpm_list_add(providers, syncPackage.Value.BackingStruct);
    providers = NativeMethods.alpm_list_add(providers, null);
    providers = NativeMethods.alpm_list_add(providers, loaded.BackingStruct);

    try
    {
      var native = new _alpm_question_t
      {
        type_ = _alpm_question_type_t.ALPM_QUESTION_SELECT_PROVIDER
      };
      native.select_provider.providers = providers;
      native.select_provider.depend = null;

      IReadOnlyList<PackageView>? captured = null;
      Callbacks.OnSelectProvider = (ref q) =>
      {
        captured = q.Providers;
        Assert.Equal(
          ["orson-provider-local", "pkg-provider", "orson-provider-loaded"],
          q.Providers.Select(package => package.Name));
        q.UseIndex = 1;
      };

      QuestionCb(QuestionCtx, &native);

      Assert.NotNull(captured);
      Assert.Equal(3, captured.Count);
      Assert.Equal(1, native.select_provider.use_index);

      db.Unregister();

      Assert.Throws<AlpmLifetimeException>(() => captured[1].Name);
      Assert.Equal("orson-provider-local", captured[0].Name);
      Assert.Equal("orson-provider-loaded", captured[2].Name);
    }
    finally
    {
      Callbacks.OnSelectProvider = null;
      NativeMethods.alpm_list_free(providers);
    }
  }

  [Fact]
  public void Dispatch_RemoveUnresolvablePackages_LocalElementRetiresWithTheLocalDatabase()
  {
    var local = _environment.Install("orson-question-local-owner");
    var dbpath = Session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-question-local-owner", "pkg-question-local-owner",
      "grp-question-local-owner");
    var db = Session.RegisterSyncDatabase("repo-question-local-owner", SigLevel.None);
    var syncPackage = db.GetPackage("pkg-question-local-owner");
    Assert.NotNull(syncPackage);
    using var loaded = Load("orson-question-loaded-owner", file: "usr/bin/probe");

    _alpm_list_t* packages = null;
    packages = NativeMethods.alpm_list_add(packages, local.BackingStruct);
    packages = NativeMethods.alpm_list_add(packages, syncPackage.Value.BackingStruct);
    packages = NativeMethods.alpm_list_add(packages, loaded.BackingStruct);

    try
    {
      var native = new _alpm_question_t
      {
        type_ = _alpm_question_type_t.ALPM_QUESTION_REMOVE_PKGS
      };
      native.remove_pkgs.packages = packages;

      IReadOnlyList<PackageView>? captured = null;
      Callbacks.OnRemoveUnresolvablePackages = (ref q) =>
      {
        captured = q.Packages;
        Assert.Equal(
          ["orson-question-local-owner", "pkg-question-local-owner", "orson-question-loaded-owner"],
          q.Packages.Select(package => package.Name));
        q.Skip = true;
      };

      QuestionCb(QuestionCtx, &native);

      Assert.NotNull(captured);

      // An unrelated commit replaces the local database token. A fallback domain would survive it.
      _environment.Install("orson-question-local-next");

      var localThrown = Assert.Throws<AlpmLifetimeException>(() => captured[0].Name);
      Assert.Equal("the local database", localThrown.Target);
      Assert.Equal("Transaction.Commit()", localThrown.InvalidatedBy);
      Assert.Equal("pkg-question-local-owner", captured[1].Name);
      Assert.Equal("orson-question-loaded-owner", captured[2].Name);
    }
    finally
    {
      Callbacks.OnRemoveUnresolvablePackages = null;
      NativeMethods.alpm_list_free(packages);
    }
  }

  [Fact]
  public void Dispatch_SelectProvider_FileLoadedElementRetiresWithTheTransaction()
  {
    var local = _environment.Install("orson-provider-local-owner");
    var dbpath = Session.Options.DatabasePath;
    PackageArchive.CreateSyncDatabase(dbpath, "repo-provider-owner", "pkg-provider-owner", "grp-provider-owner");
    var db = Session.RegisterSyncDatabase("repo-provider-owner", SigLevel.None);
    var syncPackage = db.GetPackage("pkg-provider-owner");
    Assert.NotNull(syncPackage);

    using var loaded = Load("orson-provider-loaded-owner", file: "usr/bin/probe");
    using var transaction = Session.BeginTransaction();
    var handedOver = transaction.AddPackage(loaded);

    _alpm_list_t* providers = null;
    providers = NativeMethods.alpm_list_add(providers, local.BackingStruct);
    providers = NativeMethods.alpm_list_add(providers, syncPackage.Value.BackingStruct);
    providers = NativeMethods.alpm_list_add(providers, handedOver.BackingStruct);

    try
    {
      var native = new _alpm_question_t
      {
        type_ = _alpm_question_type_t.ALPM_QUESTION_SELECT_PROVIDER
      };
      native.select_provider.providers = providers;
      native.select_provider.depend = null;

      IReadOnlyList<PackageView>? captured = null;
      Callbacks.OnSelectProvider = (ref q) =>
      {
        captured = q.Providers;
        Assert.Equal(
          ["orson-provider-local-owner", "pkg-provider-owner", "orson-provider-loaded-owner"],
          q.Providers.Select(package => package.Name));
        q.UseIndex = 1;
      };

      QuestionCb(QuestionCtx, &native);

      Assert.NotNull(captured);

      // Releasing the transaction frees the file-loaded package it owns. A fallback domain would survive it.
      transaction.Dispose();

      var loadedThrown = Assert.Throws<AlpmLifetimeException>(() => captured[2].Name);
      Assert.Equal("the transaction", loadedThrown.Target);
      Assert.Equal("Transaction.Dispose()", loadedThrown.InvalidatedBy);
      Assert.Equal("orson-provider-local-owner", captured[0].Name);
      Assert.Equal("pkg-provider-owner", captured[1].Name);
    }
    finally
    {
      Callbacks.OnSelectProvider = null;
      NativeMethods.alpm_list_free(providers);
    }
  }

  // =========================================================================
  // Helpers
  // =========================================================================

  private LoadedPackage Load(string name, string file)
    => Session.LoadPackage(
      PackageArchive.Create(PackageDirectory, new PackageSpec(name) { File = file }),
      full: true,
      SigLevel.UseDefault);
}
