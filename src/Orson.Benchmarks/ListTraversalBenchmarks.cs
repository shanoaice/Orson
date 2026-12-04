using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Orson.Alpm;

namespace Orson.Benchmarks;

/// <summary>
/// Dependency-list and file-list traversal costs on the largest local packages. AlpmList&lt;T&gt; is a forward-only
/// <see cref="IEnumerable{T}" /> view (its O(N^2) indexer was removed in commit 06b14e6), so one pass over a list can
/// be streamed through the enumerator, materialized with <c>ToArray</c>, or preceded by a fresh property read that
/// allocates a new view wrapper.
/// </summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
[ProcessCount(1)]
[WarmupCount(3)]
[IterationCount(12)]
public class ListTraversalBenchmarks
{
  private AlpmSession _alpm = null!;
  private PackageView _pkg;
  private AlpmList<Dependency> _depends = null!;
  private FileList _files = null!;

  [GlobalSetup]
  public void Setup()
  {
    _alpm = BenchEnvironment.Open();
    int bestDepends = -1;
    int bestFiles = -1;
    PackageView? bestDependsPkg = null;
    PackageView? bestFilesPkg = null;
    foreach (var pkg in _alpm.GetLocalDatabase().LoadPackageCache())
    {
      int c = 0;
      foreach (var _ in pkg.Depends) c++;
      if (c > bestDepends)
      {
        bestDepends = c;
        bestDependsPkg = pkg;
      }

      var fileCount = pkg.Files.Count;
      if (fileCount > bestFiles)
      {
        bestFiles = fileCount;
        bestFilesPkg = pkg;
      }
    }
    _pkg = bestDependsPkg!.Value;
    _depends = _pkg.Depends;
    _files = bestFilesPkg!.Value.Files;
  }

  [GlobalCleanup]
  public void Cleanup() => _alpm.Dispose();

  /// <summary>Streams a cached view through the enumerator.</summary>
  [Benchmark(Baseline = true)]
  [BenchmarkCategory("Depends")]
  public int Depends_Enumerate_CachedView()
  {
    int total = 0;
    foreach (var d in _depends)
    {
      total += d.Name?.Length ?? 0;
    }
    return total;
  }

  /// <summary>Reads the list property before streaming it: a new view wrapper per read.</summary>
  [Benchmark]
  [BenchmarkCategory("Depends")]
  public int Depends_Enumerate_PropertyRead()
  {
    int total = 0;
    foreach (var d in _pkg.Depends)
    {
      total += d.Name?.Length ?? 0;
    }
    return total;
  }

  /// <summary>Materializes the view with ToArray, then loops over the managed copy.</summary>
  [Benchmark]
  [BenchmarkCategory("Depends")]
  public int Depends_ToArray_CachedView()
  {
    var arr = _depends.ToArray();
    int total = 0;
    for (int i = 0; i < arr.Length; i++)
    {
      total += arr[i].Name?.Length ?? 0;
    }
    return total;
  }

  /// <summary>Streams the largest local package file list through <see cref="FileList.Enumerator" />.</summary>
  [Benchmark(Baseline = true)]
  [BenchmarkCategory("Files")]
  public long Files_Enumerate()
  {
    long total = 0;
    foreach (var file in _files)
    {
      total += file.Size;
    }
    return total;
  }
}
