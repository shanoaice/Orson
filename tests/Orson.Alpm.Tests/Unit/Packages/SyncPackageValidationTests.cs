using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Orson.Alpm.Bindings;
using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.Packages;

/// <summary>
/// Covers the operations libalpm only accepts on a sync-database package: checksum verification against the cached
/// archive, install-reason rejection, and signature extraction from the repository metadata.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed class SyncPackageValidationTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  private AlpmSession Session => _environment.AlpmSession;

  private string CacheDirectory => Path.Combine(_environment.Root, "var", "cache", "pacman", "pkg");

  private SyncDatabase Register(string repo, string package, string? md5Sum = null, string? pgpSig = null)
  {
    PackageArchive.CreateSyncDatabase(Session.Options.DatabasePath, repo, package, "grp-" + repo,
      md5Sum: md5Sum, pgpSig: pgpSig);
    return Session.RegisterSyncDatabase(repo, SigLevel.None);
  }

  [Fact]
  [SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms",
    Justification = "The libalpm checksum contract under test operates on MD5.")]
  public void CheckMd5Sum_SyncPackage_MatchesAndMismatchesWithoutThrowing()
  {
    const string package = "pkg-md5";
    var payload = Encoding.UTF8.GetBytes("cached md5 payload");
    var fileName = $"{package}-{PackageArchive.Version}-x86_64.pkg.tar";
    File.WriteAllBytes(Path.Combine(CacheDirectory, fileName), payload);
    Session.Options.CacheDirectories.Add(CacheDirectory);

    var digest = Convert.ToHexString(MD5.HashData(payload)).ToLowerInvariant();
    var matchingDb = Register("repo-md5-match", package, md5Sum: digest);
    var matching = matchingDb.GetPackage(package);
    Assert.NotNull(matching);
    Assert.True(matching.Value.CheckMd5Sum());

    var mismatchingDb = Register("repo-md5-mismatch", package, md5Sum: new string('0', 32));
    var mismatching = mismatchingDb.GetPackage(package);
    Assert.NotNull(mismatching);
    Assert.False(mismatching.Value.CheckMd5Sum());
  }

  [Fact]
  public void SetReason_SyncPackage_ReportsWrongArguments_AndDoesNotMutate()
  {
    var db = Register("repo-reason", "pkg-reason");
    var package = db.GetPackage("pkg-reason");
    Assert.NotNull(package);
    var view = package.Value;
    var before = view.Reason;

    var thrown = Assert.Throws<AlpmException>(() => view.SetReason(PackageReason.Dependency));

    Assert.Equal((int)_alpm_errno_t.ALPM_ERR_WRONG_ARGS, thrown.Errno);
    Assert.Equal(before, view.Reason);
  }

  [Fact]
  public void GetSignature_SignedSyncPackage_ReturnsTheDecodedBytes()
  {
    var signature = new byte[] { 1, 2, 3, 4 };
    var encoded = Convert.ToBase64String(signature);
    var db = Register("repo-signed", "pkg-signed", pgpSig: encoded);
    var package = db.GetPackage("pkg-signed");
    Assert.NotNull(package);

    var result = package.Value.GetSignature();

    Assert.NotNull(result);
    Assert.Equal(signature, result.Value.ToArray());
    Assert.Equal(encoded, package.Value.Base64Signature);
  }

  [Fact]
  public void GetSignature_UnsignedSyncPackage_ReturnsNull()
  {
    var db = Register("repo-unsigned", "pkg-unsigned");
    var package = db.GetPackage("pkg-unsigned");
    Assert.NotNull(package);

    Assert.Null(package.Value.GetSignature());
  }

  [Fact]
  public void GetSignature_CachedArchiveWithoutDetachedSignature_ReturnsNull()
  {
    const string package = "pkg-unsigned-cached";
    var fileName = $"{package}-{PackageArchive.Version}-x86_64.pkg.tar";
    File.WriteAllText(Path.Combine(CacheDirectory, fileName), "cached archive");
    Session.Options.CacheDirectories.Add(CacheDirectory);

    var db = Register("repo-unsigned-cached", package);
    var loaded = db.GetPackage(package);
    Assert.NotNull(loaded);

    Assert.Null(loaded.Value.GetSignature());
  }

  [Fact]
  public void GetSignature_InvalidEmbeddedSignature_StillThrows()
  {
    var db = Register("repo-invalid-sig", "pkg-invalid-sig", pgpSig: "!!!");
    var package = db.GetPackage("pkg-invalid-sig");
    Assert.NotNull(package);

    var thrown = Assert.Throws<AlpmSignatureException>(() => package.Value.GetSignature());

    Assert.Equal((int)_alpm_errno_t.ALPM_ERR_SIG_INVALID, thrown.Errno);
  }
}
