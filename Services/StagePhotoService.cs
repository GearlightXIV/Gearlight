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

    public static string PhotoFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Gearlight");

    /// <summary>Starts saving the texture; <paramref name="done"/> gets the file path (or null on failure) on a worker thread.</summary>
    public void Capture(ImTextureID handle, Vector2 size, string label, Action<string?> done)
    {
        if (handle.IsNull || size.X < 8 || size.Y < 8 || Interlocked.Exchange(ref _busy, 1) != 0)
        {
            done(null);
            return;
        }

        var source = new BorrowedTextureWrap(handle, (int)size.X, (int)size.Y);
        var safeLabel = string.Concat(label.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));
        var path = Path.Combine(PhotoFolder, $"Gearlight_{safeLabel}_{DateTime.Now:yyyyMMdd_HHmmss}.png");

        Task<IDalamudTextureWrap> copyTask;
        try
        {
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
                Directory.CreateDirectory(PhotoFolder);
                using var copy = await copyTask.ConfigureAwait(false);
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

    /// <summary>Non-owning wrap around a texture the game owns (the CharaView render target).</summary>
    private sealed class BorrowedTextureWrap(ImTextureID handle, int width, int height) : IDalamudTextureWrap
    {
        public ImTextureID Handle { get; } = handle;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public void Dispose() { }
    }
}
