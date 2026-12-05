using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using JetBrains.Annotations;
using Orson.Alpm.Bindings;

namespace Orson.Alpm.Interop;

/// <summary>
/// Builds a transient alpm_list_t for P/Invoke use.
/// </summary>
/// <remarks>
/// This is a mutable ref struct. If passed to a helper method, it MUST be passed by <see langword="ref"/>,
/// otherwise any heap chunks allocated inside the helper will be leaked, and the inline buffer will be on the wrong stack,
/// i.e. becomes dangling pointers once helper methods return.
/// </remarks>
[MustDisposeResource]
internal ref struct TransientAlpmListAllocator() : IDisposable
{
  private const int ListBufferCapacity = 32;

  [InlineArray(ListBufferCapacity)]
  private struct ListBuffer
  {
    [SuppressMessage("Roslynator", "RCS1213:Remove unused member declaration"),
     SuppressMessage("Roslynator", "RCS1169:Make field read-only")]
    private _alpm_list_t _elem0;
  }

  private ListBuffer _listBuffer = default;
  private int _listBufferOffset = 0;

  private unsafe struct HeapChunk
  {
    public HeapChunk* Prev;
  }

  private unsafe HeapChunk* _heap = null;

  private unsafe _alpm_list_t* AllocateBuffer(int count)
  {
    if (count <= ListBufferCapacity - _listBufferOffset)
    {
      var buffer = (_alpm_list_t*)Unsafe.AsPointer(ref _listBuffer[_listBufferOffset]);
      _listBufferOffset += count;
      return buffer;
    }

    var headerSize = (nuint)sizeof(HeapChunk);
    var payloadSize = (nuint)sizeof(_alpm_list_t) * (nuint)count;
    var prevHeap = _heap;
    _heap = (HeapChunk*)NativeMemory.Alloc(headerSize + payloadSize);
    _heap->Prev = prevHeap;
    return (_alpm_list_t*)&_heap[1];
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static unsafe void WriteNode(_alpm_list_t* buffer, int idx, int count, void* data)
  {
    buffer[idx].data = data;
    buffer[idx].prev = idx != 0 ? &buffer[idx - 1] : &buffer[count - 1];
    buffer[idx].next = idx != count - 1 ? &buffer[idx + 1] : null;
  }

  internal unsafe _alpm_list_t* ConstructNative<T>(ReadOnlySpan<T> items)
    where T : INativeWrapper
  {
    if (items.IsEmpty) return null;

    var count = items.Length;
    var buffer = AllocateBuffer(count);
    for (var i = 0; i < count; i++)
    {
      WriteNode(buffer, i, count, items[i].BackingStruct);
    }

    return buffer;
  }

  internal unsafe _alpm_list_t* ConstructNative<T>(IReadOnlyCollection<T> managedList)
    where T : INativeWrapper
  {
    ArgumentNullException.ThrowIfNull(managedList);

    switch (managedList)
    {
      case T[] array:
        return ConstructNative(new ReadOnlySpan<T>(array));
      case List<T> list:
        return ConstructNative(CollectionsMarshal.AsSpan(list));
      case AlpmList<T> alpmList:
      {
        var count = alpmList.Count;
        if (count == 0) return null;
        var buffer = AllocateBuffer(count);
        var idx = 0;
        foreach (var item in alpmList)
        {
          WriteNode(buffer, idx, count, item.BackingStruct);
          ++idx;
        }
        return buffer;
      }
      case IReadOnlyList<T> readOnlyList:
      {
        var count = readOnlyList.Count;
        if (count == 0) return null;
        var buffer = AllocateBuffer(count);
        for (var i = 0; i < count; i++)
        {
          WriteNode(buffer, i, count, readOnlyList[i].BackingStruct);
        }
        return buffer;
      }
      default:
      {
        var count = managedList.Count;
        if (count == 0) return null;
        var buffer = AllocateBuffer(count);
        var idx = 0;
        foreach (var item in managedList)
        {
          WriteNode(buffer, idx, count, item.BackingStruct);
          ++idx;
        }
        return buffer;
      }
    }
  }

  public unsafe void Dispose()
  {
    var current = _heap;
    while (current != null)
    {
      var prev = current->Prev;
      NativeMemory.Free(current);
      current = prev;
    }

    _heap = null;
  }
}
