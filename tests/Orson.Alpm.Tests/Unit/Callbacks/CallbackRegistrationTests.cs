using System.Runtime.InteropServices;
using Orson.Alpm.Bindings;
using Orson.Alpm.Tests.Fixtures;

namespace Orson.Alpm.Tests.Unit.Callbacks;

[Collection("AlpmSessionSerial")]
public sealed unsafe class CallbackRegistrationTests
{
  [Fact]
  public unsafe void InitialHandle_RegisterOnlyQuestionCallback()
  {
    using var env = new IsolatedAlpmEnvironment();
    var handle = env.AlpmSession.Handle;

    // Assert.Null and Assert.NotNull cannot be used on unmanaged function pointers (delegate*).
#pragma warning disable xUnit2024
    // ReSharper disable ConditionIsAlwaysTrueOrFalse
    Assert.True(NativeMethods.alpm_option_get_eventcb(handle) == null, "eventcb should not be registered initially");
    Assert.True(NativeMethods.alpm_option_get_fetchcb(handle) == null, "fetchcb should not be registered initially");
    Assert.True(NativeMethods.alpm_option_get_progresscb(handle) == null, "progresscb should not be registered initially");
    Assert.True(NativeMethods.alpm_option_get_dlcb(handle) == null, "dlcb should not be registered initially");
    Assert.True(NativeMethods.alpm_option_get_logcb(handle) == null, "logcb should not be registered initially");

    Assert.False(NativeMethods.alpm_option_get_questioncb(handle) == null, "questioncb should be registered initially");
    // ReSharper restore ConditionIsAlwaysTrueOrFalse
#pragma warning restore xUnit2024
  }

  [Fact]
  public unsafe void Handlers_RegisterWhenSet_AndUnregisterWhenNull()
  {
    using var env = new IsolatedAlpmEnvironment();
    var handle = env.AlpmSession.Handle;

    var cb = env.AlpmSession.Callbacks;
    Assert.Equal(LogLevel.Error | LogLevel.Warning, cb.EnabledLogLevels);

    // Assert.Null and Assert.NotNull cannot be used on unmanaged function pointers (delegate*).
#pragma warning disable xUnit2024
    // ReSharper disable ConditionIsAlwaysTrueOrFalse
    Assert.True(NativeMethods.alpm_option_get_eventcb(handle) == null);
    cb.EventHandler = _ => { };
    Assert.True(NativeMethods.alpm_option_get_eventcb(handle) != null);
    cb.EventHandler = null;
    Assert.True(NativeMethods.alpm_option_get_eventcb(handle) == null);

    Assert.True(NativeMethods.alpm_option_get_fetchcb(handle) == null);
    cb.FetchHandler = (_, _, _) => FetchResult.Success;
    Assert.True(NativeMethods.alpm_option_get_fetchcb(handle) != null);
    cb.FetchHandler = null;
    Assert.True(NativeMethods.alpm_option_get_fetchcb(handle) == null);

    Assert.True(NativeMethods.alpm_option_get_progresscb(handle) == null);
    cb.ProgressHandler = _ => { };
    Assert.True(NativeMethods.alpm_option_get_progresscb(handle) != null);
    cb.ProgressHandler = null;
    Assert.True(NativeMethods.alpm_option_get_progresscb(handle) == null);

    Assert.True(NativeMethods.alpm_option_get_dlcb(handle) == null);
    cb.DownloadHandler = (_, _) => { };
    Assert.True(NativeMethods.alpm_option_get_dlcb(handle) != null);
    cb.DownloadHandler = null;
    Assert.True(NativeMethods.alpm_option_get_dlcb(handle) == null);

    Assert.True(NativeMethods.alpm_option_get_logcb(handle) == null);
    cb.LogHandler = (_, _) => { };
    Assert.True(NativeMethods.alpm_option_get_logcb(handle) != null);
    cb.LogHandler = null;
    Assert.True(NativeMethods.alpm_option_get_logcb(handle) == null);
    // ReSharper restore ConditionIsAlwaysTrueOrFalse
#pragma warning restore xUnit2024
  }

  [Fact]
  public unsafe void ReentrancyGuard_EventContext_RoutesAndLeavesQuestionHandlerUnchanged()
  {
    using var environment = new IsolatedAlpmEnvironment();
    var callbacks = environment.AlpmSession.Callbacks;
    var observed = new List<Exception>();
    callbacks.HandlerException = observed.Add;
    callbacks.EventHandler = _ =>
      callbacks.OnPackageConflict = (ref PackageConflictQuestion _) => { };

    var native = stackalloc _alpm_event_t[1];
    native->type_ = _alpm_event_type_t.ALPM_EVENT_CHECKDEPS_START;

    callbacks.DispatchEvent(native);

    var exception = Assert.Single(observed);
    Assert.IsType<InvalidOperationException>(exception);
    Assert.Null(callbacks.OnPackageConflict);
  }

  [Fact]
  public void ReentrancyGuard_ProgressContext_RoutesAndLeavesLogLevelsUnchanged()
  {
    using var environment = new IsolatedAlpmEnvironment();
    var callbacks = environment.AlpmSession.Callbacks;
    var observed = new List<Exception>();
    var levels = callbacks.EnabledLogLevels;
    callbacks.HandlerException = observed.Add;
    callbacks.ProgressHandler = _ => callbacks.EnabledLogLevels = LogLevel.None;

    var packageName = NativeString.ToNative("orson-guard");
    try
    {
      callbacks.DispatchProgress(_alpm_progress_t.ALPM_PROGRESS_ADD_START, packageName, 0, 1, 2);
    }
    finally
    {
      NativeMemory.Free(packageName);
    }

    var exception = Assert.Single(observed);
    Assert.IsType<InvalidOperationException>(exception);
    Assert.Equal(levels, callbacks.EnabledLogLevels);
  }

  [Fact]
  public unsafe void ReentrancyGuard_DownloadContext_RoutesAndLeavesQuestionHandlerUnchanged()
  {
    using var environment = new IsolatedAlpmEnvironment();
    var callbacks = environment.AlpmSession.Callbacks;
    var observed = new List<Exception>();
    callbacks.HandlerException = observed.Add;
    callbacks.DownloadHandler = (_, _) =>
      callbacks.OnImportKey = (ref ImportKeyQuestion _) => { };

    var filename = NativeString.ToNative("orson-guard.pkg.tar.zst");
    var progress = stackalloc _alpm_download_event_progress_t[1];
    progress->downloaded = new CLong(1);
    progress->total = new CLong(2);
    try
    {
      callbacks.DispatchDownload(filename, _alpm_download_event_type_t.ALPM_DOWNLOAD_PROGRESS, progress);
    }
    finally
    {
      NativeMemory.Free(filename);
    }

    var exception = Assert.Single(observed);
    Assert.IsType<InvalidOperationException>(exception);
    Assert.Null(callbacks.OnImportKey);
  }

  [Fact]
  public unsafe void ReentrancyGuard_QuestionContext_RoutesAndLeavesHandlerUnchanged()
  {
    using var environment = new IsolatedAlpmEnvironment();
    var callbacks = environment.AlpmSession.Callbacks;
    var observed = new List<Exception>();
    callbacks.HandlerException = observed.Add;
    callbacks.OnInstallIgnorePackage = (ref InstallIgnorePackageQuestion _) =>
      callbacks.OnReplacePackage = (ref ReplacePackageQuestion _) => { };

    var question = new _alpm_question_t
    {
      type_ = _alpm_question_type_t.ALPM_QUESTION_INSTALL_IGNOREPKG
    };
    question.install_ignorepkg.pkg = null;

    var questionCallback = NativeMethods.alpm_option_get_questioncb(environment.AlpmSession.Handle);
    var questionContext = NativeMethods.alpm_option_get_questioncb_ctx(environment.AlpmSession.Handle);
    questionCallback(questionContext, &question);

    var exception = Assert.Single(observed);
    Assert.IsType<InvalidOperationException>(exception);
    Assert.Null(callbacks.OnReplacePackage);
  }

  [Fact]
  public unsafe void HandlerException_CanBeReplacedFromInsideAHandler()
  {
    using var environment = new IsolatedAlpmEnvironment();
    var callbacks = environment.AlpmSession.Callbacks;
    var first = new List<Exception>();
    var second = new List<Exception>();
    var replaceObserver = true;
    callbacks.HandlerException = first.Add;
    callbacks.EventHandler = _ =>
    {
      if (replaceObserver)
      {
        replaceObserver = false;
        callbacks.HandlerException = second.Add;
        return;
      }

      throw new InvalidOperationException("handler failed");
    };

    var native = stackalloc _alpm_event_t[1];
    native->type_ = _alpm_event_type_t.ALPM_EVENT_CHECKDEPS_START;

    callbacks.DispatchEvent(native);

    Assert.Empty(first);
    Assert.Empty(second);

    callbacks.DispatchEvent(native);

    Assert.Empty(first);
    var exception = Assert.Single(second);
    Assert.Equal("handler failed", exception.Message);
  }

  [Fact]
  public void DisposedHandle_ThrowsObjectDisposedException_WhenMutatingHandler()
  {
    var environment = new IsolatedAlpmEnvironment();
    var callback = environment.AlpmSession.Callbacks;
    environment.Dispose();

    Assert.Throws<ObjectDisposedException>(() => callback.EventHandler = _ => { });
    Assert.Throws<ObjectDisposedException>(() => callback.FetchHandler = (_, _, _) => FetchResult.Success);
    Assert.Throws<ObjectDisposedException>(() => callback.DownloadHandler = (_, _) => { });
    Assert.Throws<ObjectDisposedException>(() => callback.ProgressHandler = _ => { });
    Assert.Throws<ObjectDisposedException>(() => callback.LogHandler = (_, _) => { });
    Assert.Throws<ObjectDisposedException>(() => callback.EnabledLogLevels = LogLevel.Error);
  }

  [Fact]
  public void LeakedHandle_ThrowsAlpmLifetimeException_WhenMutatingHandler()
  {
    using var environment = new IsolatedAlpmEnvironment();
    var alpm = environment.AlpmSession;
    var callback = alpm.Callbacks;
    _ = alpm.BeginTransaction();
    alpm.CurrentTransaction = null; // hide transaction so alpm_release fails
    alpm.Dispose(); // alpm_release fails; _detached remains false, but root lifetime is invalidated

    Assert.Throws<AlpmLifetimeException>(() => callback.EventHandler = _ => { });
    Assert.Throws<AlpmLifetimeException>(() => callback.FetchHandler = (_, _, _) => FetchResult.Success);
    Assert.Throws<AlpmLifetimeException>(() => callback.DownloadHandler = (_, _) => { });
    Assert.Throws<AlpmLifetimeException>(() => callback.ProgressHandler = _ => { });
    Assert.Throws<AlpmLifetimeException>(() => callback.LogHandler = (_, _) => { });
    Assert.Throws<AlpmLifetimeException>(() => callback.EnabledLogLevels = LogLevel.Error);
  }
}
