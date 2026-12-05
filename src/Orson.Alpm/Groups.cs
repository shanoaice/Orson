using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Orson.Alpm.Bindings;
using Orson.Alpm.Interop;

namespace Orson.Alpm;

/// <summary>A package group (<c>alpm_group_t</c>) borrowed from a database.</summary>
/// <remarks>
/// A non-allocating value type directly borrowing unmanaged memory owned by libalpm.
/// Accessing any property after the owning database is updated, unregistered, or disposed
/// throws <see cref="AlpmLifetimeException" />.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public readonly unsafe partial struct GroupView : IEquatable<GroupView>
{
  private readonly _alpm_group_t* _rawGroup;
  private readonly LifetimeStamp _stamp;

  internal GroupView(_alpm_group_t* backingStruct, ChildLifetime lifetime)
  {
    ArgumentNullException.ThrowIfNull(lifetime);
    _rawGroup = backingStruct;
    _stamp = lifetime.Capture();
  }

  internal static GroupView Factory(void* ptr, Lifetime lifetime)
  {
    if (lifetime is not ChildLifetime child)
    {
      throw new InvalidOperationException("GroupView cannot be anchored directly to a root lifetime domain; a child database domain is required.");
    }

    return new GroupView((_alpm_group_t*)ptr, child);
  }

  internal _alpm_group_t* BackingStruct
  {
    get
    {
      ThrowIfStale();
      return _rawGroup;
    }
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private void ThrowIfStale()
  {
    if (_rawGroup == null)
    {
      throw new InvalidOperationException("The GroupView is uninitialized.");
    }

    _stamp.ThrowIfStale();
  }

  /// <summary>Gets the raw UTF-8 bytes of the group name directly from native memory.</summary>
  public ReadOnlySpan<byte> NameUtf8
  {
    get
    {
      ThrowIfStale();
      var ptr = _rawGroup->name;
      var span = ptr == null ? default : MemoryMarshal.CreateReadOnlySpanFromNullTerminated(ptr);
      GC.KeepAlive(_stamp.Domain);
      return span;
    }
  }

  /// <summary>Gets the name of the package group.</summary>
  public string Name
  {
    get
    {
      var name = NativeString.FromNative((nint)BackingStruct->name) ?? string.Empty;
      GC.KeepAlive(_stamp.Domain);
      return name;
    }
  }

  /// <summary>Gets a borrowed view of the packages belonging to this group.</summary>
  public AlpmList<PackageView> Packages
  {
    get
    {
      var list = BackingStruct->packages;
      var childLifetime = (ChildLifetime)_stamp.Domain;
      var view = AlpmList<PackageView>.Borrow(list, &PackageView.Factory, childLifetime);
      GC.KeepAlive(_stamp.Domain);
      return view;
    }
  }

  /// <inheritdoc />
  public bool Equals(GroupView other) => _rawGroup == other._rawGroup;

  /// <inheritdoc />
  public override bool Equals(object? obj) => obj is GroupView other && Equals(other);

  /// <inheritdoc />
  public override int GetHashCode() => unchecked((int)(nint)_rawGroup);

  /// <summary>Whether the two group views point to the same native group.</summary>
  public static bool operator ==(GroupView left, GroupView right) => left.Equals(right);

  /// <summary>Whether the two group views point to different native groups.</summary>
  public static bool operator !=(GroupView left, GroupView right) => !left.Equals(right);

  /// <inheritdoc />
  public override string ToString()
    => this == default ? string.Empty : Name;
}
