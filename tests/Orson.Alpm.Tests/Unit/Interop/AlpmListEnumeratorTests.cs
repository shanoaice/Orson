using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.Interop;

/// <summary>
/// Pins the <see cref="AlpmList{T}.Enumerator" /> state machine: the current element is unavailable before the first
/// step and after the end, <see cref="AlpmList{T}.Enumerator.Reset" /> rewinds, and disposal makes every operation throw.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed class AlpmListEnumeratorTests : IDisposable
{
  private readonly IsolatedAlpmEnvironment _environment = new();

  public void Dispose() => _environment.Dispose();

  [Fact]
  public void Enumerator_ThrowsOutsideTheSequence_AndAfterDispose()
  {
    _environment.Install("alpm-list-enumerator");
    var cache = _environment.AlpmSession.GetLocalDatabase().LoadPackageCache();
    var enumerator = cache.GetEnumerator();

    Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);

    Assert.True(enumerator.MoveNext());
    Assert.Equal("alpm-list-enumerator", enumerator.Current.Name);

    while (enumerator.MoveNext())
    {
    }

    Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);

    enumerator.Reset();
    Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);
    Assert.True(enumerator.MoveNext());
    Assert.Equal("alpm-list-enumerator", enumerator.Current.Name);

    enumerator.Dispose();

    Assert.Throws<ObjectDisposedException>(() => _ = enumerator.Current);
    Assert.Throws<ObjectDisposedException>(() => enumerator.MoveNext());
    Assert.Throws<ObjectDisposedException>(() => enumerator.Reset());
  }
}
