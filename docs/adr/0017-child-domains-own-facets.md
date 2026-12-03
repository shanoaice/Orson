# A child lifetime domain owns facets, and a stamp stays two levels deep

---
status: accepted
---

Some resources have parts that are released independently of the resource itself. `alpm_db_update`
clears a sync database's package and group caches without freeing the database handle. A
transaction's `Prepare` rewrites `trans->remove` and frees the entries it drops without releasing
the transaction. A view taken before one of those calls walks memory libalpm has already freed or
replaced. Invalidating the whole resource domain instead would also retire every unrelated view
issued from it - every package view of a database that is only refreshing its cache, or every
added-package view of a transaction that is only preparing a removal.

The decision is that such a part is a **facet**: a child domain in its own right, owned by the
domain of the resource it belongs to, and retired by the operation that releases it. The database's
package cache and the transaction's removed-package list are the facets. A facet is issued by
`ChildLifetime.Facet`, retired by `InvalidateFacet`, and cascaded into when its owner is
invalidated.

Not every independently released list needs a facet. When the accessor can copy the list out before
it returns, no view survives the native call, and the wrapper returns a managed snapshot instead.
The sync-database list, a database's server and cache-server lists, and a transaction's
added-package list use this shape. They retain no native pointer, so there is nothing to invalidate.
A facet is for a list whose **elements** still borrow native memory and whose native list is
replaced or freed by an operation the caller can invoke later.

The stamp stays two levels deep. A facet's stamp records the facet and the session root, exactly as
a child domain's stamp records the domain and the root. It does not record the owner, because the
owner's invalidation cascades into the facet and the root comparison already covers the session.
Invalidating the package cache therefore costs one increment, and checking a package-cache view
still costs two integer comparisons. When the resource itself goes away, `ChildLifetime.Invalidate`
retires every facet before the caller frees the native memory, so no facet outlives the memory it
describes. The facet is drawn below its owner because that is where its memory comes from, not
because a check walks through the owner.

Facets are stored in a lazily allocated array indexed by `LifetimeFacet`. The enum's values are
array indexes, not identities: they stay dense and zero-based, and `Count` stays last. Reordering is
safe because every call site names its member; a value at or beyond `Count` raises
`IndexOutOfRangeException` instead of silently addressing another facet. Adding a facet therefore
costs an enum member, the facet passed at the read site, and `InvalidateFacet` at the write site. It
adds no field to the type, does not touch the release path, and does not affect the handle registry.

## Considered Options

**A third stamp level.** Give every child domain a fixed slot for its owner, so a stamp compares the
root, the owner, and the resource. That is 48 bytes instead of 32 for *every* view, and a third
comparison on *every* check, including the package views that have no facet beneath them. It also
makes the depth a choice this library makes rather than a fact it reports, while every facet that
remains hangs below a database or transaction domain and is covered by that owner's cascade.

**A token chain.** Each stamp holds its ancestor chain and walks it. This was the previous design,
and it was replaced deliberately: it allocates once per view, and `GetPackageCache` issues one view
per package.

**A registry keyed by (handle, facet).** The root would hold one entry per facet. Releasing a
database would then have to invalidate a group of entries, which is a second invalidation path that
is easy to forget and hard to test. The array hangs the facets off the domain they belong to, so the
release path is the same code that already retires the domain.

**A keyed collection inside the child domain.** A dictionary costs an allocation and a hash lookup
per read, for at most a handful of entries. A separate `FacetSet` class adds a layer of indirection
and an allocation for the same reason.

## Consequences

- A read path calls `Lifetime.Facet`; a write path calls `Lifetime.InvalidateFacet`. A view taken
  before the write reports the write through `AlpmLifetimeException`. Invalidation stays narrow: a
  database that refreshes its package cache keeps its wrapper and its server-list snapshots usable,
  and a transaction that prepares retires its captured removed-package views while leaving
  added-package snapshots readable.
- Snapshot accessors allocate a managed array and copy the values out. That is the deliberate price
  of removing a lifetime dependency from a cold list accessor; ADR 0020's tiering decides whether a
  particular accessor may pay it.
- Each child domain costs one reference (null until a facet is issued), one array per domain that
  issues facets, and one small object per facet. A facet call is one array index; an invalidation of
  a domain without facets is one null check.
- Facets are created and retired on the session thread. The only cross-thread invalidation is the
  root's, which does not cascade: a dead root retires facet stamps through the root comparison, and a
  dead child domain refuses to issue a new facet.
- A facet that is never requested is never allocated, so a domain that does not need one pays only
  the reference.
