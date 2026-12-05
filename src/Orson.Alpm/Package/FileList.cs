using System.Collections;
using Orson.Alpm.Bindings;

namespace Orson.Alpm;

/// <summary>A package's file list (<c>alpm_filelist_t</c>).</summary>
/// <remarks>
/// A borrowed view: the array belongs to the package and this type never frees it. It is kept as a view rather than copied
/// because a package's file list routinely holds tens of thousands of entries, and every entry it yields is already a
/// <see cref="PackageFile" /> snapshot.
/// <para>
/// Every dereference first checks that the owning package is still alive: <see cref="Count" />, the indexer and
/// <see cref="GetEnumerator" /> throw <see cref="AlpmLifetimeException" /> once the package has been released, instead of
/// reading the freed array.
/// </para>
/// </remarks>
public sealed unsafe class FileList : IReadOnlyList<PackageFile>
{
  private readonly _alpm_filelist_t* _backingStruct;
  private readonly LifetimeStamp _lifetime;

  /// <summary>Initializes a new instance of the <see cref="FileList" /> class.</summary>
  /// <param name="backingStruct">The package-owned file list.</param>
  /// <param name="lifetime">Domain of the package that owns the array.</param>
  internal FileList(_alpm_filelist_t* backingStruct, Lifetime lifetime)
  {
    ArgumentNullException.ThrowIfNull(lifetime);
    _backingStruct = backingStruct;
    _lifetime = lifetime.Capture();
  }

  /// <summary>Gets the number of files in the file list.</summary>
  public int Count
  {
    get
    {
      _lifetime.ThrowIfStale();
      return (int)_backingStruct->count;
    }
  }

  /// <summary>Gets the package file at the specified index.</summary>
  /// <param name="index">The zero-based index of the file to retrieve.</param>
  /// <returns>The <see cref="PackageFile" /> at the specified index.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="index" /> is outside the bounds of the file list.</exception>
  /// <exception cref="AlpmLifetimeException">The owning package has already been released.</exception>
  public PackageFile this[int index]
  {
    get
    {
      _lifetime.ThrowIfStale();
      if ((nuint)index >= _backingStruct->count) throw new ArgumentOutOfRangeException(nameof(index));

      var file = new PackageFile(&_backingStruct->files[index]);
      GC.KeepAlive(this);
      return file;
    }
  }

  /// <summary>Determines whether the file list contains a file at the specified path.</summary>
  /// <param name="path">The relative path of the file to locate (e.g. <c>"usr/bin/bash"</c>).</param>
  /// <returns><c>true</c> if the file is in the list; otherwise, <c>false</c>.</returns>
  public bool Contains(string path)
  {
    ArgumentNullException.ThrowIfNull(path);
    _lifetime.ThrowIfStale();

    Span<byte> scratch = stackalloc byte[256];
    using var pathBuf = new Utf8Buffer(path, scratch);
    var filePtr = NativeMethods.alpm_filelist_contains(_backingStruct, pathBuf.Ptr);
    GC.KeepAlive(this);
    return filePtr != null;
  }

  /// <summary>Searches for a file at the specified path in this file list.</summary>
  /// <param name="path">The relative path of the file to locate.</param>
  /// <returns>A <see cref="PackageFile" /> snapshot if found; otherwise, <c>null</c> .</returns>
  public PackageFile? FindFile(string path)
  {
    ArgumentNullException.ThrowIfNull(path);
    _lifetime.ThrowIfStale();

    Span<byte> scratch = stackalloc byte[256];
    using var pathBuf = new Utf8Buffer(path, scratch);
    var filePtr = NativeMethods.alpm_filelist_contains(_backingStruct, pathBuf.Ptr);
    GC.KeepAlive(this);
    return filePtr != null ? new PackageFile(filePtr) : null;
  }

  /// <summary>Copies the file list into an exact managed array.</summary>
  /// <returns>
  /// A new array in native order, or <see cref="Array.Empty{T}" /> when the list has no entries. The result is detached
  /// from the package and stays readable after the package is released.
  /// </returns>
  /// <exception cref="AlpmLifetimeException">The owning package has already been released.</exception>
  public PackageFile[] ToArray()
  {
    _lifetime.ThrowIfStale();
    var count = (int)_backingStruct->count;
    if (count == 0) return Array.Empty<PackageFile>();

    var result = new PackageFile[count];
    for (var i = 0; i < count; i++)
    {
      result[i] = new PackageFile(&_backingStruct->files[i]);
    }

    GC.KeepAlive(this);
    return result;
  }

  /// <summary>Forward-only enumerator over the borrowed array of file entries.</summary>
  /// <remarks>
  /// <c>Count - 1</c> <i>before</i> advancing, which ended every sequence one element early: a one-entry list
  /// yielded nothing at all and a longer list silently dropped its last file. It is index-based, so it now leaves the index
  /// one past the last element, as the contract requires.
  /// </remarks>
  public struct Enumerator(FileList fileList) : IEnumerator<PackageFile>
  {
    private int _index = -1;
    private PackageFile _current = default;
    private bool _hasCurrent = false;

    /// <summary>Gets the <see cref="PackageFile" /> at the current position of the enumerator.</summary>
    public PackageFile Current => _hasCurrent ? _current : throw new InvalidOperationException();

    object IEnumerator.Current => Current;

    /// <summary>Advances the enumerator to the next <see cref="PackageFile" /> in the file list.</summary>
    public bool MoveNext()
    {
      if (fileList is null)
      {
        _hasCurrent = false;
        _current = default;
        return false;
      }

      fileList._lifetime.ThrowIfStale();
      var count = fileList._backingStruct->count;
      var next = _index + 1;

      if ((nuint)next >= count)
      {
        _index = (int)count;
        _hasCurrent = false;
        _current = default;
        GC.KeepAlive(fileList);
        return false;
      }

      _index = next;
      _current = new PackageFile(&fileList._backingStruct->files[next]);
      _hasCurrent = true;
      GC.KeepAlive(fileList);
      return true;
    }

    /// <summary>Sets the enumerator to its initial position, which is before the first element in the file list.</summary>
    public void Reset()
    {
      _index = -1;
      _hasCurrent = false;
      _current = default;
    }

    /// <summary>Releases all resources used by the <see cref="Enumerator" />.</summary>
    public void Dispose()
    {
    }
  }

  /// <summary>Returns an enumerator that iterates through the <see cref="FileList" />.</summary>
  public Enumerator GetEnumerator()
  {
    _lifetime.ThrowIfStale();
    return new Enumerator(this);
  }

  IEnumerator<PackageFile> IEnumerable<PackageFile>.GetEnumerator() => GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
