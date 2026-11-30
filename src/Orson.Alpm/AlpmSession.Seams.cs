using System.Diagnostics.CodeAnalysis;
using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;

namespace Orson.Alpm;

public sealed partial class AlpmSession
{
  /// <summary>The failure-returning seam for <see cref="Acquire" />.</summary>
  /// <param name="root">The root directory of the installation (e.g. <c>"/"</c>).</param>
  /// <param name="dbpath">The path to the pacman database directory (e.g. <c>"/var/lib/pacman"</c>).</param>
  /// <param name="session">The newly acquired session, or <c>null</c> when initialization failed.</param>
  /// <param name="failure">The failure, or <c>null</c> when initialization succeeded.</param>
  /// <returns><c>true</c> if initialization succeeded; otherwise <c>false</c>.</returns>
  /// <exception cref="InvalidOperationException">Thrown if an active session lease already exists in the process.</exception>
  internal static bool TryAcquire(string root, string dbpath,
    [NotNullWhen(true)] out AlpmSession? session,
    [NotNullWhen(false)] out AlpmFailure? failure)
  {
    ArgumentNullException.ThrowIfNull(root);
    ArgumentNullException.ThrowIfNull(dbpath);

    if (Volatile.Read(ref s_activeEpoch) != 0)
    {
      throw new InvalidOperationException(
        "An active AlpmSession already exists in this process. Only one session may be active at a time.");
    }

    var epoch = Interlocked.Increment(ref s_nextEpoch);
    if (Interlocked.CompareExchange(ref s_activeEpoch, epoch, 0) != 0)
    {
      throw new InvalidOperationException(
        "An active AlpmSession already exists in this process. Only one session may be active at a time.");
    }

    SafeAlpmHandle? handle = null;
    var ownsEpoch = true;
    try
    {
      if (!TryInitializeHandle(root, dbpath, epoch, out handle, out failure))
      {
        session = null;
        return false;
      }

      // SafeAlpmHandle owns the epoch token from construction onward and releases it in ReleaseHandle.
      ownsEpoch = false;

      session = new AlpmSession(handle);
      handle = null;
      return true;
    }
    finally
    {
      handle?.Dispose();
      if (ownsEpoch)
      {
        ReleaseProcessLease(epoch);
      }
    }
  }

  /// <summary>The failure-returning seam for <see cref="LoadPackage" />.</summary>
  internal unsafe bool TryLoadPackage(string filename, bool full, SigLevel level,
    [NotNullWhen(true)] out LoadedPackage? package,
    [NotNullWhen(false)] out AlpmFailure? failure)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(filename);

    // Paths are long, hence the 256-byte scratch; alpm_pkg_load only reads the string.
    Span<byte> scratch = stackalloc byte[256];
    using var filenameBuf = new Utf8Buffer(filename, scratch);
    // Pass the address of a stack local where libalpm will write the package handle.
    _alpm_pkg_t* rawPkg = null;
    // The SafeHandle marshaller refcounts the handle for the whole call, so the failure path
    // below cannot leak a refcount and no keep-alive is needed here.
    var err = NativeMethods.alpm_pkg_load(Handle, filenameBuf.Ptr, full ? 1 : 0, (int)level, &rawPkg);
    if (err != 0)
    {
      package = null;
      failure = AlpmFailure.Of(Handle, "load package");
      return false;
    }

    _loadedPackages.Register(rawPkg);

    var pkgLifetime = RootLifetime.CreateChild("a loaded package");
    package = new LoadedPackage(_loadedPackages, rawPkg, pkgLifetime);
    failure = null;
    return true;
  }

  /// <summary>The failure-returning seam for <see cref="BeginTransaction" />.</summary>
  internal bool TryBeginTransaction(TransactionFlags flags,
    [NotNullWhen(true)] out Transaction? transaction,
    [NotNullWhen(false)] out AlpmFailure? failure)
  {
    ThrowIfDisposed();

    if (CurrentTransaction is { } active)
    {
      throw new InvalidOperationException(
        $"A transaction is already active on this session (flags: {active.Flags}). " +
        "Dispose the active transaction before starting another.");
    }

    if (!Transaction.TryCreate(this, flags, out transaction, out failure))
    {
      return false;
    }

    CurrentTransaction = transaction;
    return true;
  }

  /// <summary>The failure-returning seam for <see cref="RegisterSyncDatabase" />.</summary>
  internal unsafe bool TryRegisterSyncDatabase(string treename, SigLevel level,
    [NotNullWhen(true)] out SyncDatabase? database,
    [NotNullWhen(false)] out AlpmFailure? failure)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(treename);

    Span<byte> scratch = stackalloc byte[64];
    using var treeNameBuf = new Utf8Buffer(treename, scratch);
    var dbPtr = NativeMethods.alpm_register_syncdb(Handle, treeNameBuf.Ptr, (int)level);
    if (dbPtr is null)
    {
      database = null;
      failure = AlpmFailure.Of(Handle, "register sync database");
      return false;
    }

    database = SyncDatabases.Wrap(dbPtr, treename);
    failure = null;
    return true;
  }

  /// <summary>The failure-returning seam for <see cref="UpdateDatabases" />.</summary>
  internal unsafe bool TryUpdateDatabases(
    IReadOnlyCollection<SyncDatabase> databases,
    bool force,
    out bool updated,
    [NotNullWhen(false)] out AlpmFailure? failure)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(databases);

    if (databases.Count == 0)
    {
      throw new ArgumentException("At least one database must be supplied.", nameof(databases));
    }

    foreach (var db in databases)
    {
      db.InvalidateViews("Database.Update");
    }

    using var builder = new TransientAlpmListAllocator();
    var nativeList = builder.ConstructNative(databases);
    var ret = NativeMethods.alpm_db_update(Handle, nativeList, force ? 1 : 0);
    if (ret < 0)
    {
      updated = false;
      failure = AlpmFailure.Of(Handle, "update databases");
      return false;
    }

    updated = ret == 0;
    failure = null;
    return true;
  }


  /// <summary>The failure-returning seam for <see cref="FetchPackageUrls" />.</summary>
  internal unsafe bool TryFetchPackageUrls(IReadOnlyCollection<string> urls,
    [NotNullWhen(true)] out IReadOnlyList<string>? fetchedUrls,
    [NotNullWhen(false)] out AlpmFailure? failure)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(urls);

    using var builder = new TransientAlpmStringListAllocator();
    var nativeUrls = builder.ConstructNative(urls);
    _alpm_list_t* fetchedList = null;
    var err = NativeMethods.alpm_fetch_pkgurl(Handle, nativeUrls, &fetchedList);
    if (err != 0)
    {
      // alpm_fetch_pkgurl's failure paths free *fetched with FREELIST and leave it NULL
      // (dload.c), so this branch normally sees null. The guard covers only a native path that
      // returns an error while still populating the out parameter.
      if (fetchedList != null)
      {
        NativeListMarshal.Free(fetchedList, &UnmanagedDestructors.CFreeExtern);
      }

      fetchedUrls = null;
      failure = AlpmFailure.Of(Handle, "fetch package URLs");
      return false;
    }

    fetchedUrls = AlpmStringList.TakeOwned(fetchedList, &UnmanagedDestructors.CFreeExtern);
    failure = null;
    return true;
  }

}
