# Strømligning API — reconciled implementation research

Updated **2026-12-18** against captured OpenAPI 3.0 / API version 1.0.1 and
anonymous response evidence. Base origin: `https://stromligning.dk`; routes begin
`/api/`. This replaces the 2026-12-13 exploratory report in full. Its broad roadmap,
proposed `strom` commands, JSON profile, key tutorial, areas suggestion, speculative
schemas and “no examples live-tested” conclusion are **superseded**, not implementation
requirements. Actual executable/commands are documented in [README](README.md).

## 1. Evidence and anonymous support boundary

Exactly five GET routes are in scope: **companies, suppliers, suppliers/find, prices,
prices/now**. No authentication configuration or dependencies are implemented.
`/api/suppliers/areas` returned **401** anonymously and is excluded. Any 401 from any
route is an unsupported anonymous feature, never a credential prompt or invitation
to retry with a key. An OpenAPI listing is not proof of anonymous availability.

The table transcribes previously captured responses; **no new live requests** were
made for this documentation/packaging task. Times are UTC. Header columns are actual
`RateLimit-Limit / RateLimit-Remaining / RateLimit-Reset` values (reset in seconds).
All responses below had `Content-Type: application/json; charset=utf-8`.

| Retrieved UTC | Request path (GET) | Status | Limit / remaining / reset |
|---|---|---:|---|
| 2026-12-18T09:26:42.212642Z | `/api/companies?region=DK1&lean=true` | 200 | 15 / 14 / 198 |
| 2026-12-18T09:26:42.302096Z | `/api/suppliers` | 200 | 15 / 14 / 198 |
| 2026-12-18T09:26:42.377414Z | `/api/prices/now?priceArea=DK1` | 200 | 15 / 14 / 198 |
| 2026-12-18T09:26:42.450785Z | `/api/suppliers/areas` | **401 — excluded** | 1 / 0 / 198 |
| 2026-12-18T09:43:32.656473Z | `/api/suppliers/find?postalCode=2100` | 200 | 15 / 14 / 88 |
| 2026-12-18T09:43:32.728281Z | `/api/prices?priceArea=DK1&from=2026-12-17T00%3A00%3A00Z&to=2026-12-17T01%3A00%3A00Z&lean=true` | 200 | 15 / 14 / 88 |
| 2026-12-18T12:36:47.378248Z | `/api/companies?region=DK1&lean=false` | 200 | 15 / 14 / 493 |

Initial four response Date headers were `Fri, 18 Dec 2026 09:26:42 GMT`.
Additional/full-company captures record the retrieval timestamps above, not an
invented Date header. Additional and full-company requests explicitly record only
`User-Agent: StroemCLI-ContractVerification/0.1` and `Accept: application/json`, no
Authorization. Initial anonymous requests are recorded in `live-contract-requests.json`.
Evidence provenance: `openapi-20261218.json`, `live-contract-requests.json`,
`companies-live.json`, `suppliers-live.json`, `prices-now-live.json`,
`anonymous-additional-verification.json`, `suppliers-find-verified.json`,
`prices-range-verified.json`, and `companies-full-anonymous-verification.json`.
These are development verification records, not runtime files or a public API SLA.
Committed tests use small sanitized/synthetic offline fixtures; they do not depend
on operational records or a network service.

### Excluded operations

The original report inventoried 23 documented operations. That inventory did not
verify access or contracts. `/companies/find`, `/companies/csv`, `/recommendation`,
`/prices/production`, `/calculations/cost`, `/calculations/average`, dedicated
`/forecasts/latest` and `/forecasts/performance`, `/outlooks`, `/factors`,
`/scheduling/optimize`, and **all webhooks** (metadata/list/create/details/delete/logs)
are unimplemented and out of scope. `/forecasts` was mentioned in quota guidance,
not established as an independently usable route. Their anonymous availability,
authentication needs, detailed schemas and operational guarantees have **not** been
verified here; no broad claim about them follows from the five supported routes.
No protected area polygons, webhook setup, scheduling, production prices, calculations,
recommendations, meter readings, billing-account access or device control are included.

## 2. Catalogue, grid lookup and explicit local selection

- Company `slug` is the retailer identity; nested product `id` is the agreement sent
  as `productId`. Grid supplier `id` is separately sent as `supplierId`. Never guess
  IDs from display names or substitute a similarly named product.
- `/companies` uses `region=DK1|DK2`. Both `lean=true` and `lean=false` have anonymous
  200 evidence. CLI discovery/selection uses **full mode** for `fixedPriceKind`.
  Core exposes both lean and detailed methods; it projects known DTO fields rather
  than promising to retain the entire full commercial catalogue.
- Full metadata evidence includes period-fixed (`nrgi_kvartal`) and signup-fixed
  (`nrgi_fast`) products, `fixedPrice`, subscriptions/fees, payment type/frequency.
  `companies-full-metadata-subset.json` is explicitly a **derived subset**, not the
  full response; original `companies-full-verified.json` SHA-256 is
  `23b7a7221a1f0299ce7f8bd27e92282be5880424a356d02f311e05a6762fc2ff`.
  This is evidence for metadata distinctions, not a recommendation or user rate.
- Signup-fixed selection needs the customer's own ex-VAT `electricityPrice` and
  `agreementStart`; the advertised comparison value is not their locked rate.
  CLI variable/period-fixed selections reject a fixed override; unknown kind is
  rejected rather than inferred. Core options expose the wire inputs without
  claiming to validate an individual's contract eligibility.
- `/suppliers` includes `id`, `name`, `companyName`, `priceArea`, and optional customer
  groups with ID/name/default/description/subscription metadata. Default-group flags
  do not authorize silent CLI selection.
- `/suppliers/find` accepts **postalCode** OR **lat and long**. Postal lookup has the
  captured anonymous 200 above (Radius, DK2); coordinate parameter names/array shape
  are corroborated by the retrieved OpenAPI and integrations, not a separately
  captured coordinate live request in this evidence set. Do not invent its timestamp.
  OpenAPI says postcode results are ordered by share and coordinate lookup returns
  an array; neither ordering nor a unique match is treated as consent to select.
- CLI `grid find --postal-code ...` or `--latitude ... --longitude ...` shows candidates
  and does not persist location. Missing, ambiguous, failed or unsupported lookup
  has the manual fallback: `grid list`, then complete `profile select --grid ID` with
  exact company/product/area IDs verified against the invoice. Areas is never called.

SQLite holds the CLI's complete explicit local profile, names/IDs/area and optional
customer group/agreement start/fixed rate plus timestamps. A replacement must remain
compatible; failed validation preserves the old selection. There is no inferred
agreement, no JSON profile configuration and no real contract mutation. Missing
selection is reported explicitly; price calls are then regional reference data.

## 3. Prices, range semantics and optional fields

`/prices/now?priceArea=DK1` returned an object with `priceArea`, supplier/company
metadata and a **single `price` record**. The record's inner `price` contains
`value`, `vat`, `total`, `unit`; `details` contains electricity, surcharge,
transmission system/net tariff, electricity tax and distribution. The captured
record has `resolution: "15m"` and **no forecast flag**. Absence means unknown,
not false. Missing optional components remain unknown, not zero.

Full range responses use an object containing `prices[]`; lean ranges are arrays
of `{date, price: number, resolution, ...}`. Lean numeric price alone does not
establish full VAT/component semantics. Core keeps `LeanPrice` separate from full
`Value`, `Vat`, `Total`; CLI requests full prices and labels DKK/kWh ex/incl VAT.
`details` is retained as JSON; additional unknown DTO fields are not a promise of
raw-response preservation. Required malformed data produces an error.

Wire options exposed by Core: `priceArea`, `productId`, `supplierId`,
`customerGroupId`, `electricityPrice` (DKK/kWh ex VAT), `agreementStart` (yyyy-MM-dd),
`aggregation`, `forecast`; ranges also send `lean`, `from`, `to`. This describes the
client/OpenAPI surface, **not live verification of every combination or default**.
No `companyId` price parameter is substituted for `productId`.

**Empirical boundary:** the captured 00:00–01:00 UTC lean range returned five 15-minute
starts: 00:00, 00:15, 00:30, 00:45, **01:00**. Thus `to` is inclusive for that sample.
Core deliberately sends the requested end and filters records to **[start,end)**,
so a one-hour consumer range contains four rows. Explicit CLI timestamps must include
UTC/offsets. Today/tomorrow helpers construct Europe/Copenhagen calendar midnights,
then convert to UTC; DST days can be 23/25 hours, not always 24.

Preserve negative values, actual resolution, forecast true/false/**unknown**, units
and UTC interval identity. No forecast flag is converted into confirmed status.
Forecast inclusion is opt-in in the CLI via `--forecast`; it does not call dedicated
forecast routes. Tomorrow's confirmed prices may be unavailable; an empty response
is reported honestly with a warning and no inferred values. Publication time,
forecast horizon, earliest historical retention, maximum query duration, completeness,
historical discount eligibility and special VAT/tax handling are **not guaranteed**.
The earlier suggested date-inclusive CLI, analytics/cheapest-window commands and
invoice-cost estimates were proposals and are not implemented.

Catalogue subscriptions/payment fees and a per-kWh total are not the same thing.
Results do not establish an invoice-inclusive total, actual consumption, historical
bill or that today's advertised agreement terms applied in the past. Meter-data,
Eloverblik and alternative market-data integrations are outside this repository's scope.

## 4. Quotas, errors, cache and ownership

Captured successful requests show limit 15 and relative-seconds reset headers, in
line with documented clock quarter-hour windows (:00/:15/:30/:45). The protected areas
response shows limit **1**, so the general table is not an entitlement to call it.
Anonymous quotas are IP-shared. Core implements conservative per-route in-process
15/quarter-hour safety, observes `RateLimit-Remaining`, `RateLimit-Reset` and
`Retry-After`, and allows cancellation while waiting for permission to send.
HTTP **429** throws a retry-deadline exception without automatically retrying.
Server remaining/reset is authoritative; no identity rotation or retry storm.

CLI owns all SQLite persistence/cache and cross-process route coordination. Core
has no SQLite/Spectre/auth package or CLI dependency. CLI catalogue/grid cache TTL is
24 hours, ranges five minutes, and current-price TTL ends at the known interval
boundary (maximum 15 minutes). Unknown resolution is not reused as fresh. Keys cover
all effective price options, including forecast, and separate lean/full catalogues.
Location lookup is not cached. CLI profile show/clear is offline. Separate databases
and external IP-sharing clients remain outside the local coordinator's control.

All 401 responses are unsupported features, not login failures to remedy with a key.
Other HTTP/malformed/network failures produce understandable nonzero CLI errors;
JSON contains one attributed envelope and an error message. Success is exit 0,
errors 1, user cancellation 130. Empty future ranges warn but currently exit 0.
No legacy proposed six-code exit scheme is implemented. No blanket retry is added.

## 5. License and provenance

The repository's **source code is MIT** (2026 chrisahx); upstream **API and data are
CC BY-NC 4.0**, not relicensed by the source/package license. The retrieved official
OpenAPI terms require non-commercial use without a commercial agreement, visible
attribution near published data, a clickable link online, and attribution retained
when sharing/exporting. CLI human/JSON output includes Strømligning/source/license.
Commercial products, monetization and internal business use require written permission
from `info@stromligning.dk`; check current upstream terms before downstream use.

Official sources: [API documentation](https://stromligning.dk/api/docs/),
[API overview](https://stromligning.dk/artikler/elpris-api),
[license](https://creativecommons.org/licenses/by-nc/4.0/).
The original exploratory report also consulted
[pyStromligning](https://github.com/MTrab/pyStromligning),
[Shelly examples](https://shelly.guide/da/scripting/live-electricity-prices/),
[evcc](https://docs.evcc.io/en/tariffs/stromligning/) and
[Home Assistant integration](https://github.com/MTrab/stromligning).
Integration-specific credential requirements do not establish this client's auth
contract. Official schemas plus captured anonymous responses take precedence over
integration assumptions; unobserved combinations remain unverified. All ongoing
tests/smokes are offline, not repeated live quota-consuming probes.
