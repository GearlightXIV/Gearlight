using System.Reflection;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;

namespace Gearlight.Localization;

/// <summary>
/// UI localization. Source strings in code are pt-BR and double as lookup keys: <c>Loc.T("Pausar")</c>.
/// Each other language is a JSON file mapping those pt-BR keys to its translation:
///   - embedded:  Localization/&lt;code&gt;.json (add the file, rebuild — it is picked up automatically)
///   - drop-in:   &lt;plugin config dir&gt;/lang/&lt;code&gt;.json (no rebuild; overrides embedded keys)
/// Interpolated texts use numbered holes: <c>Loc.T("Rank {0}/{1}", rank, max)</c>.
/// Missing keys fall back to pt-BR, so a partial translation never breaks the UI.
/// </summary>
public static class Loc
{
    public const string SourceLanguageCode = "pt-BR";
    public const string DefaultLanguageCode = "en";

    private sealed record Language(string Code, string Name, Dictionary<string, string>? Map);

    private static readonly List<Language> Languages = new() { new(SourceLanguageCode, "Português (Brasil)", null) };
    private static Dictionary<string, string>? _active;

    public static string CurrentCode { get; private set; } = SourceLanguageCode;

    public static IReadOnlyList<(string Code, string Name)> Available => Languages.Select(l => (l.Code, l.Name)).ToList();

    public static void Initialize(string? userLanguageDir, IPluginLog log)
    {
        var asm = Assembly.GetExecutingAssembly();
        foreach (var res in asm.GetManifestResourceNames().Where(n => n.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && n.Contains(".Localization.")))
        {
            try
            {
                using var stream = asm.GetManifestResourceStream(res);
                if (stream == null) continue;
                using var reader = new StreamReader(stream);
                Register(reader.ReadToEnd(), res, log);
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"[Gearlight] Falha ao carregar idioma embutido {res}");
            }
        }

        if (!string.IsNullOrEmpty(userLanguageDir) && Directory.Exists(userLanguageDir))
        {
            foreach (var file in Directory.EnumerateFiles(userLanguageDir, "*.json"))
            {
                try
                {
                    Register(File.ReadAllText(file), file, log);
                }
                catch (Exception ex)
                {
                    log.Warning(ex, $"[Gearlight] Falha ao carregar idioma {file}");
                }
            }
        }
    }

    private static void Register(string json, string origin, IPluginLog log)
    {
        var map = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
        if (map == null) return;

        var code = map.TryGetValue("_code", out var c) && !string.IsNullOrWhiteSpace(c)
            ? c.Trim()
            : Path.GetFileNameWithoutExtension(origin).Split('.').Last();
        var name = map.TryGetValue("_language", out var n) && !string.IsNullOrWhiteSpace(n) ? n.Trim() : code;
        foreach (var meta in map.Keys.Where(k => k.StartsWith('_')).ToList()) map.Remove(meta);

        var existing = Languages.FindIndex(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0 && Languages[existing].Map is { } baseMap)
        {
            // Drop-in file for an embedded language: merge (drop-in wins).
            foreach (var (k, v) in map) baseMap[k] = v;
        }
        else if (existing < 0)
        {
            Languages.Add(new Language(code, name, map));
        }

        log.Information($"[Gearlight] Idioma carregado: {name} ({code}), {map.Count} textos.");
    }

    public static void SetLanguage(string? code)
    {
        var lang = Languages.FirstOrDefault(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
                   ?? Languages.FirstOrDefault(l => l.Code.Equals(DefaultLanguageCode, StringComparison.OrdinalIgnoreCase))
                   ?? Languages[0];
        CurrentCode = lang.Code;
        _active = lang.Map;
    }

    /// <summary>Translates a pt-BR source text (returned as-is when untranslated).</summary>
    public static string T(string key)
        => _active != null && _active.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v : key;

    /// <summary>Translates a pt-BR template with numbered holes and formats it.</summary>
    public static string T(string key, params object?[] args)
    {
        var fmt = T(key);
        try
        {
            return string.Format(fmt, args);
        }
        catch (FormatException)
        {
            return string.Format(key, args); // broken translation: fall back to the source template
        }
    }
}
