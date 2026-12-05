using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;

namespace Orson.Alpm.Tests.Unit.Interop;

public sealed unsafe class AlpmListEnumeratorTests
{
  private static int ReadInt(void* data, Lifetime _) => (int)(nint)data;

  private static AlpmList<int> CreateTwoElementList(_alpm_list_t* nodes)
  {
    nodes[0] = new _alpm_list_t { data = (void*)10, prev = &nodes[1], next = &nodes[1] };
    nodes[1] = new _alpm_list_t { data = (void*)20, prev = &nodes[0], next = null };
    return AlpmList<int>.Borrow(nodes, &ReadInt, RootLifetime.Create(new object(), "test"));
  }

  [Fact]
  public void Current_BeforeFirstMoveNext_ThrowsInvalidOperationException()
  {
    var nodes = stackalloc _alpm_list_t[2];
    var list = CreateTwoElementList(nodes);
    var enumerator = list.GetEnumerator();

    Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);
  }

  [Fact]
  public void Current_AfterEndOfSequence_ThrowsInvalidOperationException()
  {
    var nodes = stackalloc _alpm_list_t[2];
    var list = CreateTwoElementList(nodes);
    var enumerator = list.GetEnumerator();

    Assert.True(enumerator.MoveNext());
    Assert.Equal(10, enumerator.Current);
    Assert.True(enumerator.MoveNext());
    Assert.Equal(20, enumerator.Current);
    Assert.False(enumerator.MoveNext());

    Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);
  }

  [Fact]
  public void Reset_RewindsEnumeratorToInitialPosition()
  {
    var nodes = stackalloc _alpm_list_t[2];
    var list = CreateTwoElementList(nodes);
    var enumerator = list.GetEnumerator();

    Assert.True(enumerator.MoveNext());
    Assert.Equal(10, enumerator.Current);

    enumerator.Reset();
    Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);

    Assert.True(enumerator.MoveNext());
    Assert.Equal(10, enumerator.Current);
    Assert.True(enumerator.MoveNext());
    Assert.Equal(20, enumerator.Current);
    Assert.False(enumerator.MoveNext());
  }

  [Fact]
  public void Dispose_IsNoOp_DoesNotThrowOnSubsequentOperations()
  {
    var nodes = stackalloc _alpm_list_t[2];
    var list = CreateTwoElementList(nodes);
    var enumerator = list.GetEnumerator();

    Assert.True(enumerator.MoveNext());
    enumerator.Dispose();

    Assert.Equal(10, enumerator.Current);
    Assert.True(enumerator.MoveNext());
    Assert.Equal(20, enumerator.Current);

    enumerator.Reset();
    Assert.True(enumerator.MoveNext());
    Assert.Equal(10, enumerator.Current);
  }
}
