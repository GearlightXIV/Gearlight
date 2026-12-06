using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;

namespace Gearlight.Services;

/// <summary>Cheapest current Market Board listing on the player's Data Center (via Universalis aggregated API).</summary>
public sealed record MarketPriceInfo(int MinPrice, uint WorldId, bool IsHq);

/// <summary>
/// On-demand Universalis Market Board price lookup for tradable items and dyes.
/// Sends only the Data Center name and item ID; results are cached for 10 minutes and rate-limited.
/// </summary>
public sealed class MarketPriceService : IDisposable
{
    public enum State { Loading, Done, NoListings, Failed }

    private sealed record Entry(State State, MarketPriceInfo? Info, DateTime ExpiresUtc);

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<(string Dc, uint ItemId), Entry> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _disposed;

    public MarketPriceService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 512 * 1024 };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Gearlight-Dalamud/1.0");
    }

    /// <summary>Returns the cached price state for an item on <paramref name="dataCenter"/>, starting a lookup on first ask.</summary>
    public (State State, MarketPriceInfo? Info) Get(string dataCenter, uint itemId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(dataCenter)) return (State.Failed, null);
        itemId %= 1_000_000;
        if (itemId == 0) return (State.Failed, null);

        var key = (dataCenter, itemId);
        var now = DateTime.UtcNow;
        if (_cache.TryGetValue(key, out var hit))
        {
            if (hit.State == State.Loading || now < hit.ExpiresUtc)
                return (hit.State, hit.Info);
            // expired: refresh once
            var refresh = new Entry(State.Loading, hit.Info, now.AddSeconds(30));
            if (_cache.TryUpdate(key, refresh, hit))
                _ = FetchAsync(dataCenter, itemId);
            return (refresh.State, refresh.Info);
        }

        var loading = new Entry(State.Loading, null, now.AddSeconds(30));
        if (_cache.TryAdd(key, loading))
            _ = FetchAsync(dataCenter, itemId);
        return (State.Loading, null);
    }

    private async Task FetchAsync(string dataCenter, uint itemId)
    {
        var key = (dataCenter, itemId);
        var acquired = false;
        try
        {
            await _gate.WaitAsync(_cts.Token).ConfigureAwait(false);
            acquired = true;

            // Aggregated endpoint accepts the player's World name directly so Universalis resolves the exact live Data Center.
            var url = $"https://universalis.app/api/v2/aggregated/{Uri.EscapeDataString(dataCenter)}/{itemId}";
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(url, _cts.Token).ConfigureAwait(false));
            var root = doc.RootElement;

            var minPrice = 0;
            uint worldId = 0;
            var isHq = false;

            if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
            {
                var item = results[0];
                void TryPick(string qualityKey, bool hqFlag)
                {
                    if (!item.TryGetProperty(qualityKey, out var q) || !q.TryGetProperty("minListing", out var ml)) return;
                    if (ml.TryGetProperty("dc", out var dcNode) && dcNode.TryGetProperty("price", out var dp) && dp.TryGetInt32(out var p) && p > 0)
                    {
                        if (minPrice == 0 || p < minPrice)
                        {
                            minPrice = p;
                            worldId = dcNode.TryGetProperty("worldId", out var wid) && wid.TryGetUInt32(out var w) ? w : 0u;
                            isHq = hqFlag;
                        }
                    }
                    else if (ml.TryGetProperty("world", out var wNode) && wNode.TryGetProperty("price", out var wp) && wp.TryGetInt32(out var pw) && pw > 0)
                    {
                        if (minPrice == 0 || pw < minPrice)
                        {
                            minPrice = pw;
                            worldId = 0u;
                            isHq = hqFlag;
                        }
                    }
                }
                TryPick("nq", false);
                TryPick("hq", true);
            }

            _cache[key] = minPrice > 0
                ? new Entry(State.Done, new MarketPriceInfo(minPrice, worldId, isHq), DateTime.UtcNow.AddMinutes(10))
                : new Entry(State.NoListings, null, DateTime.UtcNow.AddMinutes(5));

            await Task.Delay(150, _cts.Token).ConfigureAwait(false);
        }
        catch
        {
            _cache[key] = new Entry(State.Failed, null, DateTime.UtcNow.AddSeconds(60));
        }
        finally
        {
            if (acquired)
            {
                try { _gate.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _http.Dispose(); } catch { }
        try { _cts.Dispose(); } catch { }
        try { _gate.Dispose(); } catch { }
    }
}
