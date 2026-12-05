using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;

namespace Orson.Alpm;

/// <summary>
/// A detached copy of the metadata a <see cref="PackageView" /> or <see cref="LoadedPackage" /> reads, made by
/// <see cref="PackageView.ToSnapshot" /> or <see cref="LoadedPackage.ToSnapshot" />.
/// </summary>
/// <remarks>
/// A <see cref="PackageView" /> is a view over memory libalpm owns, so it stops being safe to read as soon as the
/// database, transaction or handle behind it goes away - from that point on it throws <see cref="AlpmLifetimeException" />
/// instead of returning data. A snapshot copies every value out when it is constructed and keeps no native pointer at all:
/// it stays readable after the owning database is unregistered, after the handle is released, and while a transaction
/// commits.
/// <para>
/// Creating a snapshot eagerly reads all package metadata from disk or database caches. Both the file list and backup
/// entries are gated behind <c>includeFiles</c> because libalpm parses them from the on-disk <c>files</c> manifest.
/// </para>
/// </remarks>
public sealed class PackageSnapshot : IPackageMetadata
{
  /// <summary>
  /// Copies <paramref name="package" />; when <paramref name="includeFiles" /> is set, the file list and backup entries
  /// are copied too.
  /// </summary>
  internal unsafe PackageSnapshot(PackageView package, bool includeFiles)
  {
    Name = package.Name;
    Version = package.Version;
    Filename = package.Filename;
    Base = package.Base;
    Description = package.Description;
    Url = package.Url;
    BuildDate = package.BuildDate;
    InstallDate = package.InstallDate;
    Packager = package.Packager;
    Md5Sum = package.Md5Sum;
    Sha256Sum = package.Sha256Sum;
    Architecture = package.Architecture;
    Size = package.Size;
    InstalledSize = package.InstalledSize;
    Origin = package.Origin;
    Reason = package.Reason;
    Validation = package.Validation;

    var pkgPtr = package.BackingStruct;
    Licenses = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_licenses(pkgPtr), &AlpmStringList.BareStringFactory);
    Groups = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_groups(pkgPtr), &AlpmStringList.BareStringFactory);
    Depends = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_depends(pkgPtr), &Dependency.BareFactory);
    OptionalDepends = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_optdepends(pkgPtr), &Dependency.BareFactory);
    Conflicts = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_conflicts(pkgPtr), &Dependency.BareFactory);
    Provides = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_provides(pkgPtr), &Dependency.BareFactory);
    Replaces = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_replaces(pkgPtr), &Dependency.BareFactory);
    CheckDepends = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_checkdepends(pkgPtr), &Dependency.BareFactory);
    MakeDepends = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_makedepends(pkgPtr), &Dependency.BareFactory);

    DownloadSize = package.DownloadSize;
    HasScriptlet = package.HasScriptlet;
    Base64Signature = package.Base64Signature;

    if (includeFiles)
    {
      Files = package.Files.ToArray();
      BackupFiles = NativeListMarshal.MaterializeBorrowed(NativeMethods.alpm_pkg_get_backup(pkgPtr), &BackupEntry.BareFactory);
    }
    else
    {
      Files = null;
      BackupFiles = null;
    }

    GC.KeepAlive(package.LifetimeDomain);
  }

  /// <summary>Gets the package name.</summary>
  public string Name { get; }

  /// <summary>Gets the package version.</summary>
  public PackageVersion Version { get; }

  /// <summary>Gets the archive filename of the package, or <c>null</c> if not applicable.</summary>
  public string? Filename { get; }

  /// <summary>Gets the package base name, or <c>null</c> if none was specified.</summary>
  public string? Base { get; }

  /// <summary>Gets the description of the package, or <c>null</c> if none was provided.</summary>
  public string? Description { get; }

  /// <summary>Gets the home page URL of the package, or <c>null</c> if not specified.</summary>
  public string? Url { get; }

  /// <summary>Gets the date and time when the package was built.</summary>
  public DateTimeOffset BuildDate { get; }

  /// <summary>When the package was installed, or <c>null</c> when it is not installed.</summary>
  public DateTimeOffset? InstallDate { get; }

  /// <summary>Gets the name and contact information of the packager, or <c>null</c> if not specified.</summary>
  public string? Packager { get; }

  /// <summary>Gets the MD5 checksum of the package, or <c>null</c> if none is recorded.</summary>
  public string? Md5Sum { get; }

  /// <summary>Gets the SHA-256 checksum of the package, or <c>null</c> if none is recorded.</summary>
  public string? Sha256Sum { get; }

  /// <summary>Gets the target architecture of the package, or <c>null</c> if not specified.</summary>
  public string? Arch => Architecture;

  /// <summary>Gets the target architecture of the package, or <c>null</c> if not specified.</summary>
  public string? Architecture { get; }

  /// <summary>The package size in bytes, as libalpm reports it.</summary>
  public long Size { get; }

  /// <summary>The installed size in bytes, as libalpm reports it.</summary>
  public long InstalledSize { get; }

  /// <summary>Gets the source or origin of the package.</summary>
  public PackageOrigin Origin { get; }

  /// <summary>Why the package is installed; frozen at the moment of the copy.</summary>
  public PackageReason Reason { get; }

  /// <summary>Which validations libalpm had performed; frozen at the moment of the copy.</summary>
  public PackageValidation Validation { get; }

  /// <summary>Gets the list of software licenses covering the package.</summary>
  public IReadOnlyList<string> Licenses { get; }

  /// <summary>Gets the list of package groups this package belongs to.</summary>
  public IReadOnlyList<string> Groups { get; }

  /// <summary>Gets the list of mandatory package dependencies.</summary>
  public IReadOnlyList<Dependency> Depends { get; }

  /// <summary>Gets the list of optional package dependencies.</summary>
  public IReadOnlyList<Dependency> OptionalDepends { get; }

  /// <summary>Gets the list of packages that conflict with this package.</summary>
  public IReadOnlyList<Dependency> Conflicts { get; }

  /// <summary>Gets the list of virtual provisions supplied by this package.</summary>
  public IReadOnlyList<Dependency> Provides { get; }

  /// <summary>Gets the list of packages this package replaces.</summary>
  public IReadOnlyList<Dependency> Replaces { get; }

  /// <summary>The copied backup-file entries, or <c>null</c> when the snapshot was taken without files.</summary>
  public IReadOnlyList<BackupEntry>? BackupFiles { get; }

  /// <summary>Gets the list of dependencies required only to run the test suite when building.</summary>
  public IReadOnlyList<Dependency> CheckDepends { get; }

  /// <summary>Gets the list of dependencies required only to build the package from source.</summary>
  public IReadOnlyList<Dependency> MakeDepends { get; }

  /// <summary>Gets the estimated or calculated download size of the package in bytes.</summary>
  public long DownloadSize { get; }

  /// <summary>Gets a value indicating whether the package contains an install or upgrade scriptlet.</summary>
  public bool HasScriptlet { get; }

  /// <summary>Gets the base64-encoded PGP signature of the package, or <c>null</c> if none is present.</summary>
  public string? Base64Signature { get; }

  /// <summary>The copied file list, or <c>null</c> when the snapshot was taken without it.</summary>
  public IReadOnlyList<PackageFile>? Files { get; }

  // IPackageMetadata explicit adaptations
  IReadOnlyCollection<string> IPackageMetadata.Licenses => Licenses;
  IReadOnlyCollection<string> IPackageMetadata.Groups => Groups;
  IReadOnlyCollection<Dependency> IPackageMetadata.Depends => Depends;
  IReadOnlyCollection<Dependency> IPackageMetadata.OptionalDepends => OptionalDepends;
  IReadOnlyCollection<Dependency> IPackageMetadata.CheckDepends => CheckDepends;
  IReadOnlyCollection<Dependency> IPackageMetadata.MakeDepends => MakeDepends;
  IReadOnlyCollection<Dependency> IPackageMetadata.Conflicts => Conflicts;
  IReadOnlyCollection<Dependency> IPackageMetadata.Provides => Provides;
  IReadOnlyCollection<Dependency> IPackageMetadata.Replaces => Replaces;
  IReadOnlyCollection<PackageFile>? IPackageMetadata.Files => Files;
  IReadOnlyCollection<BackupEntry>? IPackageMetadata.BackupFiles => BackupFiles;
}
