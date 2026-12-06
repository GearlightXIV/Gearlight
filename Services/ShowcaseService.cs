using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;

namespace Gearlight.Services;

/// <summary>One job's shared stage scene (what other Gearlight users see when they examine this character).</summary>
public sealed class ShowcaseJob
{
    [JsonProperty("pose")] public ushort Pose { get; set; }
    [JsonProperty("emote", DefaultValueHandling = DefaultValueHandling.Ignore)] public ushort EmoteTimeline { get; set; }
    [JsonProperty("expr", DefaultValueHandling = DefaultValueHandling.Ignore)] public byte Expression { get; set; }
    [JsonProperty("facial", DefaultValueHandling = DefaultValueHandling.Ignore)] public ushort FacialEmote { get; set; }
    [JsonProperty("paused", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Paused { get; set; }
    [JsonProperty("time", DefaultValueHandling = DefaultValueHandling.Ignore)] public float PoseTime { get; set; }
    [JsonProperty("elapsed", DefaultValueHandling = DefaultValueHandling.Ignore)] public float EmoteElapsed { get; set; }
    [JsonProperty("weapon")] public bool WeaponDrawn { get; set; }
    [JsonProperty("weaponHidden", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool WeaponHidden { get; set; }
    [JsonProperty("hideHelm", NullValueHandling = NullValueHandling.Ignore)] public bool? HideHeadgear { get; set; }
    [JsonProperty("closeVisor", NullValueHandling = NullValueHandling.Ignore)] public bool? CloseVisor { get; set; }
    [JsonProperty("light", NullValueHandling = NullValueHandling.Ignore)] public int? Lighting { get; set; }
    /// <summary>Custom lighting: dir R,G,B (0-255), dir brightness (0-100), vertical, horizontal angle, amb R,G,B, amb brightness.</summary>
    [JsonProperty("lc", NullValueHandling = NullValueHandling.Ignore)] public int[]? CustomLight { get; set; }
    [JsonProperty("cam", NullValueHandling = NullValueHandling.Ignore)] public ShowcaseCamera? Camera { get; set; }
    [JsonProperty("gaze", NullValueHandling = NullValueHandling.Ignore)] public ShowcaseGaze? Gaze { get; set; }
    [JsonProperty("bg", NullValueHandling = NullValueHandling.Ignore)] public ShowcaseBackground? Background { get; set; }
    /// <summary>
    /// Window frame (<see cref="WindowFrameStyle"/>); only sent when it is unlocked for that job.
    /// </summary>
    [JsonProperty("frame", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Frame { get; set; }
}

/// <summary>Camera framing shared for a job (yaw relative to front, pitch, distance ratio, lens zoom, pan).</summary>
public sealed class ShowcaseCamera
{
    [JsonProperty("yaw")] public float Yaw { get; set; }
    [JsonProperty("pitch")] public float Pitch { get; set; }
    [JsonProperty("dist")] public float DistRatio { get; set; }
    [JsonProperty("zoom")] public float Zoom { get; set; }
    [JsonProperty("panX", DefaultValueHandling = DefaultValueHandling.Ignore)] public float PanX { get; set; }
    [JsonProperty("panY")] public float PanYRatio { get; set; }
}

/// <summary>Eye / head gaze direction shared for a job.</summary>
public sealed class ShowcaseGaze
{
    [JsonProperty("mode")] public int Mode { get; set; }
    [JsonProperty("x", DefaultValueHandling = DefaultValueHandling.Ignore)] public float X { get; set; }
    [JsonProperty("y", DefaultValueHandling = DefaultValueHandling.Ignore)] public float Y { get; set; }
    [JsonProperty("head")] public bool Head { get; set; } = true;
}

/// <summary>A game background (no custom images: they are files on the owner's PC) plus the particles.</summary>
public sealed class ShowcaseBackground
{
    [JsonProperty("theme")] public int Theme { get; set; }
    [JsonProperty("region", DefaultValueHandling = DefaultValueHandling.Ignore)] public ushort Region { get; set; }
    [JsonProperty("card", DefaultValueHandling = DefaultValueHandling.Ignore)] public ushort CharaCard { get; set; }
    [JsonProperty("banner", DefaultValueHandling = DefaultValueHandling.Ignore)] public ushort Banner { get; set; }
    [JsonProperty("duty", DefaultValueHandling = DefaultValueHandling.Ignore)] public uint Duty { get; set; }
    [JsonProperty("vista", DefaultValueHandling = DefaultValueHandling.Ignore)] public uint Sightseeing { get; set; }
    [JsonProperty("panX", DefaultValueHandling = DefaultValueHandling.Ignore)] public float PanX { get; set; }
    [JsonProperty("bright", NullValueHandling = NullValueHandling.Ignore)] public float? Brightness { get; set; }
    [JsonProperty("blur", NullValueHandling = NullValueHandling.Ignore)] public int? Blur { get; set; }
    [JsonProperty("particles", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Particles { get; set; }
}

public sealed class ShowcaseDoc
{
    [JsonProperty("v")] public int Version { get; set; } = 1;
    [JsonProperty("jobs")] public Dictionary<string, ShowcaseJob> Jobs { get; set; } = new();
}

/// <summary>
/// Client of the Gearlight showcase server (Cloudflare Worker, see the Gearlight-sync project): a character is keyed
/// by SHA-256("name@world") — no names are sent — and the first upload claims the key with a random secret kept in the
/// configuration. Only used when the user turned the showcase options on.
/// </summary>
public sealed class ShowcaseService : IDisposable
{
    public const string BaseUrl = "https://gearlight-sync.gearlightxiv.workers.dev";

    public enum State { Loading, Found, None, Failed }

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 64 * 1024 };
    private readonly CancellationTokenSource _cts = new();
    private readonly IPluginLog _log;
    private readonly ConcurrentDictionary<string, (State State, ShowcaseDoc? Doc, DateTime At)> _cache = new();
    private int _uploading;
    private volatile bool _disposed;

    public ShowcaseService(IPluginLog log)
    {
        _log = log;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Gearlight-Showcase/1");
    }

    public static string Key(string name, string world)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{name.Trim()}@{world.Trim()}".ToLowerInvariant()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>The examined character's showcase: cached briefly, fetched in the background.</summary>
    public (State State, ShowcaseDoc? Doc) Get(string name, string world)
    {
        if (_disposed || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(world)) return (State.None, null);
        var key = Key(name, world);
        if (_cache.TryGetValue(key, out var hit))
        {
            var ttl = hit.State == State.Failed ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(60);
            if (hit.State == State.Loading || DateTime.UtcNow - hit.At < ttl)
                return (hit.State, hit.Doc);
        }
        if (_cache.Count > 64) PruneCache();
        _cache[key] = (State.Loading, null, DateTime.UtcNow);
        _ = FetchAsync(key);
        return (State.Loading, null);
    }

    private void PruneCache()
    {
        var cutoff = DateTime.UtcNow - TimeSpan.FromMinutes(3);
        foreach (var kv in _cache)
            if (kv.Value.State != State.Loading && kv.Value.At < cutoff)
                _cache.TryRemove(kv.Key, out _);
    }

    public bool IsUploading => Volatile.Read(ref _uploading) == 1;

    /// <summary>Drops any cached entry for this player so the next <see cref="Get"/> fetches fresh data from the server.</summary>
    public void Invalidate(string name, string world)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(world)) return;
        _cache.TryRemove(Key(name, world), out _);
    }

    private async Task FetchAsync(string key)
    {
        try
        {
            using var resp = await _http.GetAsync($"{BaseUrl}/v1/scene/{key}", _cts.Token).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound) { _cache[key] = (State.None, null, DateTime.UtcNow); return; }
            resp.EnsureSuccessStatusCode();
            var doc = JsonConvert.DeserializeObject<ShowcaseDoc>(await resp.Content.ReadAsStringAsync(_cts.Token).ConfigureAwait(false));
            _cache[key] = (doc is { Version: 1, Jobs: not null } ? State.Found : State.None, doc, DateTime.UtcNow);
        }
        catch (OperationCanceledException)
        {
            _cache.TryRemove(key, out _);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Vitrine: falha ao buscar");
            _cache[key] = (State.Failed, null, DateTime.UtcNow);
        }
    }

    /// <summary>Uploads (replaces) the user's own showcase. One upload at a time; returns false if already uploading or disposed.</summary>
    public bool Upload(string name, string world, string secret, ShowcaseDoc doc, Action<bool, HttpStatusCode?> done)
    {
        if (_disposed || Interlocked.Exchange(ref _uploading, 1) == 1) return false;
        var key = Key(name, world);
        var body = JsonConvert.SerializeObject(doc);
        _ = Task.Run(async () =>
        {
            var ok = false;
            HttpStatusCode? status = null;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Put, $"{BaseUrl}/v1/scene/{key}") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                req.Headers.Add("X-Gearlight-Secret", secret);
                using var resp = await _http.SendAsync(req, _cts.Token).ConfigureAwait(false);
                status = resp.StatusCode;
                ok = resp.IsSuccessStatusCode;
                if (!ok) _log.Warning($"[Gearlight] Vitrine: envio recusado ({(int)resp.StatusCode}, {body.Length} bytes, {doc.Jobs.Count} jobs).");
                else
                {
                    _cache.TryRemove(key, out _);
                    _log.Information($"[Gearlight] Vitrine: enviada ({doc.Jobs.Count} jobs, {body.Length} bytes).");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _log.Debug(ex, "[Gearlight] Vitrine: falha ao enviar");
            }
            finally
            {
                Interlocked.Exchange(ref _uploading, 0);
                done(ok, status);
            }
        });
        return true;
    }

    public void Delete(string name, string world, string secret, Action<bool> done)
    {
        if (_disposed) { done(false); return; }
        var key = Key(name, world);
        _ = Task.Run(async () =>
        {
            var ok = false;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Delete, $"{BaseUrl}/v1/scene/{key}");
                req.Headers.Add("X-Gearlight-Secret", secret);
                using var resp = await _http.SendAsync(req, _cts.Token).ConfigureAwait(false);
                ok = resp.IsSuccessStatusCode;
                _cache.TryRemove(key, out _);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _log.Debug(ex, "[Gearlight] Vitrine: falha ao apagar");
            }
            done(ok);
        });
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
