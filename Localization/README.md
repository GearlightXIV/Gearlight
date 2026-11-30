# Localization

The UI source texts are written in **pt-BR** directly in code and double as lookup keys:

```csharp
ImGui.Button(Loc.T("Pausar"));                       // plain text
Loc.T("Rank {0}/{1} • Máx", tr.Rank, tr.MaxRank);    // numbered holes, string.Format style
```

Every other language is a JSON file here (`en.json`, …) mapping those pt-BR keys to its translation, plus
`_language` (name shown in the selector) and `_code`. Files in this folder are embedded and auto-discovered;
the default language is English (`Configuration.UiLanguage = "en"`). Missing keys fall back to pt-BR.

## Add a language

1. `python tools/new_language.py fr "Français"` — creates `fr.json` pre-filled with the English texts.
2. Translate the values. Keep placeholders exactly: `{0}`, `{1:N0}`, `%d`, `%.0f%%`, `\n`.
3. `python tools/check_localization.py` — reports missing keys / placeholder mismatches.
4. Rebuild. The language shows up in **3D Studio → language selector**.

Testing without rebuilding: drop the JSON into `%APPDATA%\XIVLauncher\pluginConfigs\Gearlight\lang\`
(it is loaded at startup and overrides embedded keys).

## Add a new UI text

Write it in pt-BR wrapped in `Loc.T(...)`, add the key to every `*.json`, run the checker.
