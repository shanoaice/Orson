# Orson.Alpm Documentation

High-performance, memory-safe .NET bindings for Arch Linux's `libalpm` C library.

## Installation

Add a package reference to `Orson.Alpm`:

```xml
<ItemGroup>
  <PackageReference Include="Orson.Alpm" Version="0.3.0" />
</ItemGroup>
```

Make sure you have libalpm installed on your machine. If you are on Arch Linux or any distro that uses pacman as a package manager, you already do.
If you want to read the MTree info of local packages, you will also need libarchive. libarchive is a dependency of pacman on Arch Linux. On other pacman-powered distros, check the dependency list.

## Initializing an ALPM Session

The primary entry point is the `AlpmSession` class:

```csharp
using Orson.Alpm;

// Initialize an ALPM handle with the system root and default database path
using var alpm = AlpmSession.Acquire(root: "/", dbpath: "/var/lib/pacman");
```

`AlpmSession` implements `IDisposable` and enforces one active session per process. Always dispose the instance when finished, or wrap it in a `using` declaration.

## Querying the Local Database

The local database contains installed packages on the system:

```csharp
var localDb = alpm.GetLocalDatabase();

// 1. Find a specific package
if (localDb.GetPackage("glibc") is { } glibc)
{
    Console.WriteLine($"Installed: {glibc.Name} {glibc.Version} (Size: {glibc.InstalledSize} bytes)");
}

// 2. High-performance iteration over all installed packages
foreach (var pkg in localDb.LoadPackageCache())
{
    Console.WriteLine($"{pkg.Name,-30} {pkg.Version}");
}
```

## Understanding Lifetime and Snapshots

Packages returned by `LoadPackageCache()` or `GetPackage()` are **borrowed views** (`PackageView`). They wrap raw unmanaged pointers and remain valid only while the owning session and database cache stay valid (operations like `SyncDatabase.Update()` and `Transaction.Commit()` also retire affected views).

If you need to keep package metadata across scopes, updates, or background threads:

```csharp
PackageSnapshot snapshot;

using (var alpm = AlpmSession.Acquire("/", "/var/lib/pacman"))
{
    var localDb = alpm.GetLocalDatabase();
    var pkg = localDb.GetPackage("linux")!.Value;

    // Detaches unmanaged pointers into pure managed memory
    snapshot = pkg.ToSnapshot(includeFiles: false);
} // alpm is disposed here

// Safe: PackageSnapshot survives handle disposal
Console.WriteLine($"Retained Linux version: {snapshot.Version}");
```

For the complete rules on view invalidation, `LoadedPackage` disposal, and threading, see [Lifetimes and Ownership](./docs/lifetimes-and-ownership.md).
