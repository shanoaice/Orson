using Orson.Alpm.Bindings;

namespace Orson.Alpm;

/// <summary>
/// Tracks the registered sync databases on an <see cref="AlpmSession" /> using per-database lifetime domains keyed by
/// native pointer.
/// </summary>
/// <remarks>
/// Anchors <see cref="RootLifetime" /> (which owns <see cref="SafeAlpmHandle" />), never <see cref="AlpmSession" />, so
/// retaining a sync-database view keeps the native handle alive without rooting the session or callback context.
/// </remarks>
internal sealed unsafe class SyncDatabaseRegistry
{
  private readonly RootLifetime _root;
  private readonly Dictionary<nint, ChildLifetime> _domains = [];

  internal SyncDatabaseRegistry(RootLifetime root) => _root = root;

  /// <summary>
  /// Returns the shared <see cref="ChildLifetime" /> for <paramref name="dbPtr" />, creating and registering it on first
  /// sight so every wrapper and package view for the same native sync database invalidates together.
  /// </summary>
  internal ChildLifetime GetOrCreateDomain(_alpm_db_t* dbPtr, string? knownName = null)
  {
    var key = (nint)dbPtr;
    if (_domains.TryGetValue(key, out var domain)) return domain;

    var name = knownName
               ?? NativeString.FromNative((nint)NativeMethods.alpm_db_get_name(dbPtr))
               ?? "(unknown)";
    domain = _root.CreateChild($"the sync database {name}");
    _domains[key] = domain;
    return domain;
  }

  /// <summary>Wraps a native sync database pointer using its deduplicated domain and unregistration hook.</summary>
  internal SyncDatabase Wrap(_alpm_db_t* dbPtr, string? knownName = null)
  {
    var domain = GetOrCreateDomain(dbPtr, knownName);
    return new SyncDatabase(dbPtr, domain, () => Unregister(dbPtr, domain));
  }

  /// <summary>Retires every registered sync-database domain and clears the registry.</summary>
  internal void InvalidateAll(string reason)
  {
    foreach (var domain in _domains.Values)
    {
      domain.Invalidate(reason);
    }

    _domains.Clear();
  }

  internal void Unregister(_alpm_db_t* dbPtr, ChildLifetime domain)
  {
    domain.Invalidate("Database.Unregister()");
    _domains.Remove((nint)dbPtr);
  }
}
