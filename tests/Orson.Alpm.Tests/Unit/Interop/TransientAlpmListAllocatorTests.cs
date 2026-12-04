using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Orson.Alpm.Interop;
using static Orson.Alpm.Tests.Unit.Interop.TransientAlpmAllocatorTestHelpers;

namespace Orson.Alpm.Tests.Unit.Interop;

public sealed class TransientAlpmListAllocatorTests
{
  private readonly struct TestNativeWrapper(nint ptr) : INativeWrapper
  {
    public unsafe void* BackingStruct => (void*)ptr;
  }

  private static TestNativeWrapper[] CreateTestWrapperList(int count, int startPayload = 1)
  {
    var values = new TestNativeWrapper[count];
    for (var i = 0; i < count; i++) values[i] = new TestNativeWrapper(startPayload + i);
    return values;
  }

  private static (IReadOnlyCollection<TestNativeWrapper> Empty, IReadOnlyCollection<TestNativeWrapper> Items)
    BuildCollection(string shape, long[] payloads)
  {
    var items = Array.ConvertAll(payloads, p => new TestNativeWrapper((nint)p));
    return shape switch
    {
      "array" => ([], items),
      "list" => ([], [.. items]),
      "readonly-collection" => (new ReadOnlyCollection<TestNativeWrapper>([]), new ReadOnlyCollection<TestNativeWrapper>(items)),
      "queue" => (new Queue<TestNativeWrapper>(), new Queue<TestNativeWrapper>(items)),
      _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null),
    };
  }

  [Fact]
  public unsafe void TransientAlpmListBuilder_EmptyInput_ReturnsNullAndConsumesNoCapacity()
  {
    var exactFull = CreateTestWrapperList(32);

    using var builder = new TransientAlpmListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var empty = builder.ConstructNative<TestNativeWrapper>([]);
    var full = builder.ConstructNative(exactFull);

    Assert.Null(empty);
    AssertValidList(full, exactFull, builderPtr, expectStackNodes: true);
  }

  [Theory]
  [InlineData("array", new long[] { 42 })]
  [InlineData("array", new long[] { 11, 22, 33 })]
  [InlineData("list", new long[] { 11, 22, 33 })]
  [InlineData("readonly-collection", new long[] { 101, 102, 103 })]
  [InlineData("queue", new long[] { 201, 202, 203, 204 })]
  public unsafe void TransientAlpmListBuilder_CollectionInputs_PreserveCountOrderAndLinks(
    string shape,
    long[] payloads)
  {
    var (empty, items) = BuildCollection(shape, payloads);

    using var builder = new TransientAlpmListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    Assert.Null(builder.ConstructNative(empty));
    AssertValidList(builder.ConstructNative(items), items, builderPtr, expectStackNodes: true);
  }

  [Fact]
  public unsafe void TransientAlpmListBuilder_MultipleListsRemainValidUntilScopeExit()
  {
    TestNativeWrapper[] firstValues = [new(1), new(2)];
    TestNativeWrapper[] secondValues = [new(3), new(4), new(5)];
    TestNativeWrapper[] thirdValues = [new(6)];

    using var builder = new TransientAlpmListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var first = builder.ConstructNative(firstValues);
    var second = builder.ConstructNative(secondValues);
    var third = builder.ConstructNative(thirdValues);

    AssertValidList(first, firstValues, builderPtr, expectStackNodes: true);
    AssertValidList(second, secondValues, builderPtr, expectStackNodes: true);
    AssertValidList(third, thirdValues, builderPtr, expectStackNodes: true);
  }

  [Fact]
  public unsafe void TransientAlpmListBuilder_InterleavesStackAndHeapAllocations()
  {
    var list1 = CreateTestWrapperList(20, startPayload: 1);
    var list2 = CreateTestWrapperList(15, startPayload: 101);
    var list3 = CreateTestWrapperList(12, startPayload: 201);
    var list4 = CreateTestWrapperList(5, startPayload: 301);

    using var builder = new TransientAlpmListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var nativeList1 = builder.ConstructNative(list1);
    var nativeList2 = builder.ConstructNative(list2);
    var nativeList3 = builder.ConstructNative(list3);
    var nativeList4 = builder.ConstructNative(list4);

    AssertValidList(nativeList1, list1, builderPtr, expectStackNodes: true);
    AssertValidList(nativeList2, list2, builderPtr, expectStackNodes: false);
    AssertValidList(nativeList3, list3, builderPtr, expectStackNodes: true);
    AssertValidList(nativeList4, list4, builderPtr, expectStackNodes: false);
  }

  [Theory]
  [InlineData(20, 12, true, true)]
  [InlineData(20, 13, false, false)]
  public unsafe void TransientAlpmListBuilder_ExactNodeBoundaries_SelectExpectedStorage(
    int seedCount,
    int probeCount,
    bool expectProbeOnStack,
    bool checkZeroLeftOverflow)
  {
    var seed = CreateTestWrapperList(seedCount, startPayload: 1);
    var probe = CreateTestWrapperList(probeCount, startPayload: 101);

    using var builder = new TransientAlpmListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var seedList = builder.ConstructNative(seed);
    var probeList = builder.ConstructNative(probe);

    AssertValidList(seedList, seed, builderPtr, expectStackNodes: true);
    AssertValidList(probeList, probe, builderPtr, expectStackNodes: expectProbeOnStack);

    if (checkZeroLeftOverflow)
    {
      var overflow = CreateTestWrapperList(1, startPayload: 201);
      AssertValidList(builder.ConstructNative(overflow), overflow, builderPtr, expectStackNodes: false);
    }
  }

  [Fact]
  public unsafe void TransientAlpmListBuilder_HeapFallback_SupportsLargeLists()
  {
    var values = CreateTestWrapperList(3_000);

    using var builder = new TransientAlpmListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var list = builder.ConstructNative(values);

    AssertValidList(list, values, builderPtr, expectStackNodes: false);
  }

  [Fact]
  public unsafe void TransientAlpmListBuilder_MultipleHeapChunks_DisposeClearsChainAndIsIdempotent()
  {
    var seed = CreateTestWrapperList(1, startPayload: 1);
    var chunk1 = CreateTestWrapperList(32, startPayload: 100);
    var chunk2 = CreateTestWrapperList(32, startPayload: 200);

    using var builder = new TransientAlpmListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var nativeSeed = builder.ConstructNative(seed);
    var nativeChunk1 = builder.ConstructNative(chunk1);
    var nativeChunk2 = builder.ConstructNative(chunk2);

    Assert.True(nativeChunk1 != nativeChunk2);

    var heapHead = ReadPointerField(builderPtr, typeof(TransientAlpmListAllocator), "_heap");
    Assert.NotEqual((nint)0, heapHead);
    Assert.Equal(2, CountHeapChunks(heapHead));

    AssertValidList(nativeSeed, seed, builderPtr, expectStackNodes: true);
    AssertValidList(nativeChunk1, chunk1, builderPtr, expectStackNodes: false);
    AssertValidList(nativeChunk2, chunk2, builderPtr, expectStackNodes: false);

    builder.Dispose();

    var headAfterFirstDispose = ReadPointerField(builderPtr, typeof(TransientAlpmListAllocator), "_heap");
    Assert.Equal((nint)0, headAfterFirstDispose);
    Assert.Equal(0, CountHeapChunks(headAfterFirstDispose));

    builder.Dispose();

    var headAfterSecondDispose = ReadPointerField(builderPtr, typeof(TransientAlpmListAllocator), "_heap");
    Assert.Equal((nint)0, headAfterSecondDispose);
    Assert.Equal(0, CountHeapChunks(headAfterSecondDispose));
  }
}
