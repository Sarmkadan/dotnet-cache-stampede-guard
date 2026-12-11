# dotnet-cache-stampede-guard

Probabilistic early refresh, request coalescing and stale-while-revalidate on top of
`HybridCache` / `IDistributedCache`, for services that fall over when a hot key expires.

## What

`CacheStampedeGuard` wraps every cached value in a small envelope (`CacheEnvelope<T>`: value,
computedAt, computeDuration, softTtl, hardTtl) and uses it to decide, per request, whether to:

- serve from cache,
- refresh **early** in the background (XFetch: probability grows as expiry nears and as the recompute cost grows),
- serve a **stale** value while one background refresh runs (stale-while-revalidate),
- serve a stale value because the origin is failing (serve-stale-on-error),
- or call the origin, with **per-key single-flight** so N concurrent misses cause one origin call.

Also: jittered TTLs so keys written together do not expire together, negative caching with its own TTL,
`System.Diagnostics.Metrics` counters, and a deterministic load simulator.

## Why

A hot key expiring under load triggers a thundering herd: every in-flight request misses at once and the
database receives hundreds of identical queries. `HybridCache` already coalesces in-process misses, but it
has no notion of soft expiry, so the first request after expiry still waits for the origin and an origin
outage turns straight into errors. This library adds the missing pieces without replacing your cache.

## Install

```bash
dotnet add package CacheStampedeGuard
```

Targets .NET 10. Dependencies: `Microsoft.Extensions.Caching.Abstractions`, `Microsoft.Extensions.DependencyInjection.Abstractions`.

## Quick start

```csharp
using CacheStampedeGuard;

builder.Services.AddDistributedMemoryCache();
builder.Services.AddStampedeGuard(o => o.DefaultPolicy = new StampedeGuardPolicy
{
    SoftTtl = TimeSpan.FromMinutes(1),   // stale after
    HardTtl = TimeSpan.FromMinutes(10),  // never served after
    EarlyRefresh = new XFetchPolicy(beta: 1.0),
    NegativeTtl = TimeSpan.FromSeconds(30),
    JitterRatio = 0.1,
});

app.MapGet("/menu/{id}", async (string id, IDistributedCache cache, StampedeGuard guard, MenuDb db, CancellationToken ct) =>
    await cache.GetOrComputeAsync(
        $"menu:{id}",
        token => db.LoadMenuAsync(id, token),   // returning null = negative result
        guard: guard,
        cancellationToken: ct));
```

The same `GetOrComputeAsync` / `GetOrComputeEntryAsync` extensions exist for `HybridCache`.
`GetOrComputeEntryAsync` returns a `StaleEntry<T>` with the value, its age and its `EntrySource`
(`Cache`, `Origin`, `Coalesced`, `StaleWhileRevalidate`, `StaleOnError`, `Negative`).

### Metrics

Meter `CacheStampedeGuard`: `stampede_guard.early_refreshes`, `stampede_guard.coalesced_waits`,
`stampede_guard.stale_serves` (tag `reason` = `revalidate` | `error`), `stampede_guard.origin_calls`,
`stampede_guard.negative_hits`, `stampede_guard.refresh_failures`, `stampede_guard.store_write_failures` (failed cache writes that were ignored and still returned the origin value).

### Comparing policies with the simulator

```csharp
using CacheStampedeGuard.Simulation;

var options = new LoadSimulationOptions
{
    Duration = TimeSpan.FromMinutes(5),
    RequestsPerSecond = 50,
    OriginLatency = TimeSpan.FromSeconds(2),
    Policy = new StampedeGuardPolicy { SoftTtl = TimeSpan.FromSeconds(30), HardTtl = TimeSpan.FromMinutes(2) },
};

var naive = await LoadSimulator.RunAsync(options with { Mode = SimulationMode.NaiveCacheAside });
var guarded = await LoadSimulator.RunAsync(options);
Console.WriteLine($"origin calls: naive {naive.OriginCalls}, guarded {guarded.OriginCalls}");
```

The simulator runs on a simulated clock, so a 5-minute run takes milliseconds and the same seed always
produces the same report.

## Roadmap

- v0.1: single-flight, soft/hard TTL, XFetch, stale-while-revalidate, stale-on-error, jitter, negative caching, metrics, simulator.
- v0.2: per-caller cancellation independent of the leader, refresh timeouts, bounded background refresh concurrency, origin latency distributions in the simulator.
- Later: cross-node coalescing via Redis pub/sub and lock keys.
- Out of scope: cache invalidation buses, serializers other than System.Text.Json.

## License

MIT
