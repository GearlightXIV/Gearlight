using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace Gearlight.Services;

/// <summary>
/// "Photo" of the 3D stage: saves the raw CharaView render target as a PNG. With native supersampling active that
/// texture is 2–3× the on-screen size (e.g. 1920² at 2×), so the photo is sharper than a screenshot and has no UI.
/// The texture is copied on the GPU first (Dalamud <c>CreateFromExistingTextureAsync</c>, made opaque), so it doesn't
/// matter if the stage swaps its render targets while the file is being encoded.
/// </summary>
public sealed class StagePhotoService
{
    // WIC GUID_ContainerFormatPng
    private static readonly Guid PngContainer = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");

    private readonly ITextureProvider _textureProvider;
    private readonly ITextureReadbackProvider _readback;
    private readonly IPluginLog _log;

    private int _busy;

    public bool Busy => Volatile.Read(ref _busy) != 0;

    public StagePhotoService(ITextureProvider textureProvider, ITextureReadbackProvider readback, IPluginLog log)
    {
        _textureProvider = textureProvider;
        _readback = readback;
        _log = log;
    }

    public static string DefaultPhotoFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Gearlight");

    /// <summary>User-chosen folder (Configuration.PhotoFolderPath); empty = DefaultPhotoFolder.</summary>
    public static string CustomFolder { get; set; } = string.Empty;

    /// <summary>Where photos go: the custom folder when it is a valid absolute path, otherwise Pictures/Gearlight.</summary>
    public static string PhotoFolder
    {
        get
        {
            var custom = CustomFolder;
            if (!string.IsNullOrWhiteSpace(custom))
            {
                try
                {
                    if (Path.IsPathFullyQualified(custom)) return Path.GetFullPath(custom);
                }
                catch
                {
                    // invalid path: fall back to the default
                }
            }
            return DefaultPhotoFolder;
        }
    }

    /// <summary>Starts saving the texture; <paramref name="done"/> gets the file path (or null on failure) on a worker thread.</summary>
    public void Capture(ImTextureID handle, Vector2 size, string label, Action<string?> done)
    {
        if (handle.IsNull || size.X < 8 || size.Y < 8 || Interlocked.Exchange(ref _busy, 1) != 0)
        {
            done(null);
            return;
        }

        Task<IDalamudTextureWrap> copyTask;
        string folder;
        string path;
        try
        {
            var source = new BorrowedTextureWrap(handle, (int)size.X, (int)size.Y);
            folder = PhotoFolder;
            path = UniquePhotoPath(folder, label);
            // Kick off the GPU copy synchronously on the main/UI thread while the borrowed SRV handle is live.
            copyTask = _textureProvider.CreateFromExistingTextureAsync(
                source, new TextureModificationArgs { MakeOpaque = true }, leaveWrapOpen: true, debugName: "Gearlight_Photo");
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _busy, 0);
            _log.Warning(ex, "[Gearlight] Falha ao iniciar a captura da foto do palco.");
            done(null);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var copy = await copyTask.ConfigureAwait(false);
                Directory.CreateDirectory(folder);
                await _readback.SaveToFileAsync(copy, PngContainer, path, leaveWrapOpen: true).ConfigureAwait(false);
                _log.Information($"[Gearlight] Foto do palco salva: {path} ({copy.Width}x{copy.Height})");
                done(path);
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[Gearlight] Falha ao salvar a foto do palco.");
                done(null);
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        });
    }

    /// <summary>
    /// Full-window photo: captures the window's area of its ImGui viewport after this frame is rendered (call it while
    /// the window draws its clean photo frame) and saves it as a PNG with the window's rounded corners made transparent.
    /// Must be called from inside the window's Draw.
    /// </summary>
    public void CaptureWindow(Vector2 min, Vector2 size, float cornerRadius, string label, Action<string?> done)
    {
        if (size.X < 8 || size.Y < 8 || Interlocked.Exchange(ref _busy, 1) != 0)
        {
            done(null);
            return;
        }

        Task<IDalamudTextureWrap> shotTask;
        string folder;
        string path;
        try
        {
            folder = PhotoFolder;
            path = UniquePhotoPath(folder, label);
            var vp = ImGui.GetWindowViewport();
            var vpSize = new Vector2(MathF.Max(1f, vp.Size.X), MathF.Max(1f, vp.Size.Y));
            var uv0 = Vector2.Clamp((min - vp.Pos) / vpSize, Vector2.Zero, Vector2.One);
            var uv1 = Vector2.Clamp((min + size - vp.Pos) / vpSize, Vector2.Zero, Vector2.One);
            if (uv1.X - uv0.X < 0.01f || uv1.Y - uv0.Y < 0.01f)
                throw new InvalidOperationException("window is off-screen");
            shotTask = _textureProvider.CreateFromImGuiViewportAsync(
                new ImGuiViewportTextureArgs { ViewportId = vp.ID, Uv0 = uv0, Uv1 = uv1 }, "Gearlight_PhotoWindow");
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _busy, 0);
            _log.Warning(ex, "[Gearlight] Falha ao iniciar a foto da janela.");
            done(null);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var shot = await shotTask.ConfigureAwait(false);
                Directory.CreateDirectory(folder);
                // BGRA8 so the corner mask below knows where alpha is
                var (spec, data) = await _readback.GetRawImageAsync(
                    shot, new TextureModificationArgs { DxgiFormat = 87, MakeOpaque = true }, leaveWrapOpen: true).ConfigureAwait(false);
                if (spec.DxgiFormat == 87)
                    ClearRoundedCorners(data, spec.Width, spec.Height, spec.Pitch, cornerRadius * spec.Width / size.X);
                using var final = _textureProvider.CreateFromRaw(spec, data, "Gearlight_PhotoWindowFinal");
                await _readback.SaveToFileAsync(final, PngContainer, path, leaveWrapOpen: true).ConfigureAwait(false);
                _log.Information($"[Gearlight] Foto da janela salva: {path} ({spec.Width}x{spec.Height})");
                done(path);
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[Gearlight] Falha ao salvar a foto da janela.");
                done(null);
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        });
    }

    private static string UniquePhotoPath(string folder, string label)
    {
        var safeLabel = string.Concat((label ?? "stage").Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));
        var stem = $"Gearlight_{safeLabel}_{DateTime.Now:yyyyMMdd_HHmmss}";
        var path = Path.Combine(folder, $"{stem}.png");
        for (var i = 2; File.Exists(path); i++)
            path = Path.Combine(folder, $"{stem}_{i}.png");
        return path;
    }

    /// <summary>Outside the window's rounded corners the capture shows the game behind it: make those pixels transparent (anti-aliased edge).</summary>
    private static void ClearRoundedCorners(byte[] bgra, int w, int h, int pitch, float radius)
    {
        var r = Math.Clamp(radius, 0f, MathF.Min(w, h) * 0.5f);
        var n = (int)MathF.Ceiling(r);
        if (n <= 0) return;
        for (var y = 0; y < n; y++)
        for (var x = 0; x < n; x++)
        {
            // distance from the corner circle's centre, sampled at the pixel centre
            var dx = r - (x + 0.5f);
            var dy = r - (y + 0.5f);
            var cover = Math.Clamp(r - MathF.Sqrt(dx * dx + dy * dy) + 0.5f, 0f, 1f);
            if (dx <= 0f || dy <= 0f) cover = 1f;
            if (cover >= 1f) continue;
            var a = (byte)MathF.Round(cover * 255f);
            bgra[y * pitch + x * 4 + 3] = a;                              // top-left
            bgra[y * pitch + (w - 1 - x) * 4 + 3] = a;                    // top-right
            bgra[(h - 1 - y) * pitch + x * 4 + 3] = a;                    // bottom-left
            bgra[(h - 1 - y) * pitch + (w - 1 - x) * 4 + 3] = a;          // bottom-right
        }
    }

    /// <summary>Non-owning wrap around a texture the game owns (the CharaView render target).</summary>
    private sealed class BorrowedTextureWrap(ImTextureID handle, int width, int height) : IDalamudTextureWrap
    {
        public ImTextureID Handle { get; } = handle;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public void Dispose() { }
    }
}
