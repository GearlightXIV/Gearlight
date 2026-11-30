using System.Collections.Concurrent;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace Gearlight.Rendering;

/// <summary>
/// Crash-safe game icon lookup. <see cref="ITextureProvider.GetFromGameIcon"/> THROWS (IconNotFoundException) when an
/// icon id doesn't exist in the client — some Excel rows point at icons that were never shipped — which takes the
/// whole window down. Always use <see cref="TryGetIcon"/> instead; missing ids are remembered so we don't retry
/// every frame, and a missing HQ variant falls back to the normal icon.
/// </summary>
public static class SafeIcons
{
    private static readonly ConcurrentDictionary<(uint Id, bool Hq, bool HiRes), byte> Missing = new();

    public static IDalamudTextureWrap? TryGetIcon(this ITextureProvider provider, uint iconId, bool itemHq = false, bool hiRes = true)
    {
        if (iconId == 0) return null;

        // Some icons only ship at normal resolution (no _hr1) or without an HQ variant: try the closest available.
        return TryGetExact(provider, iconId, itemHq, hiRes)
               ?? (itemHq ? TryGetExact(provider, iconId, false, hiRes) : null)
               ?? (hiRes ? TryGetExact(provider, iconId, itemHq, false) : null)
               ?? (itemHq && hiRes ? TryGetExact(provider, iconId, false, false) : null);
    }

    private static IDalamudTextureWrap? TryGetExact(ITextureProvider provider, uint iconId, bool itemHq, bool hiRes)
    {
        var key = (iconId, itemHq, hiRes);
        if (Missing.ContainsKey(key)) return null;

        try
        {
            if (provider.TryGetFromGameIcon(new GameIconLookup(iconId, itemHq, hiRes), out var texture))
                return texture.GetWrapOrDefault();
        }
        catch
        {
            // treat any lookup failure like a missing icon
        }

        Missing[key] = 0;
        return null;
    }
}
