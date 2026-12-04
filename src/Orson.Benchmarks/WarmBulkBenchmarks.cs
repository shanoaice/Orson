using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Orson.Alpm;

namespace Orson.Benchmarks;

/// <summary>
/// Warm-cache bulk workloads (pacman -Q / -Qs / -Ss / -Qu equivalents). The GlobalSetup forces every native lazy load
/// (INFRQ_DESC, INFRQ_FILES) up front, so the measured runs isolate the managed cost of "lazy view vs eager snapshot"
/// without any disk I/O. The native lazy-load parse cost is measured separately in <see cref="ColdLoadBenchmarks" />.
/// </summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
[ProcessCount(1)]
[WarmupCount(3)]
[IterationCount(10)]
public class WarmBulkBenchmarks
{
  private const string LocalQuery = "system";
  private const string SyncQuery = "python";

  private AlpmSession _alpm = null!;
  private AlpmList<PackageView> _localPkgs = null!;
  private AlpmList<PackageView> _syncPkgs = null!;
  private IReadOnlyList<SyncDatabase> _syncDbs = null!;

  [GlobalSetup]
  public void Setup()
  {
    _alpm = BenchEnvironment.Open();
    var localDb = _alpm.GetLocalDatabase();
    _localPkgs = localDb.LoadPackageCache();
    _syncPkgs = BenchEnvironment.RegisterSyncDatabase(_alpm).LoadPackageCache();
    _syncDbs = _alpm.GetSyncDatabases();

    // Touch everything once so every native lazy load has already happened.
    foreach (var pkg in _localPkgs)
    {
      _ = pkg.ToSnapshot();
      _ = pkg.Files.Count;
    }
    foreach (var pkg in _syncPkgs)
    {
      _ = pkg.Name;
      _ = pkg.Description;
    }
  }

  [GlobalCleanup]
  public void Cleanup() => _alpm.Dispose();

  [Benchmark(Baseline = true)]
  [BenchmarkCategory("Bulk")]
  public int Bulk_Lazy_NameVersion()
  {
    int count = 0;
    foreach (var pkg in _localPkgs)
    {
      var name = pkg.Name;
      var ver = pkg.Version.ToString();
      if (name.Length > 0 && ver.Length > 0) count++;
    }
    return count;
  }

  [Benchmark]
  [BenchmarkCategory("Bulk")]
  public int Bulk_Utf8_NameVersion()
  {
    int count = 0;
    foreach (var pkg in _localPkgs)
    {
      if (!pkg.NameUtf8.IsEmpty && !pkg.VersionUtf8.IsEmpty) count++;
    }
    return count;
  }

  [Benchmark]
  [BenchmarkCategory("Bulk")]
  public int Bulk_Eager_MetadataSnapshot()
  {
    var snapshots = new List<PackageSnapshot>();
    foreach (var pkg in _localPkgs) snapshots.Add(pkg.ToSnapshot());
    return snapshots.Count;
  }

  [Benchmark]
  [BenchmarkCategory("Bulk")]
  public int Bulk_Eager_FullSnapshot_InclFiles()
  {
    var snapshots = new List<PackageSnapshot>();
    foreach (var pkg in _localPkgs) snapshots.Add(pkg.ToSnapshot(includeFiles: true));
    return snapshots.Count;
  }

  [Benchmark]
  [BenchmarkCategory("UpgradeCheck")]
  public int Bulk_UpgradeCheck_GetNewVersion()
  {
    int updates = 0;
    foreach (var pkg in _localPkgs)
    {
      if (pkg.GetNewVersion(_syncDbs) is not null) updates++;
    }
    return updates;
  }

  [Benchmark(Baseline = true)]
  [BenchmarkCategory("Search-Local")]
  public int Search_Local_Lazy_NameDesc()
  {
    int matches = 0;
    foreach (var pkg in _localPkgs)
    {
      if (pkg.Name.Contains(LocalQuery, StringComparison.OrdinalIgnoreCase) ||
          (pkg.Description != null && pkg.Description.Contains(LocalQuery, StringComparison.OrdinalIgnoreCase)))
      {
        matches++;
      }
    }
    return matches;
  }

  [Benchmark]
  [BenchmarkCategory("Search-Local")]
  public int Search_Local_Utf8_NameDesc()
  {
    int matches = 0;
    var query = "system"u8;
    foreach (var pkg in _localPkgs)
    {
      if (ContainsAsciiIgnoreCase(pkg.NameUtf8, query) ||
          ContainsAsciiIgnoreCase(pkg.DescriptionUtf8, query))
      {
        matches++;
      }
    }
    return matches;
  }

  [Benchmark]
  [BenchmarkCategory("Search-Local")]
  public int Search_Local_Eager_SnapshotFirst()
  {
    var snapshots = new List<PackageSnapshot>();
    foreach (var pkg in _localPkgs) snapshots.Add(pkg.ToSnapshot());
    int matches = 0;
    foreach (var s in snapshots)
    {
      if (s.Name.Contains(LocalQuery, StringComparison.OrdinalIgnoreCase) ||
          (s.Description != null && s.Description.Contains(LocalQuery, StringComparison.OrdinalIgnoreCase)))
      {
        matches++;
      }
    }
    return matches;
  }

  [Benchmark(Baseline = true)]
  [BenchmarkCategory("Search-Sync")]
  public int Search_Sync_Lazy_NameDesc()
  {
    int matches = 0;
    foreach (var pkg in _syncPkgs)
    {
      if (pkg.Name.Contains(SyncQuery, StringComparison.OrdinalIgnoreCase) ||
          (pkg.Description != null && pkg.Description.Contains(SyncQuery, StringComparison.OrdinalIgnoreCase)))
      {
        matches++;
      }
    }
    return matches;
  }

  [Benchmark]
  [BenchmarkCategory("Search-Sync")]
  public int Search_Sync_Utf8_NameDesc()
  {
    int matches = 0;
    var query = "python"u8;
    foreach (var pkg in _syncPkgs)
    {
      if (ContainsAsciiIgnoreCase(pkg.NameUtf8, query) ||
          ContainsAsciiIgnoreCase(pkg.DescriptionUtf8, query))
      {
        matches++;
      }
    }
    return matches;
  }

  [Benchmark]
  [BenchmarkCategory("Search-Sync")]
  public int Search_Sync_Eager_SnapshotFirst()
  {
    var snapshots = new List<PackageSnapshot>();
    foreach (var pkg in _syncPkgs) snapshots.Add(pkg.ToSnapshot());
    int matches = 0;
    foreach (var s in snapshots)
    {
      if (s.Name.Contains(SyncQuery, StringComparison.OrdinalIgnoreCase) ||
          (s.Description != null && s.Description.Contains(SyncQuery, StringComparison.OrdinalIgnoreCase)))
      {
        matches++;
      }
    }
    return matches;
  }

  private static bool ContainsAsciiIgnoreCase(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
  {
    if (needle.IsEmpty) return true;
    if (haystack.Length < needle.Length) return false;

    var firstLower = (byte)(needle[0] | 0x20);
    var firstUpper = (byte)(needle[0] & ~0x20);
    var offset = 0;
    var limit = haystack.Length - needle.Length;
    while (offset <= limit)
    {
      var idx = haystack[offset..(limit + 1)].IndexOfAny(firstLower, firstUpper);
      if (idx < 0) return false;
      offset += idx;
      if (Ascii.EqualsIgnoreCase(haystack.Slice(offset, needle.Length), needle)) return true;
      offset++;
    }
    return false;
  }
}
