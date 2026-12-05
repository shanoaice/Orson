using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;

namespace Orson.Alpm;

/// <summary>A registered sync package database repository.</summary>
/// <remarks>
/// A borrowed handle representing a remote synchronization database repository. In addition to common database
/// queries, it supports remote server administration, synchronization updates, and unregistering from the session.
/// </remarks>
public sealed unsafe partial class SyncDatabase : Database
{
  private readonly SyncDatabaseRegistry? _registry;

  internal SyncDatabase(_alpm_db_t* backingStruct, ChildLifetime lifetime, SyncDatabaseRegistry? registry = null)
    : base(backingStruct, lifetime)
  {
    _registry = registry;
  }

  /// <summary>
  /// Sync-database package and group caches are freed independently by <see cref="Update" />, leaving the database
  /// handle and its server and cache-server snapshots usable.
  /// </summary>
  internal override ChildLifetime CacheLifetime
    => Lifetime.Facet(LifetimeFacet.PackageCache, Lifetime.Target);

  internal override void InvalidateViews(string reason)
    => Lifetime.InvalidateFacet(LifetimeFacet.PackageCache, reason);

  /// <summary>The tree name of this sync repository.</summary>
  public string TreeName => Name;

  /// <summary>The signature verification level configured for this database.</summary>
  public SigLevel SigLevel
  {
    get
    {
      var sig = (SigLevel)NativeMethods.alpm_db_get_siglevel(ValidatedPtr);
      GC.KeepAlive(this);
      return sig;
    }
  }

  /// <summary>The servers configured for this database; empty when none are set.</summary>
  public IReadOnlyList<string> Servers
  {
    get
    {
      var servers = NativeMethods.alpm_db_get_servers(ValidatedPtr);
      var result = NativeListMarshal.MaterializeBorrowed(servers, &AlpmStringList.BareStringFactory);
      GC.KeepAlive(this);
      return result;
    }
  }

  /// <summary>The cache servers configured for this database; empty when none are set.</summary>
  public IReadOnlyList<string> CacheServers
  {
    get
    {
      var servers = NativeMethods.alpm_db_get_cache_servers(ValidatedPtr);
      var result = NativeListMarshal.MaterializeBorrowed(servers, &AlpmStringList.BareStringFactory);
      GC.KeepAlive(this);
      return result;
    }
  }

  /// <summary>Adds a download server to this database.</summary>
  public void AddServer(string url)
  {
    ArgumentNullException.ThrowIfNull(url);
    var dbPtr = ValidatedPtr;
    var handlePtr = RawHandle;
    Span<byte> scratch = stackalloc byte[256];
    using var urlBuf = new Utf8Buffer(url, scratch);

    var err = NativeMethods.alpm_db_add_server(dbPtr, urlBuf.Ptr);
    if (err != 0)
    {
      var rawErrno = (int)NativeMethods.alpm_errno(handlePtr);
      GC.KeepAlive(this);
      throw AlpmFailure.Of(rawErrno, "add server").ToException();
    }

    GC.KeepAlive(this);
  }

  /// <summary>Removes a download server from this database.</summary>
  /// <returns><c>true</c> if the server was removed; <c>false</c> if it was not found.</returns>
  public bool RemoveServer(string url)
  {
    ArgumentNullException.ThrowIfNull(url);
    var dbPtr = ValidatedPtr;
    var handlePtr = RawHandle;
    Span<byte> scratch = stackalloc byte[256];
    using var urlBuf = new Utf8Buffer(url, scratch);

    var ret = NativeMethods.alpm_db_remove_server(dbPtr, urlBuf.Ptr);
    if (ret < 0)
    {
      var rawErrno = (int)NativeMethods.alpm_errno(handlePtr);
      GC.KeepAlive(this);
      throw AlpmFailure.Of(rawErrno, "remove server").ToException();
    }

    GC.KeepAlive(this);
    return ret == 0;
  }

  /// <summary>Sets the complete list of download servers for this database.</summary>
  public void SetServers(IReadOnlyCollection<string> servers)
  {
    ArgumentNullException.ThrowIfNull(servers);
    var dbPtr = ValidatedPtr;
    var handlePtr = RawHandle;
    using var builder = new TransientAlpmStringListAllocator();
    var nativeList = builder.ConstructNative(servers);
    var err = NativeMethods.alpm_db_set_servers(dbPtr, nativeList);
    if (err != 0)
    {
      var rawErrno = (int)NativeMethods.alpm_errno(handlePtr);
      GC.KeepAlive(this);
      throw AlpmFailure.Of(rawErrno, "set servers").ToException();
    }

    GC.KeepAlive(this);
  }

  /// <summary>Adds a download cache server to this database.</summary>
  public void AddCacheServer(string url)
  {
    ArgumentNullException.ThrowIfNull(url);
    var dbPtr = ValidatedPtr;
    var handlePtr = RawHandle;
    Span<byte> scratch = stackalloc byte[256];
    using var urlBuf = new Utf8Buffer(url, scratch);

    var err = NativeMethods.alpm_db_add_cache_server(dbPtr, urlBuf.Ptr);
    if (err != 0)
    {
      var rawErrno = (int)NativeMethods.alpm_errno(handlePtr);
      GC.KeepAlive(this);
      throw AlpmFailure.Of(rawErrno, "add cache server").ToException();
    }

    GC.KeepAlive(this);
  }

  /// <summary>Removes a download cache server from this database.</summary>
  /// <returns><c>true</c> if the cache server was removed; <c>false</c> if it was not found.</returns>
  public bool RemoveCacheServer(string url)
  {
    ArgumentNullException.ThrowIfNull(url);
    var dbPtr = ValidatedPtr;
    var handlePtr = RawHandle;
    Span<byte> scratch = stackalloc byte[256];
    using var urlBuf = new Utf8Buffer(url, scratch);

    var ret = NativeMethods.alpm_db_remove_cache_server(dbPtr, urlBuf.Ptr);
    if (ret < 0)
    {
      var rawErrno = (int)NativeMethods.alpm_errno(handlePtr);
      GC.KeepAlive(this);
      throw AlpmFailure.Of(rawErrno, "remove cache server").ToException();
    }

    GC.KeepAlive(this);
    return ret == 0;
  }

  /// <summary>Sets the complete list of download cache servers for this database.</summary>
  public void SetCacheServers(IReadOnlyCollection<string> servers)
  {
    ArgumentNullException.ThrowIfNull(servers);
    var dbPtr = ValidatedPtr;
    var handlePtr = RawHandle;
    using var builder = new TransientAlpmStringListAllocator();
    var nativeList = builder.ConstructNative(servers);
    var err = NativeMethods.alpm_db_set_cache_servers(dbPtr, nativeList);
    if (err != 0)
    {
      var rawErrno = (int)NativeMethods.alpm_errno(handlePtr);
      GC.KeepAlive(this);
      throw AlpmFailure.Of(rawErrno, "set cache servers").ToException();
    }

    GC.KeepAlive(this);
  }

  /// <summary>Updates this database from its configured download servers.</summary>
  /// <param name="force">
  /// If <c>true</c>, forces the download even if the local copy is current, as in <c>pacman -Syy</c>
  /// </param>
  /// <returns>
  /// <c>true</c> if at least one file was downloaded, including a forced download of content that did not change;
  /// <c>false</c> if every file was already current.
  /// </returns>
  /// <remarks>
  /// Existing views of this database are invalidated before the download starts, so they are invalid even when the
  /// call fails. A forced update only downloads the files again; it does not promise that their contents changed.
  /// </remarks>
  public bool Update(bool force = false)
  {
    if (!TryUpdate(force, out var updated, out var failure))
    {
      throw failure.ToException();
    }

    return updated;
  }

  /// <summary>Unregisters this database from its handle, releasing it.</summary>
  /// <remarks>
  /// On success every wrapper and view for this database starts throwing <see cref="AlpmLifetimeException" />. A
  /// failed unregister leaves the database usable.
  /// </remarks>
  public void Unregister()
  {
    var dbPtr = ValidatedPtr;
    var handlePtr = NativeMethods.alpm_db_get_handle(dbPtr);
    var err = NativeMethods.alpm_db_unregister(dbPtr);
    if (err != 0)
    {
      var rawErrno = (int)NativeMethods.alpm_errno(handlePtr);
      GC.KeepAlive(this);
      throw AlpmFailure.Of(rawErrno, "unregister database").ToException();
    }

    Lifetime.Invalidate("Database.Unregister()");
    _registry?.Unregister(dbPtr, Lifetime);
  }
}
