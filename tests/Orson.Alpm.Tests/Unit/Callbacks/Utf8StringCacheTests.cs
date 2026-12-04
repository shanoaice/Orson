using System.Reflection;
using System.Text;

namespace Orson.Alpm.Tests.Unit.Callbacks;

public sealed unsafe class Utf8StringCacheTests
{
  [Fact]
  public void GetOrCreate_ReusesTheStringForEqualUtf8()
  {
    var cache = new Utf8StringCache();
    ReadOnlySpan<byte> utf8 = "中文-package"u8;

    var first = cache.GetOrCreate(utf8);
    var second = cache.GetOrCreate(utf8);

    Assert.Same(first, second);
    Assert.Equal("中文-package", first);
  }

  [Fact]
  public void GetOrCreate_ReplacesTheStringWhenTheUtf8Changes()
  {
    var cache = new Utf8StringCache();

    var first = cache.GetOrCreate("first"u8);
    var second = cache.GetOrCreate("second"u8);

    Assert.NotSame(first, second);
    Assert.Equal("first", first);
    Assert.Equal("second", second);
  }

  [Fact]
  public void GetOrCreate_GrowsBeyondTheInitialBuffer()
  {
    var cache = new Utf8StringCache();
    var text = new string('ü', 400);
    var utf8 = Encoding.UTF8.GetBytes(text);

    Assert.Equal(text, cache.GetOrCreate(utf8));
  }

  [Fact]
  public void GetOrCreate_ReturnsEmptyForANullNativeString()
  {
    var cache = new Utf8StringCache();

    Assert.Same(string.Empty, cache.GetOrCreate((byte*)null));
  }

  [Fact]
  public void GetOrCreate_NonEmptyThenEmptyThenNonEmpty_ResetsTheCache()
  {
    var cache = new Utf8StringCache();

    var first = cache.GetOrCreate("alpha"u8);
    Assert.True(HasValue(cache));
    Assert.Equal(5, CachedLength(cache));

    var empty = cache.GetOrCreate(ReadOnlySpan<byte>.Empty);
    Assert.Same(string.Empty, empty);
    Assert.True(HasValue(cache));
    Assert.Equal(0, CachedLength(cache));

    var third = cache.GetOrCreate("alpha"u8);
    Assert.Equal("alpha", third);
    Assert.NotSame(first, third);
    Assert.True(HasValue(cache));
    Assert.Equal(5, CachedLength(cache));
  }

  [Fact]
  public void GetOrCreate_RejectsSameLengthDifferentBytes()
  {
    var cache = new Utf8StringCache();

    var first = cache.GetOrCreate("alpha"u8);
    var second = cache.GetOrCreate("bravo"u8);

    Assert.Equal("alpha", first);
    Assert.Equal("bravo", second);
    Assert.NotSame(first, second);
    Assert.Same(second, cache.GetOrCreate("bravo"u8));
  }

  [Fact]
  public void Release_ReturnsTheBufferAndLeavesTheCacheReusable()
  {
    var cache = new Utf8StringCache();
    _ = cache.GetOrCreate("alpha"u8);

    cache.Release();

    Assert.Null(GetBuffer(cache));
    Assert.False(HasValue(cache));

    cache.Release();

    Assert.Equal("bravo", cache.GetOrCreate("bravo"u8));
    Assert.NotNull(GetBuffer(cache));
    Assert.True(HasValue(cache));
  }

  private static readonly FieldInfo BufferField = GetField("_buffer");
  private static readonly FieldInfo LengthField = GetField("_length");
  private static readonly FieldInfo HasValueField = GetField("_hasValue");

  private static FieldInfo GetField(string name)
    => typeof(Utf8StringCache).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
       ?? throw new InvalidOperationException($"Utf8StringCache.{name} was renamed; update this test seam.");

  private static byte[]? GetBuffer(Utf8StringCache cache)
    => (byte[]?)BufferField.GetValue(cache);

  private static int CachedLength(Utf8StringCache cache)
    => (int)LengthField.GetValue(cache)!;

  private static bool HasValue(Utf8StringCache cache)
    => (bool)HasValueField.GetValue(cache)!;
}
