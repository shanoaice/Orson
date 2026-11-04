# Upgrade Question Context and UI Pitfalls

This report explains why `libalpm` upgrade questions lack dependency provenance, documents the hazards of inspecting `Orson.Alpm` inside callbacks, and defines a safe pattern for an informed UI.

---

## 1. Why `libalpm` Leaves the UI Guessing

### 1.1 Inherent Solver Constraints

- Dependency resolution (3-SAT) searches for a valid package graph; before it completes, the final change set does not exist yet.
- Multiple packages in the same transaction can require the same virtual capability (`wayland-compositor`, `jdk-openjdk`). The "cause" of a choice can be a chain or set of packages rather than one edge.
- Interactive prompts inside a recursive search clash with backtracking because the solver pauses with a half-built plan.

### 1.2 Specific `libalpm` Design Limitations

Unlike modern solvers (`libsolv`, PubGrub in `uv`/`cargo`) that solve purely in memory and produce a provenance tree before prompting, `libalpm` drops causality at the API boundary:

1. **Missing requester in `SelectProvider`:** In `deps.c` (`_alpm_resolvedeps`), `libalpm` holds the requiring package `pkg` on the C stack and even logs `"pulling dependency %s (needed by %s)"` after resolution. Yet it calls `resolvedep(handle, missdep, ...)` without passing `pkg`, so `alpm_question_select_provider_t` carries only `depend` and `providers`.
2. **No backtracking or conflict derivation:** `resolvedep` runs a greedy, non-backtracking DFS. Causality metadata (`target`, `causingpkg`) exists only on failure via `alpm_depmissing_t`.
3. **Imperative mutation inside `alpm_trans_prepare`:** `_alpm_sync_prepare` (`sync.c`) mutates `trans->add`, `spkg->removes`, and `pkg->reason` directly on sync-database package structs while firing `QUESTION(...)` mid-loop. Newly pulled dependencies stay in a C local list (`resolved`) until `trans->add` is replaced later in prepare.

---

## 2. Hazards When Querying State During Questions

### 2.1 `Orson.Alpm` Bugs to Watch For

1. **`Transaction.AddedPackages` and `RemovedPackages` invalidation across `Prepare()` and callbacks:**
   - `alpm_trans_prepare` (`trans.c`), `_alpm_sync_prepare` (`sync.c`), and `_alpm_remove_prepare` (`remove.c`) free and replace `trans->add` and `trans->remove` in place.
   - **Rule:** Never retain an `AlpmList<PackageView>` from `AddedPackages` or `RemovedPackages` across `AddPackage`, `RemovePackage`, `SystemUpgrade`, `Prepare()`, or callback boundaries; always call `.ToArray()` before continuing.
   - **Guarded by `Orson.Alpm`:** Both properties ([Transaction.cs](../src/Orson.Alpm/Transaction.cs#L294-L336)) now borrow under `LifetimeFacet.TransactionAddedPackages` / `TransactionRemovedPackages`, which retire on those mutations and at callback exit (`AlpmLifetimeException`).

2. **Recursive `QuestionAgent` re-entry via `ResolveDependency`:**
   - `AlpmSession.ResolveDependency` ([AlpmSession.cs](../src/Orson.Alpm/AlpmSession.cs#L491-L513)) calls `alpm_find_dbs_satisfier`, which invokes `resolvedep(..., prompt = 1)`. Calling it inside a question handler can recursively fire `OnInstallIgnorePackage` or `OnSelectProvider`.
   - **Guarded by `Orson.Alpm`:** `ALPM_QUESTION_CONFLICT_PKG` ([AlpmCallbacks.Questions.cs](../src/Orson.Alpm/Events/AlpmCallbacks.Questions.cs#L79-L100)) now isolates nested conflict frames so an inner conflict prompt cannot retire an outer prompt's `Package1`/`Package2` views early, though recursive UI prompts remain undesirable.

### 2.2 `libalpm` State and Error Traps

1. **Incomplete `AddedPackages` mid-question:**
   - During `OnSelectProvider`, `tx.AddedPackages` holds only top-level targets (`SystemUpgrade` / `AddPackage`). Transitive dependencies pulled so far sit in the local `resolved` list in C (`sync.c`).
   - During `OnReplacePackage`, `alpm_sync_sysupgrade` is still building `trans->add` and has not joined the current loop's `replacers` yet.

2. **`GetRequiredBy()` misleads on sync candidates:**
   - On sync packages (such as `SelectProviderQuestion.Providers`), `PackageView.GetRequiredBy()` calls `alpm_pkg_compute_requiredby`, which scans **every package across all registered sync databases** (`package.c`) and loads unloaded sync caches. It does not isolate transaction requesters.

3. **`pm_errno` clobbering in `CorruptedPackageQuestion`:**
   - `PackageView`, `Database`, and `AlpmSession` read operations reset `handle->pm_errno = ALPM_ERR_OK` (`package.c`, `db.c`).
   - `SelectProvider`, `ReplacePackage`, `PackageConflict`, `InstallIgnorePackage`, and `RemoveUnresolvablePackages` do not rely on `pm_errno` surviving across `QUESTION(...)`.
   - However, `check_validity` (`sync.c`) inspects `handle->pm_errno == ALPM_ERR_OK` after `ALPM_QUESTION_CORRUPTED_PKG`, converting `ALPM_ERR_PKG_INVALID_CHECKSUM` or `ALPM_ERR_PKG_INVALID_SIG` into generic `ALPM_ERR_PKG_INVALID`. Avoid `Orson.Alpm` queries inside `OnCorruptedPackage`.

### 2.3 Async UI Blocking and Threading Trap

`QuestionAgent` blocks `libalpm`'s OS thread until the handler sets an answer and returns ([ACTORS.md](../src/Orson.Alpm.FSharp/ACTORS.md)).

- A UI modal cannot post inspection queries back onto an `AlpmWorker` actor queue while that worker thread is blocked inside `QuestionAgent` (deadlock).
- The UI thread cannot touch `AlpmSession`, `Database`, or `PackageView` directly while `QuestionAgent` is paused (single-thread violation).

---

## 3. Safe UI Pattern for Informed Prompts

1. **Pre-diff upgrades before calling `Prepare()`:**
   - Right after `tx.SystemUpgrade()`, materialize `var targets = tx.AddedPackages.ToArray()`.
   - Compare each target's `Depends` against `localDb.GetPackage(pkg.Name)?.Depends` to build an upfront map of added or tightened requirements (for example, new dependency `B`, or bumped constraint `foo >= 2.0`).

2. **Resolve question provenance synchronously on the callback thread:**
   - Inside `OnSelectProvider` (or `OnReplacePackage` / `OnPackageConflict`), trace `q.DependencyName` synchronously on `libalpm`'s thread **before** waking the UI modal.
   - Match `Depends` directly or run a breadth-first walk from `targets` through `SyncDatabases` using pure `PackageView` metadata, [PackageView.FindSatisfier](../src/Orson.Alpm/Package/PackageView.cs#L529-L552) (`alpm_find_satisfier`, non-prompting), or [AlpmSession.CheckDependencies](../src/Orson.Alpm/AlpmSession.cs#L445-L461) (`alpm_checkdeps`, non-prompting). Do not call `ResolveDependency`.
   - Snapshot candidate `PackageView`s with `ToSnapshot()` and pass pure managed strings/snapshots to the UI dialog.

3. **Pair provenance with native selection signals:**
   - Display the recovered path (`upgraded-pkg -> intermediate-dep -> DependencyName`) alongside the repository default (`use_index = 0`) and local-stack matching badges defined in [GUI Interface Considerations](./gui-interface-considerations.md#L59-L86).

---

## 4. See Also

- [GUI Interface Considerations](./gui-interface-considerations.md)
- [Orson.Alpm Async Worker & GUI/TUI Host Design](../src/Orson.Alpm.FSharp/ACTORS.md)
- [ADR 0011: Sessions are Single-Threaded](../docs/adr/0011-sessions-are-single-threaded.md)
