using System.Numerics;
using Gearlight.Services;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using Lumina.Data.Files;

namespace Gearlight.Rendering;

/// <summary>
/// Loads official FFXIV 4K region paintings (LoadingImage), Adventurer Plate artworks (CharaCardBase),
/// custom PNG/JPG images, or atmospheric gradients directly into FFXIV Kernel Textures
/// so OffscreenRenderingManager composites them natively behind the 3D character with zero distortion!
/// </summary>
public sealed unsafe class ProceduralBackgroundTexture : IDisposable
{
    private const int OutWidth = 1280;
    private const int OutHeight = 720;
    private const int GradWidth = 384;
    private const int GradHeight = 640;

    private readonly ITextureProvider _textureProvider;
    private readonly IDataManager _dataManager;
    private readonly GameDataService _gameData;
    private readonly IPluginLog _log;

    private IDalamudTextureWrap? _currentWrap;
    private Texture* _currentKernelTex;
    private IDalamudTextureWrap? _heroSliceWrap;

    private Texture* _heroSliceKernelTex;

    private readonly record struct BgBuildKey(
        StageTheme Theme,
        uint SubId,
        string CustomPath,
        int AspectBucket,
        int HeroAspectBucket,
        int PanBucket,
        int BrightBucket,
        int BlurRadius);

    private sealed record PendingBgPixels(
        int Generation,
        BgBuildKey Key,
        byte[] FullRgba,
        int FullW,
        int FullH,
        byte[]? SliceRgba,
        int SliceW,
        int SliceH,
        string DebugName);

    private readonly object _asyncLock = new();
    private int _buildGen;
    private BgBuildKey? _inFlightKey;
    private PendingBgPixels? _readyPixels;
    private BgBuildKey? _cachedKey;
    private volatile bool _disposed;

    // Replaced GPU background textures wait ~8 frames before DecRef/Dispose so the GPU render thread never reads freed VRAM.
    private sealed class DeferredBgRelease
    {
        public Texture* HeroKernel;
        public Texture* CurrentKernel;
        public IDalamudTextureWrap? HeroWrap;
        public IDalamudTextureWrap? CurrentWrap;
        public int FramesLeft = 8;
    }
    private readonly List<DeferredBgRelease> _deferredReleases = new();

    public Texture* KernelTexture => _currentKernelTex;
    public IDalamudTextureWrap? PreviewWrap => _currentWrap;
    public IDalamudTextureWrap? FullBackgroundWrap => _currentWrap;

    /// <summary>A background build is in flight or waiting to be uploaded.</summary>
    public bool IsBuilding
    {
        get { lock (_asyncLock) return _inFlightKey.HasValue || _readyPixels != null; }
    }
    public Texture* HeroSliceKernelTexture => _heroSliceKernelTex;
    public bool HasSplitHeroBackground => _currentWrap != null && _heroSliceKernelTex != null;

    private readonly ITextureReadbackProvider _textureReadback;

    // Custom image decoded to BGRA pixels (read back from the GPU texture Dalamud loaded), so it goes through the same
    // pipeline as the game's paintings: full 16:9 backdrop + hero column slice. Without the slice the split stage never
    // shows the character ("Loading 3D model..." forever).
    private string? _customPixelsPath;
    private byte[]? _customPixels;
    private int _customW, _customH;
    private string? _customReadbackPath;
    private string? _customFailedPath; // don't retry a file that couldn't be read every frame

    public ProceduralBackgroundTexture(
        ITextureProvider textureProvider,
        ITextureReadbackProvider textureReadback,
        IDataManager dataManager,
        GameDataService gameData,
        IPluginLog log)
    {
        _textureReadback = textureReadback;
        _textureProvider = textureProvider;
        _dataManager = dataManager;
        _gameData = gameData;
        _log = log;
    }

    public Texture* EnsureForConfig(Configuration config, float stageAspect, float heroAspect, uint currentTerritoryId)
    {
        if (_disposed) return null;
        TickDeferredReleases();

        if (config.Theme != StageTheme.CustomImage)
        {
            lock (_asyncLock)
            {
                if (_customPixels != null)
                {
                    _customPixels = null;
                    _customPixelsPath = null;
                    _customW = _customH = 0;
                }
            }
        }

        // Resolve effective aspect ratio (when WidescreenStage is off, CharaView shows native 576/960 = 0.60)
        var effStageAspect = config.WidescreenStage
            ? Math.Clamp(stageAspect, 0.55f, 3.60f)
            : 0.60f;
        var effHeroAspect = config.WidescreenStage
            ? Math.Clamp(heroAspect, 0.55f, effStageAspect)
            : 0.60f;
        var aspectBucket = (int)MathF.Round(effStageAspect * 20f);
        var heroAspectBucket = (int)MathF.Round(effHeroAspect * 20f);
        var panBucket = (int)MathF.Round(config.BackgroundPanX * 50f);
        var brightBucket = (int)MathF.Round(config.BackgroundBrightness * 50f);
        var blurRadius = Math.Clamp(config.BackgroundBlurRadius, 0, 18);

        uint effectiveSubId = 0;
        if (config.Theme == StageTheme.FfxivRegion)
        {
            var autoId = config.FollowCurrentZoneBg ? _gameData.GetLoadingImageIdForTerritory(currentTerritoryId) : (ushort)0;
            effectiveSubId = autoId > 0 ? autoId : config.SelectedRegionBgId;
            if (effectiveSubId == 0 && _gameData.RegionBackgrounds.Count > 0)
                effectiveSubId = _gameData.RegionBackgrounds[0].RowId;
        }
        else if (config.Theme == StageTheme.InGameBannerBg)
        {
            effectiveSubId = config.SelectedBannerBgId;
            if (effectiveSubId == 0 && _gameData.BannerBackgrounds.Count > 0)
                effectiveSubId = _gameData.BannerBackgrounds[0].RowId;
        }
        else if (config.Theme == StageTheme.FfxivCharaCard)
        {
            effectiveSubId = config.SelectedCharaCardBgId;
            if (effectiveSubId == 0 && _gameData.CharaCardBackgrounds.Count > 0)
                effectiveSubId = _gameData.CharaCardBackgrounds[0].RowId;
        }
        else if (config.Theme == StageTheme.FfxivDuty)
        {
            effectiveSubId = config.SelectedDutyBgId;
            if (effectiveSubId == 0 && _gameData.DutyBackgrounds.Count > 0)
                effectiveSubId = _gameData.DutyBackgrounds[0].RowId;
        }
        else if (config.Theme == StageTheme.FfxivSightseeing)
        {
            effectiveSubId = config.SelectedSightseeingBgId;
            if (effectiveSubId == 0 && _gameData.SightseeingBackgrounds.Count > 0)
                effectiveSubId = _gameData.SightseeingBackgrounds[0].RowId;
        }

        var key = new BgBuildKey(
            config.Theme,
            effectiveSubId,
            config.CustomBackgroundPath ?? string.Empty,
            aspectBucket,
            heroAspectBucket,
            panBucket,
            brightBucket,
            blurRadius);

        // 1. Upload finished background pixels prepared by worker thread (~1ms on main thread!)
        PendingBgPixels? readyToUpload = null;
        lock (_asyncLock)
        {
            if (_readyPixels != null)
            {
                if (_readyPixels.Generation == _buildGen && _readyPixels.Key.Equals(key))
                    readyToUpload = _readyPixels;
                _readyPixels = null;
            }
        }

        if (readyToUpload != null)
        {
            ReleaseTexturesOnly();
            try
            {
                _currentWrap = _textureProvider.CreateFromRaw(
                    RawImageSpecification.Rgba32(readyToUpload.FullW, readyToUpload.FullH),
                    readyToUpload.FullRgba,
                    readyToUpload.DebugName);

                if (readyToUpload.SliceRgba != null)
                {
                    _heroSliceWrap = _textureProvider.CreateFromRaw(
                        RawImageSpecification.Rgba32(readyToUpload.SliceW, readyToUpload.SliceH),
                        readyToUpload.SliceRgba,
                        $"{readyToUpload.DebugName}_Hero");
                    _heroSliceKernelTex = (Texture*)_textureProvider.ConvertToKernelTexture(_heroSliceWrap, leaveWrapOpen: true);
                    _currentKernelTex = null;
                }
                else
                {
                    _heroSliceWrap = null;
                    _heroSliceKernelTex = null;
                    _currentKernelTex = (Texture*)_textureProvider.ConvertToKernelTexture(_currentWrap, leaveWrapOpen: true);
                }

                _cachedKey = readyToUpload.Key;
                return _heroSliceKernelTex != null ? _heroSliceKernelTex : _currentKernelTex;
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Falha ao enviar textura de fundo para a GPU");
                ReleaseTexturesOnly();
            }
        }

        // 2. Fast cache hit
        if ((_heroSliceKernelTex != null || _currentKernelTex != null) && _cachedKey.HasValue && _cachedKey.Value.Equals(key))
        {
            return _heroSliceKernelTex != null ? _heroSliceKernelTex : _currentKernelTex;
        }

        try
        {
            if (config.Theme == StageTheme.CustomImage
                && !string.IsNullOrWhiteSpace(config.CustomBackgroundPath)
                && File.Exists(config.CustomBackgroundPath)
                && !TryGetCustomPixels(config.CustomBackgroundPath))
            {
                // still decoding: keep showing the current background
                return _heroSliceKernelTex != null ? _heroSliceKernelTex : _currentKernelTex;
            }

            // 3. Avoid duplicate background worker if this exact key is already building
            lock (_asyncLock)
            {
                if (_inFlightKey.HasValue && _inFlightKey.Value.Equals(key))
                    return _heroSliceKernelTex != null ? _heroSliceKernelTex : _currentKernelTex;
            }

            // 4. Read raw Lumina TexFile bytes on main thread (~1-2ms), then run resampling + Gaussian blur on worker thread!
            byte[]? srcPixels = null;
            int srcW = 0, srcH = 0;
            string debugName = $"Gearlight_BG_{config.Theme}";

            if (config.Theme == StageTheme.FfxivRegion)
            {
                var region = _gameData.RegionBackgrounds.FirstOrDefault(r => r.RowId == effectiveSubId)
                             ?? _gameData.RegionBackgrounds.FirstOrDefault();
                if (region != null)
                {
                    var tex = _dataManager.GetFile<TexFile>(region.TexPath);
                    if (tex != null && tex.Header.Width >= 16 && tex.Header.Height >= 16
                        && tex.ImageData != null && tex.ImageData.Length >= tex.Header.Width * tex.Header.Height * 4)
                    {
                        srcPixels = tex.ImageData;
                        srcW = tex.Header.Width;
                        srcH = tex.Header.Height;
                        debugName = $"Gearlight_Region_{region.RowId}";
                    }
                }
            }
            else if (config.Theme == StageTheme.CustomImage)
            {
                lock (_asyncLock)
                {
                    if (_customPixels != null
                        && _customW >= 2 && _customH >= 2
                        && string.Equals(_customPixelsPath, config.CustomBackgroundPath, StringComparison.OrdinalIgnoreCase))
                    {
                        srcPixels = _customPixels;
                        srcW = _customW;
                        srcH = _customH;
                        debugName = "Gearlight_Custom";
                    }
                }
            }
            else if (config.Theme is StageTheme.FfxivCharaCard or StageTheme.InGameBannerBg or StageTheme.FfxivDuty or StageTheme.FfxivSightseeing)
            {
                // Plate artworks, portrait backdrops, duty banners and sightseeing vistas are all game icons:
                // decode the _hr1 texture into our cover-cropped full + hero slice pipeline.
                var iconId = config.Theme switch
                {
                    StageTheme.InGameBannerBg => (_gameData.BannerBackgrounds.FirstOrDefault(b => b.RowId == effectiveSubId) ?? _gameData.BannerBackgrounds.FirstOrDefault())?.ImageIconId ?? 0,
                    StageTheme.FfxivCharaCard => (_gameData.CharaCardBackgrounds.FirstOrDefault(c => c.RowId == effectiveSubId) ?? _gameData.CharaCardBackgrounds.FirstOrDefault())?.ImageIconId ?? 0,
                    StageTheme.FfxivDuty => (_gameData.DutyBackgrounds.FirstOrDefault(d => d.RowId == effectiveSubId) ?? _gameData.DutyBackgrounds.FirstOrDefault())?.ImageIconId ?? 0,
                    StageTheme.FfxivSightseeing => (_gameData.SightseeingBackgrounds.FirstOrDefault(s => s.RowId == effectiveSubId) ?? _gameData.SightseeingBackgrounds.FirstOrDefault())?.ImageIconId ?? 0,
                    _ => 0u,
                };
                if (iconId != 0)
                {
                    var hrPath = $"ui/icon/{iconId / 1000 * 1000:D6}/{iconId:D6}_hr1.tex";
                    var stdPath = $"ui/icon/{iconId / 1000 * 1000:D6}/{iconId:D6}.tex";
                    var tex = _dataManager.GetFile<TexFile>(hrPath) ?? _dataManager.GetFile<TexFile>(stdPath);
                    if (tex != null && tex.Header.Width >= 16 && tex.Header.Height >= 16
                        && tex.ImageData != null && tex.ImageData.Length >= tex.Header.Width * tex.Header.Height * 4)
                    {
                        srcPixels = tex.ImageData;
                        srcW = tex.Header.Width;
                        srcH = tex.Header.Height;
                        debugName = $"Gearlight_{config.Theme}_{effectiveSubId}";
                    }
                }
            }

            int gen;
            lock (_asyncLock)
            {
                _buildGen++;
                gen = _buildGen;
                _inFlightKey = key;
                _readyPixels = null;
            }

            var panX = config.BackgroundPanX;
            var bright = config.BackgroundBrightness;
            _ = Task.Run(() =>
            {
                try
                {
                    var built = srcPixels != null
                        ? ComputeTexBackgroundPixels(gen, key, srcPixels, srcW, srcH, effStageAspect, effHeroAspect, panX, bright, blurRadius, debugName)
                        : ComputeGradientBackgroundPixels(gen, key, effStageAspect, effHeroAspect, debugName);

                    lock (_asyncLock)
                    {
                        if (!_disposed && gen == _buildGen)
                        {
                            _readyPixels = built;
                            _inFlightKey = null;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _log.Error(ex, "Erro ao processar textura de fundo em segundo plano");
                    lock (_asyncLock)
                    {
                        if (gen == _buildGen)
                            _inFlightKey = null;
                    }
                }
            });

            return _heroSliceKernelTex != null ? _heroSliceKernelTex : _currentKernelTex;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao agendar textura de fundo 3D");
            ReleaseCurrent();
            return null;
        }
    }

    /// <summary>
    /// True once the custom image's BGRA pixels are cached. Otherwise starts (once per path) loading the file and reading
    /// it back from the GPU; huge images are scaled down to 4096 px on the long side.
    /// </summary>
    private bool TryGetCustomPixels(string path)
    {
        lock (_asyncLock)
        {
            if (_customPixels != null && string.Equals(_customPixelsPath, path, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(_customReadbackPath, path, StringComparison.OrdinalIgnoreCase)) return false; // in flight
            if (string.Equals(_customFailedPath, path, StringComparison.OrdinalIgnoreCase)) return true; // unreadable: build a gradient instead
        }

        var wrap = _textureProvider.GetFromFileAbsolute(path).GetWrapOrDefault();
        if (wrap == null) return false; // Dalamud is still loading the file

        lock (_asyncLock) _customReadbackPath = path;
        var w = wrap.Width;
        var h = wrap.Height;
        var scale = Math.Min(1f, 4096f / Math.Max(w, h));
        var args = new TextureModificationArgs
        {
            DxgiFormat = 87, // DXGI_FORMAT_B8G8R8A8_UNORM: same layout as Lumina TexFile.ImageData
            MakeOpaque = true,
            NewWidth = scale < 1f ? Math.Max(16, (int)(w * scale)) : 0,
            NewHeight = scale < 1f ? Math.Max(16, (int)(h * scale)) : 0,
        };
        // (ContinueWith instead of await: this class is unsafe)
        _textureReadback.GetRawImageAsync(wrap, args, leaveWrapOpen: true).ContinueWith(t =>
        {
            try
            {
                var (spec, raw) = t.GetAwaiter().GetResult();
                var rowBytes = spec.Width * 4;
                byte[] pixels;
                if (spec.Pitch == rowBytes) pixels = raw;
                else
                {
                    pixels = new byte[rowBytes * spec.Height];
                    for (var y = 0; y < spec.Height; y++)
                        Buffer.BlockCopy(raw, y * spec.Pitch, pixels, y * rowBytes, rowBytes);
                }
                lock (_asyncLock)
                {
                    if (!_disposed && string.Equals(_customReadbackPath, path, StringComparison.OrdinalIgnoreCase))
                    {
                        _customPixels = pixels;
                        _customPixelsPath = path;
                        _customW = spec.Width;
                        _customH = spec.Height;
                        _customReadbackPath = null;
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Falha ao ler a imagem de fundo personalizada");
                lock (_asyncLock)
                {
                    if (string.Equals(_customReadbackPath, path, StringComparison.OrdinalIgnoreCase))
                        _customReadbackPath = null;
                    _customFailedPath = path;
                }
            }
        }, TaskScheduler.Default);
        return false;
    }

    private static PendingBgPixels ComputeGradientBackgroundPixels(
        int gen,
        BgBuildKey key,
        float stageAspect,
        float heroAspect,
        string debugName)
    {
        var gradTheme = key.Theme is StageTheme.DarkForest or StageTheme.AetherGold or StageTheme.VoidAbyss or StageTheme.IshgardFrost or StageTheme.InfernoEmber
            ? key.Theme
            : StageTheme.DarkForest;
        var pixels = RenderGradientPixels(gradTheme);

        byte[]? sliceBuf = heroAspect < stageAspect - 0.04f
            ? BuildHeroSliceBuffer(pixels, GradWidth, GradHeight, stageAspect, heroAspect)
            : null;
        return new PendingBgPixels(gen, key, pixels, GradWidth, GradHeight, sliceBuf, sliceBuf != null ? 576 : 0, sliceBuf != null ? 960 : 0, debugName);
    }

    private static PendingBgPixels ComputeTexBackgroundPixels(
        int gen,
        BgBuildKey key,
        byte[] src,
        int srcW,
        int srcH,
        float targetAspect,
        float heroAspect,
        float panX,
        float brightness,
        int blurRadius,
        string debugName)
    {

        var srcAspect = srcW / (float)srcH;
        float cropW, cropH;
        if (srcAspect > targetAspect)
        {
            cropH = srcH;
            cropW = srcH * targetAspect;
        }
        else
        {
            cropW = srcW;
            cropH = srcW / targetAspect;
        }

        var maxOffsetX = MathF.Max(0f, srcW - cropW);
        var panNorm = Math.Clamp(panX, -1f, 1f) * 0.5f + 0.5f;
        var startX = maxOffsetX * panNorm;
        var startY = (srcH - cropH) * 0.5f;

        var bright = Math.Clamp(brightness, 0.35f, 1.25f);
        // Kept in float until the very end: the blur used to truncate to bytes on each of its 6 passes, which turned
        // dark, smooth areas into flat blotches (each channel stepping on its own -> odd colour patches).
        var buf = new float[OutWidth * OutHeight * 3];

        for (var y = 0; y < OutHeight; y++)
        {
            var v = y / (float)(OutHeight - 1);
            var sy = Math.Clamp(startY + v * (cropH - 1f), 0f, MathF.Max(0f, srcH - 1.001f));
            var y0 = (int)sy;
            var y1 = Math.Min(y0 + 1, srcH - 1);
            var fy = sy - y0;
            var row0 = y0 * srcW * 4;
            var row1 = y1 * srcW * 4;
            var vy = (v - 0.5f) * 2.0f;
            var edgeY = MathF.Max(0f, MathF.Abs(vy) - 0.72f) / 0.28f;
            var vigY = edgeY * edgeY * 0.38f;

            for (var x = 0; x < OutWidth; x++)
            {
                var u = x / (float)(OutWidth - 1);
                var sx = Math.Clamp(startX + u * (cropW - 1f), 0f, MathF.Max(0f, srcW - 1.001f));
                var x0 = (int)sx;
                var x1 = Math.Min(x0 + 1, srcW - 1);
                var fx = sx - x0;

                var i00 = row0 + x0 * 4;
                var i10 = row0 + x1 * 4;
                var i01 = row1 + x0 * 4;
                var i11 = row1 + x1 * 4;

                var w00 = (1f - fx) * (1f - fy);
                var w10 = fx * (1f - fy);
                var w01 = (1f - fx) * fy;
                var w11 = fx * fy;

                var b = (src[i00 + 0] * w00 + src[i10 + 0] * w10 + src[i01 + 0] * w01 + src[i11 + 0] * w11) / 255f;
                var g = (src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11) / 255f;
                var r = (src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11) / 255f;

                var vx = (u - 0.5f) * 2.0f;
                var edgeX = MathF.Max(0f, MathF.Abs(vx) - 0.76f) / 0.24f;
                var vig = Math.Clamp(1f - (edgeX * edgeX * 0.24f + vigY), 0.42f, 1.0f);

                var col = new Vector3(r, g, b) * (bright * vig * 255f);

                var fIdx = (y * OutWidth + x) * 3;
                buf[fIdx + 0] = col.X;
                buf[fIdx + 1] = col.Y;
                buf[fIdx + 2] = col.Z;
            }
        }

        // 1. Silky Depth-of-Field Gaussian Blur on the scenic landscape
        if (blurRadius > 0)
        {
            ApplyGaussianBlurRgb(buf, OutWidth, OutHeight, blurRadius);
        }

        // 2. Back to bytes with a fine triangular dither (±1 level, independent per channel): smooth gradients
        // instead of visible steps in the dark, blurred background.
        var dst = new byte[OutWidth * OutHeight * 4];
        for (var i = 0; i < OutWidth * OutHeight; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                var n = DitherNoise((uint)i * 3u + (uint)c);
                dst[i * 4 + c] = (byte)Math.Clamp((int)MathF.Floor(buf[i * 3 + c] + 0.5f + n), 0, 255);
            }
            dst[i * 4 + 3] = 255;
        }

        byte[]? sliceBuf = heroAspect < targetAspect - 0.04f
            ? BuildHeroSliceBuffer(dst, OutWidth, OutHeight, targetAspect, heroAspect)
            : null;
        return new PendingBgPixels(gen, key, dst, OutWidth, OutHeight, sliceBuf, sliceBuf != null ? 576 : 0, sliceBuf != null ? 960 : 0, debugName);
    }

    private static byte[] BuildHeroSliceBuffer(
        byte[] srcRgba,
        int srcW,
        int srcH,
        float stageAspect,
        float heroAspect)
    {
        const int sliceW = 576;
        const int sliceH = 960;
        var frac = Math.Clamp(heroAspect / stageAspect, 0.25f, 1.0f);
        var u0 = 0.5f - frac * 0.5f;

        var sliceBuf = new byte[sliceW * sliceH * 4];
        for (var y = 0; y < sliceH; y++)
        {
            var v = y / (float)(sliceH - 1);
            var sy = Math.Clamp(v * (srcH - 1f), 0f, srcH - 1.001f);
            var y0 = (int)sy;
            var y1 = Math.Min(y0 + 1, srcH - 1);
            var fy = sy - y0;
            var row0 = y0 * srcW * 4;
            var row1 = y1 * srcW * 4;
            var dstRow = y * sliceW * 4;

            for (var x = 0; x < sliceW; x++)
            {
                var u = u0 + (x / (float)(sliceW - 1)) * frac;
                var sx = Math.Clamp(u * (srcW - 1f), 0f, srcW - 1.001f);
                var x0 = (int)sx;
                var x1 = Math.Min(x0 + 1, srcW - 1);
                var fx = sx - x0;

                var i00 = row0 + x0 * 4;
                var i10 = row0 + x1 * 4;
                var i01 = row1 + x0 * 4;
                var i11 = row1 + x1 * 4;

                var w00 = (1f - fx) * (1f - fy);
                var w10 = fx * (1f - fy);
                var w01 = (1f - fx) * fy;
                var w11 = fx * fy;

                var dIdx = dstRow + x * 4;
                sliceBuf[dIdx + 0] = (byte)Math.Clamp((int)MathF.Round(srcRgba[i00 + 0] * w00 + srcRgba[i10 + 0] * w10 + srcRgba[i01 + 0] * w01 + srcRgba[i11 + 0] * w11), 0, 255);
                sliceBuf[dIdx + 1] = (byte)Math.Clamp((int)MathF.Round(srcRgba[i00 + 1] * w00 + srcRgba[i10 + 1] * w10 + srcRgba[i01 + 1] * w01 + srcRgba[i11 + 1] * w11), 0, 255);
                sliceBuf[dIdx + 2] = (byte)Math.Clamp((int)MathF.Round(srcRgba[i00 + 2] * w00 + srcRgba[i10 + 2] * w10 + srcRgba[i01 + 2] * w01 + srcRgba[i11 + 2] * w11), 0, 255);
                sliceBuf[dIdx + 3] = 255;
            }
        }

        return sliceBuf;
    }

    /// <summary>Triangular-distributed noise in (-1, 1) from an integer seed (two hashed uniforms summed).</summary>
    private static float DitherNoise(uint seed)
    {
        static float Hash(uint v)
        {
            v ^= v >> 16; v *= 0x7feb352dU; v ^= v >> 15; v *= 0x846ca68bU; v ^= v >> 16;
            return (v & 0xFFFFFF) / 16777216f;
        }
        return Hash(seed * 2u) + Hash(seed * 2u + 1u) - 1f;
    }

    /// <summary>
    /// 3-pass separable sliding-window box blur (≈ Gaussian) on an RGB float buffer, ~O(W*H) per pass; runs once per
    /// background change on a worker thread.
    /// </summary>
    private static void ApplyGaussianBlurRgb(float[] rgb, int width, int height, int radius)
    {
        var temp = new float[rgb.Length];
        var r = Math.Clamp(radius, 1, 24);
        var inv = 1f / (r * 2 + 1);

        for (var pass = 0; pass < 3; pass++)
        {
            // Horizontal pass: rgb -> temp
            for (var y = 0; y < height; y++)
            {
                var row = y * width * 3;
                float sumR = 0, sumG = 0, sumB = 0;
                for (var k = -r; k <= r; k++)
                {
                    var idx = row + Math.Clamp(k, 0, width - 1) * 3;
                    sumR += rgb[idx]; sumG += rgb[idx + 1]; sumB += rgb[idx + 2];
                }
                for (var x = 0; x < width; x++)
                {
                    var o = row + x * 3;
                    temp[o] = sumR * inv; temp[o + 1] = sumG * inv; temp[o + 2] = sumB * inv;
                    var rem = row + Math.Clamp(x - r, 0, width - 1) * 3;
                    var add = row + Math.Clamp(x + r + 1, 0, width - 1) * 3;
                    sumR += rgb[add] - rgb[rem]; sumG += rgb[add + 1] - rgb[rem + 1]; sumB += rgb[add + 2] - rgb[rem + 2];
                }
            }

            // Vertical pass: temp -> rgb
            for (var x = 0; x < width; x++)
            {
                float sumR = 0, sumG = 0, sumB = 0;
                for (var k = -r; k <= r; k++)
                {
                    var idx = (Math.Clamp(k, 0, height - 1) * width + x) * 3;
                    sumR += temp[idx]; sumG += temp[idx + 1]; sumB += temp[idx + 2];
                }
                for (var y = 0; y < height; y++)
                {
                    var o = (y * width + x) * 3;
                    rgb[o] = sumR * inv; rgb[o + 1] = sumG * inv; rgb[o + 2] = sumB * inv;
                    var rem = (Math.Clamp(y - r, 0, height - 1) * width + x) * 3;
                    var add = (Math.Clamp(y + r + 1, 0, height - 1) * width + x) * 3;
                    sumR += temp[add] - temp[rem]; sumG += temp[add + 1] - temp[rem + 1]; sumB += temp[add + 2] - temp[rem + 2];
                }
            }
        }
    }

    private static byte[] RenderGradientPixels(StageTheme theme)
    {
        var data = new byte[GradWidth * GradHeight * 4];

        var (skyTop, skyMid, mistCol, groundCol, glowCol, accentCol, _, _) = theme switch
        {
            StageTheme.DarkForest => (
                new Vector3(0.03f, 0.08f, 0.11f),
                new Vector3(0.05f, 0.18f, 0.18f),
                new Vector3(0.11f, 0.34f, 0.30f),
                new Vector3(0.03f, 0.07f, 0.06f),
                new Vector3(0.24f, 0.68f, 0.58f),
                new Vector3(0.95f, 0.72f, 0.30f),
                new Vector3(0.16f, 0.20f, 0.21f),
                new Vector3(0.32f, 0.76f, 0.64f)),

            StageTheme.AetherGold => (
                new Vector3(0.06f, 0.05f, 0.10f),
                new Vector3(0.14f, 0.11f, 0.08f),
                new Vector3(0.28f, 0.21f, 0.12f),
                new Vector3(0.05f, 0.04f, 0.05f),
                new Vector3(0.98f, 0.78f, 0.36f),
                new Vector3(0.38f, 0.74f, 0.96f),
                new Vector3(0.19f, 0.17f, 0.15f),
                new Vector3(0.96f, 0.78f, 0.38f)),

            StageTheme.VoidAbyss => (
                new Vector3(0.05f, 0.02f, 0.10f),
                new Vector3(0.14f, 0.04f, 0.22f),
                new Vector3(0.28f, 0.08f, 0.32f),
                new Vector3(0.04f, 0.02f, 0.06f),
                new Vector3(0.72f, 0.28f, 0.96f),
                new Vector3(0.96f, 0.24f, 0.48f),
                new Vector3(0.14f, 0.11f, 0.19f),
                new Vector3(0.78f, 0.36f, 0.98f)),

            StageTheme.IshgardFrost => (
                new Vector3(0.03f, 0.06f, 0.13f),
                new Vector3(0.08f, 0.16f, 0.28f),
                new Vector3(0.18f, 0.34f, 0.48f),
                new Vector3(0.04f, 0.07f, 0.12f),
                new Vector3(0.46f, 0.80f, 1.00f),
                new Vector3(0.84f, 0.94f, 1.00f),
                new Vector3(0.17f, 0.22f, 0.28f),
                new Vector3(0.56f, 0.88f, 1.00f)),

            _ => ( // InfernoEmber
                new Vector3(0.07f, 0.02f, 0.03f),
                new Vector3(0.24f, 0.06f, 0.04f),
                new Vector3(0.46f, 0.14f, 0.05f),
                new Vector3(0.09f, 0.03f, 0.02f),
                new Vector3(1.00f, 0.46f, 0.12f),
                new Vector3(1.00f, 0.80f, 0.26f),
                new Vector3(0.18f, 0.12f, 0.11f),
                new Vector3(1.00f, 0.54f, 0.18f)),
        };

        for (var y = 0; y < GradHeight; y++)
        {
            var v = y / (float)(GradHeight - 1);
            var rowOff = y * GradWidth * 4;

            for (var x = 0; x < GradWidth; x++)
            {
                var u = x / (float)(GradWidth - 1);

                Vector3 col;
                if (v < 0.62f)
                {
                    var t = v / 0.62f;
                    col = Vector3.Lerp(skyTop, skyMid, t * t * (3f - 2f * t));
                }
                else
                {
                    var t = (v - 0.62f) / 0.38f;
                    col = Vector3.Lerp(skyMid, groundCol, t);
                }

                var fog1 = Fbm3(u * 4.2f + 1.3f, v * 5.0f + 0.7f);
                var fog2 = Fbm3(u * 8.5f - 2.1f, v * 9.0f + 3.4f);
                var mistBand = MathF.Exp(-MathF.Pow((v - 0.56f) / 0.26f, 2f));
                col += mistCol * (fog1 * 0.42f + fog2 * 0.18f) * mistBand;

                var dx = (u - 0.50f) * 1.15f;
                var dy = (v - 0.42f) * 1.35f;
                var mainGlow = MathF.Exp(-(dx * dx + dy * dy) * 3.8f);
                col += glowCol * mainGlow * 0.34f;

                var adx = (u - 0.62f) * 1.4f;
                var ady = (v - 0.34f) * 1.6f;
                var accentGlow = MathF.Exp(-(adx * adx + ady * ady) * 5.5f);
                col += accentCol * accentGlow * 0.16f;

                var vy = (v - 0.5f) * 2.0f;
                var edgeFadeY = MathF.Max(0f, MathF.Abs(vy) - 0.80f) / 0.20f;
                var vig = Math.Clamp(1f - edgeFadeY * edgeFadeY * 0.52f, 0.35f, 1.0f);
                col *= vig;

                var idx = rowOff + x * 4;
                data[idx + 0] = (byte)Math.Clamp((int)(col.X * 255f), 0, 255);
                data[idx + 1] = (byte)Math.Clamp((int)(col.Y * 255f), 0, 255);
                data[idx + 2] = (byte)Math.Clamp((int)(col.Z * 255f), 0, 255);
                data[idx + 3] = 255;
            }
        }

        return data;
    }

    private static float Hash(int x, int y)
    {
        var n = x * 374761393 + y * 668265263;
        n = (n ^ (n >> 13)) * 1274126177;
        return ((n ^ (n >> 16)) & 0x7FFFFFFF) / (float)0x7FFFFFFF;
    }

    private static float ValueNoise(float x, float y)
    {
        var ix = (int)MathF.Floor(x);
        var iy = (int)MathF.Floor(y);
        var fx = x - ix;
        var fy = y - iy;
        var ux = fx * fx * (3f - 2f * fx);
        var uy = fy * fy * (3f - 2f * fy);

        var a = Hash(ix, iy);
        var b = Hash(ix + 1, iy);
        var c = Hash(ix, iy + 1);
        var d = Hash(ix + 1, iy + 1);

        return a + (b - a) * ux + (c - a) * uy + (a - b - c + d) * ux * uy;
    }

    private static float Fbm3(float x, float y)
    {
        var sum = 0.50f * ValueNoise(x, y);
        sum += 0.25f * ValueNoise(x * 2.03f, y * 2.03f);
        sum += 0.125f * ValueNoise(x * 4.07f, y * 4.07f);
        return sum * 1.14f;
    }

    private void ReleaseTexturesOnly(bool immediate = false)
    {
        if (!immediate && (_heroSliceKernelTex != null || _currentKernelTex != null || _heroSliceWrap != null || _currentWrap != null))
        {
            _deferredReleases.Add(new DeferredBgRelease
            {
                HeroKernel = _heroSliceKernelTex,
                CurrentKernel = _currentKernelTex,
                HeroWrap = _heroSliceWrap,
                CurrentWrap = _currentWrap,
                FramesLeft = 8,
            });
            _heroSliceKernelTex = null;
            _currentKernelTex = null;
            _heroSliceWrap = null;
            _currentWrap = null;
            _cachedKey = null;
            return;
        }

        FreeTexturePair(_heroSliceKernelTex, _heroSliceWrap, _currentKernelTex, _currentWrap);
        _heroSliceKernelTex = null;
        _heroSliceWrap = null;
        _currentKernelTex = null;
        _currentWrap = null;
        _cachedKey = null;
    }

    private void FreeTexturePair(Texture* heroKernel, IDalamudTextureWrap? heroWrap, Texture* curKernel, IDalamudTextureWrap? curWrap)
    {
        if (heroKernel != null)
        {
            try { heroKernel->DecRef(); }
            catch (Exception ex) { _log.Warning(ex, "Aviso ao liberar KernelTexture do recorte central"); }
        }
        heroWrap?.Dispose();

        if (curKernel != null)
        {
            try { curKernel->DecRef(); }
            catch (Exception ex) { _log.Warning(ex, "Aviso ao liberar KernelTexture de fundo"); }
        }
        curWrap?.Dispose();
    }

    public void TickDeferredReleases()
    {
        for (var i = _deferredReleases.Count - 1; i >= 0; i--)
        {
            if (--_deferredReleases[i].FramesLeft > 0) continue;
            var item = _deferredReleases[i];
            _deferredReleases.RemoveAt(i);
            FreeTexturePair(item.HeroKernel, item.HeroWrap, item.CurrentKernel, item.CurrentWrap);
        }
    }

    public void ReleaseCurrent()
    {
        lock (_asyncLock)
        {
            _buildGen++;
            _inFlightKey = null;
            _readyPixels = null;
        }

        ReleaseTexturesOnly(immediate: false);
    }

    public void Dispose()
    {
        lock (_asyncLock)
        {
            _disposed = true;
            _buildGen++;
            _inFlightKey = null;
            _readyPixels = null;
            _customPixels = null;
            _customPixelsPath = null;
            _customW = _customH = 0;
        }

        ReleaseTexturesOnly(immediate: true);
        foreach (var item in _deferredReleases)
            FreeTexturePair(item.HeroKernel, item.HeroWrap, item.CurrentKernel, item.CurrentWrap);
        _deferredReleases.Clear();
    }
}
