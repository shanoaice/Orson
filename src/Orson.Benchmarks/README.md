# Orson.Benchmarks

BenchmarkDotNet suite for `Orson.Alpm`: it measures the cost model behind UTF-8 spans, lazy views,
eager managed snapshots, callback hot paths, and `AlpmList<T>` / `FileList` traversal.

## Requirements

- .NET 10 SDK.
- A C compiler available as `cc`; the callback log benchmark compiles a small `va_list` harness.
- A pacman database to measure against (any Arch-based host, or a copy of one). All benchmarks
  are **read-only**; they never modify the database. `NativeListScratchBenchmarks` is the
  exception: it builds native list nodes from plain integers, so it runs without a database.

By default the suite uses `/` and `/var/lib/pacman`. Point it elsewhere through the environment:

| Variable | Default | Meaning |
| :--- | :--- | :--- |
| `ORSON_BENCH_ROOT` | `/` | Root directory handed to libalpm |
| `ORSON_BENCH_DBPATH` | `/var/lib/pacman` | Pacman database path (`local/` + `sync/`) |

## Running

```sh
dotnet run -c Release --project src/Orson.Benchmarks -- --filter "*"
```

A single group, e.g. the cold-load ladder:

```sh
dotnet run -c Release --project src/Orson.Benchmarks -- --filter "*ColdLoad*"
```

Reports land in `BenchmarkDotNet.Artifacts/results/` (markdown, CSV, HTML).

## Benchmark groups

| Class | Question it answers |
| :--- | :--- |
| `WarmBulkBenchmarks` | What do UTF-8 spans, lazy views, upgrade checks, and eager snapshots cost purely in managed code during `pacman -Q`/`-Qs`/`-Ss`/`-Qu`-style scans? |
| `ColdLoadBenchmarks` | What does libalpm's lazy loading actually cost on first access (`INFRQ_BASE` -> `INFRQ_DESC` -> `INFRQ_FILES`)? |
| `ListTraversalBenchmarks` | What does streaming `AlpmList<Dependency>` or `FileList` cost compared to re-reading properties or calling `ToArray`? |
| `CallbackHotPathBenchmarks` | Do stateless events, repeated Progress callbacks, filtered debug logs, and pooled long log messages keep hot callback paths free of steady-state GC churn? |
| `NativeListScratchBenchmarks` | What does building a transient P/Invoke pointer list cost across `alpm_list_add`, arrays, `List<T>`, and `AlpmList<PackageView>`? |
| `NativeStringScratchBenchmarks` | What does stack-first `Utf8Buffer` save on `alpm_pkg_vercmp` compared to heap-allocated native strings? |
| `TrySeamBenchmarks` | What does the internal `Try*` seam save over exception unwinding on expected native failures? |

## Methodology

Two pitfalls dominate this benchmark space, and the suite is shaped around them:

1. **libalpm's lazy loads happen only once per package.** `LAZY_LOAD` parses `/desc`/`/files`
   when the field is first touched and never again, so a conventional warm-up silently measures
   the *cached* path. The warm group therefore forces every native load in `GlobalSetup` and
   reports strictly warm numbers, while the cold group hands each iteration a fresh libalpm handle
   (`IterationSetup` + `RunOncePerIteration`) to measure the first-touch parse ladder honestly.
2. **Single-shot timings are noise.** Everything runs under BenchmarkDotNet with warm-up and
   measured iterations, `MemoryDiagnoser` for allocations and GC counts, and ratios against a
   declared baseline.

Caveats: the cold group keeps the OS page cache warm, so its numbers isolate parse + allocation
cost rather than raw disk latency; absolute values are machine-dependent, so compare ratios rather
than milliseconds across machines.

## Notes

- `PackageSnapshot.cs` exposes the eager snapshot returned by `PackageView.ToSnapshot()`;
  the benchmarks here measure what it costs.
- `ListTraversalBenchmarks` picks whichever local packages have the most dependencies and the most files,
  so element counts vary between machines. It also doubles as a regression check for `AlpmList<T>.ToArray`.
