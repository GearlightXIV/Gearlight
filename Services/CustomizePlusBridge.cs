using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Gearlight.Services;

/// <summary>
/// Mirrors the local player's active Customize+ profile onto the CharaView stage actor as a TEMPORARY profile
/// (Customize+ IPC, API 6+). The player's real profiles are never modified; the temporary profile is removed
/// when the stage is released. Customize+ is optional: every call is guarded and silently no-ops without it.
/// </summary>
public sealed class CustomizePlusBridge
{
    private const ushort LocalPlayerObjectIndex = 0;

    private readonly IPluginLog _log;
    private readonly ICallGateSubscriber<bool> _isValid;
    private readonly ICallGateSubscriber<ushort, (int, Guid?)> _getActiveProfileId;
    private readonly ICallGateSubscriber<Guid, (int, string?)> _getProfileByUniqueId;
    private readonly ICallGateSubscriber<ushort, string, (int, Guid?)> _setTemporaryProfile;
    private readonly ICallGateSubscriber<ushort, int> _deleteTemporaryProfile;

    private int _appliedObjectIndex = -1;
    private string? _appliedJson;
    private int _lastErrorLogged;

    public bool Applied => _appliedObjectIndex >= 0;

    public CustomizePlusBridge(IDalamudPluginInterface pi, IPluginLog log)
    {
        _log = log;
        _isValid = pi.GetIpcSubscriber<bool>("CustomizePlus.General.IsValid");
        _getActiveProfileId = pi.GetIpcSubscriber<ushort, (int, Guid?)>("CustomizePlus.Profile.GetActiveProfileIdOnCharacter");
        _getProfileByUniqueId = pi.GetIpcSubscriber<Guid, (int, string?)>("CustomizePlus.Profile.GetByUniqueId");
        _setTemporaryProfile = pi.GetIpcSubscriber<ushort, string, (int, Guid?)>("CustomizePlus.Profile.SetTemporaryProfileOnCharacter");
        _deleteTemporaryProfile = pi.GetIpcSubscriber<ushort, int>("CustomizePlus.Profile.DeleteTemporaryProfileOnCharacter");
    }

    private bool IsAvailable()
    {
        try
        {
            return _isValid.InvokeFunc();
        }
        catch
        {
            return false; // Customize+ not installed / not loaded
        }
    }

    /// <summary>Applies (or refreshes) the player's active profile on the stage actor; cheap when nothing changed.</summary>
    public void Sync(ushort stageObjectIndex)
    {
        if (!IsAvailable())
        {
            _appliedObjectIndex = -1;
            _appliedJson = null;
            return;
        }

        try
        {
            var (activeErr, profileId) = _getActiveProfileId.InvokeFunc(LocalPlayerObjectIndex);
            if (activeErr != 0 || profileId is not { } id)
            {
                Clear(); // player has no active profile anymore
                return;
            }

            var (getErr, json) = _getProfileByUniqueId.InvokeFunc(id);
            if (getErr != 0 || string.IsNullOrEmpty(json))
            {
                Clear();
                return;
            }

            if (_appliedObjectIndex == stageObjectIndex && json == _appliedJson) return;
            if (_appliedObjectIndex >= 0 && _appliedObjectIndex != stageObjectIndex) Clear();

            var (setErr, _) = _setTemporaryProfile.InvokeFunc(stageObjectIndex, json);
            if (setErr == 0)
            {
                _appliedObjectIndex = stageObjectIndex;
                _appliedJson = json;
                _lastErrorLogged = 0;
                _log.Information($"[Gearlight] Customize+: perfil {id} aplicado (temporário) no palco 3D (objeto {stageObjectIndex}).");
            }
            else if (setErr != _lastErrorLogged)
            {
                _lastErrorLogged = setErr;
                _log.Warning($"[Gearlight] Customize+ recusou o perfil temporário no objeto {stageObjectIndex} (erro {setErr}).");
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Customize+ IPC indisponível.");
        }
    }

    /// <summary>Removes the temporary profile from the stage actor (call before the CharaView is released).</summary>
    public void Clear()
    {
        if (_appliedObjectIndex < 0) return;
        try
        {
            _deleteTemporaryProfile.InvokeFunc((ushort)_appliedObjectIndex);
        }
        catch
        {
            // Customize+ unloaded meanwhile: nothing to clean up on its side.
        }

        _appliedObjectIndex = -1;
        _appliedJson = null;
    }
}
