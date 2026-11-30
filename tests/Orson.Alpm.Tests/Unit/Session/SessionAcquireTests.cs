namespace Orson.Alpm.Tests.Unit.Session;

/// <summary>
/// Verifies <see cref="AlpmSession.Acquire" /> and <see cref="AlpmSession.TryAcquire" /> under the exclusive
/// process lease.
/// </summary>
[Collection("AlpmSessionSerial")]
public sealed class SessionAcquireTests : IDisposable
{
  private readonly string _tempRoot;
  private readonly string _root;
  private readonly string _dbpath;

  public SessionAcquireTests()
  {
    _tempRoot = Path.Combine(Path.GetTempPath(), "orson-acquire-" + Guid.NewGuid().ToString("n"));
    _root = Path.Combine(_tempRoot, "root");
    _dbpath = Path.Combine(_tempRoot, "db");
    Directory.CreateDirectory(_root);
    Directory.CreateDirectory(Path.Combine(_dbpath, "local"));
  }

  public void Dispose()
  {
    if (Directory.Exists(_tempRoot))
    {
      Directory.Delete(_tempRoot, recursive: true);
    }
  }

  [Fact]
  public void TryAcquire_Success_SetsSessionAndNullFailure_AndAllowsReacquireAfterDispose()
  {
    var ok = AlpmSession.TryAcquire(_root, _dbpath, out var first, out var failure);
    Assert.True(ok);
    Assert.NotNull(first);
    Assert.Null(failure);

    first.Dispose();

    var reacquired = AlpmSession.TryAcquire(_root, _dbpath, out var second, out var secondFailure);
    Assert.True(reacquired);
    Assert.NotNull(second);
    Assert.Null(secondFailure);
    second.Dispose();
  }

  [Fact]
  public void TryAcquire_WhenLeaseIsActive_ThrowsInvalidOperationException()
  {
    var ok = AlpmSession.TryAcquire(_root, _dbpath, out var active, out _);
    Assert.True(ok);
    using (active)
    {
      Assert.Throws<InvalidOperationException>(
        () => AlpmSession.TryAcquire(_root, _dbpath, out _, out _));
    }
  }

  [Fact]
  public void TryAcquire_Failure_SetsNullSessionAndFailure_AndReleasesLease()
  {
    var ok = AlpmSession.TryAcquire("/dev/null/not/a/dir", "/dev/null/not/a/dir", out var failed, out var failure);

    using (failed)
    {
      Assert.False(ok);
      Assert.Null(failed);
      Assert.NotNull(failure);
      Assert.NotEqual(0, failure.NativeCode);
      Assert.NotEqual(AlpmFailureCode.UnknownNative, failure.Code);
    }

    var recovered = AlpmSession.TryAcquire(_root, _dbpath, out var session, out var nextFailure);
    Assert.True(recovered);
    Assert.NotNull(session);
    Assert.Null(nextFailure);
    session.Dispose();
  }

  [Fact]
  public void Acquire_WhenLeaseIsActive_ThrowsInvalidOperationException()
  {
    using var active = AlpmSession.Acquire(_root, _dbpath);

    Assert.Throws<InvalidOperationException>(() => AlpmSession.Acquire(_root, _dbpath));
  }

  [Fact]
  public void Acquire_InvalidPath_ThrowsAlpmException_AndReleasesLease()
  {
    Assert.Throws<AlpmException>(() => AlpmSession.Acquire("/dev/null/not/a/dir", "/dev/null/not/a/dir"));

    using var recovered = AlpmSession.Acquire(_root, _dbpath);
    Assert.False(recovered.Disposed);
  }
}
