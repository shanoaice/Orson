using System.Runtime.InteropServices;
using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;

namespace Orson.Alpm.Tests.Unit.Interop;

/// <summary>
/// Shared pointer-range, private-field inspection, and link-validation helpers for transient list allocator tests.
/// </summary>
internal static class TransientAlpmAllocatorTestHelpers
{
  private static readonly unsafe int ListAllocatorNodeArenaSize = 32 * sizeof(_alpm_list_t);

  internal static unsafe void* FieldAddress(void* builder, Type type, string field)
    => (byte*)builder + (long)Marshal.OffsetOf(type, field);

  internal static unsafe nint ReadPointerField(void* builder, Type type, string field)
    => *(nint*)FieldAddress(builder, type, field);

  internal static unsafe int CountHeapChunks(nint head)
  {
    var count = 0;
    // Bound the walk so a corrupted Prev cycle fails the assertion instead of hanging the test.
    for (var chunk = (nint*)head; chunk != null && count < 16; chunk = (nint*)*chunk) count++;
    return count;
  }

  internal static unsafe bool PointerInRange(void* start, int byteLength, void* target)
  {
    var s = (nuint)start;
    var t = (nuint)target;
    return t >= s && t < s + (nuint)byteLength;
  }

  internal static unsafe void AssertArenasAreDisjoint(
    void* firstStart,
    int firstByteLength,
    void* secondStart,
    int secondByteLength)
  {
    var firstBegin = (nuint)firstStart;
    var firstEnd = firstBegin + (nuint)firstByteLength;
    var secondBegin = (nuint)secondStart;
    var secondEnd = secondBegin + (nuint)secondByteLength;

    Assert.True(firstEnd <= secondBegin || secondEnd <= firstBegin);
  }

  internal static unsafe void AssertValidList<T>(
    _alpm_list_t* head,
    IReadOnlyCollection<T> expected,
    void* builderPtr,
    bool expectStackNodes)
    where T : INativeWrapper
  {
    Assert.NotNull(head);
    Assert.True(builderPtr != null);

    var nodeArenaStart = FieldAddress(builderPtr, typeof(TransientAlpmListAllocator), "_listBuffer");
    _alpm_list_t* prev = null;
    var node = head;
    var nodeCount = 0;

    foreach (var item in expected)
    {
      Assert.NotNull(node);
      if (prev != null) Assert.True(node->prev == prev);
      Assert.Equal(expectStackNodes, PointerInRange(nodeArenaStart, ListAllocatorNodeArenaSize, node));

      Assert.True(node->data == item.BackingStruct);
      prev = node;
      node = node->next;
      nodeCount++;
    }

    Assert.Null(node);
    Assert.Equal(expected.Count, nodeCount);
    Assert.True(head->prev == prev);
  }
}
