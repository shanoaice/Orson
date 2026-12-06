<!-- markdownlint-disable MD024 -->
# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Common Changelog](https://common-changelog.org/), and this project adheres to [Semantic Versioning](https://semver.org/).

## [0.3.0] - 2026-12-05

### Changed

- **Breaking:** replace confusing half-snapshot `Group` with pure `GroupView` and move cross-database lookup to `AlpmSession.FindGroupPackages` ([`4a3a7fb`](https://github.com/shanoaice/Orson/commit/4a3a7fb05d1ec45fc3ed460746050e9c6320beca))
- **Breaking:** replace `Package` with zero-allocation `PackageView`, `LoadedPackage`, and `IPackageMetadata` types, and make `PackageSnapshot` construction internal ([`ddcbb60`](https://github.com/shanoaice/Orson/commit/ddcbb6033bb431cc10adeebbd6e932f4079d634b), [`b70ba76`](https://github.com/shanoaice/Orson/commit/b70ba76ad1dbb50b4ea74416a47554a423ef9232))
- **Breaking:** split `Database` into `LocalDatabase` and `SyncDatabase` to separate local and sync database capabilities ([`c6ec20a`](https://github.com/shanoaice/Orson/commit/c6ec20add28feef41ec230ea637ca12b271437be))
- **Breaking:** replace `new AlpmSession(root, dbpath)` with `AlpmSession.Acquire(root, dbpath)` enforcing an exclusive process lease to protect against process-wide `static` libalpm internal states ([`7c313ed`](https://github.com/shanoaice/Orson/commit/7c313edeaf9ca057bd1f53a46964e5c762aa3291), [`26f0ef4`](https://github.com/shanoaice/Orson/commit/26f0ef48c7ab7df8e3fe121ed9178f65ef87d7c7), [`1eae407`](https://github.com/shanoaice/Orson/commit/1eae407f31261f7ae0aa2904b41951ffda59c9c2))
- **Breaking:** throw `InvalidOperationException` from `AlpmSession.BeginTransaction` when a transaction is already active ([`450c103`](https://github.com/shanoaice/Orson/commit/450c103845a7e774b5f0bd615594e0af1cf455e2))
- **Breaking:** replace `AlpmCallbacks.QuestionHandler` and `AlpmQuestion` with `ref struct` question payloads and dedicated `On*` handlers ([`bf0c47b`](https://github.com/shanoaice/Orson/commit/bf0c47b366ceb5975aac3c7d7d9a8208cedfb30e))
- **Breaking:** convert `AlpmDownloadEvent` payloads to value types (`DownloadInit`, `DownloadProgress`, `DownloadRetry`, `DownloadCompleted`) and change `AlpmCallbacks.LogHandler` to `LogMessageHandler` with callback-scoped UTF-8 spans ([`f9ed0f2`](https://github.com/shanoaice/Orson/commit/f9ed0f2f1f5269b273597544c778c2effa6487d1), [`8a290cd`](https://github.com/shanoaice/Orson/commit/8a290cdcd2e6581c848d1007d1b02642f6b577a1))
- **Breaking:** convert `PackageVersion` to a `readonly struct` with inline UTF-8 small-buffer storage and `ISpanFormattable`/`IUtf8SpanFormattable` support ([`1049f27`](https://github.com/shanoaice/Orson/commit/1049f275d8210b20840c08837f8f317804780620))
- **Breaking:** return copied `IReadOnlyList<T>` snapshots from `AlpmSession.GetSyncDatabases`, `SyncDatabase.Servers`, `SyncDatabase.CacheServers`, `Transaction.AddedPackages`, `Transaction.RemovedPackages`, and question package lists ([`12a1496`](https://github.com/shanoaice/Orson/commit/12a149682733a102daab41ba9309e74f6c817619), [`11b0c43`](https://github.com/shanoaice/Orson/commit/11b0c43df2a0c880069567caae30f5cab189e7a0))
- **Breaking:** require `IReadOnlyCollection<T>` instead of `IEnumerable<T>` on multi-pass collection parameters and implement `IReadOnlyCollection<T>` on `AlpmOptionList` ([`95e0600`](https://github.com/shanoaice/Orson/commit/95e060094ada412af929fb6a8384bdc7f40562de), [`5e80054`](https://github.com/shanoaice/Orson/commit/5e800544a3f3fc493d07d1ad8cd3311847fd1200))
- Align `AlpmList<T>.Enumerator` and `FileList.Enumerator` with BCL enumerator semantics and cache resolved list elements ([`209ef42`](https://github.com/shanoaice/Orson/commit/209ef42a5ce596a65c07926cbcb07e588e0eba37), [`8d71152`](https://github.com/shanoaice/Orson/commit/8d7115215509941a4512c3e426ca85e60982acb2))
- Replace native list marshalling with stack-first transient allocators, span/list fast paths, exact-sized snapshot arrays, and stack-allocated initialization `errno` ([`d7947ee`](https://github.com/shanoaice/Orson/commit/d7947ee503010dd57199cb7ae755568cd5cfbc11), [`4e10e6c`](https://github.com/shanoaice/Orson/commit/4e10e6c2e82f17d85fb89e6f87588146f147cf60), [`f537c91`](https://github.com/shanoaice/Orson/commit/f537c914960fa852f7f98ac72eed1670e1a40304), [`ade520f`](https://github.com/shanoaice/Orson/commit/ade520f1e06561d21a44b0337a2b867f1845bcfc))

### Added

- Add `PackageView.NameUtf8`, `PackageView.VersionUtf8`, `PackageView.DescriptionUtf8`, and `GroupView.NameUtf8` zero-allocation UTF-8 span properties ([`ddcbb60`](https://github.com/shanoaice/Orson/commit/ddcbb6033bb431cc10adeebbd6e932f4079d634b), [`4a3a7fb`](https://github.com/shanoaice/Orson/commit/4a3a7fb05d1ec45fc3ed460746050e9c6320beca))
- Add `FileList.ToArray()` to copy borrowed package file lists into detached managed arrays ([`33d4c74`](https://github.com/shanoaice/Orson/commit/33d4c74573e53d2293e2bfa2c05acb7e7be17154))
- Add `AlpmCallbacks.EnabledLogLevels` filtering (defaulting to `LogLevel.Error | LogLevel.Warning`) and reentrancy guards preventing handler mutation inside active callbacks ([`f9ed0f2`](https://github.com/shanoaice/Orson/commit/f9ed0f2f1f5269b273597544c778c2effa6487d1))
- Add `TransactionPlan` domain types in `Orson.Alpm.FSharp` ([`cad3c37`](https://github.com/shanoaice/Orson/commit/cad3c37733eb676d3ad7ddae331f19099c8c0b12))
- Add consumer lifetime and ownership guide and consolidate DocFX documentation ([`7381e09`](https://github.com/shanoaice/Orson/commit/7381e099c0e299a855439661ce003aa711c25d8b), [`21364ac`](https://github.com/shanoaice/Orson/commit/21364ac8ccb85b7873c695f1b1b375ecebfbacc1))

### Removed

- **Breaking:** remove public parameterless `AlpmStringList()` constructor and disallow null lifetime parameters ([`b25cea6`](https://github.com/shanoaice/Orson/commit/b25cea6abb60c69ad08c07aac2c449d7eb45b839))

### Fixed

- Retire local database and transaction child lifetime domains before `Transaction.Commit` to prevent use-after-free during commit callbacks ([`16f5c96`](https://github.com/shanoaice/Orson/commit/16f5c96f5e7f6d34156962682f6f05dbd5e8f417))
- Isolate nested `PackageConflictQuestion` lifetime frames during recursive conflict prompts ([`5e91531`](https://github.com/shanoaice/Orson/commit/5e915318d6e1ba0cabea1a11f0d59e65749f74fe))
- Guard `Transaction.AddedPackages` and `Transaction.RemovedPackages` lifetime domains and read failing package names only on failure ([`5736294`](https://github.com/shanoaice/Orson/commit/57362941153784f07e2f0ad53e2cf27024c7a220), [`b7d7148`](https://github.com/shanoaice/Orson/commit/b7d714852acdb164706210f64ea6e027c0d3462c))
- Guard `LoadedPackage.View` against accessing a disposed or transferred package ([`e993cc4`](https://github.com/shanoaice/Orson/commit/e993cc426f1a3dceb7f8b787158648dd2b0b3d0e))
- Return `null` from `PackageView.GetSignature()` when no signature is present and preserve `WrongArguments` errno in `PackageView.SetReason()` ([`33d4c74`](https://github.com/shanoaice/Orson/commit/33d4c74573e53d2293e2bfa2c05acb7e7be17154))
- Resolve libc `free` globally for `UnmanagedDestructors` ([`f8fd34b`](https://github.com/shanoaice/Orson/commit/f8fd34b29ad1493b17e18e56d4aed8cc28114539))

## [0.2.1] - 2026-11-09

### Added

- Add dynamic P/Invoke extensions for CachyOS `libalpm` fork features ([`6837a44`](https://github.com/shanoaice/Orson/commit/6837a44198774753bda577ad531f6d21dd6835e8))

## [0.2.0-preview.1] - 2026-11-06

### Removed

- **Breaking:** remove unmerged upstream network sandbox options (`AlpmOptions.Sandbox`) to align with canonical Arch Linux `libalpm` ([`be37ab3`](https://github.com/shanoaice/Orson/commit/be37ab35198d67f27bad35b1bbb51f37f215d9b6))

## [0.1.0-preview.1] - 2026-11-06

### _First release._

[0.3.0]: https://github.com/shanoaice/Orson/compare/v0.2.1...v0.3.0
[0.2.1]: https://github.com/shanoaice/Orson/compare/v0.2.0-preview.1...v0.2.1
[0.2.0-preview.1]: https://github.com/shanoaice/Orson/compare/v0.1.0-preview.1...v0.2.0-preview.1
[0.1.0-preview.1]: https://github.com/shanoaice/Orson/releases/tag/v0.1.0-preview.1
