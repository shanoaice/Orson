# Handoff: Evaluating a `static abstract` Native Factory Interface

Date: 2026-11-27

## Context

Borrowed and materialized native lists currently pass an explicit function pointer (`delegate*<void*, T>` or `delegate*<void*, TState, T>`) at construction time:

- `NativeListMarshal.MaterializeAndFree<T>(_alpm_list_t* list, delegate*<void*, T> factory, ...)` for self-contained managed snapshots (`Conflict`, `FileConflict`, `MissingDependency`, `PackageFile`, and `AlpmStringList.TakeOwned`).
- `AlpmList<T>.Borrow(_alpm_list_t* list, delegate*<void*, Lifetime, T> factory, Lifetime lifetime)` for lazy borrowed views (`PackageView`, `Group`, `Dependency`, `BackupEntry`, `AlpmStringList`).

An alternative is moving the factory contract onto an interface with a `static abstract` method (C# interfaces support `static abstract` methods or properties, not fields), e.g.:

```csharp
internal interface INativeElementFactory<out TSelf>
{
  static abstract unsafe TSelf CreateFromNative(void* ptr);
}
```

## Evaluation Summary

### 1. Good fit: `NativeListMarshal.MaterializeAndFree<T>` for owned snapshot types

`NativeListMarshal` is `internal`, and every non-string snapshot type (`Conflict`, `FileConflict`, `MissingDependency`, `PackageFile`) is owned by this assembly, requires no `Lifetime` or external registry, and has one canonical native representation.

- Call sites drop the repeated `&Type.Factory` argument (`MaterializeAndFree<MissingDependency>(result, ...)`).
- For value-type snapshots (`PackageFile`), the JIT specializes the generic method and can inline `T.CreateFromNative` directly, eliminating the indirect `calli` through `delegate*`.
- Keeping the explicit `delegate*` overloads remains necessary for `string` (`AlpmStringList.TakeOwned`) and context-passing callers (`Database.TrySearch`, `Group.FindPackages`).

### 2. Poor fit: `AlpmList<T>` (`Borrow`)

Applying a `static abstract` constraint to `AlpmList<T>` hits four structural blockers:

1. **`System.String` cannot implement an internal interface.** `AlpmStringList` inherits `AlpmList<string>`. Requiring `where T : INativeElementFactory<T>` on `AlpmList<T>` forces either a string wrapper type, duplicating `AlpmList<T>` for strings, or keeping a `delegate*` fallback path anyway.
2. **Public vs. internal accessibility mismatch.** `AlpmList<T>` is `public`, whereas `void*` and `Lifetime` are `internal` (ADR 0006 forbids exposing binding-layer primitives publicly). Putting a `where T : I...` constraint on `AlpmList<T>` leaks the contract into the public API. Putting it only on `internal static Borrow<T>` and `AlpmBorrowedList<T>` leaves `AlpmList<T>.Enumerator.MoveNext()` and `ToArray()` on the public base class unable to call the static abstract member directly—they must still dispatch via `delegate*` or a `virtual` override, losing the direct-call benefit.
3. **Multiple factories for the same `T`.** `PackageView` has both a shared-domain factory (`PackageView.Factory`) and a per-element owning-database resolver (`Group.FindPackages`), so a single per-type contract cannot cover both.
4. **Stateless signature constraint.** A fixed `(void*, Lifetime)` interface method cannot carry external state such as `SyncDatabaseRegistry` or `AlpmList<Database>`, which previously pushed handle-registry state onto `RootLifetime`.

## Recommended Scope If Adopted

- Keep `AlpmList<T>` on explicit `delegate*` factories plus `virtual CreateElement(void* data)` overrides for specialized subclasses such as `SyncDatabaseList`.
- Restrict any future `static abstract` refactor to `NativeListMarshal.MaterializeAndFree<T>(...)` for assembly-owned snapshot types (`Conflict`, `FileConflict`, `MissingDependency`, `PackageFile`), keeping `MaterializeAndFree<T>(list, delegate*<void*, T>, ...)` for `string` and `MaterializeAndFree<T, TState>(list, delegate*<void*, TState, T>, state, ...)` for contextual callers.
- Verify no `PublicAPI.*.txt` changes and confirm `GcAnchorAuditTests` passes with any updated `NeedsReview` method names.
