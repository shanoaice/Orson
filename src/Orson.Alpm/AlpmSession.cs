using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;

namespace Orson.Alpm;

/// <summary>Compile-time feature flags supported by libalpm.</summary>
[Flags]
public enum Capability : uint
{
  /// <summary>No optional capabilities supported (0).</summary>
  None = 0,

  /// <summary>Localization support (<c>ALPM_CAPABILITY_NLS</c>).</summary>
  Nls = 1 << 0,

  /// <summary>Ability to download packages and databases (<c>ALPM_CAPABILITY_DOWNLOADER</c>).</summary>
  Downloader = 1 << 1,

  /// <summary>Package and database signature checking (<c>ALPM_CAPABILITY_SIGNATURES</c>).</summary>
  Signatures = 1 << 2,
}

// ReSharper disable once ClassNeverInstantiated.Global
/// <summary>
/// A live session with libalpm: the root object that owns the native handle and is the entry point for databases
/// and transactions.
/// </summary>
/// <remarks>
/// libalpm is not thread-safe, so a session, the databases and transactions that hang off it, and every view they
/// issue belong to one thread at a time. The rest of the library assumes this contract, and if you violated it, bad things
/// WILL happen. Concurrent work belongs on other threads that hand results back to the session's thread, and anything that
/// must cross a thread boundary should be copied out with <see cref="PackageView.ToSnapshot" /> first.
/// </remarks>
public sealed partial class AlpmSession : IDisposable
{
  private static long s_nextEpoch;
  private static long s_activeEpoch;

  // opaque handle to libalpm wrapped in a SafeHandle
  private readonly SafeAlpmHandle _handle;

  private readonly LoadedPackageRegistry _loadedPackages = new();

  private ChildLifetime? _localDatabaseLifetime;

  private int _disposeStarted;
  private int _disposedFlag;

  private AlpmSession(SafeAlpmHandle handle)
  {
    _handle = handle;
    RootLifetime = RootLifetime.Create(_handle, "the ALPM handle");
    _handle.OwnDomain(RootLifetime);
    SyncDatabases = new SyncDatabaseRegistry(RootLifetime);
    Options = new AlpmOptions(_handle, RootLifetime);
    Callbacks = new AlpmCallbacks(this, _handle, RootLifetime);
  }

  /// <summary>
  /// Acquires an exclusive process lease and initializes a new <see cref="AlpmSession" /> instance.
  /// </summary>
  /// <param name="root">The root directory of the installation (e.g. <c>"/"</c>).</param>
  /// <param name="dbpath">The path to the pacman database directory (e.g. <c>"/var/lib/pacman"</c>).</param>
  /// <returns>An initialized <see cref="AlpmSession" /> instance.</returns>
  /// <exception cref="InvalidOperationException">Thrown if an active session lease already exists in the process.</exception>
  /// <exception cref="AlpmException">Thrown if libalpm fails to initialize.</exception>
  public static AlpmSession Acquire(string root, string dbpath)
  {
    return !TryAcquire(root, dbpath, out var session, out var failure) ? throw failure.ToException("Failed to initialize libalpm.") : session;
  }

  internal static void ReleaseProcessLease(long epoch)
  {
    if (epoch != 0)
    {
      Interlocked.CompareExchange(ref s_activeEpoch, 0, epoch);
    }
  }

  private static unsafe bool TryInitializeHandle(string root, string dbpath, long leaseEpoch,
    [NotNullWhen(true)] out SafeAlpmHandle? handle,
    [NotNullWhen(false)] out AlpmFailure? failure)
  {
    using (AlpmExecutionLock.Hold())
    {
      ArgumentNullException.ThrowIfNull(root);
      ArgumentNullException.ThrowIfNull(dbpath);

      var initializeErrno = _alpm_errno_t.ALPM_ERR_OK;

      Span<byte> rootScratch = stackalloc byte[256];
      Span<byte> dbpathScratch = stackalloc byte[256];
      using var rootBuf = new Utf8Buffer(root, rootScratch);
      using var dbpathBuf = new Utf8Buffer(dbpath, dbpathScratch);
      var rawHandle = NativeMethods.alpm_initialize(rootBuf.Ptr, dbpathBuf.Ptr, &initializeErrno);

      if (rawHandle == null)
      {
        var rawErrno = (int)initializeErrno;
        handle = null;
        failure = AlpmFailure.Of(rawErrno, "initialize libalpm");
        return false;
      }

      handle = new SafeAlpmHandle(rawHandle, leaseEpoch);
      failure = null;
      return true;
    }
  }

  /// <summary>Gets the version of libalpm.</summary>
  public static unsafe string Version => NativeString.FromNative((nint)NativeMethods.alpm_version())!;

  /// <summary>Gets the compile-time capabilities of libalpm.</summary>
  public static Capability Capabilities => (Capability)(uint)NativeMethods.alpm_capabilities();

  private void ThrowIfDisposed()
  {
    ObjectDisposedException.ThrowIf(Disposed, this);
  }

  /// <summary>Exposes properties to set libalpm options.</summary>
  public AlpmOptions Options
  {
    get
    {
      ThrowIfDisposed();
      return field;
    }
  }

  /// <summary>Exposes properties to configure libalpm callbacks on demand.</summary>
  public AlpmCallbacks Callbacks
  {
    get
    {
      ThrowIfDisposed();
      return field;
    }
  }

  /// <summary>The transaction currently initialized on this handle, or <c>null</c> when there is none.</summary>
  /// <remarks>
  /// libalpm allows one transaction per handle at a time. The property is cleared when the transaction is disposed.
  /// <para>
  /// <see cref="Dispose()" /> releases this transaction before releasing the handle: an initialized transaction holds
  /// the database lock, and <c>alpm_release</c> refuses to run while one exists (<c>ALPM_ERR_TRANS_NOT_NULL</c>, freeing
  /// nothing), which would leak the handle and <c>db.lck</c>.
  /// </para>
  /// </remarks>
  public Transaction? CurrentTransaction
  {
    get
    {
      ThrowIfDisposed();
      return field;
    }
    internal set;
  }

  /// <summary>
  /// Whether the handle is fully released. Published with a volatile write at the end of teardown and read with
  /// <c>Volatile.Read</c>, so a concurrent caller never sees a half-disposed handle as usable.
  /// </summary>
  internal bool Disposed => Volatile.Read(ref _disposedFlag) != 0;

  /// <summary>
  /// The root of this handle's lifetime token tree. Transactions, the local-database token and the sync-database
  /// handle registry all hang off it, and a successful <see cref="Dispose()" /> retires every wrapper and view issued from
  /// this handle in one step.
  /// </summary>
  internal RootLifetime RootLifetime { get; }

  /// <summary>The lifetime domain for the local database.</summary>
  internal ChildLifetime LocalDatabaseLifetime => _localDatabaseLifetime ??= RootLifetime.CreateChild("the local database");

  /// <summary>The registry owning the sync database domains.</summary>
  internal SyncDatabaseRegistry SyncDatabases { get; }

  /// <summary>Resolves the owning child lifetime domain for an unmanaged package pointer.</summary>
  internal unsafe ChildLifetime ResolvePackageLifetime(Bindings._alpm_pkg_t* package, string? fallbackTarget = null)
  {
    if (package == null)
    {
      return CurrentTransaction?.Lifetime
             ?? RootLifetime.CreateChild(fallbackTarget ?? "a package");
    }

    var packageDatabase = Bindings.NativeMethods.alpm_pkg_get_db(package);
    if (packageDatabase == null)
    {
      return CurrentTransaction?.Lifetime
             ?? RootLifetime.CreateChild(fallbackTarget ?? "a file-loaded package");
    }

    var localDb = Bindings.NativeMethods.alpm_get_localdb(_handle);
    GC.KeepAlive(this);
    if (packageDatabase == localDb)
    {
      return LocalDatabaseLifetime;
    }

    var dbDomain = SyncDatabases.GetOrCreateDomain(packageDatabase);
    return dbDomain.Facet(LifetimeFacet.PackageCache, dbDomain.Target);
  }

  /// <summary>The safe handle that owns this instance's libalpm context.</summary>
  /// <remarks>
  /// Handing this to the <c>[LibraryImport]</c> overloads in <see cref="NativeMethods" /> routes the call through
  /// the runtime's SafeHandle marshaller, which takes a refcount on the handle for the whole duration of the native call and
  /// releases it afterward. That is what keeps <c>alpm_release</c> from running underneath an in-flight call, so it
  /// replaces both the per-call-site <c>GC.KeepAlive</c> sprinkling and the former public raw-handle escape hatch: nothing
  /// outside this assembly can reach a bare <c>_alpm_handle_t*</c> anymore.
  /// </remarks>
  internal SafeAlpmHandle Handle
  {
    get
    {
      ThrowIfDisposed();
      return _handle;
    }
  }

  /// <summary>The handle's current errno, as reported by libalpm.</summary>
  /// <remarks>
  /// The value is libalpm's own numbering; consult <c>alpm.h</c>. It carries no stability promise of its own -
  /// match on the exception hierarchy, and use this only to distinguish or report a case the hierarchy collapsed.
  /// </remarks>
  public int Errno
  {
    get
    {
      ThrowIfDisposed();
      // No keep-alive: the SafeHandle marshaller refcounts the handle across the call, so
      // alpm_release cannot run underneath it even when this Alpm is already unreachable.
      return (int)NativeMethods.alpm_errno(Handle);
    }
  }

  /// <summary>Gets the textual description of the last error reported by libalpm on this handle.</summary>
  /// <returns>A string describing the current error.</returns>
  /// <remarks>
  /// Libalpm returns "unexpected error" for a healthy handle because errno 0 is out of the mapping range. To ask
  /// whether there is an error at all, read <see cref="Errno" /> or call <see cref="GetCurrentError" />, which answers
  /// <c>null</c> when there is none.
  /// </remarks>
  public unsafe string? GetCurrentErrorString()
  {
    ThrowIfDisposed();
    var str = NativeString.FromNative((nint)NativeMethods.alpm_strerror((_alpm_errno_t)Errno));
    GC.KeepAlive(this);
    return str;
  }

  /// <summary>
  /// Gets the current error reported by libalpm on this handle as an <see cref="Exception" />, or <c>null</c> if
  /// there is no error.
  /// </summary>
  /// <returns>An exception representing the current error, or <c>null</c> if <see cref="Errno" /> is OK.</returns>
  public Exception? GetCurrentError()
  {
    ThrowIfDisposed();
    return ErrnoMapper.GetException(Errno);
  }

  /// <summary>Loads a package archive from disk.</summary>
  /// <param name="filename">The path to the package archive file.</param>
  /// <param name="full">Whether to load all package metadata eagerly into memory.</param>
  /// <param name="level">The signature verification requirements for loading the package.</param>
  /// <returns>A <see cref="LoadedPackage" /> representing the package file.</returns>
  /// <exception cref="AlpmException">Thrown if libalpm fails to load or parse the package archive.</exception>
  public LoadedPackage LoadPackage(string filename, bool full, SigLevel level)
  {
    if (!TryLoadPackage(filename, full, level, out var package, out var failure))
    {
      throw failure.ToException();
    }

    return package;
  }

  /// <summary>
  /// Returns the transaction this handle has initialized, beginning one with <paramref name="flags" /> when there
  /// is none.
  /// </summary>
  /// <param name="flags">
  /// The transaction's flags. The default, <c>0</c>, is libalpm's fully-checked mode - see
  /// <see cref="TransactionFlags" /> for what each deviation from it means.
  /// </param>
  /// <returns>The new transaction.</returns>
  /// <remarks>
  /// libalpm initializes at most one transaction per handle. This method does not join an active transaction; it
  /// throws instead, and the caller must dispose the active transaction before starting another.
  /// </remarks>
  /// <exception cref="InvalidOperationException">
  /// A transaction is already active on this session. Dispose the active transaction before starting another.
  /// </exception>
  public Transaction BeginTransaction(TransactionFlags flags = default)
  {
    if (!TryBeginTransaction(flags, out var transaction, out var failure))
    {
      throw failure.ToException();
    }

    return transaction;
  }

  /// <summary>The local database of this handle.</summary>
  /// <remarks>
  /// Repeated calls return wrappers that are retired together. A successful transaction commit retires the ones
  /// issued before it - committing frees libalpm's in-memory package caches - and the next call returns a fresh wrapper for
  /// the re-opened database.
  /// </remarks>
  public unsafe LocalDatabase GetLocalDatabase()
  {
    ThrowIfDisposed();
    var databasePtr = NativeMethods.alpm_get_localdb(Handle);
    if (databasePtr is null)
    {
      throw new InvalidOperationException("The local database is not available on this handle.");
    }

    _localDatabaseLifetime ??= RootLifetime.CreateChild("the local database");
    return new LocalDatabase(databasePtr, _localDatabaseLifetime);
  }

  /// <summary>Gets the list of registered sync package databases.</summary>
  /// <returns>A read-only snapshot list of registered <see cref="SyncDatabase" /> wrappers.</returns>
  public unsafe IReadOnlyList<SyncDatabase> GetSyncDatabases()
  {
    ThrowIfDisposed();
    var syncDatabases = NativeMethods.alpm_get_syncdbs(Handle);
    var result = NativeListMarshal.MaterializeBorrowed(syncDatabases, &WrapSyncDatabase, SyncDatabases);
    GC.KeepAlive(this);
    return result;
  }

  private static unsafe SyncDatabase WrapSyncDatabase(void* data, SyncDatabaseRegistry registry)
    => registry.Wrap((Bindings._alpm_db_t*)data);

  /// <summary>Registers a new sync package database on this handle.</summary>
  /// <param name="treename">The name of the database repository (e.g. "core", "extra").</param>
  /// <param name="level">The signature verification requirements for this database.</param>
  /// <returns>The newly registered <see cref="SyncDatabase" />.</returns>
  /// <remarks>
  /// The registration appends a node to the handle's sync-database list. It never frees an existing node, so a list
  /// view taken before this call stays safe to walk - but it cannot see the new database either, so take a fresh
  /// <see cref="GetSyncDatabases" /> afterwards.
  /// </remarks>
  public SyncDatabase RegisterSyncDatabase(string treename, SigLevel level)
  {
    if (!TryRegisterSyncDatabase(treename, level, out var database, out var failure))
    {
      throw failure.ToException();
    }

    return database;
  }

  /// <summary>Unregisters every sync database from this handle.</summary>
  public void UnregisterAllSyncDatabases()
  {
    ThrowIfDisposed();
    if (CurrentTransaction is not null)
    {
      throw new InvalidOperationException("Cannot unregister databases while a transaction is active.");
    }

    var err = NativeMethods.alpm_unregister_all_syncdbs(Handle);
    if (err != 0)
    {
      throw AlpmFailure.Of(Handle, "unregister all sync databases").ToException();
    }

    SyncDatabases.InvalidateAll("AlpmSession.UnregisterAllSyncDatabases()");
  }

  /// <summary>Updates the specified synchronization databases from their configured download servers.</summary>
  /// <param name="databases">The databases to update.</param>
  /// <param name="force">If <c>true</c>, forces the download even if local copies are current.</param>
  /// <returns>
  /// <c>true</c> if at least one file was downloaded, including a forced download of content that did not change;
  /// <c>false</c> if every file was already current.
  /// </returns>
  /// <exception cref="ArgumentException"><paramref name="databases" /> is empty.</exception>
  /// <remarks>
  /// Every database in <paramref name="databases" /> is invalidated before the download starts, so its existing
  /// views are invalid even when the call fails. A forced update downloads the files again; it does not promise that their
  /// contents changed.
  /// </remarks>
  public bool UpdateDatabases(IReadOnlyCollection<SyncDatabase> databases, bool force = false)
  {
    ThrowIfDisposed();
    if (!TryUpdateDatabases(databases, force, out var updated, out var failure))
    {
      throw failure.ToException();
    }

    return updated;
  }

  /// <summary>Releases the database lock held by this session.</summary>
  /// <remarks>
  /// Closes the lock file descriptor and deletes <see cref="AlpmOptions.Lockfile" /> when this session holds the lock
  /// (during an active transaction or <see cref="UpdateDatabases" />).
  /// <para>
  /// When this session does not hold the lock, this method is a no-op; it never deletes a lock file created by another
  /// process. If a stale lock file remains after a crash and no other instance is running, delete
  /// <see cref="AlpmOptions.Lockfile" /> directly with <see cref="System.IO.File" />.
  /// </para>
  /// </remarks>
  /// <exception cref="ObjectDisposedException">The session has been disposed.</exception>
  /// <exception cref="InvalidOperationException">Unlinking the held lock file failed.</exception>
  public void Unlock()
  {
    ThrowIfDisposed();
    var err = NativeMethods.alpm_unlock(Handle);
    if (err != 0)
    {
      throw new InvalidOperationException("The session does not hold the database lock.");
    }
  }

  /// <summary>Writes an audit record to the log file.</summary>
  /// <remarks>
  /// <paramref name="message" /> is written literally and does not accept C-style <c>printf</c> format specifiers.
  /// A trailing newline is appended if absent.
  /// </remarks>
  public unsafe void LogAction(string prefix, string message)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(prefix);
    ArgumentNullException.ThrowIfNull(message);

    var messageWithNewline = message.EndsWith('\n') ? message : message + "\n";
    var safeMessage = messageWithNewline.Replace("%", "%%", StringComparison.Ordinal);
    Span<byte> prefixScratch = stackalloc byte[64];
    Span<byte> messageScratch = stackalloc byte[256];
    using var prefixBuf = new Utf8Buffer(prefix, prefixScratch);
    using var messageBuf = new Utf8Buffer(safeMessage, messageScratch);

    var err = NativeMethods.alpm_logaction(Handle, prefixBuf.Ptr, messageBuf.Ptr);
    if (err != 0)
    {
      throw AlpmFailure.Of(Handle, "log action").ToException();
    }
  }

  /// <summary>Fetches packages from the specified URLs.</summary>
  public IReadOnlyList<string> FetchPackageUrls(IReadOnlyCollection<string> urls)
  {
    ThrowIfDisposed();
    return !TryFetchPackageUrls(urls, out var fetchedUrls, out var failure) ? throw failure.ToException() : fetchedUrls;
  }

  /// <summary>Checks a list of packages for missing dependencies.</summary>
  public unsafe IReadOnlyList<MissingDependency> CheckDependencies(
    IReadOnlyCollection<PackageView> packages,
    IReadOnlyCollection<PackageView>? remove = null,
    IReadOnlyCollection<PackageView>? upgrade = null,
    bool reverseDependencies = false)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(packages);

    using var builder = new TransientAlpmListAllocator();
    var pkgList = builder.ConstructNative(packages);
    var remList = remove == null ? null : builder.ConstructNative(remove);
    var upgList = upgrade == null ? null : builder.ConstructNative(upgrade);

    var result = NativeMethods.alpm_checkdeps(Handle, pkgList, remList, upgList, reverseDependencies ? 1 : 0);
    return NativeListMarshal.MaterializeAndFree(result, &MissingDependency.Factory, &UnmanagedDestructors.DepMissingFreeExtern);
  }

  /// <summary>Checks a list of packages for conflicts.</summary>
  public unsafe IReadOnlyList<Conflict> CheckConflicts(IReadOnlyCollection<PackageView> packages)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(packages);

    using var builder = new TransientAlpmListAllocator();
    var pkgList = builder.ConstructNative(packages);
    var result = NativeMethods.alpm_checkconflicts(Handle, pkgList);
    return NativeListMarshal.MaterializeAndFree(result, &Conflict.Factory, &UnmanagedDestructors.ConflictFreeExtern);
  }

  /// <summary>Resolves a dependency string to the package that provides it, searching the given databases in order.</summary>
  /// <param name="databases">The databases to search, in the order they should be consulted.</param>
  /// <param name="dependency">The dependency query string (e.g. <c>"glibc&gt;=2.30"</c>).</param>
  /// <returns>A <see cref="PackageView" /> for the providing package, or <c>null</c> if no database provides it.</returns>
  /// <remarks>
  /// <para>
  /// The returned view is new. It is anchored to the lifetime domain of the database that provided the package,
  /// resolved among the wrappers the caller handed in; reading it after that database is retired - by
  /// <see cref="SyncDatabase.Update" />, unregistration, or a commit - throws <see cref="AlpmLifetimeException" /> instead of
  /// reading freed memory.
  /// </para>
  /// <para>
  /// To match a dependency against packages you already hold, use <see cref="PackageView.FindSatisfier" /> instead: it
  /// needs no handle, touches no database, and hands back one of the views you passed in.
  /// </para>
  /// </remarks>
  public unsafe PackageView? ResolveDependency(IReadOnlyCollection<Database> databases, string dependency)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(databases);
    ArgumentNullException.ThrowIfNull(dependency);

    Span<byte> depBytes = stackalloc byte[64];
    using var depBuf = new Utf8Buffer(dependency, depBytes);
    using var builder = new TransientAlpmListAllocator();
    var nativeList = builder.ConstructNative(databases);
    var pkgPtr = NativeMethods.alpm_find_dbs_satisfier(Handle, nativeList, depBuf.Ptr);
    if (pkgPtr == null)
    {
      return null;
    }

    var dbPtr = NativeMethods.alpm_pkg_get_db(pkgPtr);
    // Resolved among the wrappers the caller handed in, not through the handle registry: the local
    // database is never registered there (see AlpmSession.GetLocalDatabase), and a registry lookup would
    // therefore mint a second domain for it. See Database.ResolveLifetime for what rides on this.
    var dbLifetime = Database.ResolveLifetime(databases, dbPtr);
    return new PackageView(pkgPtr, dbLifetime);
  }

  /// <summary>Finds installation-candidate packages belonging to <paramref name="groupName" /> across <paramref name="databases" />.</summary>
  /// <param name="databases">The databases to search, in the order they should be consulted.</param>
  /// <param name="groupName">The name of the package group.</param>
  /// <returns>A read-only list of borrowed <see cref="PackageView" /> instances anchored to their owning databases.</returns>
  /// <remarks>
  /// Wraps <c>alpm_find_group_pkgs</c>, which filters group members for transaction installation:
  /// <list type="bullet">
  /// <item><description>Deduplicates by package name, keeping only the first matching database entry.</description></item>
  /// <item><description>When <see cref="CurrentTransaction" /> has <see cref="TransactionFlags.Needed" />, logs a warning and omits members already installed at the same version.</description></item>
  /// <item><description>For members matching <see cref="AlpmOptions.IgnorePackages" /> or <see cref="AlpmOptions.IgnoreGroups" />, invokes <see cref="AlpmCallbacks.OnInstallIgnorePackage" /> (defaulting to skip unless the handler sets <c>Install = true</c>).</description></item>
  /// </list>
  /// <para>
  /// For unfiltered read-only group inspection, call <see cref="Database.GetGroup" /> or <see cref="Database.LoadGroupCache" />.
  /// </para>
  /// <para>
  /// Each returned view stays anchored to the database that owns it. Unregistering or updating one database
  /// invalidates its own members without invalidating members from sibling databases.
  /// </para>
  /// </remarks>
  public unsafe IReadOnlyList<PackageView> FindGroupPackages(IReadOnlyCollection<Database> databases, string groupName)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(databases);
    ArgumentNullException.ThrowIfNull(groupName);

    Span<byte> scratch = stackalloc byte[64];
    using var nameBuf = new Utf8Buffer(groupName, scratch);
    using var dbsBuilder = new TransientAlpmListAllocator();
    var dbsList = dbsBuilder.ConstructNative(databases);
    var result = NativeMethods.alpm_find_group_pkgs(dbsList, nameBuf.Ptr);
    var list = NativeListMarshal.MaterializeAndFree(result, &GroupPackageFromDatabases, databases);
    GC.KeepAlive(this);
    GC.KeepAlive(databases);
    return list;
  }

  private static unsafe Bindings._alpm_db_t* GetOwningDatabase(Bindings._alpm_pkg_t* pkg)
  {
    var db = Bindings.NativeMethods.alpm_pkg_get_db(pkg);
    return db != null
      ? db
      : throw new InvalidOperationException("Group member package has no owning database.");
  }

  private static unsafe PackageView GroupPackageFromDatabases(void* ptr, IReadOnlyCollection<Database> databases)
  {
    var pkg = (Bindings._alpm_pkg_t*)ptr;
    return new PackageView(pkg, Database.ResolveLifetime(databases, GetOwningDatabase(pkg)));
  }

  /// <summary>
  /// Retires the current local-database token and forgets it, so the next <see cref="GetLocalDatabase" /> issues a
  /// fresh one.
  /// </summary>
  /// <remarks>
  /// Called after a successful <c>alpm_trans_commit</c>: committing rewrites the local database and frees the
  /// in-memory package caches every borrowed view points into. The native database itself stays registered - which is why
  /// the token is replaced rather than the database unregistered - but every view issued before the commit is stale. Callers
  /// that must keep package data across a commit take a <c>ToSnapshot()</c> first.
  /// </remarks>
  internal void InvalidateLocalDatabase(string reason)
  {
    _localDatabaseLifetime?.Invalidate(reason);
    _localDatabaseLifetime = null;
  }

  /// <summary>Releases all unmanaged resources used by the <see cref="AlpmSession" /> and invalidates associated handles.</summary>
  /// <remarks>
  /// Disposes any active transaction before releasing the native handle. Invalidates the root lifetime token to
  /// invalidate all derived child views and package objects. Frees all undisposed file-loaded packages tracked by this
  /// session.
  /// </remarks>
  public void Dispose()
  {
    using (AlpmExecutionLock.Hold())
    {
      if (Interlocked.CompareExchange(ref _disposeStarted, 1, 0) != 0) return;

      CurrentTransaction?.Dispose();

      // Retire the whole tree in one step before anything is freed: the sweep below releases the
      // file-loaded packages and alpm_release below that frees the rest. Bumping the root retires
      // every child stamp - including the ones for packages we are about to alpm_pkg_free - so no
      // wrapper can pass its check while its memory is on the way out.
      RootLifetime.Invalidate("AlpmSession.Dispose()");
      _localDatabaseLifetime = null;
      SyncDatabases.InvalidateAll("AlpmSession.Dispose()");

      // Free any undisposed file-loaded packages from this session
      _loadedPackages.Dispose();

      // Release the native library handle. SafeAlpmHandle.ReleaseHandle calls alpm_release and
      // releases the handle's lease epoch afterwards.
      _handle.Dispose();

      // Only after alpm_release has succeeded and native code will no longer call back,
      // dispose the callback context GCHandle.
      if (_handle.ReleaseSucceeded)
      {
        Callbacks.Dispose();
      }

      Volatile.Write(ref _disposedFlag, 1);
    }
  }
}
