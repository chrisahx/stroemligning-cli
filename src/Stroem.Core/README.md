# Stroem.Core

Independent .NET 11 anonymous client for [Strømligning](https://stromligning.dk).
No CLI, SQLite, Spectre or authentication dependencies. The caller owns `HttpClient`,
its lifetime, cancellation and any durable caching/coordination.

```csharp
using Stroem.Core;

using var http = new HttpClient { BaseAddress = new Uri("https://stromligning.dk") };
var client = new StroemClient(http);
var companies = await client.GetCompanyDetailsAsync("DK1", cancellationToken);
var window = CopenhagenDays.Tomorrow();
var prices = await client.GetPricesAsync(window.Start, window.End,
    new PriceOptions { PriceArea = "DK1", Lean = false, Forecast = false }, cancellationToken);
```

In Blazor or another DI host, inject an appropriately configured `HttpClient` and
construct `StroemClient` with it; do not reference the executable. Browser clients
remain subject to upstream CORS policy; use a server-side host if necessary.
Base address is the origin; client paths begin with `/api/`. Do not set Authorization.
Only companies, suppliers, suppliers/find, prices and prices/now are supported.
All HTTP 401 responses are unsupported anonymous features, never credential prompts;
suppliers/areas and webhooks are excluded.

Ranges are half-open `[start,end)` in UTC. Copenhagen calendar helpers handle DST.
Full prices preserve VAT, negative amounts, optional components, resolution and
forecast flags; missing values are unknown, not zero. Lean numeric prices do not
establish full VAT/component semantics. Prices are not fee-inclusive invoices;
future confirmed data and historical agreement validity are not guaranteed.

In-process quota safety conservatively limits each route to 15 requests/quarter-hour
and honors remaining/reset and Retry-After. Exhausted quotas may wait (cancellable).
HTTP 429 throws `RateLimitException` with a retry time, without an automatic retry.
Other callers sharing the public IP remain outside this client's control.

Source: MIT. **API/data: CC BY-NC 4.0**, not MIT. Attribute displayed/exported data:
“Data: Strømligning https://stromligning.dk — CC BY-NC 4.0”. Commercial data use
requires permission from Strømligning. See the repository README and research notes
at https://github.com/chrisahx/stroemligning-cli for distribution and contract limits.
