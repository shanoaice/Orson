using System.Globalization;
using System.Runtime.InteropServices;
using Orson.Alpm;
using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;

namespace Orson.NativeLeakProbe;

internal static unsafe class Program
{
  private const int WarmupIterations = 200;
  private const int RarePeriod = 500;
  private const int InnerStringsPerIter = 3;
  private const int NodesPerIter = 3;

  private static long s_sink;

  private static readonly TestWrapper[] s_testWrappers = CreateTestWrappers(40);
  private static readonly string[] s_spillStrings = CreateSpillStrings(6, 100);

  public static int Main(string[] args)
  {
    if (args.Length != 2
      || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var iterations)
      || iterations <= 0)
    {
      WriteUsage();
      return 2;
    }

    var scenario = args[0];
    if (string.Equals(scenario, "clean", StringComparison.Ordinal))
    {
      RunClean(iterations);
    }
    else if (string.Equals(scenario, "inner", StringComparison.Ordinal))
    {
      RunInner(iterations);
    }
    else if (string.Equals(scenario, "nodes", StringComparison.Ordinal))
    {
      RunNodes(iterations);
    }
    else if (string.Equals(scenario, "transient", StringComparison.Ordinal))
    {
      RunTransient(iterations);
    }
    else if (string.Equals(scenario, "rare", StringComparison.Ordinal))
    {
      RunRare(iterations);
    }
    else
    {
      WriteUsage();
      return 2;
    }

    GC.KeepAlive(s_sink);
    return 0;
  }

  private static void WriteUsage()
    => Console.Error.WriteLine("Usage: Orson.NativeLeakProbe <clean|inner|nodes|transient|rare> <iterations>");

  private static void RunClean(int iterations)
  {
    var tempRoot = Path.Combine(Path.GetTempPath(), $"orson-probe-{Guid.NewGuid():N}");
    var root = Path.Combine(tempRoot, "root");
    var dbpath = Path.Combine(tempRoot, "dbpath");
    Directory.CreateDirectory(root);
    Directory.CreateDirectory(Path.Combine(dbpath, "local"));

    var probeDep = ParseDependency("orson-dep=1.0");
    try
    {
      for (var i = 0; i < WarmupIterations; i++)
      {
        RunCleanIteration(root, dbpath, probeDep);
      }

      for (var i = 0; i < iterations; i++)
      {
        RunCleanIteration(root, dbpath, probeDep);
      }
    }
    finally
    {
      if (Directory.Exists(tempRoot))
      {
        Directory.Delete(tempRoot, recursive: true);
      }
    }
  }

  private static void RunCleanIteration(string root, string dbpath, Dependency probeDep)
  {
    var list = BuildThreeStringList();
    var owned = AlpmStringList.TakeOwned(list, &UnmanagedDestructors.CFreeExtern);
    s_sink += owned.Count;

    using (var listAlloc = new TransientAlpmListAllocator())
    {
      var head = listAlloc.ConstructNative<TestWrapper>(s_testWrappers);
      s_sink += head != null ? 1 : 0;
    }

    using (var strAlloc = new TransientAlpmStringListAllocator())
    {
      var head = strAlloc.ConstructNative(s_spillStrings);
      s_sink += head != null ? 1 : 0;
    }

    using var session = AlpmSession.Acquire(root, dbpath);
    session.Options.IgnorePackages.Add("orson-probe-pkg");
    session.Options.IgnorePackages.Remove("orson-probe-pkg");
    session.Options.AssumeInstalled.Add(probeDep);
    session.Options.AssumeInstalled.Remove(probeDep);
  }

  private static void RunInner(int iterations)
  {
    for (var i = 0; i < WarmupIterations; i++)
    {
      RunInnerIteration();
    }

    for (var i = 0; i < iterations; i++)
    {
      RunInnerIteration();
    }
  }

  private static void RunInnerIteration()
  {
    var list = BuildThreeStringList();
    s_sink += list != null ? InnerStringsPerIter : 0;
    NativeListMarshal.Free(list, innerFree: null);
  }

  private static void RunNodes(int iterations)
  {
    for (var i = 0; i < WarmupIterations; i++)
    {
      RunNodesIteration(i);
    }

    for (var i = 0; i < iterations; i++)
    {
      RunNodesIteration(i);
    }
  }

  private static void RunNodesIteration(int iterIndex)
  {
    _alpm_list_t* list = null;
    for (var n = 0; n < NodesPerIter; n++)
    {
      list = NativeMethods.alpm_list_add(list, (void*)(nint)(iterIndex + n + 1));
    }

    s_sink += list != null ? 1 : 0;
  }

  private static void RunTransient(int iterations)
  {
    for (var i = 0; i < WarmupIterations; i++)
    {
      RunTransientLeakIteration();
    }

    for (var i = 0; i < iterations; i++)
    {
      RunTransientLeakIteration();
    }
  }

#pragma warning disable CA2000
  private static void RunTransientLeakIteration()
  {
    var listAlloc = new TransientAlpmListAllocator();
    var listHead = listAlloc.ConstructNative<TestWrapper>(s_testWrappers);
    s_sink += listHead != null ? 1 : 0;

    var strAlloc = new TransientAlpmStringListAllocator();
    var strHead = strAlloc.ConstructNative(s_spillStrings);
    s_sink += strHead != null ? 1 : 0;
  }
#pragma warning restore CA2000

  private static void RunRare(int iterations)
  {
    for (var i = 0; i < WarmupIterations; i++)
    {
      s_sink += i;
    }

    for (var i = 1; i <= iterations; i++)
    {
      if (i % RarePeriod == 0)
      {
        _alpm_list_t* list = null;
        fixed (byte* ptr = "rare-leak"u8)
        {
          _ = NativeMethods.alpm_list_append_strdup(&list, ptr);
        }

        s_sink += list != null ? 1 : 0;
        NativeListMarshal.Free(list, innerFree: null);
      }
    }
  }

  private static _alpm_list_t* BuildThreeStringList()
  {
    _alpm_list_t* list = null;
    fixed (byte* p1 = "alpha"u8)
    fixed (byte* p2 = "beta"u8)
    fixed (byte* p3 = "gamma"u8)
    {
      _ = NativeMethods.alpm_list_append_strdup(&list, p1);
      _ = NativeMethods.alpm_list_append_strdup(&list, p2);
      _ = NativeMethods.alpm_list_append_strdup(&list, p3);
    }

    return list;
  }

  private static Dependency ParseDependency(string spec)
  {
    var specPtr = NativeString.ToNative(spec);
    try
    {
      var native = NativeMethods.alpm_dep_from_string(specPtr);
      if (native == null)
      {
        throw new InvalidOperationException($"libalpm could not parse the dependency spec '{spec}'.");
      }

      try
      {
        return new Dependency(native);
      }
      finally
      {
        NativeMethods.alpm_dep_free(native);
      }
    }
    finally
    {
      NativeMemory.Free(specPtr);
    }
  }

  private static TestWrapper[] CreateTestWrappers(int count)
  {
    var items = new TestWrapper[count];
    for (var i = 0; i < count; i++)
    {
      items[i] = new TestWrapper((void*)(nint)(i + 1));
    }

    return items;
  }

  private static string[] CreateSpillStrings(int count, int length)
  {
    var items = new string[count];
    var value = new string('a', length);
    for (var i = 0; i < count; i++)
    {
      items[i] = value;
    }

    return items;
  }

  private readonly struct TestWrapper(void* backingStruct) : INativeWrapper
  {
    public void* BackingStruct => backingStruct;
  }
}
