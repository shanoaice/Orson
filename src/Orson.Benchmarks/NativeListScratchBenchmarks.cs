using BenchmarkDotNet.Attributes;
using Orson.Alpm;
using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;

namespace Orson.Benchmarks;

/// <summary>
/// Measures the performance of building transient <c>alpm_list_t</c> pointer chains.
/// </summary>
[MemoryDiagnoser]
[ProcessCount(1)]
[WarmupCount(3)]
[IterationCount(10)]
public unsafe class NativeListScratchBenchmarks
{
  private TestItem[] _items = null!;
  private List<TestItem> _listItems = null!;
  private _alpm_list_t* _nativePkgList;
  private RootLifetime _rootLifetime = null!;
  private ChildLifetime _pkgLifetime = null!;
  private AlpmList<PackageView> _alpmPkgList = null!;

  /// <summary>Number of nodes to construct per list.</summary>
  [Params(32, 256, 1024)]
  public int Count { get; set; }

  [GlobalSetup]
  public void Setup()
  {
    _items = new TestItem[Count];
    _listItems = new List<TestItem>(Count);
    _nativePkgList = null;
    _rootLifetime = RootLifetime.Create(new object(), "benchmark root");
    _pkgLifetime = _rootLifetime.CreateChild("benchmark packages");

    for (var i = 0; i < Count; i++)
    {
      _items[i] = new(i + 1);
      _listItems.Add(_items[i]);
      _nativePkgList = NativeMethods.alpm_list_add(_nativePkgList, (void*)(nint)(i + 1));
    }

    _alpmPkgList = AlpmList<PackageView>.Borrow(_nativePkgList, &PackageView.Factory, _pkgLifetime);

    var heapTail = BuildHeapList();
    var arrayTail = BuildTransientArray();
    var listTail = BuildTransientList();
    var alpmListTail = BuildTransientAlpmList();
    if (heapTail != Count || arrayTail != Count || listTail != Count || alpmListTail != Count)
    {
      throw new InvalidOperationException(
        $"Benchmark paths disagree: heap={heapTail}, array={arrayTail}, list={listTail}, alpmList={alpmListTail}, expected={Count}.");
    }
  }

  [GlobalCleanup]
  public void Cleanup()
  {
    NativeListMarshal.Free(_nativePkgList);
    _nativePkgList = null;
  }

  /// <summary>Builds the native list via individual <c>alpm_list_add</c> calls.</summary>
  [Benchmark(Baseline = true)]
  public nint Heap_AlpmListAdd() => BuildHeapList();

  /// <summary>Builds the native list via <see cref="TransientAlpmListAllocator" /> from an array.</summary>
  [Benchmark]
  public nint Builder_TransientAlpmList_Array() => BuildTransientArray();

  /// <summary>Builds the native list via <see cref="TransientAlpmListAllocator" /> from a <see cref="List{T}" />.</summary>
  [Benchmark]
  public nint Builder_TransientAlpmList_List() => BuildTransientList();

  /// <summary>Builds the native list via <see cref="TransientAlpmListAllocator" /> from an <see cref="AlpmList{T}" />.</summary>
  [Benchmark]
  public nint Builder_TransientAlpmList_AlpmList() => BuildTransientAlpmList();

  private nint BuildHeapList()
  {
    _alpm_list_t* list = null;
    try
    {
      foreach (var item in _items) list = NativeMethods.alpm_list_add(list, (void*)item.Pointer);
      return TailPayload(list);
    }
    finally
    {
      NativeListMarshal.Free(list);
    }
  }

  private nint BuildTransientArray()
  {
    using var builder = new TransientAlpmListAllocator();
    var list = builder.ConstructNative(_items);
    return TailPayload(list);
  }

  private nint BuildTransientList()
  {
    using var builder = new TransientAlpmListAllocator();
    var list = builder.ConstructNative(_listItems);
    return TailPayload(list);
  }

  private nint BuildTransientAlpmList()
  {
    using var builder = new TransientAlpmListAllocator();
    var list = builder.ConstructNative(_alpmPkgList);
    return TailPayload(list);
  }

  private static nint TailPayload(_alpm_list_t* list) => list == null ? 0 : (nint)list->prev->data;

  private readonly struct TestItem(nint ptr) : INativeWrapper
  {
    public nint Pointer => ptr;
    public unsafe void* BackingStruct => (void*)ptr;
  }
}
