using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;

namespace Gearlight.Services;

/// <summary>
/// Optional Honorific integration (custom titles): reads the local player's custom title (text + color) over IPC so the
/// HUD shows what players see in game, and opens Honorific's own editor (/honorific) — Honorific's IPC is meant for
/// sync plugins, so permanent editing stays in its UI. Everything no-ops when Honorific isn't installed.
/// </summary>
public sealed class HonorificBridge
{
    public sealed record CustomTitle(string Text, bool IsPrefix, Vector4? Color);

    private readonly ICommandManager _commands;
    private readonly ICallGateSubscriber<(uint, uint)> _apiVersion;
    private readonly ICallGateSubscriber<string> _getLocalTitle;

    private DateTime _nextPoll = DateTime.MinValue;
    private CustomTitle? _cached;
    private bool _available;

    public HonorificBridge(IDalamudPluginInterface pi, ICommandManager commands)
    {
        _commands = commands;
        _apiVersion = pi.GetIpcSubscriber<(uint, uint)>("Honorific.ApiVersion");
        _getLocalTitle = pi.GetIpcSubscriber<string>("Honorific.GetLocalCharacterTitle");
    }

    public bool IsAvailable
    {
        get
        {
            Poll();
            return _available;
        }
    }

    /// <summary>Active custom title of the local player, or null (none / Honorific missing). Polled at most once a second.</summary>
    public CustomTitle? LocalTitle
    {
        get
        {
            Poll();
            return _cached;
        }
    }

    public void OpenEditor()
    {
        try
        {
            _commands.ProcessCommand("/honorific");
        }
        catch
        {
            // Honorific unloaded meanwhile
        }
    }

    private void Poll()
    {
        if (DateTime.UtcNow < _nextPoll) return;
        _nextPoll = DateTime.UtcNow.AddSeconds(1);

        try
        {
            _apiVersion.InvokeFunc();
            _available = true;
        }
        catch
        {
            _available = false;
            _cached = null;
            return;
        }

        try
        {
            _cached = Parse(_getLocalTitle.InvokeFunc());
        }
        catch
        {
            _cached = null;
        }
    }

    private static CustomTitle? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var o = JObject.Parse(json);
        var text = o["Title"]?.ToString();
        if (string.IsNullOrWhiteSpace(text)) return null;

        Vector4? color = null;
        if (o["Color"] is JObject c && c["X"] != null)
            color = new Vector4(c.Value<float>("X"), c.Value<float>("Y"), c.Value<float>("Z"), 1f);
        else if (o["Color"] is JArray a && a.Count >= 3)
            color = new Vector4(a[0].Value<float>(), a[1].Value<float>(), a[2].Value<float>(), 1f);

        return new CustomTitle(text, o.Value<bool?>("IsPrefix") ?? false, color);
    }
}
