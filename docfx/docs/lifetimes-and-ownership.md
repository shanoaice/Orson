# Lifetimes and Ownership

`Orson.Alpm` exposes `libalpm` data without copying it into managed memory on every read. Follow a few simple rules to keep borrowed views valid and release native resources on time.

## Owners, Borrowed Views, and Snapshots

Every type in `Orson.Alpm` falls into one of three roles:

| Role | Types | What it means for your code |
|---|---|---|
| **Owner** | `AlpmSession`, `LocalDatabase`, `SyncDatabase`, `Transaction`, `LoadedPackage` | Represents an active `libalpm` resource. Disposing or releasing an owner retires views borrowed from it. |
| **Borrowed view** | `PackageView`, `GroupView`, `FileList`, `AlpmList<T>`, `AlpmStringList` | Reads native memory directly without copying. Does not own memory and does not implement `IDisposable`. |
| **Snapshot** | `PackageSnapshot` | Plain managed copy created by `PackageView.ToSnapshot()` or `LoadedPackage.ToSnapshot()`. Valid forever, across scopes and threads. |

Use borrowed views when scanning or filtering packages inside an active session. Call `ToSnapshot()` when you need to keep package data after an owner changes or ends.

```csharp
PackageSnapshot linux;

using (var session = AlpmSession.Acquire("/", "/var/lib/pacman"))
{
    var localDb = session.GetLocalDatabase();
    var pkg = localDb.GetPackage("linux")!.Value;

    // Copies metadata into managed memory before the session closes.
    linux = pkg.ToSnapshot(includeFiles: false);
}

Console.WriteLine($"{linux.Name} {linux.Version}");
```

## When Views Stop Being Valid

A borrowed view becomes invalid as soon as the resource behind it is released or rebuilt. Note that a lot of these rules come from libalpm behavior. Do check the documents while you upgrade to make sure libalpm didn't change its behavior.

| Operation | What becomes invalid | What stays valid |
|---|---|---|
| `AlpmSession.Dispose()` | Everything created from the session | Existing `PackageSnapshot` instances |
| `SyncDatabase.Update()` or `AlpmSession.UpdateDatabases(...)` | Package and group views from the updated sync database(s) | The `SyncDatabase` object itself and its server lists |
| `SyncDatabase.Unregister()` | That `SyncDatabase` and all views from it | Other databases and their views |
| `AlpmSession.UnregisterAllSyncDatabases()` | All `SyncDatabase` objects and their views | `LocalDatabase` and its views |
| `Transaction.Prepare()` | Views from `Transaction.RemovedPackages` | `Transaction.AddedPackages` and database views |
| `Transaction.Commit()` | `LocalDatabase` views and `Transaction` views (`AddedPackages`, `RemovedPackages`) | `SyncDatabase` objects and their views |
| `Transaction.Dispose()` | The `Transaction` and its views | `LocalDatabase` and `SyncDatabase` views |
| `LoadedPackage.Dispose()` | That `LoadedPackage` and any `PackageView` taken from it | Other packages and databases |
| `Transaction.AddPackage(LoadedPackage)` | The `LoadedPackage` wrapper and any `PackageView` previously taken from it | The new `PackageView` returned by `AddPackage` (tied to the `Transaction`) |

> [!NOTE]
> `SyncDatabase.Update()` and `AlpmSession.UpdateDatabases(...)` invalidate existing views for those databases **before** starting the download. Those views stay invalid even if the update fails.

## What Happens When You Access an Invalid View

`Orson.Alpm` checks validity before reading native memory. It never silently reads freed memory.

- Accessing an invalidated view (`PackageView`, `GroupView`, `FileList`, `AlpmList<T>`, `AlpmStringList`) or a released `Database` throws `AlpmLifetimeException` (a subclass of `InvalidOperationException`).
- Calling members on an already-disposed `AlpmSession`, `Transaction`, or `LoadedPackage` throws `ObjectDisposedException`.

If you keep a `PackageView` across an update, unregister, or commit, fetch a fresh view afterward or capture a `PackageSnapshot` beforehand.

## Views Inside Callbacks

Event and question handlers in `AlpmCallbacks` often receive `PackageView` arguments:

- A view backed by a live database or transaction stays valid for that owner's normal lifetime.
- An unowned package view (such as a transient payload created only for an event) is valid **only while your callback is running**.
- Views from `Transaction.RemovedPackages` also expire when the callback returns.

If you need to store package details outside the callback, call `ToSnapshot()` inside the handler before returning.

## Disposing `LoadedPackage`

`LoadedPackage` opens and holds a package archive in native memory. Dispose it explicitly when you are done:

1. **Preferred**: Wrap it in a `using` statement or `using` declaration.
2. **Handover**: Pass it to `Transaction.AddPackage(LoadedPackage)`. The transaction takes over release, and `LoadedPackage.Dispose()` becomes a no-op.

If you drop a `LoadedPackage` without disposing it or handing it to a transaction, its native memory remains allocated until `AlpmSession.Dispose()` runs.

## Process and Thread Rules

- **One session per process**: Only one `AlpmSession` may be active at a time. Dispose the active session before calling `AlpmSession.Acquire(...)` again.
- **Single-threaded**: An `AlpmSession`, its databases, its transactions, and its borrowed views belong to one thread. Do not share them across threads or access them concurrently.
- **Crossing threads**: Call `ToSnapshot()` on the session thread, then pass the `PackageSnapshot` to background tasks or UI threads.

## Further Reading

- For contributor notes on how `Orson.Alpm` enforces these rules internally, see [Lifetime and GC Safety](design-docs/lifetime-and-gc-safety.md).
