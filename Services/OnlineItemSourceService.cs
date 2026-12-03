using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using Gearlight.Localization;

namespace Gearlight.Services;

/// <summary>
/// Opt-in (<see cref="Configuration.FetchOnlineItemSources"/>): where an item drops, from Garland Tools. Dungeon / raid
/// loot tables live on the game's servers, never in the client files, so this is the only way to name the duty.
/// One small request per item (only its id is sent), on demand, cached for the session, at most one at a time.
/// Mog Station items come from Teamcraft's public data (one file from GitHub, once per session).
/// </summary>
public sealed class OnlineItemSourceService : IDisposable
{
    public enum State { Loading, Done, Failed }

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<uint, (State State, List<string> Lines)> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _disposed;

    public OnlineItemSourceService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Gearlight-Dalamud/1.0");
    }

    // Mog Station items: Teamcraft's public list (one small file, fetched once per session)
    private volatile HashSet<uint>? _mogStation;
    private int _mogStationRequested;

    /// <summary>Drop sources for an item; starts the request the first time it is asked for.</summary>
    public (State State, List<string> Lines) Get(uint itemId)
    {
        if (_disposed) return (State.Failed, new List<string>());
        itemId %= 1_000_000;
        if (Interlocked.Exchange(ref _mogStationRequested, 1) == 0) _ = FetchMogStationAsync();
        if (_cache.TryGetValue(itemId, out var hit))
        {
            if (hit.State == State.Done && hit.Lines.Count == 0 && _mogStation?.Contains(itemId) == true)
                return (State.Done, new List<string> { Loc.T("Mog Station") });
            return hit;
        }
        var loading = (State.Loading, new List<string>());
        if (_cache.TryAdd(itemId, loading)) _ = FetchAsync(itemId);
        return loading;
    }

    private async Task FetchMogStationAsync()
    {
        try
        {
            const string url = "https://raw.githubusercontent.com/ffxiv-teamcraft/ffxiv-teamcraft/staging/libs/data/src/lib/json/mogstation-sources.json";
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(url, _cts.Token).ConfigureAwait(false));
            var set = new HashSet<uint>();
            foreach (var p in doc.RootElement.EnumerateObject())
                if (uint.TryParse(p.Name, out var id)) set.Add(id);
            _mogStation = set;
        }
        catch
        {
            if (!_disposed) Interlocked.Exchange(ref _mogStationRequested, 0); // try again on a later hover
        }
    }

    private static string GarlandLanguage() => Loc.CurrentCode switch
    {
        "ja" => "ja",
        "de" => "de",
        "fr" => "fr",
        _ => "en",
    };

    private async Task FetchAsync(uint itemId)
    {
        var acquired = false;
        try
        {
            await _gate.WaitAsync(_cts.Token).ConfigureAwait(false);
            acquired = true;

            var url = $"https://www.garlandtools.org/db/doc/item/{GarlandLanguage()}/3/{itemId}.json";
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(url, _cts.Token).ConfigureAwait(false));
            var root = doc.RootElement;
            var item = root.GetProperty("item");

            // names of the instances / mobs / FATEs the item lists, from the "partials" that come with it
            var names = new Dictionary<(string Type, string Id), string>();
            if (root.TryGetProperty("partials", out var partials))
                foreach (var p in partials.EnumerateArray())
                    if (p.TryGetProperty("type", out var t) && p.TryGetProperty("id", out var id)
                        && p.TryGetProperty("obj", out var obj) && obj.TryGetProperty("n", out var n))
                        names[(t.GetString() ?? "", id.ToString())] = n.GetString() ?? "";

            var lines = new List<string>();
            void AddFrom(string field, string type, string label)
            {
                if (!item.TryGetProperty(field, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
                foreach (var e in arr.EnumerateArray())
                {
                    if (lines.Count >= 8) return;
                    if (names.TryGetValue((type, e.ToString()), out var name) && name.Length > 0)
                        lines.Add(Loc.T(label, name));
                }
            }
            AddFrom("instances", "instance", "Drop: {0}");
            AddFrom("drops", "mob", "Drop de monstro: {0}");
            AddFrom("fates", "fate", "FATE: {0}");
            _cache[itemId] = (State.Done, lines);
        }
        catch
        {
            _cache[itemId] = (State.Failed, new List<string>());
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
        _http.Dispose();
        _cts.Dispose();
    }
}
