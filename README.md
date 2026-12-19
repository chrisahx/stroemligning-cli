# Stroem CLI and Stroem.Core

A .NET 11, API-key-free client for Danish electricity provider/agreement discovery,
grid selection and current/historical/future prices from [Strømligning](https://stromligning.dk).
Local selection **does not change your real electricity contract**.

## Build and install

### Install or update (Linux and macOS)

Copy and paste:

```sh
curl -fsSL https://raw.githubusercontent.com/chrisahx/stroemligning-cli/main/install.sh -o install-stroem.sh && bash install-stroem.sh
```

Or download and inspect the script before running it:

```sh
curl -fsSL https://raw.githubusercontent.com/chrisahx/stroemligning-cli/main/install.sh -o install-stroem.sh
less install-stroem.sh
bash install-stroem.sh
```

This installs the latest **stable CLI** release at `~/.local/bin/stroem`. Add `~/.local/bin` to your PATH if needed. No sudo or .NET SDK/runtime is required. Rerun to update, or pin a release and choose another directory:

```sh
bash install-stroem.sh --version v0.1.0
bash install-stroem.sh --install-dir "$HOME/bin"
stroem --version
```

Linux (glibc) and macOS on x64 and ARM64 are supported; Alpine/musl is not included. The installer requires Bash, curl, tar and `sha256sum` or `shasum`. It verifies `SHA256SUMS`, validates the archive, checks `stroem --version` against the release tag, then atomically switches the command to a private versioned bundle under `~/.local/bin/.stroem-bundles/`. Failed updates preserve your existing command and never modify your saved selection database. Older bundles are retained for running processes; remove unused ones manually, never the active symlink target.

A published stable CLI release must exist before the default installer can succeed; prereleases require `--version`. Checksums detect corruption, not a compromised release server. Releases are initially unsigned/not notarized, so OS trust policies may require review or block execution. Do not disable system security globally.

### Build from source

Use SDK **11.0.100** (pinned in `global.json`).

```bash
dotnet build -c Release
dotnet test -c Release
dotnet run --project src/Stroem.Cli -c Release -- --help
```

Standalone CLI releases use `vMAJOR.MINOR.PATCH` tags; the installer above consumes
them automatically. For a manual install or Windows, download the matching
`stroem-cli-VERSION-RID.tar.gz` (Linux/macOS) or `.zip` (Windows) — VERSION has no
leading `v`, e.g. `stroem-cli-0.1.0-linux-x64.tar.gz` — from this repository's GitHub
Releases, verify `SHA256SUMS`, and extract the **whole directory**. Run `stroem`
(`stroem.exe` on Windows), or put that directory on PATH. Standalone archives include
the runtime and SQLite native assets; no separately installed .NET runtime is needed.
Keep the archive's `licenses/` directory: it contains the bundled runtime's actual
`LICENSE.TXT`/`THIRD-PARTY-NOTICES.TXT`, versioned dependency license/NOTICE texts,
and `PROVENANCE.json` with source URLs/hashes. The root `LICENSE` remains this
project's MIT license, not a substitute for dependency notices. Packaging fails
if required notices are missing or an unreviewed dependency version is encountered.
See [notice provenance and update procedure](notices/README.md).
Supported build targets: linux/osx/win, x64/arm64. There is no global-tool package;
use the installer above (Linux/macOS) or the manual download (all platforms).
For a local current-platform build (replace the RID as appropriate):

```bash
dotnet publish src/Stroem.Cli -c Release -r linux-x64 -p:PublishProfile=Standalone -p:Version=0.1.0 -o artifacts/publish
python3 scripts/release.py smoke artifacts/publish/stroem
```

Core is independently versioned with `core-vMAJOR.MINOR.PATCH` tags, not CLI tags.
Download `Stroem.Core.VERSION.nupkg` from a Core release to a local feed directory:

```bash
dotnet add path/to/consumer.csproj package Stroem.Core --version 0.1.0 --source /absolute/path/to/feed
# Build and verify a fresh package/consumer locally, entirely offline from the API:
bash scripts/smoke-core.sh 0.1.0 artifacts/core
```

Release workflows attach archives/packages and checksums to GitHub Releases; they
**do not push to NuGet.org**. Source builds/restores need the normal .NET dependencies;
only the Core consumer restore uses the isolated package-only feed.

## Agent skill

The portable [Stroem CLI agent skill](skills/stroem-cli/SKILL.md) teaches agents to
use the installed `stroem` executable for discovery, local profiles and price analysis.
It includes a [JSON field reference](skills/stroem-cli/references/data.md), timezone/VAT
rules, quota guidance and data attribution requirements.

Copy the complete `skills/stroem-cli/` directory into your agent's supported skills
location (for example `~/.agents/skills/stroem-cli/`), keeping `references/` alongside
`SKILL.md`. Install `stroem` separately and put it on PATH; no authentication is needed.
The skill does not automatically change your saved profile or real electricity contract.

## Discover and explicitly select

Examples below assume the extracted executable is on PATH. Discovery/price commands
use the anonymous API and respect its quotas. Read IDs from results; placeholders
are not real agreement recommendations.

```bash
stroem companies search --area DK1 --search NRGi
stroem grid list
stroem grid find --postal-code 2100
stroem grid find --latitude 55.6736 --longitude 12.5681
stroem profile show --json
stroem profile select --area DK1 --company COMPANY_SLUG --product PRODUCT_ID --grid GRID_ID
stroem profile show
stroem profile clear
```

Company slug, agreement/product ID and distribution-grid supplier ID are distinct.
Lookup returns **candidates only**, never an automatic selection. For ambiguous,
unavailable or unsupported location lookup, use `grid list`, check your invoice,
and manually pass `--grid ID` with the complete selection. `--group ID` optionally
selects a customer group shown by `grid list`; no default group is silently chosen.
Locations are not persisted or cached.

Every selection replaces the complete profile and verifies product ownership and
grid/region compatibility; changing area/grid never silently reuses an agreement.
The full catalogue (`lean=false`) supplies `fixedPriceKind`. Signup-fixed products
require your own `--fixed-price DKK_EX_VAT --agreement-start yyyy-MM-dd`; the advertised
comparison rate is not your locked rate. Variable products reject `--fixed-price`;
period-fixed products use API period pricing and also reject the override. Unknown
fixed-kind metadata is rejected rather than guessed. Agreement start can also be
supplied for other agreements to describe discount eligibility.

Without a profile, `profile show` clearly says **No provider/agreement selected**.
Prices then use DK1 (or explicit `--area DK2`) as **reference-only**, not personalized
household prices. An `--area` conflicting with a saved profile is rejected.

## Prices and output

```bash
stroem prices now --json
stroem prices today
stroem prices tomorrow --forecast --json
stroem prices range --from 2026-12-17T00:00:00Z --to 2026-12-18T00:00:00Z --json
```

`today`/`tomorrow` mean Europe/Copenhagen calendar days, including 23/25-hour DST days.
Explicit ranges require offsets and are half-open **[from,to)**; Core trims the API's
empirically inclusive `to` response at the exclusive boundary. Preserve actual
resolution, UTC offsets and negative prices. Output is DKK/kWh, with ex-VAT, VAT and
VAT-inclusive amounts labeled. Missing components/forecast flags are unknown, not
zero/confirmed. Forecasts are opt-in and labeled; tomorrow's confirmed data may be
unpublished. Empty ranges produce a warning, not invented prices (currently exit 0).
Do not treat any result as a fee-inclusive invoice total or a historical bill:
subscriptions, payment fees, discounts and actual contract validity need separate checking.

`--json` on each command emits a single envelope with `data`, `selection`, `provenance`,
`warnings`, and `attribution`; errors add `error.message` and null data. It is not raw
API JSON. Human output safely displays remote names as text, not console markup.
Failures return 1, cancellation 130, success 0. Human errors go to stderr; JSON errors
go to stdout. HTTP 401 means **unsupported anonymously**, never a request to configure
credentials. There are no API-key options, auth setup, protected areas or webhooks.

## Storage, cache and quotas

All state belongs to the CLI, in SQLite at the platform's per-user LocalApplicationData
`stroem/state.db` (typically `~/.local/share/stroem/state.db` on Linux). Use
`--database /absolute/path/state.db` on **each** command to isolate state. Profile show
and clear require no HTTP, though they initialize the selected database. Symbolic-link
database paths are rejected; use canonical paths. Back up the database while the CLI
is not running. Local file permissions and backup privacy remain your responsibility.

Catalogues/grid lists cache for 24 hours; price ranges for five minutes; current price
until the known interval ends, capped at 15 minutes (unknown resolution is not reused).
Lean/full catalogues and all effective price options/ranges have separate cache keys;
forecast and confirmed queries never share a key. Expired data is not silently served
as fresh. Provenance includes fetch/expiry times and cache status where applicable.
SQLite plus route locks coordinate persisted quota reservations/deadlines across CLI
processes using the same database. Separate databases and other applications on the
same public IP are not coordinated.

Core conservatively permits 15 requests/route per quarter-hour, honors server
`RateLimit-Remaining`, relative-seconds `RateLimit-Reset` and `Retry-After`, and may
wait cancellably before sending. Server IP-shared limits are authoritative. HTTP 429
reports a retry deadline; there is **no automatic 429 retry** or identity rotation.
The default HTTP request timeout is 100 seconds; Ctrl-C cancels. See
[verified research](stromligning-api-research-2.md) for precise evidence and limitations.

## Use Core without the CLI (including Blazor)

`src/Stroem.Core` contains HTTP DTOs, parsers, Copenhagen day helpers and in-process
quota safety only. It has no SQLite, Spectre or auth dependencies. `src/Stroem.Cli`
contains Spectre commands, SQLite profiles/cache and persistent quota coordination.
The caller owns `HttpClient`, its lifetime and cancellation:

```csharp
using Stroem.Core;

using var http = new HttpClient { BaseAddress = new Uri("https://stromligning.dk") };
var client = new StroemClient(http);
var companies = await client.GetCompanyDetailsAsync("DK1", cancellationToken);
var window = CopenhagenDays.Tomorrow();
var prices = await client.GetPricesAsync(window.Start, window.End,
    new PriceOptions { PriceArea = "DK1", Lean = false, Forecast = false }, cancellationToken);
```

In Blazor/DI, inject an `HttpClient` configured with this **origin** and construct
`StroemClient` from it. Paths start `/api/`. Do not add Authorization. Browser callers
remain subject to upstream CORS; use a server-side host if necessary. Core does not
persist your selection/cache and cannot coordinate separate processes automatically.

## Validation and release boundaries

```bash
dotnet tool restore --tool-manifest dotnet-tools.json
dotnet csharpier check tests/PackageConsumer
bash -n scripts/smoke-core.sh
python3 -B -m unittest discover -s tests -p 'test_*.py' -v
bash scripts/smoke-core.sh 0.1.0 artifacts/core
```

.NET tests use fake HTTP/temp SQLite; the independent consumer uses only the newly
packed nupkg and fake HTTP, with a new local feed/cache/consumer on every run. CLI smoke
uses a temporary database/home and disabled proxies, runs only help/profile show,
and cleans its state. Installer tests stub curl/uname with offline fixtures; set
`STROEM_TEST_RELEASE_DIR` to a built release directory to additionally install and
smoke a real archive. No validation script calls the live electricity API or releases
anything. Formatting is scoped to the new packaging fixture, not a blanket rewrite
of older source. CI runs Release build/tests on Linux/Windows/macOS, package smoke,
and six host-matched standalone builds/smokes. Remote platforms require CI execution;
local Linux verification is not proof of remote success. Only tag release jobs have
contents-write permission, behind the `github-release` environment. Configure desired
environment protections in GitHub before releasing. Creating workflows does not run
or authorize a release; CLI and Core tag filters are disjoint.

## Licenses and attribution

Repository source is **MIT** ([LICENSE](LICENSE), copyright 2026 chrisahx).
This does **not** license upstream API/data under MIT. Strømligning API/data is
[CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/), subject to its
[terms](https://stromligning.dk/api/docs/): non-commercial use only without an explicit
agreement. Commercial products, monetization and internal business use require written
permission from [info@stromligning.dk](mailto:info@stromligning.dk).
Keep visible attribution next to published/shared/exported data (including JSON),
with a clickable link online: **Data provided by Strømligning. https://stromligning.dk**.
The CLI includes source/license attribution in every data envelope; downstream apps
must preserve appropriate attribution and review current upstream terms themselves.
