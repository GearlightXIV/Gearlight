using Gearlight.Localization;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;

namespace Gearlight.Rendering;

/// <summary>
/// Real supersampling for the CharaView 3D stage.
///
/// FFXIV creates every CharaView render resource once at startup (RenderTargetManager init, RVA ~0x2D5150 at the time
/// of writing) with a hardcoded 576x960 size. Those Kernel textures are read fresh from <see cref="RenderTargetManager"/>
/// every frame by the offscreen renderer, and viewports are derived from each texture's own size, so we can swap in
/// larger textures with identical formats/flags and the game renders the character at N× resolution natively.
///
/// Swapped set (all 576x960 in vanilla): 8 per-slot final textures (+0x2C8) and 22 shared G-buffer / light / depth
/// targets (+0x308..+0x3D8), plus the reduced 1/2-1/4-1/8 chain (+0x3E0..+0x418). Everything is validated against the creation table below before any pointer is touched,
/// so a game patch that changes the layout simply disables the feature instead of corrupting the renderer.
/// </summary>
public sealed unsafe class CharaViewSupersampler : IDisposable
{
    public const int BaseWidth = 576;
    public const int BaseHeight = 960;

    private const uint FlagRt = (uint)TextureFlags.TextureRenderTarget;
    private const uint FlagDs = (uint)TextureFlags.TextureDepthStencil;
    private const uint FlagUser = (uint)TextureFlags.UserManaged;

    private readonly record struct Slot(int Offset, TextureFormat Format, uint Flags, int Divisor = 1);

    // Mirrors the CreateTexture2D calls in RenderTargetManager init (format & flags passed by the game itself).
    private static readonly Slot[] Slots = BuildSlots();

    private static Slot[] BuildSlots()
    {
        var list = new List<Slot>();
        for (var i = 0; i < 8; i++) list.Add(new(0x2C8 + i * 8, TextureFormat.B8G8R8A8_UNORM, FlagRt)); // CharaViewTextures[8]
        foreach (var o in new[] { 0x308, 0x310, 0x318, 0x320, 0x328 }) list.Add(new(o, TextureFormat.B8G8R8A8_UNORM, FlagRt)); // CharaView G-buffers
        list.Add(new(0x330, TextureFormat.R8_UNORM, FlagRt));
        list.Add(new(0x338, TextureFormat.R8_UNORM, FlagRt));
        list.Add(new(0x340, TextureFormat.R16G16B16A16_FLOAT, FlagRt));
        list.Add(new(0x348, TextureFormat.R16G16B16A16_FLOAT, FlagRt));
        list.Add(new(0x358, TextureFormat.R16G16B16A16_FLOAT, FlagRt));
        foreach (var o in new[] { 0x378, 0x380, 0x388 }) list.Add(new(o, TextureFormat.B8G8R8A8_UNORM, FlagRt)); // semitransparent G-buffers
        list.Add(new(0x3A0, TextureFormat.R8_UNORM, FlagRt));
        list.Add(new(0x3A8, TextureFormat.R8_UNORM, FlagRt));
        list.Add(new(0x3B0, TextureFormat.R16G16B16A16_FLOAT, FlagRt));
        list.Add(new(0x3B8, TextureFormat.R16G16B16A16_FLOAT, FlagRt));
        list.Add(new(0x3C8, TextureFormat.R16G16B16A16_FLOAT, FlagRt));
        list.Add(new(0x3D0, TextureFormat.D24_UNORM_S8_UINT_3, FlagUser));
        list.Add(new(0x360, TextureFormat.D24_UNORM_S8_UINT_3, FlagDs));
        list.Add(new(0x368, TextureFormat.D24_UNORM_S8_UINT_3, FlagUser));
        list.Add(new(0x3D8, TextureFormat.D24_UNORM_S8_UINT_3, FlagDs));
        // Reduced-size CharaView chain (1/2, 1/4, 1/8 of 576x960). Left at vanilla size they were magnified ~8x on a
        // supersampled stage: Hrothgar fur / skin came out in big blocks (clothes were fine).
        list.Add(new(0x3E0, TextureFormat.R16G16B16A16_FLOAT, FlagRt, 2));
        list.Add(new(0x3E8, TextureFormat.R16G16B16A16_FLOAT, FlagRt, 2));
        list.Add(new(0x3F0, TextureFormat.R16G16B16A16_FLOAT, FlagRt, 4));
        list.Add(new(0x3F8, TextureFormat.R16G16B16A16_FLOAT, FlagRt, 4));
        list.Add(new(0x400, TextureFormat.R16G16B16A16_FLOAT, FlagRt, 8));
        list.Add(new(0x408, TextureFormat.R16G16B16A16_FLOAT, FlagRt, 8));
        list.Add(new(0x410, TextureFormat.R16G16B16A16_FLOAT, FlagRt, 8));
        list.Add(new(0x418, (TextureFormat)0x2250, FlagRt, 2));
        return list.ToArray();
    }

    private sealed class PendingRelease
    {
        public required Texture*[] Textures;
        public int FramesLeft;
    }

    private readonly IPluginLog _log;
    private readonly Texture*[] _originals = new Texture*[Slots.Length];
    private readonly Texture*[] _replacements = new Texture*[Slots.Length];
    private readonly List<PendingRelease> _pending = new();

    private bool _active;
    private bool _permanentlyDisabled;
    private DateTime _retryAfter = DateTime.MinValue;
    private int _allocFailures;
    private float _activeScale = 1f;
    private float _activeAspect = BaseAspect;
    private bool _disposed;

    /// <summary>Vanilla CharaView target aspect (576/960).</summary>
    public const float BaseAspect = (float)BaseWidth / BaseHeight;
    private const int MaxDimension = 4096;

    // Process-wide hand-off: an instance unloaded with the stage open can't wait frames to release its targets, so it
    // leaves their addresses here; the next instance (same game process) releases them after a few frames. Without
    // this every dev reload leaked ~1 GB of VRAM until supersampling could no longer allocate.
    private const string LeakEnvVar = "GEARLIGHT_SS_PENDING_RELEASE";

    public CharaViewSupersampler(IPluginLog log)
    {
        _log = log;
        AdoptLeakedTextures();
    }

    private void AdoptLeakedTextures()
    {
        try
        {
            var list = Environment.GetEnvironmentVariable(LeakEnvVar);
            Environment.SetEnvironmentVariable(LeakEnvVar, null);
            if (string.IsNullOrWhiteSpace(list)) return;
            var parts = list.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var ptrs = new Texture*[parts.Length];
            for (var i = 0; i < parts.Length; i++)
                ptrs[i] = (Texture*)(nint)long.Parse(parts[i], System.Globalization.NumberStyles.HexNumber);
            _pending.Add(new PendingRelease { Textures = ptrs, FramesLeft = 8 });
            _log.Information($"[Gearlight] Supersampling: liberando {ptrs.Length} render targets deixados pela instância anterior do plugin.");
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Gearlight] Supersampling: não foi possível recuperar render targets da instância anterior.");
        }
    }

    public bool IsActive => _active;
    public float ActiveScale => _active ? _activeScale : 1f;

    /// <summary>Wanted but not on yet because the previous set is still being freed (reopening right after closing).</summary>
    public bool WaitingToActivate { get; private set; }
    public string? DisabledReason { get; private set; }

    /// <summary>
    /// Call every framework tick (main thread). Applies, changes or removes the replacement targets.
    /// <paramref name="aspect"/> widens them beyond the vanilla 0.6 portrait column (the stage camera is set to the
    /// same aspect), so a wider hero column keeps square pixels instead of being stretched.
    /// </summary>
    public void Update(float requestedScale, bool wanted, float aspect = BaseAspect)
    {
        if (_disposed) return;

        TickPendingReleases();
        WaitingToActivate = false;

        var scale = NormalizeScale(requestedScale);
        aspect = Math.Clamp(MathF.Round(aspect, 2), BaseAspect, 1.6f);
        var widened = aspect > BaseAspect + 0.01f;
        if (!wanted || (scale <= 1f && !widened) || _permanentlyDisabled)
        {
            if (_active) Deactivate();
            return;
        }

        if (_active)
        {
            if (MathF.Abs(scale - _activeScale) < 0.01f && MathF.Abs(aspect - _activeAspect) < 0.01f && StillOwnsSlots()) return;
            Deactivate();
        }

        if (_pending.Count > 0)                            // wait until the old set is actually freed
        {
            WaitingToActivate = true;
            return;
        }
        if (DateTime.UtcNow < _retryAfter) return;         // recent allocation failure: try again a bit later
        Activate(scale, aspect);
    }

    private static float NormalizeScale(float s) => s switch
    {
        >= 2.9f => 3.0f,
        >= 1.9f => 2.0f,
        >= 1.4f => 1.5f,
        _ => 1.0f,
    };

    private void Activate(float scale, float aspect)
    {
        var rtm = RenderTargetManager.Instance();
        var dev = Device.Instance();
        if (rtm == null || dev == null) return;

        var basePtr = (byte*)rtm;

        // 1) Validate the whole set first — never touch anything if this game build differs.
        for (var i = 0; i < Slots.Length; i++)
        {
            var tex = *(Texture**)(basePtr + Slots[i].Offset);
            if (tex == null)
            {
                DisableForSession($"textura nula em +0x{Slots[i].Offset:X}");
                return;
            }

            var ew = BaseWidth / Slots[i].Divisor;
            var eh = BaseHeight / Slots[i].Divisor;
            if (tex->ActualWidth != ew || tex->ActualHeight != eh || tex->TextureFormat != Slots[i].Format)
            {
                DisableForSession($"+0x{Slots[i].Offset:X} é {tex->ActualWidth}x{tex->ActualHeight} fmt=0x{(uint)tex->TextureFormat:X} " +
                                  $"(esperado {ew}x{eh} fmt=0x{(uint)Slots[i].Format:X})");
                return;
            }
        }

        // 2) Create every replacement before swapping anything. Candidate sizes, best first: the requested aspect within
        //    the same pixel budget as plain N× supersampling (38 targets, several 8 bytes/px: a 2880² set is >1 GB and
        //    failed to allocate), then the vanilla aspect, then lower scales. Only if all fail is it disabled.
        var size = stackalloc int[2];
        var created = false;
        foreach (var (s, a) in Candidates(scale, aspect))
        {
            var budget = (double)BaseWidth * s * BaseHeight * s;
            var h = (int)Math.Min(BaseHeight * s, Math.Sqrt(budget / a));
            size[1] = Math.Max(8, Math.Min(MaxDimension, h) & ~7);
            size[0] = Math.Max(8, Math.Min(MaxDimension, (int)MathF.Round(size[1] * a)) & ~7);
            if (TryCreateSet(dev, size)) { created = true; break; }
        }
        if (!created)
        {
            // VRAM can be temporarily short (another set still releasing, game loading a zone): retry a few times.
            if (++_allocFailures >= 4) DisableForSession(Loc.T("falha de alocação na GPU"));
            else
            {
                _retryAfter = DateTime.UtcNow.AddSeconds(5);
                _log.Warning($"[Gearlight] Supersampling: sem memória de vídeo agora; nova tentativa em 5 s ({_allocFailures}/3).");
            }
            return;
        }
        _allocFailures = 0;

        // 3) Swap pointers (main thread, between frames). Originals stay alive for restore.
        for (var i = 0; i < Slots.Length; i++)
        {
            var slot = (Texture**)(basePtr + Slots[i].Offset);
            _originals[i] = *slot;
            *slot = _replacements[i];
        }

        _active = true;
        _activeScale = scale;
        _activeAspect = aspect;
        _log.Information($"[Gearlight] Supersampling nativo do CharaView ativo: {BaseWidth}x{BaseHeight} -> {size[0]}x{size[1]} ({Slots.Length} render targets).");
    }

    private static IEnumerable<(float Scale, float Aspect)> Candidates(float scale, float aspect)
    {
        yield return (scale, aspect);
        if (aspect > BaseAspect + 0.01f) yield return (scale, BaseAspect);
        foreach (var lower in new[] { 2.0f, 1.5f })
            if (lower < scale) yield return (lower, BaseAspect);
    }

    /// <summary>Creates every replacement at <paramref name="size"/>; on any failure releases what was made.</summary>
    private bool TryCreateSet(Device* dev, int* size)
    {
        var slotSize = stackalloc int[2];
        for (var i = 0; i < Slots.Length; i++)
        {
            // reduced chain: halve like the game does (576 -> 288 -> 144 -> 72)
            slotSize[0] = Math.Max(1, size[0] / Slots[i].Divisor);
            slotSize[1] = Math.Max(1, size[1] / Slots[i].Divisor);
            // Same arguments the game passes in RenderTargetManager init: mipLevel = 1, unk = 3.
            var tex = dev->CreateTexture2D(slotSize, 1, Slots[i].Format, (TextureFlags)Slots[i].Flags, 3);
            if (tex == null || tex->D3D11Texture2D == null)
            {
                _log.Warning($"[Gearlight] Supersampling: falha ao criar textura {slotSize[0]}x{slotSize[1]} para +0x{Slots[i].Offset:X}; tentando um tamanho menor.");
                if (tex != null) tex->DecRef();
                for (var j = 0; j < i; j++)
                {
                    _replacements[j]->DecRef();
                    _replacements[j] = null;
                }
                return false;
            }
            _replacements[i] = tex;
        }
        return true;
    }

    private bool StillOwnsSlots()
    {
        var rtm = RenderTargetManager.Instance();
        if (rtm == null) return false;
        var basePtr = (byte*)rtm;
        for (var i = 0; i < Slots.Length; i++)
        {
            if (*(Texture**)(basePtr + Slots[i].Offset) != _replacements[i])
            {
                // The game rebuilt its targets (device reset?) and already released whatever was in the slots (ours).
                // Drop our references without DecRef (avoids a double free) and without restoring stale originals.
                _log.Warning("[Gearlight] Supersampling: o jogo recriou os render targets do CharaView; reaplicando.");
                Array.Clear(_replacements);
                Array.Clear(_originals);
                _active = false;
                return false;
            }
        }
        return true;
    }

    /// <summary>Restores the vanilla 576x960 targets and releases ours after a few frames (render thread may still use them).</summary>
    public void Deactivate()
    {
        if (!_active) return;

        var rtm = RenderTargetManager.Instance();
        if (rtm != null)
        {
            var basePtr = (byte*)rtm;
            for (var i = 0; i < Slots.Length; i++)
            {
                var slot = (Texture**)(basePtr + Slots[i].Offset);
                if (*slot == _replacements[i]) *slot = _originals[i];
                else _replacements[i] = null; // game already replaced/freed this slot: never double-DecRef it
            }
        }

        QueueRelease(clearOriginals: true);
        _active = false;
        _log.Information("[Gearlight] Supersampling nativo do CharaView desativado (render targets originais restaurados).");
    }

    private void QueueRelease(bool clearOriginals)
    {
        var batch = new Texture*[Slots.Length];
        for (var i = 0; i < Slots.Length; i++)
        {
            batch[i] = _replacements[i];
            _replacements[i] = null;
            if (clearOriginals) _originals[i] = null;
        }
        _pending.Add(new PendingRelease { Textures = batch, FramesLeft = 8 });
    }

    private void TickPendingReleases()
    {
        for (var p = _pending.Count - 1; p >= 0; p--)
        {
            if (--_pending[p].FramesLeft > 0) continue;
            // take the batch out first: a bad pointer must never make this throw again every frame (it froze the
            // whole stage on "Loading 3D model..." after a reload)
            var batch = _pending[p].Textures;
            _pending.RemoveAt(p);
            foreach (var t in batch)
            {
                if (!LooksAlive(t)) continue;
                try { t->DecRef(); }
                catch (Exception ex) { _log.Warning(ex, "[Gearlight] Supersampling: falha ao liberar um render target antigo (ignorado)."); }
            }
        }
    }

    private static readonly nint MainModuleStart;
    private static readonly nint MainModuleEnd;

    static CharaViewSupersampler()
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            var module = proc.MainModule;
            if (module != null)
            {
                MainModuleStart = module.BaseAddress;
                MainModuleEnd = module.BaseAddress + module.ModuleMemorySize;
            }
        }
        catch { /* best effort */ }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern nuint VirtualQuery(nint lpAddress, out MemoryBasicInformation lpBuffer, nuint dwLength);

    private static bool IsReadablePointer(nint addr)
    {
        if (addr <= 0x10000) return false;
        if (VirtualQuery(addr, out var mbi, (nuint)sizeof(MemoryBasicInformation)) == 0) return false;
        const uint MemCommit = 0x1000;
        const uint PageNoAccess = 0x01;
        const uint PageGuard = 0x100;
        return mbi.State == MemCommit && (mbi.Protect & (PageNoAccess | PageGuard)) == 0;
    }

    /// <summary>
    /// Sanity check before releasing a texture handed over by a previous plugin instance: verify the page is mapped
    /// and its vtable points into the game module (a texture the game already freed reads as zeros / unmapped).
    /// </summary>
    private static bool LooksAlive(Texture* t)
    {
        if (t == null || !IsReadablePointer((nint)t)) return false;
        var vtbl = *(nint*)t;
        if (vtbl == 0) return false;
        if (MainModuleStart == 0) return true;
        return vtbl >= MainModuleStart && vtbl < MainModuleEnd;
    }

    private void DisableForSession(string reason)
    {
        _permanentlyDisabled = true;
        DisabledReason = reason;
        _log.Warning($"[Gearlight] Supersampling nativo desativado nesta sessão: {reason}. Usando a resolução nativa do jogo.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Deactivate();

        // Any fresh pending textures (FramesLeft >= 6 — whether Deactivate ran right now or 1-2 frames ago when the
        // window closed) may still be referenced by the GPU render thread: hand them to the next plugin instance.
        var handOff = new List<string>();
        foreach (var p in _pending)
        {
            if (p.FramesLeft < 6) continue;
            foreach (var t in p.Textures)
                if (t != null) handOff.Add(((nint)t).ToString("X"));
        }
        if (handOff.Count > 0)
        {
            _pending.RemoveAll(p => p.FramesLeft >= 6);
            var previous = Environment.GetEnvironmentVariable(LeakEnvVar);
            if (!string.IsNullOrEmpty(previous)) handOff.Insert(0, previous);
            Environment.SetEnvironmentVariable(LeakEnvVar, string.Join(",", handOff));
            _log.Information("[Gearlight] Supersampling: plugin descarregado com render targets recentes; a próxima instância libera.");
        }

        // never let a stale pointer break unloading: a failed Dispose leaves the plugin unloadable until the game
        // restarts (and leaks its hooks)
        var batches = _pending.ToList();
        _pending.Clear();
        foreach (var p in batches)
            foreach (var t in p.Textures)
            {
                if (!LooksAlive(t)) continue;
                try { t->DecRef(); }
                catch (Exception ex) { _log.Warning(ex, "[Gearlight] Supersampling: falha ao liberar um render target ao descarregar (ignorado)."); }
            }
    }
}
