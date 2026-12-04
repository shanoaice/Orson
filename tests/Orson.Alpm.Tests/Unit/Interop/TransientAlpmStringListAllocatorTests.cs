using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Text;
using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;
using static Orson.Alpm.Tests.Unit.Interop.TransientAlpmAllocatorTestHelpers;

namespace Orson.Alpm.Tests.Unit.Interop;

public sealed class TransientAlpmStringListAllocatorTests
{
  private static readonly unsafe int NodeArenaSize = 4 * sizeof(_alpm_list_t);
  private const int StringArenaSize = 512;

  private static (IReadOnlyCollection<string> Empty, IReadOnlyCollection<string> Items)
    BuildCollection(string shape, string[] values)
    => shape switch
    {
      "array" => ([], values),
      "list" => ([], [.. values]),
      "readonly-collection" => (new ReadOnlyCollection<string>([]), new ReadOnlyCollection<string>(values)),
      "queue" => (new Queue<string>(), new Queue<string>(values)),
      _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null),
    };

  private static unsafe void AssertValidStringList(
    _alpm_list_t* head,
    IReadOnlyCollection<string> expected,
    void* builderPtr,
    bool expectStackNodes,
    bool expectStackStrings,
    bool checkContiguousStrings = false)
  {
    Assert.True(head != null);
    Assert.True(builderPtr != null);

    var nodeArenaStart = FieldAddress(builderPtr, typeof(TransientAlpmStringListAllocator), "_listBuffer");
    var stringArenaStart = FieldAddress(builderPtr, typeof(TransientAlpmStringListAllocator), "_stringBuffer");

    _alpm_list_t* prev = null;
    byte* expectedNextData = null;
    var node = head;
    var nodeCount = 0;

    foreach (var t in expected)
    {
      Assert.NotNull(node);
      if (prev != null) Assert.True(node->prev == prev);
      Assert.Equal(expectStackNodes, PointerInRange(nodeArenaStart, NodeArenaSize, node));

      Assert.True(node->data != null);
      Assert.Equal(expectStackStrings, PointerInRange(stringArenaStart, StringArenaSize, node->data));

      var utf8 = Encoding.UTF8.GetBytes(t);
      var data = (byte*)node->data;

      Assert.True(new ReadOnlySpan<byte>(data, utf8.Length).SequenceEqual(utf8));
      Assert.Equal((byte)0, data[utf8.Length]);
      Assert.Equal(t, Encoding.UTF8.GetString(data, utf8.Length));

      if (checkContiguousStrings && expectedNextData != null)
        Assert.True(data == expectedNextData);

      expectedNextData = data + utf8.Length + 1;
      prev = node;
      node = node->next;
      nodeCount++;
    }

    Assert.Null(node);
    Assert.Equal(expected.Count, nodeCount);
    Assert.True(head->prev == prev);
  }

  // Samples uniformly across the 4 UTF-8 byte widths; uniform scalar sampling would bias ~94% to 4-byte runes.
  private static string CreateRandomUtf8String(Random rng, int runeCount)
  {
    var sb = new StringBuilder(runeCount * 2); // Up to 2 UTF-16 chars per Rune (surrogate pairs).
    Span<char> utf16 = stackalloc char[2];

    for (var i = 0; i < runeCount; i++)
    {
      var scalar = rng.Next(4) switch
      {
        0 => rng.Next(0x0001, 0x0080),    // 1-byte UTF-8 (U+0001..U+007F); excludes U+0000 (C-string terminator).
        1 => rng.Next(0x0080, 0x0800),    // 2-byte UTF-8 (U+0080..U+07FF).
        2 => NextThreeByteScalar(rng),    // 3-byte UTF-8 (U+0800..U+FFFF), skipping UTF-16 surrogates.
        _ => rng.Next(0x10000, 0x110000), // 4-byte UTF-8 (U+10000..U+10FFFF).
      };

      var written = new Rune(scalar).EncodeToUtf16(utf16);
      sb.Append(utf16[..written]);
    }

    return sb.ToString();

    static int NextThreeByteScalar(Random rng)
    {
      // Skip the 2,048 invalid surrogate code points (U+D800..U+DFFF, span 0x0800) by shrinking the upper bound
      // from 0x10000 to 0xF800 and shifting [0xD800, 0xF800) onto [0xE000, 0x10000).
      var raw = rng.Next(0x0800, 0xF800);
      return raw >= 0xD800 ? raw + 0x0800 : raw;
    }
  }

  public static TheoryData<string[], string[], string[]?, bool, bool, bool, bool> BoundaryCases => new()
  {
    // seed, probe, zero-left overflow, probe nodes/strings on stack, overflow nodes/strings on stack
    { ["seed-α"], ["n1-β", "n2-γ", "n3-🧪"], ["over-δ"], true, true, false, true },
    { ["seed-α"], ["a", "b", "c", "d"], null, false, true, false, false },
    { ["α"], ["🧪", new string('ü', 251) + "a"], ["x"], true, true, true, false },
    { ["α"], ["🧪", new string('ü', 252)], null, true, false, false, false },
  };

  [Fact]
  public unsafe void TransientAlpmStringListBuilder_InlineArenasAreDisjoint()
  {
    using var builder = new TransientAlpmStringListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);
    var nodeArena = FieldAddress(builderPtr, typeof(TransientAlpmStringListAllocator), "_listBuffer");
    var stringArena = FieldAddress(builderPtr, typeof(TransientAlpmStringListAllocator), "_stringBuffer");

    AssertArenasAreDisjoint(nodeArena, NodeArenaSize, stringArena, StringArenaSize);
  }

  [Fact]
  public unsafe void TransientAlpmStringListBuilder_EmptyInput_ReturnsNullAndConsumesNoCapacity()
  {
    string[] exactFull = [new string('ü', 250), "🧪", "α", "ab"]; // 4 nodes, 501 + 5 + 3 + 3 = 512 bytes

    using var builder = new TransientAlpmStringListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var empty = builder.ConstructNative([]);
    var full = builder.ConstructNative(exactFull);

    Assert.Null(empty);
    AssertValidStringList(full, exactFull, builderPtr, expectStackNodes: true, expectStackStrings: true);
  }

  [Theory]
  [InlineData("array", new[] { "singleton-αβ🧪" })]
  [InlineData("array", new[] { "foo", "αβγ", "🧪" })]
  [InlineData("list", new[] { "ascii", "αβγ", "🧪🚀" })]
  [InlineData("readonly-collection", new[] { "ro-1", "ro-α" })]
  [InlineData("queue", new[] { "q-1", "q-🧪" })]
  public unsafe void TransientAlpmStringListBuilder_CollectionInputs_PreserveCountOrderAndLinks(
    string shape,
    string[] values)
  {
    var (empty, items) = BuildCollection(shape, values);

    using var builder = new TransientAlpmStringListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    Assert.Null(builder.ConstructNative(empty));
    AssertValidStringList(
      builder.ConstructNative(items),
      items,
      builderPtr,
      expectStackNodes: true,
      expectStackStrings: true,
      checkContiguousStrings: true);
  }

  [Fact]
  public unsafe void TransientAlpmStringListBuilder_SupportsMultipleListBuilding()
  {
    string[] strings1 = ["first", "αβ", "🧪"];
    string[] strings2 = ["日本語", "second"];
    string[] strings3 = ["foo", "bar-é", "baz"];

    using var builder = new TransientAlpmStringListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var firstNative = builder.ConstructNative(strings1);
    var secondNative = builder.ConstructNative(strings2);
    var thirdNative = builder.ConstructNative(strings3);

    AssertValidStringList(firstNative, strings1, builderPtr, expectStackNodes: true, expectStackStrings: true);
    AssertValidStringList(secondNative, strings2, builderPtr, expectStackNodes: false, expectStackStrings: true);
    AssertValidStringList(thirdNative, strings3, builderPtr, expectStackNodes: false, expectStackStrings: true);
  }

  [Theory]
  [InlineData(9)]
  [InlineData(42)]
  [InlineData(325)]
  [InlineData(1337)]
  public unsafe void TransientAlpmStringListBuilder_RandomUtf8Strings_RoundTripPackAndTerminate(int seed)
  {
    var rng = new Random(seed);
    var strings = new string[4];
    for (var i = 0; i < strings.Length; i++)
      strings[i] = CreateRandomUtf8String(rng, rng.Next(0, 12));

    using var builder = new TransientAlpmStringListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var list = builder.ConstructNative(strings);

    AssertValidStringList(
      list,
      strings,
      builderPtr,
      expectStackNodes: true,
      expectStackStrings: true,
      checkContiguousStrings: true);
  }

  [Fact]
  public unsafe void TransientAlpmStringListBuilder_Utf8Sizing_PacksMixedWidthsAndSpillsByByteCount()
  {
    string[] mixed = ["", "ascii", "αβγ", "🧪🚀"];

    using var stackBuilder = new TransientAlpmStringListAllocator();
    var packed = stackBuilder.ConstructNative(mixed);

    AssertValidStringList(
      packed,
      mixed,
      Unsafe.AsPointer(in stackBuilder),
      expectStackNodes: true,
      expectStackStrings: true,
      checkContiguousStrings: true);

    string[] multibyteOverflow = [new string('日', 200)]; // 200 UTF-16 chars < 512, 601 UTF-8 bytes > 512

    using var spillBuilder = new TransientAlpmStringListAllocator();
    var spilled = spillBuilder.ConstructNative(multibyteOverflow);

    AssertValidStringList(
      spilled,
      multibyteOverflow,
      Unsafe.AsPointer(in spillBuilder),
      expectStackNodes: true,
      expectStackStrings: false);
  }

  [Fact]
  public unsafe void TransientAlpmStringListBuilder_SuccessfullyInterleavesStackAndHeapAllocation()
  {
    string[] list1 = ["a-α", "b-🧪"];
    string[] list2 = [new string('日', 200)];
    string[] list3 = ["c", "δ-ε", "ζ"];
    string[] list4 = [new string('ü', 300), new string('中', 200)];
    string[] list5 = ["final-Ω"];

    using var builder = new TransientAlpmStringListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var nativeList1 = builder.ConstructNative(list1);
    var nativeList2 = builder.ConstructNative(list2);
    var nativeList3 = builder.ConstructNative(list3);
    var nativeList4 = builder.ConstructNative(list4);
    var nativeList5 = builder.ConstructNative(list5);

    AssertValidStringList(nativeList1, list1, builderPtr, expectStackNodes: true, expectStackStrings: true);
    AssertValidStringList(nativeList2, list2, builderPtr, expectStackNodes: true, expectStackStrings: false);
    AssertValidStringList(nativeList3, list3, builderPtr, expectStackNodes: false, expectStackStrings: true);
    AssertValidStringList(nativeList4, list4, builderPtr, expectStackNodes: false, expectStackStrings: false);
    AssertValidStringList(nativeList5, list5, builderPtr, expectStackNodes: true, expectStackStrings: true);
  }

  [Theory]
  [MemberData(nameof(BoundaryCases))]
  public unsafe void TransientAlpmStringListBuilder_ExactBoundaries_SelectExpectedStorage(
    string[] seed,
    string[] probe,
    string[]? overflow,
    bool expectProbeStackNodes,
    bool expectProbeStackStrings,
    bool expectOverflowStackNodes,
    bool expectOverflowStackStrings)
  {
    using var builder = new TransientAlpmStringListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var seedList = builder.ConstructNative(seed);
    var probeList = builder.ConstructNative(probe);

    AssertValidStringList(seedList, seed, builderPtr, expectStackNodes: true, expectStackStrings: true);
    AssertValidStringList(probeList, probe, builderPtr, expectProbeStackNodes, expectProbeStackStrings);

    if (overflow is not null)
    {
      var overflowList = builder.ConstructNative(overflow);
      AssertValidStringList(
        overflowList,
        overflow,
        builderPtr,
        expectOverflowStackNodes,
        expectOverflowStackStrings);
    }
  }

  [Fact]
  public unsafe void TransientAlpmStringListBuilder_MultipleHeapChunks_DisposeClearsBothChainsAndIsIdempotent()
  {
    string[] seed = ["α"]; // 1 node, 3 bytes -> 3 nodes and 509 bytes remaining
    string[] chunk1 = ["c1-a", "c1-b", "c1-c", new string('日', 170)];
    string[] chunk2 = ["c2-a", "c2-b", "c2-c", new string('ü', 255)];

    using var builder = new TransientAlpmStringListAllocator();
    var builderPtr = Unsafe.AsPointer(in builder);

    var nativeSeed = builder.ConstructNative(seed);
    var nativeChunk1 = builder.ConstructNative(chunk1);
    var nativeChunk2 = builder.ConstructNative(chunk2);

    Assert.True(nativeChunk1 != nativeChunk2);

    var listHead = ReadPointerField(builderPtr, typeof(TransientAlpmStringListAllocator), "_heapLists");
    var stringHead = ReadPointerField(builderPtr, typeof(TransientAlpmStringListAllocator), "_heapStrings");
    Assert.NotEqual((nint)0, listHead);
    Assert.NotEqual((nint)0, stringHead);
    Assert.Equal(2, CountHeapChunks(listHead));
    Assert.Equal(2, CountHeapChunks(stringHead));

    AssertValidStringList(nativeSeed, seed, builderPtr, expectStackNodes: true, expectStackStrings: true);
    AssertValidStringList(nativeChunk1, chunk1, builderPtr, expectStackNodes: false, expectStackStrings: false);
    AssertValidStringList(nativeChunk2, chunk2, builderPtr, expectStackNodes: false, expectStackStrings: false);

    builder.Dispose();

    var listHeadAfterFirst = ReadPointerField(builderPtr, typeof(TransientAlpmStringListAllocator), "_heapLists");
    var stringHeadAfterFirst = ReadPointerField(builderPtr, typeof(TransientAlpmStringListAllocator), "_heapStrings");
    Assert.Equal((nint)0, listHeadAfterFirst);
    Assert.Equal((nint)0, stringHeadAfterFirst);
    Assert.Equal(0, CountHeapChunks(listHeadAfterFirst));
    Assert.Equal(0, CountHeapChunks(stringHeadAfterFirst));

    builder.Dispose();

    var listHeadAfterSecond = ReadPointerField(builderPtr, typeof(TransientAlpmStringListAllocator), "_heapLists");
    var stringHeadAfterSecond = ReadPointerField(builderPtr, typeof(TransientAlpmStringListAllocator), "_heapStrings");
    Assert.Equal((nint)0, listHeadAfterSecond);
    Assert.Equal((nint)0, stringHeadAfterSecond);
    Assert.Equal(0, CountHeapChunks(listHeadAfterSecond));
    Assert.Equal(0, CountHeapChunks(stringHeadAfterSecond));
  }
}
