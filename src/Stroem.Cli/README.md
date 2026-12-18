# CLI state services

`ProfileStore` owns the explicit selection. Pass a database path for isolated use, or omit it to use `stroem/state.db` under the per-user local application-data directory. A missing row is a missing selection. Product and supplier areas must be explicitly verified against the selected price area; changing an agreement requires clearing its start/fixed-price settings, and changing a grid requires clearing its customer group before saving new settings. Each replacement and its update timestamp are committed atomically. No location or credentials are stored.

Schema version 1 databases created by the unreleased preliminary implementation lack the application ownership marker and are rejected rather than adopted or reset. Use a new path; no automatic migration is provided.

`StroemService` composes Core with SQLite caching and a durable request handler. Pass the same path to both services (or null for the per-user default), an API base address and an anonymous HTTP transport. The service owns and disposes that transport. Supplier location lookups are not cached. Catalogue entries expire after 24 hours; price ranges expire after five minutes, and current prices no later than their active interval end (unknown or future intervals are not cached fresh). Results include fetch/expiry timestamps, source and cache-hit status.

Same-route dispatches are serialized through server feedback using a process-owned lock file beside the database; collaborating processes must use the same normalized absolute database path. Detected symbolic-link path components are rejected; hard-linked or other aliases are unsupported. Lock files must not be deleted while clients are running. Each transport is given a 100-second cancellation deadline; a transport that ignores cancellation keeps the lock until it actually returns. Every HTTP dispatch reserves a per-route slot in SQLite first. A failed dispatch retains its reservation. An exhausted local or persisted server deadline raises `RateLimitException` with the earliest retry time; it does not retry automatically. Core's independent in-process limiter remains enabled. Coordination covers processes using the same database, not other applications sharing the external IP; server feedback remains authoritative. Never bypass `StroemService` for CLI network calls.

## Noninteractive commands

All commands support `--database PATH` and `--json`. Use the same database path across invocations. Help and profile show/clear never make HTTP requests. Nested `--help` lists the applicable options.

```text
stroem companies search --area DK1 --search NRGi
stroem grid list
stroem grid find --postal-code 8000
stroem grid find --latitude 56.15 --longitude 10.2
stroem profile select --area DK1 --company EXACT-SLUG --product EXACT-ID --grid EXACT-ID
stroem profile show --json
stroem prices now
stroem prices today
stroem prices tomorrow --forecast --json
stroem prices range --from 2026-03-29T00:00:00+01:00 --to 2026-03-30T00:00:00+02:00 --json
stroem profile clear
```

Discovery never selects automatically. A complete selection requires explicit area/company/product/grid IDs. `--group` must belong to that grid. Location results are candidates only; an anonymously unsupported lookup can be replaced by `grid list` and manual `profile select --grid ID`. No location, API key or credentials are stored. Selecting locally does not change your real electricity contract.

Every selection is newly constructed from explicit arguments, validated against the full region catalogue and grid list, then atomically replaces the local profile. Omitting optional settings clears old ones. Signup-fixed agreements require your own `--fixed-price` (DKK/kWh **excluding VAT**) and `--agreement-start yyyy-MM-dd`. Period-fixed agreements use API period pricing without a customer override. Variable agreements reject fixed overrides. Missing/unknown agreement type metadata fails with guidance rather than guessing. A corrupt stored selection is not silently overwritten; inspect/recover it or explicitly clear it.

Prices use the saved complete profile, or clearly labeled **reference-only** DK1 prices (`--area DK2` is available without a profile). An explicit area conflicting with a saved profile fails; replace or clear the profile first. Today/tomorrow are Copenhagen calendar days, including 23/25-hour DST days. Range instants require offsets and use inclusive start, exclusive end. Full breakdowns preserve negative prices, unknown components, resolution and forecast flags. Missing future data is not invented. Prices are DKK/kWh with VAT labeled, **not fee-inclusive invoice totals**.

JSON success envelopes contain `data`, `selection`, `provenance`, `warnings` and `attribution`; price provenance also includes effective query options and range boundaries. JSON errors have those fields plus `error.message`, with a nonzero exit. `--help --json` wraps help text in the same envelope. Human output treats remote names as literal text, not Spectre markup. All data outputs credit Strømligning and link to https://stromligning.dk (CC BY-NC 4.0).

Errors do not retry automatically. Rate limiting reports the earliest retry instant, API 401 reports unsupported anonymous access without credential advice, and request timeouts explain the 100-second deadline. Ctrl-C cancels pending HTTP/lock waits and exits 130. The app factory accepts a fake transport, clock and text writers for fully offline command tests against temporary SQLite databases.
