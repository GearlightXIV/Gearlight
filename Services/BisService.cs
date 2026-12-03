using Gearlight.Localization;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace Gearlight.Services;

public enum BisLoadState
{
    Idle = 0,
    Loading = 1,
    Loaded = 2,
    NotAvailable = 3,
    Error = 4,
}

public enum BisMatchStatus
{
    Unknown = 0,
    ItemAndMeldsBis = 1,
    ItemBisMeldsDiffer = 2,
    NotBis = 3,
}

public sealed record BisMateriaRef(
    uint ItemId,
    string Name,
    string ShortStat,
    uint IconId);

public sealed record BisSlotRef(
    int SlotIndex,
    string SlotName,
    uint ItemId,
    string ItemName,
    uint IconId,
    uint ItemLevel,
    byte Rarity,
    List<BisMateriaRef> Materias);

public sealed record BisGearsetRef(
    string Name,
    string Description,
    uint FoodItemId,
    string? FoodName,
    uint FoodIconId,
    Dictionary<int, BisSlotRef> Slots);

public sealed class JobBisSheet
{
    private volatile int _state = (int)BisLoadState.Idle;
    private volatile IReadOnlyList<BisGearsetRef> _sets = Array.Empty<BisGearsetRef>();

    public string JobAbbr { get; init; } = string.Empty;
    public string SheetName { get; set; } = string.Empty;
    public string SourceLabel { get; set; } = string.Empty;
    public BisLoadState State
    {
        get => (BisLoadState)_state;
        set => _state = (int)value;
    }
    public string StatusMessage { get; set; } = string.Empty;
    public IReadOnlyList<BisGearsetRef> Sets => _sets;

    internal void Publish(IReadOnlyList<BisGearsetRef> sets, string sheetName, string sourceLabel)
    {
        SheetName = sheetName;
        SourceLabel = sourceLabel;
        StatusMessage = string.Empty;
        _sets = sets;
        State = BisLoadState.Loaded;
    }
}

public sealed record SlotBisComparison(
    BisMatchStatus Status,
    BisSlotRef? ExpectedSlot,
    int MatchedMelds,
    int TotalExpectedMelds,
    List<(BisMateriaRef Materia, bool Equipped)> MeldChecklist);

public sealed record GearsetBisSummary(
    BisGearsetRef ActiveSet,
    int ItemsMatched,
    int TotalItems,
    int MeldsMatched,
    int TotalMelds,
    Dictionary<int, SlotBisComparison> BySlot);

/// <summary>
/// Fetches and caches official The Balance / XivGear static BiS sheets (plus custom XivGear & Etro links),
/// resolves all Item & Materia metadata via Lumina, and compares any gearset slot-by-slot against BiS!
/// </summary>
public sealed class BisService : IDisposable
{
    private const string StaticBisBaseUrl = "https://raw.githubusercontent.com/xiv-gear-planner/static-bis-sets/main";
    private const string TheBalanceBaseUrl = "https://raw.githubusercontent.com/The-Balance-FFXIV/balance-static/master/content/jobs";

    private static readonly Dictionary<string, string> BalanceJobPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PLD"] = "tanks/paladin",
        ["WAR"] = "tanks/warrior",
        ["DRK"] = "tanks/dark-knight",
        ["GNB"] = "tanks/gunbreaker",
        ["WHM"] = "healers/white-mage",
        ["SCH"] = "healers/scholar",
        ["AST"] = "healers/astrologian",
        ["SGE"] = "healers/sage",
        ["MNK"] = "melee/monk",
        ["DRG"] = "melee/dragoon",
        ["NIN"] = "melee/ninja",
        ["SAM"] = "melee/samurai",
        ["RPR"] = "melee/reaper",
        ["VPR"] = "melee/viper",
        ["BRD"] = "ranged/bard",
        ["MCH"] = "ranged/machinist",
        ["DNC"] = "ranged/dancer",
        ["BLM"] = "casters/black-mage",
        ["SMN"] = "casters/summoner",
        ["RDM"] = "casters/red-mage",
        ["PCT"] = "casters/pictomancer",
    };

    private static readonly HashSet<string> CombatJobs = new(StringComparer.OrdinalIgnoreCase)
    {
        "PLD", "WAR", "DRK", "GNB",
        "WHM", "SCH", "AST", "SGE",
        "MNK", "DRG", "NIN", "SAM", "RPR", "VPR",
        "BRD", "MCH", "DNC",
        "BLM", "SMN", "RDM", "PCT",
    };

    private readonly IDataManager _dataManager;
    private readonly Configuration _config;
    private readonly IPluginLog _log;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _disposed;

    private readonly ExcelSheet<Item>? _items;
    private readonly Dictionary<uint, string> _materiaShortStatByItemId = new();
    private readonly Dictionary<uint, string> _englishAbbrByJob = new();
    private readonly ConcurrentDictionary<string, JobBisSheet> _cache = new(StringComparer.OrdinalIgnoreCase);

    public BisService(IDataManager dataManager, Configuration config, IPluginLog log)
    {
        _dataManager = dataManager;
        _config = config;
        _log = log;

        // Responses are small JSON/markdown files: cap them so a bad custom link can't flood memory.
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 5 * 1024 * 1024 };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Gearlight-Dalamud/1.0");

        _items = _dataManager.GetExcelSheet<Item>();
        BuildMateriaLookup();
        BuildEnglishJobLookup();
    }

    private void BuildEnglishJobLookup()
    {
        var sheet = _dataManager.GetExcelSheet<ClassJob>(Dalamud.Game.ClientLanguage.English);
        if (sheet == null) return;
        foreach (var row in sheet)
            if (row.Abbreviation.ExtractText() is { Length: > 0 } a)
                _englishAbbrByJob[row.RowId] = a.ToUpperInvariant();
    }

    private void BuildMateriaLookup()
    {
        var materias = _dataManager.GetExcelSheet<Materia>();
        if (materias == null) return;

        foreach (var row in materias)
        {
            var stat = row.BaseParam.ValueNullable?.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(stat)) continue;

            var shortStat = AbbreviateStat(stat);
            for (var g = 0; g < row.Item.Count && g < row.Value.Count; g++)
            {
                var itemId = row.Item[g].RowId;
                var val = row.Value[g];
                if (itemId == 0 || val == 0) continue;
                _materiaShortStatByItemId[itemId] = $"{shortStat} +{val}";
            }
        }
    }

    public bool IsCombatJob(string jobAbbr) => !string.IsNullOrWhiteSpace(jobAbbr) && CombatJobs.Contains(jobAbbr);

    // Crafters / gatherers: no official BiS source exists, so their "BiS" is built from the game data (best piece of
    // each slot) unless the player pastes their own Etro / XivGear set.
    private static readonly HashSet<string> CrafterGathererJobs = new(StringComparer.OrdinalIgnoreCase)
    {
        "CRP", "BSM", "ARM", "GSM", "LTW", "WVR", "ALC", "CUL", "MIN", "BTN", "FSH",
    };

    public bool IsCrafterOrGatherer(string jobKey) => !string.IsNullOrWhiteSpace(jobKey) && CrafterGathererJobs.Contains(jobKey);

    /// <summary>Jobs the BiS features cover: combat jobs and crafters / gatherers.</summary>
    public bool SupportsBis(string jobKey) => IsCombatJob(jobKey) || IsCrafterOrGatherer(jobKey);

    /// <summary>
    /// The job's BiS key: its English abbreviation ("PLD", "CRP"), whatever the client language. The gearset's own
    /// abbreviation is in the client language (German/French ones differ), which made BiS lookups miss there.
    /// </summary>
    public string KeyForJob(uint classJobId)
        => _englishAbbrByJob.TryGetValue(classJobId, out var key) ? key : string.Empty;

    public bool RequiresOnlineFetch(string jobKey)
        => !IsCrafterOrGatherer(jobKey)
           || (_config.CustomBisUrlByJob.TryGetValue(jobKey, out var u) && !string.IsNullOrWhiteSpace(u));

    public JobBisSheet? GetOrStartFetch(string jobAbbr, bool forceOnline = false)
    {
        if (_disposed || string.IsNullOrWhiteSpace(jobAbbr)) return null;
        var key = jobAbbr.ToUpperInvariant();
        if (!SupportsBis(key)) return null;

        // Respect ShowBisBadges: never perform unsolicited outbound HTTP requests when BiS badges are disabled.
        // Local DoH/DoL game-data BiS (no custom URL) works 100% offline.
        if (!forceOnline && !_config.ShowBisBadges && RequiresOnlineFetch(key))
            return null;

        if (_cache.TryGetValue(key, out var existing))
            return existing;

        var sheet = new JobBisSheet
        {
            JobAbbr = key,
            State = BisLoadState.Loading,
            StatusMessage = IsCrafterOrGatherer(key)
                ? Loc.T("Montando o melhor equipamento do jogo para {0}...", key)
                : Loc.T("Consultando BiS oficial de {0} (The Balance / XivGear)...", key),
        };

        if (_cache.TryAdd(key, sheet))
        {
            _ = FetchForJobAsync(key, sheet);
        }

        return _cache.TryGetValue(key, out var result) ? result : sheet;
    }

    public void RefreshJob(string jobAbbr, bool forceOnline = false)
    {
        if (_disposed || string.IsNullOrWhiteSpace(jobAbbr)) return;
        var key = jobAbbr.ToUpperInvariant();
        _cache.TryRemove(key, out _);
        GetOrStartFetch(key, forceOnline);
    }

    public void SetCustomUrlAndReload(string jobAbbr, string url)
    {
        if (string.IsNullOrWhiteSpace(jobAbbr)) return;
        var key = jobAbbr.ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(url))
            _config.CustomBisUrlByJob.Remove(key);
        else
            _config.CustomBisUrlByJob[key] = url.Trim();

        _config.SelectedBisSetIndexByJob.Remove(key);
        _config.Save();
        RefreshJob(key, forceOnline: !string.IsNullOrWhiteSpace(url));
    }

    public BisGearsetRef? GetSelectedSet(JobBisSheet? sheet)
    {
        if (sheet == null || sheet.State != BisLoadState.Loaded || sheet.Sets.Count == 0)
            return null;

        if (_config.SelectedBisSetIndexByJob.TryGetValue(sheet.JobAbbr, out var idx)
            && idx >= 0 && idx < sheet.Sets.Count)
        {
            return sheet.Sets[idx];
        }

        return sheet.Sets[0];
    }

    public int GetSelectedSetIndex(JobBisSheet? sheet)
    {
        if (sheet == null || sheet.Sets.Count == 0) return 0;
        if (_config.SelectedBisSetIndexByJob.TryGetValue(sheet.JobAbbr, out var idx)
            && idx >= 0 && idx < sheet.Sets.Count)
            return idx;
        return 0;
    }

    public void SelectSetIndex(string jobAbbr, int index)
    {
        var key = jobAbbr.ToUpperInvariant();
        _config.SelectedBisSetIndexByJob[key] = Math.Max(0, index);
        _config.Save();
    }

    public GearsetBisSummary? CompareGearset(GearsetInfo gearset, JobBisSheet? sheet)
    {
        var activeSet = GetSelectedSet(sheet);
        if (activeSet == null) return null;

        var bySlot = new Dictionary<int, SlotBisComparison>();
        int itemsMatched = 0;
        int totalItems = 0;
        int meldsMatched = 0;
        int totalMelds = 0;

        // Smart order-independent ring pairing (slots 11 & 12)
        var ringSlotMap = MatchRingsOrderIndependent(gearset.Slots, activeSet.Slots);

        foreach (var kv in activeSet.Slots)
        {
            var bisSlotIdx = kv.Key;
            var bisSlot = kv.Value;
            if (bisSlot.ItemId == 0) continue;

            totalItems++;
            totalMelds += bisSlot.Materias.Count;

            // For rings, compare using optimal pairing
            var gearSlotIdx = bisSlotIdx;
            if (bisSlotIdx is 11 or 12 && ringSlotMap.TryGetValue(bisSlotIdx, out var mappedIdx))
                gearSlotIdx = mappedIdx;

            var equipped = gearset.Slots.FirstOrDefault(s => s.SlotIndex == gearSlotIdx);
            var itemMatches = equipped != null && equipped.ItemId == bisSlot.ItemId;

            var checklist = EvaluateMelds(equipped?.Materias, bisSlot.Materias, out var matchedCount);

            BisMatchStatus status;
            if (!itemMatches)
            {
                status = BisMatchStatus.NotBis;
            }
            else
            {
                itemsMatched++;
                meldsMatched += matchedCount;
                status = (bisSlot.Materias.Count == 0 || matchedCount >= bisSlot.Materias.Count)
                    ? BisMatchStatus.ItemAndMeldsBis
                    : BisMatchStatus.ItemBisMeldsDiffer;
            }

            bySlot[gearSlotIdx] = new SlotBisComparison(
                Status: status,
                ExpectedSlot: bisSlot,
                MatchedMelds: itemMatches ? matchedCount : 0,
                TotalExpectedMelds: bisSlot.Materias.Count,
                MeldChecklist: checklist);
        }

        return new GearsetBisSummary(activeSet, itemsMatched, totalItems, meldsMatched, totalMelds, bySlot);
    }

    private static Dictionary<int, int> MatchRingsOrderIndependent(
        List<GearSlotInfo> equippedSlots,
        Dictionary<int, BisSlotRef> bisSlots)
    {
        var result = new Dictionary<int, int> { [11] = 11, [12] = 12 };
        if (!bisSlots.TryGetValue(11, out var bis11) || !bisSlots.TryGetValue(12, out var bis12))
            return result;

        var eq11 = equippedSlots.FirstOrDefault(s => s.SlotIndex == 11)?.ItemId ?? 0;
        var eq12 = equippedSlots.FirstOrDefault(s => s.SlotIndex == 12)?.ItemId ?? 0;

        var directScore = (eq11 == bis11.ItemId ? 1 : 0) + (eq12 == bis12.ItemId ? 1 : 0);
        var swappedScore = (eq11 == bis12.ItemId ? 1 : 0) + (eq12 == bis11.ItemId ? 1 : 0);

        if (swappedScore > directScore)
        {
            result[11] = 12;
            result[12] = 11;
        }

        return result;
    }

    private static List<(BisMateriaRef Materia, bool Equipped)> EvaluateMelds(
        List<MateriaInfo>? equippedMelds,
        List<BisMateriaRef> expectedMelds,
        out int matchedCount)
    {
        var checklist = new List<(BisMateriaRef, bool)>(expectedMelds.Count);
        matchedCount = 0;

        // Multiset copy of equipped materia item IDs
        var remaining = new List<uint>();
        if (equippedMelds != null)
        {
            foreach (var m in equippedMelds)
            {
                if (m.ItemId > 0) remaining.Add(m.ItemId);
            }
        }

        foreach (var exp in expectedMelds)
        {
            var idx = remaining.IndexOf(exp.ItemId);
            if (idx >= 0)
            {
                remaining.RemoveAt(idx);
                matchedCount++;
                checklist.Add((exp, true));
            }
            else
            {
                checklist.Add((exp, false));
            }
        }

        return checklist;
    }

    private async Task FetchForJobAsync(string jobAbbr, JobBisSheet target)
    {
        try
        {
            var ct = _cts.Token;
            if (_config.CustomBisUrlByJob.TryGetValue(jobAbbr, out var customUrl) && !string.IsNullOrWhiteSpace(customUrl))
            {
                await LoadFromCustomUrlAsync(customUrl, target, ct).ConfigureAwait(false);
                return;
            }

            if (IsCrafterOrGatherer(jobAbbr))
            {
                await Task.Run(() => BuildBestFromGameData(jobAbbr, target), ct).ConfigureAwait(false); // ~50k items: off the UI thread
                return;
            }

            var url = $"{StaticBisBaseUrl}/{jobAbbr.ToLowerInvariant()}/current.json";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                ParseXivGearJson(json, target, Loc.T("The Balance / XivGear (Oficial)"));
                return;
            }

            if (await TryLoadFromTheBalanceAsync(jobAbbr, target, ct).ConfigureAwait(false))
                return;

            target.StatusMessage = Loc.T("BiS automático de {0} indisponível no momento (cole um link do XivGear ou Etro abaixo!).", jobAbbr);
            target.State = BisLoadState.NotAvailable;
        }
        catch (OperationCanceledException)
        {
            // Plugin shutting down
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"[Gearlight] Falha ao buscar BiS de {jobAbbr}");
            target.StatusMessage = Loc.T("Erro ao consultar BiS: {0}", ex.Message);
            target.State = BisLoadState.Error;
        }
    }

    private async Task<bool> TryLoadFromTheBalanceAsync(string jobAbbr, JobBisSheet target, CancellationToken ct)
    {
        if (!BalanceJobPaths.TryGetValue(jobAbbr, out var slug))
            return false;

        try
        {
            using var resp = await _http.GetAsync($"{TheBalanceBaseUrl}/{slug}/best-in-slot.md", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return false;

            var md = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var patchMatch = Regex.Match(md, @"^patch:\s*[""']?([^""'\r\n]+)", RegexOptions.Multiline);
            var patch = patchMatch.Success ? patchMatch.Groups[1].Value.Trim().Trim('"', '\'') : string.Empty;

            var candidates = new List<(int Priority, int Order, string Name, string Uuid)>();
            var blocks = Regex.Split(md, @"(?m)^  - type:");
            for (var i = 1; i < blocks.Length; i++)
            {
                var block = blocks[i];
                var linkMatch = Regex.Match(block, @"(?m)^\s+link:\s*(.+)$");
                if (!linkMatch.Success) continue;

                var rawVal = linkMatch.Groups[1].Value.Trim().Trim('"', '\'');
                string rawLink;
                try { rawLink = Uri.UnescapeDataString(rawVal); }
                catch { rawLink = rawVal; }
                var slMatch = Regex.Match(rawLink, @"sl\|([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})", RegexOptions.IgnoreCase);
                if (!slMatch.Success) continue;

                var nameMatch = Regex.Match(block, @"(?m)^\s+name:\s*(.+)$");
                var name = nameMatch.Success ? nameMatch.Groups[1].Value.Trim().Trim('"', '\'') : string.Empty;
                var lower = name.ToLowerInvariant();

                int prio;
                if (lower.Contains("fru") || lower.Contains("dmu") || lower.Contains("dsr")
                    || lower.Contains("top") || lower.Contains("tea") || lower.Contains("ucob")
                    || lower.Contains("uwu") || lower.Contains("ultimate") || lower.Contains("chaotic")
                    || lower.Contains("criterion") || lower.Contains("synced"))
                {
                    prio = 2;
                }
                else if (lower.Contains("week 1") || lower.Contains("prog"))
                {
                    prio = 1;
                }
                else
                {
                    prio = 0;
                }

                candidates.Add((prio, i, name, slMatch.Groups[1].Value));
            }

            var deduped = candidates
                .GroupBy(c => c.Uuid, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderBy(c => c.Priority).ThenBy(c => c.Order).First())
                .OrderBy(c => c.Priority)
                .ThenBy(c => c.Order)
                .ToList();

            if (deduped.Count == 0)
                return false;

            var hasPrio0 = deduped.Any(c => c.Priority == 0);
            var selected = (hasPrio0 ? deduped.Where(c => c.Priority <= 1) : deduped)
                .Take(6)
                .ToList();

            var fetchTasks = selected.Select(async entry =>
            {
                try
                {
                    var json = await _http.GetStringAsync($"https://api.xivgear.app/shortlink/{entry.Uuid}", ct).ConfigureAwait(false);
                    return ExtractXivGearSets(JObject.Parse(json), entry.Name);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _log.Debug($"[Gearlight] Aviso ao ler shortlink BiS {entry.Uuid} ({jobAbbr}): {ex.Message}");
                    return new List<BisGearsetRef>();
                }
            });

            var results = await Task.WhenAll(fetchTasks).ConfigureAwait(false);
            var allSets = new List<BisGearsetRef>();
            var seenSignatures = new HashSet<string>(StringComparer.Ordinal);

            foreach (var list in results)
            {
                foreach (var set in list)
                {
                    var sig = string.Join(",", set.Slots.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value.ItemId}"));
                    if (seenSignatures.Add(sig))
                    {
                        allSets.Add(set);
                    }
                }
            }

            if (allSets.Count == 0)
                return false;

            var sheetName = string.IsNullOrWhiteSpace(patch)
                ? $"{jobAbbr} BiS"
                : $"{jobAbbr} BiS (Patch {patch})";
            target.Publish(allSets, sheetName, Loc.T("The Balance (Oficial)"));
            _log.Information($"[Gearlight] BiS oficial do The Balance carregado para {jobAbbr}: {allSets.Count} sets (Patch {patch})");
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Gearlight] Fallback The Balance falhou para {jobAbbr}: {ex.Message}");
            return false;
        }
    }

    private List<BisGearsetRef> ExtractXivGearSets(JObject root, string? fallbackSetName = null)
    {
        var setsArr = root["sets"] as JArray;
        var parsedSets = new List<BisGearsetRef>();

        if (setsArr != null)
        {
            foreach (var token in setsArr)
            {
                if (token is not JObject setObj) continue;
                if (setObj["isSeparator"]?.Value<bool>() == true) continue;
                var parsed = ParseXivGearSingleSet(setObj);
                if (parsed != null && parsed.Slots.Count > 0)
                    parsedSets.Add(parsed);
            }
        }
        else if (root["items"] is JObject)
        {
            var parsed = ParseXivGearSingleSet(root);
            if (parsed != null && parsed.Slots.Count > 0)
            {
                if (!string.IsNullOrWhiteSpace(fallbackSetName)
                    && (parsed.Name.Length <= 8 || parsed.Name.Equals("BiS Set", StringComparison.OrdinalIgnoreCase) || parsed.Name.Contains("Unnamed", StringComparison.OrdinalIgnoreCase)))
                {
                    parsed = parsed with { Name = fallbackSetName };
                }
                parsedSets.Add(parsed);
            }
        }

        return parsedSets;
    }

    private async Task LoadFromCustomUrlAsync(string input, JobBisSheet target, CancellationToken ct)
    {
        var trimmed = input.Trim();

        // 1. Etro link: https://etro.gg/gearset/<uuid>
        var etroMatch = Regex.Match(trimmed, @"etro\.gg/(?:api/)?gearsets?/([0-9a-fA-F\-]{36})", RegexOptions.IgnoreCase);
        if (etroMatch.Success)
        {
            var id = etroMatch.Groups[1].Value;
            var json = await _http.GetStringAsync($"https://etro.gg/api/gearsets/{id}/", ct).ConfigureAwait(false);
            ParseEtroJson(json, target, Loc.T("Etro (Link Personalizado)"));
            return;
        }

        // 2. XivGear static bis link: xivgear.app/?page=bis|pld|current or #/bis/pld/current
        var bisPathMatch = Regex.Match(trimmed, @"bis[|/]+([a-z]{3}[|/][A-Za-z0-9_\-|/.]+)", RegexOptions.IgnoreCase);
        if (bisPathMatch.Success)
        {
            var relPath = bisPathMatch.Groups[1].Value.Replace('|', '/').TrimEnd('/');
            var segments = relPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(s => s is "." or ".." || s.Contains("..")))
            {
                target.StatusMessage = Loc.T("Link inválido. Cole um link do XivGear (xivgear.app) ou Etro (etro.gg).");
                target.State = BisLoadState.Error;
                return;
            }
            relPath = string.Join('/', segments);
            if (!relPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) relPath += ".json";
            var json = await _http.GetStringAsync($"{StaticBisBaseUrl}/{relPath}", ct).ConfigureAwait(false);
            ParseXivGearJson(json, target, Loc.T("XivGear BiS (Link Personalizado)"));
            return;
        }

        // 3. XivGear shortlink: xivgear.app/?page=sl|<uuid> or api.xivgear.app/shortlink/<uuid> or raw UUID
        var slMatch = Regex.Match(trimmed, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
        if (slMatch.Success)
        {
            var id = slMatch.Groups[1].Value;
            var json = await _http.GetStringAsync($"https://api.xivgear.app/shortlink/{id}", ct).ConfigureAwait(false);
            ParseXivGearJson(json, target, Loc.T("XivGear (Link Personalizado)"));
            return;
        }

        // 4. Direct JSON URL (HTTPS only)
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var direct) && direct.Scheme == Uri.UriSchemeHttps)
        {
            var json = await _http.GetStringAsync(trimmed, ct).ConfigureAwait(false);
            ParseXivGearJson(json, target, Loc.T("JSON Externo"));
            return;
        }

        target.StatusMessage = Loc.T("Link inválido. Cole um link do XivGear (xivgear.app) ou Etro (etro.gg).");
        target.State = BisLoadState.Error;
    }

    private void ParseXivGearJson(string json, JobBisSheet target, string sourceLabel)
    {
        var root = JObject.Parse(json);
        var sheetName = root["name"]?.ToString() ?? $"{target.JobAbbr} BiS";
        var parsedSets = ExtractXivGearSets(root);

        if (parsedSets.Count == 0)
        {
            target.StatusMessage = Loc.T("Nenhum set de equipamento encontrado neste JSON.");
            target.State = BisLoadState.NotAvailable;
            return;
        }

        target.Publish(parsedSets, sheetName, sourceLabel);
        _log.Information($"[Gearlight] BiS carregado para {target.JobAbbr}: '{sheetName}' ({parsedSets.Count} sets)");
    }

    private BisGearsetRef? ParseXivGearSingleSet(JObject setObj)
    {
        if (setObj["items"] is not JObject itemsObj) return null;

        var slots = new Dictionary<int, BisSlotRef>();
        var slotMapping = new (string Key, int SlotIdx)[]
        {
            ("Weapon", 0),
            ("OffHand", 1),
            ("Head", 2),
            ("Body", 3),
            ("Hand", 4),
            ("Legs", 6),
            ("Feet", 7),
            ("Ears", 8),
            ("Neck", 9),
            ("Wrist", 10),
            ("RingLeft", 11),
            ("RingRight", 12),
        };

        foreach (var (key, slotIdx) in slotMapping)
        {
            if (itemsObj[key] is not JObject itemObj) continue;
            var itemId = itemObj["id"]?.Value<uint>() ?? 0u;
            if (itemId == 0) continue;

            var materias = new List<BisMateriaRef>();
            if (itemObj["materia"] is JArray matArr)
            {
                foreach (var mt in matArr)
                {
                    var matId = mt["id"]?.Value<uint>() ?? 0u;
                    if (matId <= 0) continue;
                    materias.Add(ResolveMateriaRef(matId));
                }
            }

            slots[slotIdx] = BuildBisSlotRef(slotIdx, itemId, materias);
        }

        var foodId = setObj["food"]?.Value<uint>() ?? 0u;
        var (foodName, foodIcon) = ResolveFood(foodId);

        return new BisGearsetRef(
            Name: setObj["name"]?.ToString() ?? "BiS Set",
            Description: setObj["description"]?.ToString() ?? string.Empty,
            FoodItemId: foodId,
            FoodName: foodName,
            FoodIconId: foodIcon,
            Slots: slots);
    }

    private void ParseEtroJson(string json, JobBisSheet target, string sourceLabel)
    {
        var root = JObject.Parse(json);
        var setName = root["name"]?.ToString() ?? $"{target.JobAbbr} BiS (Etro)";
        var slots = new Dictionary<int, BisSlotRef>();
        var materiaRoot = root["materia"] as JObject;

        var etroSlots = new (string Key, int SlotIdx)[]
        {
            ("weapon", 0),
            ("offHand", 1),
            ("head", 2),
            ("body", 3),
            ("hands", 4),
            ("legs", 6),
            ("feet", 7),
            ("ears", 8),
            ("neck", 9),
            ("wrists", 10),
            ("fingerL", 11),
            ("fingerR", 12),
        };

        foreach (var (key, slotIdx) in etroSlots)
        {
            var itemId = root[key]?.Value<uint>() ?? 0u;
            if (itemId == 0) continue;

            var materias = new List<BisMateriaRef>();
            // Etro stores materia keyed by itemId (or "<itemId>L"/"<itemId>R" for rings)
            JObject? matObj = null;
            if (materiaRoot != null)
            {
                if (slotIdx == 11) matObj = materiaRoot[$"{itemId}L"] as JObject ?? materiaRoot[$"{itemId}"] as JObject;
                else if (slotIdx == 12) matObj = materiaRoot[$"{itemId}R"] as JObject ?? materiaRoot[$"{itemId}"] as JObject;
                else matObj = materiaRoot[$"{itemId}"] as JObject;
            }

            if (matObj != null)
            {
                foreach (var prop in matObj.Properties().OrderBy(p => p.Name))
                {
                    var matId = prop.Value?.Value<uint>() ?? 0u;
                    if (matId > 0) materias.Add(ResolveMateriaRef(matId));
                }
            }

            slots[slotIdx] = BuildBisSlotRef(slotIdx, itemId, materias);
        }

        if (slots.Count == 0)
        {
            target.StatusMessage = Loc.T("Gearset do Etro vazio ou formato não reconhecido.");
            target.State = BisLoadState.NotAvailable;
            return;
        }

        var foodId = root["food"]?.Value<uint>() ?? 0u;
        var (foodName, foodIcon) = ResolveFood(foodId);

        target.Publish([new BisGearsetRef(setName, string.Empty, foodId, foodName, foodIcon, slots)], setName, sourceLabel);
    }

    /// <summary>
    /// Crafter / gatherer "BiS" from the game data: the highest item level piece each slot can take for this job
    /// (newest on ties; a unique ring is not doubled). No materia: melds for crafters depend on the player's goals.
    /// </summary>
    private void BuildBestFromGameData(string jobKey, JobBisSheet target)
    {
        var jobId = _englishAbbrByJob.FirstOrDefault(kv => kv.Value == jobKey).Key;
        var categories = _dataManager.GetExcelSheet<ClassJobCategory>();
        if (jobId == 0 || _items == null || categories == null)
        {
            target.StatusMessage = Loc.T("BiS automático de {0} indisponível no momento (cole um link do XivGear ou Etro abaixo!).", jobKey);
            target.State = BisLoadState.NotAvailable;
            return;
        }

        var allowed = new Dictionary<uint, bool>();
        bool JobIn(uint categoryRow)
        {
            if (allowed.TryGetValue(categoryRow, out var ok)) return ok;
            ok = categoryRow > 1 && categories.GetRowOrDefault(categoryRow) is { } c && jobKey switch
            {
                "CRP" => c.CRP, "BSM" => c.BSM, "ARM" => c.ARM, "GSM" => c.GSM, "LTW" => c.LTW, "WVR" => c.WVR,
                "ALC" => c.ALC, "CUL" => c.CUL, "MIN" => c.MIN, "BTN" => c.BTN, "FSH" => c.FSH,
                _ => false,
            };
            allowed[categoryRow] = ok;
            return ok;
        }

        // best (and second best, for the rings) per slot
        var best = new Dictionary<int, List<Item>>();
        foreach (var row in _items)
        {
            if (row.LevelItem.RowId <= 1 || !JobIn(row.ClassJobCategory.RowId)) continue;
            if (row.EquipSlotCategory.ValueNullable is not { } e) continue;
            var slot = e.MainHand == 1 ? 0 : e.OffHand == 1 ? 1 : e.Head == 1 ? 2 : e.Body == 1 ? 3 : e.Gloves == 1 ? 4
                : e.Legs == 1 ? 6 : e.Feet == 1 ? 7 : e.Ears == 1 ? 8 : e.Neck == 1 ? 9 : e.Wrists == 1 ? 10
                : e.FingerR == 1 || e.FingerL == 1 ? 11 : -1;
            if (slot < 0 || string.IsNullOrWhiteSpace(row.Name.ExtractText())) continue;
            if (!best.TryGetValue(slot, out var list)) best[slot] = list = new List<Item>();
            list.Add(row);
        }

        var slots = new Dictionary<int, BisSlotRef>();
        uint topIlvl = 0;
        foreach (var (slot, list) in best)
        {
            var ordered = list.OrderByDescending(i => i.LevelItem.RowId).ThenByDescending(i => i.RowId).ToList();
            var first = ordered[0];
            slots[slot] = BuildBisSlotRef(slot, first.RowId, new List<BisMateriaRef>());
            topIlvl = Math.Max(topIlvl, first.LevelItem.RowId);
            if (slot == 11)
            {
                // second ring: the same one again unless it is unique (can't wear two)
                var second = first.IsUnique ? ordered.Skip(1).FirstOrDefault(i => i.RowId != first.RowId) : first;
                if (second.RowId != 0) slots[12] = BuildBisSlotRef(12, second.RowId, new List<BisMateriaRef>());
            }
        }

        if (slots.Count == 0)
        {
            target.StatusMessage = Loc.T("BiS automático de {0} indisponível no momento (cole um link do XivGear ou Etro abaixo!).", jobKey);
            target.State = BisLoadState.NotAvailable;
            return;
        }

        var name = Loc.T("Melhor equipamento do jogo (ILV {0})", topIlvl);
        target.Publish(
            [new BisGearsetRef(name,
                Loc.T("A peça de maior nível de cada slot para este job, pelos dados do jogo (sem matérias). Cole um link do Etro abaixo para usar o seu próprio set."),
                0, null, 0, slots)],
            name,
            Loc.T("Dados do jogo"));
        _log.Information($"[Gearlight] BiS de {jobKey} montado pelos dados do jogo: {slots.Count} peças, ILV máx. {topIlvl}.");
    }

    private BisSlotRef BuildBisSlotRef(int slotIdx, uint itemId, List<BisMateriaRef> materias)
    {
        Item? item = null;
        if (!_disposed) { try { item = _items?.GetRowOrDefault(itemId); } catch { } }
        var name = item?.Name.ExtractText() ?? $"Item #{itemId}";
        var iconId = (uint)(item?.Icon ?? 0);
        var ilvl = item?.LevelItem.RowId ?? 0;
        var rarity = item?.Rarity ?? 3;
        var slotName = slotIdx >= 0 && slotIdx < GameDataService.SlotNames.Length
            ? GameDataService.SlotNames[slotIdx]
            : $"Slot {slotIdx}";

        return new BisSlotRef(slotIdx, slotName, itemId, name, iconId, ilvl, rarity, materias);
    }

    private BisMateriaRef ResolveMateriaRef(uint matItemId)
    {
        Item? item = null;
        if (!_disposed) { try { item = _items?.GetRowOrDefault(matItemId); } catch { } }
        var name = item?.Name.ExtractText() ?? $"Materia #{matItemId}";
        var iconId = (uint)(item?.Icon ?? 0);
        var shortStat = _materiaShortStatByItemId.TryGetValue(matItemId, out var s) ? s : name;
        return new BisMateriaRef(matItemId, name, shortStat, iconId);
    }

    private (string? Name, uint IconId) ResolveFood(uint foodId)
    {
        if (foodId == 0 || _disposed) return (null, 0);
        Item? item = null;
        try { item = _items?.GetRowOrDefault(foodId); } catch { }
        if (!item.HasValue) return (null, 0);
        return (item.Value.Name.ExtractText(), item.Value.Icon);
    }

    private static string AbbreviateStat(string stat) => stat switch
    {
        "Critical Hit" => "Crit",
        "Direct Hit Rate" => "DH",
        "Determination" => "Det",
        "Skill Speed" => "SkS",
        "Spell Speed" => "SpS",
        "Tenacity" => "Ten",
        "Piety" => "Pie",
        _ => stat.Length > 6 ? stat[..6] : stat,
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        _http.Dispose();
        _cts.Dispose();
    }
}
