# Stroem CLI data and field reference

These are modeled fields emitted by `stroem --json`, not the complete upstream API. JSON uses camelCase. Preserve nulls as unknown and IDs as opaque strings. Do not infer units or enum values for metadata whose semantics are not established below.

## Envelope and relationships

| Field | Meaning |
| --- | --- |
| `data` | Command payload: discovery/price array, profile object or null, or help `{text}`. Even `prices now` returns an array. |
| `selection` | Saved profile applied to price results; profile commands also return it here. Null for discovery, no selection, or errors. A discovery envelope's null selection does not prove no profile exists. |
| `provenance` | Source, cache/fetch metadata or local update metadata; shape varies by command. |
| `warnings[]` | Human-readable caveats, including reference-only prices, missing prices and invoice limitations. |
| `attribution` | Strømligning source/link/license attribution; retain with transformed data. |
| `error.message` | Present on failure with null data. No stable structured error code is exposed. |

Relationships:

- Company `slug` → profile `companySlug` and `profile select --company`.
- Company `products[].id` → profile `productId` and `--product`.
- Grid supplier `id` → profile `supplierId` and `--grid`.
- Grid `customerGroups[].id` → profile `customerGroup` and `--group`.
- Profile `priceArea` must match verified `productArea` and `supplierArea` (`DK1` or `DK2`).
- Effective price query `customerGroupId` corresponds to profile `customerGroup`; `electricityPrice` corresponds to profile `fixedPrice`. Similar names are not interchangeable CLI flags.

## Companies and agreements

Command: `companies search [--area DK1|DK2] [--search TEXT]`.

| Fields | Available information |
| --- | --- |
| `slug`, `name` | Company identity and display name. |
| `products[]` | Agreements belonging to this company that match the local filter. Companies with no matching products are omitted. |
| `products[].id`, `name` | Exact agreement ID and display name. |
| `products[].productType` | Reported agreement type. |
| `products[].paymentType`, `paymentFrequency` | Optional payment metadata; not bill totals. |
| `products[].fixedPriceKind` | Fixed-pricing classification from the full catalogue, used to validate selection. Unknown classification must not be guessed. |

Search matches company slug/name or product ID/name, case-insensitively. A matching company includes its products; a product-only match may return only some products. No `--search` means all modeled agreements for the requested area. The catalogue payload does not expose a customer-specific locked signup rate or a complete invoice-cost model.

## Distribution-grid suppliers

Commands: `grid list`, `grid find`.

| Fields | Available information |
| --- | --- |
| `id`, `name`, `companyName` | Distribution-grid identity, name and optional company name; not the retail agreement. |
| `priceArea` | Reported grid price area. |
| `share` | Optional lookup metadata; do not treat as proof of the user's grid or infer a percentage scale. |
| `customerGroups` | Nullable list of grid customer groups; absent groups are unknown, not an instruction to select a default. |
| `customerGroups[].id`, `name`, `description` | Group identity, display name and optional description. |
| `customerGroups[].default` | Reported default marker, not authorization for automatic selection. |
| `customerGroups[].currentMonthlySubscriptionPrice` | Optional current subscription metadata. Do not fold a monthly amount into a per-kWh rate or assume it establishes historical fees/VAT basis. |

Both commands return candidates only. Location lookup has no paging and no persisted/cached location result. Incompatible, unsupported or ambiguous results require manual verification, not guessed selection.

## Local profile

Commands: `profile show`, `profile select`, `profile clear`. `data` and `selection` both contain this object, or both are null after clear/when no profile exists.

| Fields | Meaning |
| --- | --- |
| `companySlug`, `companyName` | Selected retail company. |
| `productId`, `productName`, `productType` | Selected agreement identity/name/type. |
| `priceArea` | Explicit DK1 or DK2 selection. |
| `supplierId`, `supplierName` | Selected distribution-grid supplier. |
| `customerGroup` | Optional exact grid customer-group ID. |
| `agreementStart` | Optional `yyyy-MM-dd` agreement start, required for signup-fixed pricing. |
| `fixedPrice` | Optional customer-specific signup-fixed DKK/kWh **excluding VAT**, not an advertised comparison rate. |
| `supplierArea`, `productArea` | Areas verified during selection validation. |

Profile provenance is `{source: "local profile", updatedAt: ...}`; update time can be null when no selection exists. The local profile does not establish real contract activation, historical validity or a contractual change.

## Prices

Commands: `prices now`, `prices today`, `prices tomorrow`, `prices range`. All return arrays of this model.

| Field | Meaning |
| --- | --- |
| `date` | Interval timestamp as an ISO 8601 instant with an explicit UTC offset. Convert to Europe/Copenhagen for local reporting and retain the offset. |
| `value` | Nullable DKK/kWh **excluding VAT**. |
| `vat` | Nullable VAT amount in DKK/kWh, not a percentage. |
| `total` | Nullable DKK/kWh **including VAT**. Do not add `vat` again. |
| `resolution` | Reported interval resolution; may be unknown. Do not assume hourly observations. |
| `forecast` | True: forecast; false: confirmed; null: status unknown. |
| `details` | Optional raw JSON component breakdown. Inspect returned structure; keys can vary. Do not invent a fixed nested schema or replace absent components with zero. |
| `leanPrice` | Optional compact-price fallback with VAT semantics as supplied. Not an alias for `total` or `value`. CLI price requests use full breakdowns (`lean: false`). |
| `unit` | Optional reported unit. CLI price output is labeled DKK/kWh; flag contradictory metadata rather than silently converting it. |

Negative values are valid. Missing totals, breakdowns or forecast flags remain unknown. A successful empty range is not evidence that electricity is free or that all expected intervals were published. One per-kWh observation is a rate, not energy consumption or a monetary interval charge.

## Provenance and effective query options

Catalogue/grid-list provenance contains `source`, `fetchedAt`, `expiresAt`, `fromCache`. Catalogue search additionally includes `area`. Grid-find provenance has `source` and `fetchedAt`, without cache expiry/status.

Price provenance contains `source`, `fetchedAt`, `expiresAt`, `fromCache`, and `options`. Range/day queries additionally include `from` and `to` for the effective half-open window; current-price queries do not have these range fields.

Effective `options` fields:

- `priceArea`, `productId`, `supplierId`, `customerGroupId`: actual reference or profile scope.
- `electricityPrice`: customer-specific fixed override, excluding VAT, or null.
- `agreementStart`: supplied agreement date or null.
- `lean`: false for CLI prices.
- `forecast`: whether forecasts were requested; inspect individual rows for actual status.
- `aggregation`: a Core capability left unset by the CLI, **not an available CLI flag**.

Fetch time is not necessarily the underlying market publication time. `fromCache` describes CLI reuse; it does not prove upstream data was freshly published. Keep provenance and warnings with derived analyses and preserve the source attribution.
