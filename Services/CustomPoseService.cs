using System.Globalization;
using System.Numerics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Container.Array;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using FFXIVClientStructs.Havok.Common.Base.Math.Quaternion;
using FFXIVClientStructs.Havok.Common.Base.Math.Vector;
using Newtonsoft.Json.Linq;
using GameSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace Gearlight.Services;

public sealed record CustomPoseFileEntry(string Name, string FullPath, string RelativePath);

public sealed record BoneTransformData(
    Vector3? Position,
    Quaternion? Rotation,
    Vector3? Scale);

public sealed class ParsedPoseData
{
    public string Name { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public Dictionary<string, BoneTransformData> Bones { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, BoneTransformData> MainHand { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, BoneTransformData> OffHand { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public int TotalBoneCount => Bones.Count + MainHand.Count + OffHand.Count;
}

/// <summary>
/// Loads custom .pose JSON files (Brio / Anamnesis / Ktisis) and applies their Havok bone transforms
/// exclusively onto Gearlight's CharaView 3D clone skeleton — never touching the player's world character!
/// </summary>
public sealed unsafe class CustomPoseService : IDisposable
{
    private const string UpdateBonePhysicsSig =
        "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 56 48 83 EC ?? 48 8B 59 ?? 45 33 E4";

    private delegate nint UpdateBonePhysicsDelegate(nint a1);

    private readonly IPluginLog _log;
    private readonly string _defaultPoseFolder;
    private readonly Hook<UpdateBonePhysicsDelegate>? _updateBonePhysicsHook;

    private volatile bool _disposed;
    private volatile ParsedPoseData? _activePose;
    private volatile bool _applyPosition;
    private volatile bool _applyScale;

    private CharacterBase* _targetBody;
    private CharacterBase* _targetMainHand;
    private CharacterBase* _targetOffHand;
    private readonly object _targetLock = new();

    public bool IsHookActive { get; }
    public bool HasActivePose => _activePose != null;
    public ParsedPoseData? ActivePose => _activePose;
    public string DefaultPoseFolder => _defaultPoseFolder;

    public CustomPoseService(IGameInteropProvider gameInterop, ISigScanner sigScanner, string pluginConfigDir, IPluginLog log)
    {
        _log = log;
        _defaultPoseFolder = Path.Combine(pluginConfigDir, "Poses");
        try
        {
            Directory.CreateDirectory(_defaultPoseFolder);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Não foi possível criar pasta padrão de poses.");
        }

        try
        {
            if (sigScanner.TryScanText(UpdateBonePhysicsSig, out var addr) && addr != nint.Zero)
            {
                _updateBonePhysicsHook = gameInterop.HookFromAddress<UpdateBonePhysicsDelegate>(addr, UpdateBonePhysicsDetour);
                _updateBonePhysicsHook.Enable();
                IsHookActive = true;
                _log.Information("[Gearlight] Hook de skeleton Havok para poses custom (.pose) ativo!");
            }
            else
            {
                _log.Warning("[Gearlight] Assinatura UpdateBonePhysics não encontrada; arquivos .pose ficarão indisponíveis.");
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Gearlight] Falha ao inicializar hook de poses custom.");
        }
    }

    public string ResolvePoseFolder(string? configuredFolder)
    {
        if (!string.IsNullOrWhiteSpace(configuredFolder) && Directory.Exists(configuredFolder))
            return configuredFolder;
        return _defaultPoseFolder;
    }

    public List<(string Label, string Path)> DiscoverKnownPoseFolders()
    {
        var found = new List<(string Label, string Path)>();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        (string Label, string Path)[] candidates =
        [
            ("Gearlight", _defaultPoseFolder),
            ("Brio", Path.Combine(appData, "XIVLauncher", "pluginConfigs", "Brio", "Poses")),
            ("Ktisis", Path.Combine(appData, "XIVLauncher", "pluginConfigs", "Ktisis", "Poses")),
            ("Anamnesis", Path.Combine(docs, "Anamnesis", "Poses")),
        ];

        foreach (var (label, path) in candidates)
        {
            if (Directory.Exists(path) && !found.Any(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                found.Add((label, path));
        }
        return found;
    }

    public List<CustomPoseFileEntry> ScanPoseFiles(string? configuredFolder)
    {
        var folder = ResolvePoseFolder(configuredFolder);
        var results = new List<CustomPoseFileEntry>();
        if (!Directory.Exists(folder)) return results;

        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.pose", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(folder, file);
                var name = Path.GetFileNameWithoutExtension(file);
                results.Add(new CustomPoseFileEntry(name, file, rel));
            }

            results.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"Falha ao listar arquivos .pose em {folder}");
        }

        return results;
    }

    public bool LoadPoseFile(string filePath)
    {
        if (!File.Exists(filePath)) return false;

        try
        {
            var json = File.ReadAllText(filePath);
            var root = JObject.Parse(json);

            var bones = ParseBoneDictionary(root["Bones"] as JObject);
            var mainHand = ParseBoneDictionary(root["MainHand"] as JObject);
            var offHand = ParseBoneDictionary(root["OffHand"] as JObject);

            if (bones.Count == 0 && mainHand.Count == 0 && offHand.Count == 0)
            {
                _log.Warning($"[Gearlight] Arquivo .pose sem ossos reconhecíveis: {filePath}");
                return false;
            }

            _activePose = new ParsedPoseData
            {
                Name = Path.GetFileNameWithoutExtension(filePath),
                FilePath = filePath,
                Bones = bones,
                MainHand = mainHand,
                OffHand = offHand,
            };
            _log.Information($"[Gearlight] Pose custom carregada: {filePath} (Bones={bones.Count}, MH={mainHand.Count}, OH={offHand.Count})");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Erro ao carregar arquivo .pose: {filePath}");
            return false;
        }
    }

    public void ClearActivePose()
    {
        _activePose = null;
    }

    public void SetTargetCharacterBase(CharacterBase* body, CharacterBase* mainHand, CharacterBase* offHand, bool applyPosition, bool applyScale)
    {
        lock (_targetLock)
        {
            _targetBody = body;
            _targetMainHand = mainHand;
            _targetOffHand = offHand;
            _applyPosition = applyPosition;
            _applyScale = applyScale;
        }
    }

    public void ClearTargetCharacterBase()
    {
        lock (_targetLock)
        {
            _targetBody = null;
            _targetMainHand = null;
            _targetOffHand = null;
            _liveSource = null;
            _liveHiddenProp = null;
            _mirrorSrc = null;
            _mirrorDst = null;
            _mirrorMhSrc = null; _mirrorMhDst = null;
            _mirrorOhSrc = null; _mirrorOhDst = null;
            _mirrorPropSrc = null; _mirrorPropDst = null;
            _mirrorScaleSrc = null;
            _mirrorGazeEnabled = false;
            _mirrorGazeHead = false;
            _mirrorGazeDir = Vector2.Zero;
            _mirrorDiag = 0;
            _mirrorGazeDiag = 0;
            _boneMaps.Clear();
            _centreBones.Clear();
            _mirrorTransBones.Clear();
            _gazeBoneCache.Clear();
            _faceEyeBoneCache.Clear();
        }
    }

    // ---------- live pose: the stage copies another character's bones every frame ----------

    // While materia is extracted the stage actor shows the same movement as the player's character in the world. The
    // CharaView actor can't play action timelines (tested three ways), but its bones can be posed like a .pose file:
    // here, each frame, the world character's local bone rotations are copied onto it (rotations only, so the stage
    // keeps its own proportions / Customize+ scaling).
    private CharacterBase* _liveSource;
    private FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject* _liveHiddenProp;
    private float _liveWeight = 1f; // 0..1 blend between the stage's own pose and the copied one (smooth in / out)
    private readonly Dictionary<(nint Src, int SrcLen, nint Dst, int DstLen), int[]> _boneMaps = new();
    private readonly Dictionary<(nint Dst, int Len), bool[]> _centreBones = new(); // per target skeleton: root / hip / pelvis flags
    private readonly Dictionary<(nint Dst, int Len), bool[]> _mirrorTransBones = new();

    public bool HasLiveSource
    {
        get { lock (_targetLock) return _liveSource != null; }
    }

    // Showcase mirror (Examine): our stage actor plays the examined player's shared pose and its bones are copied
    // onto the game's Examine actor, which is the one rendered with that player's mods.
    private int _mirrorDiag;
    private CharacterBase* _mirrorSrc;
    private CharacterBase* _mirrorDst;
    private CharacterBase* _mirrorMhSrc, _mirrorMhDst;
    private CharacterBase* _mirrorOhSrc, _mirrorOhDst;
    private CharacterBase* _mirrorPropSrc, _mirrorPropDst;
    private CharacterBase* _mirrorScaleSrc;
    private bool _mirrorGazeEnabled;
    private bool _mirrorGazeHead;
    private Vector2 _mirrorGazeDir;
    private int _mirrorGazeDiag;
    private readonly Dictionary<(nint Skel, int Len), (int Kubi, int Kao, Quaternion KaoRefMs)> _gazeBoneCache = new();
    private readonly Dictionary<(nint Skel, int Len), (int EyeL, int EyeR, string EyeNames)> _faceEyeBoneCache = new();

    public void SetMirrorGaze(bool enabled, bool head, Vector2 gazeDir)
    {
        lock (_targetLock)
        {
            var changed = _mirrorGazeEnabled != enabled || _mirrorGazeHead != head
                || Vector2.DistanceSquared(_mirrorGazeDir, gazeDir) > 1e-4f;
            _mirrorGazeEnabled = enabled;
            _mirrorGazeHead = head;
            _mirrorGazeDir = gazeDir;
            if (changed) _mirrorGazeDiag = 0;
        }
    }

    public void SetMirrorScaleSource(CharacterBase* scaleSrc)
    {
        lock (_targetLock)
        {
            _mirrorScaleSrc = scaleSrc;
        }
    }

    public void SetMirror(
        CharacterBase* source,
        CharacterBase* target,
        CharacterBase* mhSrc = null, CharacterBase* mhDst = null,
        CharacterBase* ohSrc = null, CharacterBase* ohDst = null,
        CharacterBase* propSrc = null, CharacterBase* propDst = null)
    {
        lock (_targetLock)
        {
            var bodyChanged = _mirrorSrc != source || _mirrorDst != target;
            var anyChanged = bodyChanged
                || _mirrorMhSrc != mhSrc || _mirrorMhDst != mhDst
                || _mirrorOhSrc != ohSrc || _mirrorOhDst != ohDst
                || _mirrorPropSrc != propSrc || _mirrorPropDst != propDst;
            _mirrorSrc = source;
            _mirrorDst = target;
            _mirrorMhSrc = mhSrc; _mirrorMhDst = mhDst;
            _mirrorOhSrc = ohSrc; _mirrorOhDst = ohDst;
            _mirrorPropSrc = propSrc; _mirrorPropDst = propDst;
            if (!anyChanged) return;
            if (bodyChanged) { _mirrorDiag = 0; _mirrorGazeDiag = 0; }
            _boneMaps.Clear();
            _centreBones.Clear();
            _mirrorTransBones.Clear();
            _gazeBoneCache.Clear();
            _faceEyeBoneCache.Clear();
        }
    }

    public void SetLiveSource(CharacterBase* source, float weight = 1f, FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject* hiddenProp = null)
    {
        lock (_targetLock)
        {
            var changed = _liveSource != source;
            _liveSource = source;
            _liveHiddenProp = source != null ? hiddenProp : null;
            _liveWeight = Math.Clamp(weight, 0f, 1f);
            if (changed || source == null)
            {
                _boneMaps.Clear();
                _centreBones.Clear();
                _mirrorTransBones.Clear();
            }
        }
    }

    /// <summary>Root / hip / pelvis: the bones whose position carries the whole body's movement.</summary>
    private static bool IsBodyCentreBone(string? name)
        => name is "n_root" or "n_hara" or "j_kosi";

    /// <summary>Body centre + emote prop bone (n_throw) + weapon attachment bones (*buki*): need translations in Showcase mirror.</summary>
    private static bool IsMirrorTranslationBone(string? name)
        => name != null && (IsBodyCentreBone(name) || name == "n_throw" || name.Contains("buki", StringComparison.Ordinal));

    /// <summary>Shortest-path spherical blend of two Havok quaternions (t = 0 → a, 1 → b).</summary>
    private static hkQuaternionf Slerp(hkQuaternionf a, hkQuaternionf b, float t)
    {
        if (t >= 0.999f) return b;
        var qa = new Quaternion(a.X, a.Y, a.Z, a.W);
        var qb = new Quaternion(b.X, b.Y, b.Z, b.W);
        var q = Quaternion.Slerp(qa, qb, t);
        return new hkQuaternionf { X = q.X, Y = q.Y, Z = q.Z, W = q.W };
    }

    /// <summary>Target bone index for each source bone, by name (same race = same order, but never assume it).</summary>
    private int[] BoneMap(hkaSkeleton* src, hkaSkeleton* dst)
    {
        var key = ((nint)src, src->Bones.Length, (nint)dst, dst->Bones.Length);
        if (_boneMaps.TryGetValue(key, out var map)) return map;
        var byName = new Dictionary<string, int>();
        for (var i = 0; i < dst->Bones.Length; i++)
            if (dst->Bones[i].Name.String is { Length: > 0 } n) byName.TryAdd(n, i);
        map = new int[src->Bones.Length];
        for (var i = 0; i < map.Length; i++)
            map[i] = src->Bones[i].Name.String is { Length: > 0 } n && byName.TryGetValue(n, out var d) ? d : -1;
        _boneMaps[key] = map;
        return map;
    }

    /// <summary>Which target bones are the body's centre (computed once per skeleton, not per frame).</summary>
    private bool[] CentreBones(hkaSkeleton* dst)
    {
        var key = ((nint)dst, dst->Bones.Length);
        if (_centreBones.TryGetValue(key, out var flags)) return flags;
        flags = new bool[dst->Bones.Length];
        for (var i = 0; i < flags.Length; i++) flags[i] = IsBodyCentreBone(dst->Bones[i].Name.String);
        _centreBones[key] = flags;
        return flags;
    }

    private bool[] MirrorTransBones(hkaSkeleton* dst)
    {
        var key = ((nint)dst, dst->Bones.Length);
        if (_mirrorTransBones.TryGetValue(key, out var flags)) return flags;
        flags = new bool[dst->Bones.Length];
        for (var i = 0; i < flags.Length; i++) flags[i] = IsMirrorTranslationBone(dst->Bones[i].Name.String);
        _mirrorTransBones[key] = flags;
        return flags;
    }

    private (int Kubi, int Kao, Quaternion KaoRefMs) GazeBodyBones(hkaSkeleton* dst)
    {
        var key = ((nint)dst, dst->Bones.Length);
        if (_gazeBoneCache.TryGetValue(key, out var cached)) return cached;
        var kubi = -1;
        var kao = -1;
        for (var i = 0; i < dst->Bones.Length; i++)
        {
            var name = dst->Bones[i].Name.String;
            if (name == "j_kubi") kubi = i;
            else if (name == "j_kao") kao = i;
        }
        var kaoRef = kao >= 0 ? ComputeRefModelRotation(dst, kao) : Quaternion.Identity;
        cached = (kubi, kao, kaoRef);
        _gazeBoneCache[key] = cached;
        return cached;
    }

    private (int EyeL, int EyeR, string EyeNames) GazeFaceEyeBones(hkaSkeleton* dst)
    {
        var key = ((nint)dst, dst->Bones.Length);
        if (_faceEyeBoneCache.TryGetValue(key, out var cached)) return cached;
        var eyeL = -1;
        var eyeR = -1;
        var found = new List<string>();
        for (var i = 0; i < dst->Bones.Length; i++)
        {
            var name = dst->Bones[i].Name.String;
            if (string.IsNullOrEmpty(name)) continue;
            if (name == "j_f_eye_l") eyeL = i;
            else if (name == "j_f_eye_r") eyeR = i;
            if (name.Contains("eye", StringComparison.OrdinalIgnoreCase)) found.Add($"{name}@{i}");
        }
        cached = (eyeL, eyeR, string.Join(",", found));
        _faceEyeBoneCache[key] = cached;
        return cached;
    }

    private static Quaternion ComputeRefModelRotation(hkaSkeleton* skel, int boneIdx)
    {
        var q = Quaternion.Identity;
        var cur = boneIdx;
        var guard = 0;
        while (cur >= 0 && cur < skel->ReferencePose.Length && cur < skel->ParentIndices.Length && ++guard < 64)
        {
            var r = skel->ReferencePose[cur].Rotation;
            var qr = new Quaternion(r.X, r.Y, r.Z, r.W);
            q = Quaternion.Multiply(qr, q);
            cur = skel->ParentIndices[cur];
        }
        return q.LengthSquared() > 1e-6f ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    private static Quaternion FromToRotation(Vector3 from, Vector3 to, float maxAngleRad)
    {
        if (from.LengthSquared() < 1e-6f || to.LengthSquared() < 1e-6f) return Quaternion.Identity;
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.9999f) return Quaternion.Identity;
        var axis = Vector3.Cross(from, to);
        axis = axis.LengthSquared() < 1e-6f ? Vector3.UnitY : Vector3.Normalize(axis);
        var angle = MathF.Min(MathF.Acos(dot), maxAngleRad);
        return Quaternion.CreateFromAxisAngle(axis, angle);
    }

    private static void RotateBoneModelSpace(hkaPose* pose, int boneIdx, Quaternion qDelta, hkaPose.PropagateOrNot propagate)
    {
        var ms = pose->AccessBoneModelSpace(boneIdx, propagate);
        if (ms == null) return;
        var cur = new Quaternion(ms->Rotation.X, ms->Rotation.Y, ms->Rotation.Z, ms->Rotation.W);
        var next = Quaternion.Normalize(Quaternion.Multiply(qDelta, cur));
        ms->Rotation = new hkQuaternionf { X = next.X, Y = next.Y, Z = next.Z, W = next.W };
    }

    private void CopyLivePose(GameSkeleton* src, GameSkeleton* dst)
    {
        string? ignored = null;
        CopyLivePose(src, dst, _liveWeight, mirrorMode: false, copyAllTranslations: false, scaleSrc: null, ref ignored);
    }

    private void CopyLivePose(GameSkeleton* src, GameSkeleton* dst, float weight, bool mirrorMode, bool copyAllTranslations, GameSkeleton* scaleSrc, ref string? gazeDiagMsg)
    {
        var count = Math.Min(src->PartialSkeletonCount, dst->PartialSkeletonCount);
        if (count <= 0 || count > 16 || src->PartialSkeletons == null || dst->PartialSkeletons == null) return;

        var eyeTurn = Quaternion.Identity;
        var hasEyeTurn = false;
        Vector3 diagCurFwd = default, diagWantDir = default;
        int diagKubi = -1, diagKao = -1;

        for (var p = 0; p < count; p++)
        {
            var sPart = &src->PartialSkeletons[p];
            var dPart = &dst->PartialSkeletons[p];
            if (sPart->HavokPoses.Length == 0 || dPart->HavokPoses.Length == 0) continue;
            var sPose = sPart->GetHavokPose(0);
            var dPose = dPart->GetHavokPose(0);
            if (sPose == null || dPose == null || sPose->Skeleton == null || dPose->Skeleton == null) continue;
            var sLocal = sPose->GetSyncedPoseLocalSpace();
            if (sLocal == null || sLocal->Data == null) continue;
            var dstBoneCount = dPose->Skeleton->Bones.Length;
            if (dstBoneCount <= 0) continue;
            var map = BoneMap(sPose->Skeleton, dPose->Skeleton);
            var transFlags = p == 0 ? (mirrorMode ? MirrorTransBones(dPose->Skeleton) : CentreBones(dPose->Skeleton)) : null;
            var copyFace = mirrorMode && p == 1;
            var n = Math.Min(map.Length, sLocal->Length);

            // Optional Customize+ bone scale source (the examined player's live world skeleton synced by Lightless/Mare).
            hkArray<hkQsTransformf>* scLocal = null;
            int[]? scMap = null;
            if (mirrorMode && scaleSrc != null && p < scaleSrc->PartialSkeletonCount && scaleSrc->PartialSkeletons != null)
            {
                var scPart = &scaleSrc->PartialSkeletons[p];
                if (scPart->HavokPoses.Length > 0)
                {
                    var scPose = scPart->GetHavokPose(0);
                    if (scPose != null && scPose->Skeleton != null)
                    {
                        scLocal = scPose->GetSyncedPoseLocalSpace();
                        if (scLocal != null && scLocal->Data != null)
                            scMap = BoneMap(scPose->Skeleton, dPose->Skeleton);
                    }
                }
            }

            for (var i = 0; i < n; i++)
            {
                var d = map[i];
                if (d < 0 || d >= dstBoneCount) continue;
                var target = dPose->AccessBoneLocalSpace(d);
                if (target == null) continue;
                // blended with the stage's own rotation (what the game just computed for it) for a smooth in / out
                target->Rotation = Slerp(target->Rotation, sLocal->Data[i].Rotation, weight);
                // body centre (plus n_throw prop bone, *buki* weapon sockets, and face bones in mirror mode) also copy translation
                if (copyAllTranslations || (transFlags != null && d < transFlags.Length && transFlags[d]) || (copyFace && d != dPart->ConnectedBoneIndex))
                {
                    var a = target->Translation;
                    var b = sLocal->Data[i].Translation;
                    var w = weight;
                    target->Translation = new hkVector4f { X = a.X + (b.X - a.X) * w, Y = a.Y + (b.Y - a.Y) * w, Z = a.Z + (b.Z - a.Z) * w, W = a.W };
                }
                // Weapon / emote-prop skeletons (e.g. /tea cup, open grimoires) often toggle visibility via bone Scale (0 -> 1)
                if (copyAllTranslations)
                {
                    target->Scale = sLocal->Data[i].Scale;
                }
            }

            if (scLocal != null && scMap != null)
            {
                var scN = Math.Min(scMap.Length, scLocal->Length);
                for (var i = 0; i < scN; i++)
                {
                    var d = scMap[i];
                    if (d < 0 || d >= dstBoneCount) continue;
                    var sc = scLocal->Data[i].Scale;
                    if (float.IsFinite(sc.X) && float.IsFinite(sc.Y) && float.IsFinite(sc.Z)
                        && sc.X is >= 0.25f and <= 3.0f && sc.Y is >= 0.25f and <= 3.0f && sc.Z is >= 0.25f and <= 3.0f)
                    {
                        var target = dPose->AccessBoneLocalSpace(d);
                        if (target != null)
                            target->Scale = sc;
                    }
                }
            }

            dPose->SyncModelSpace();

            // Direct Showcase Gaze on Examine: AgentInspect's base CharaView never runs portrait LookAtIkUpdater,
            // so we aim j_kubi (neck), j_kao (head), and face eyes directly in Havok Model Space before p > 0 re-anchors
            // (so face, hair, ears, and headgear/crown all turn cleanly with the head!).
            if (mirrorMode && p == 0 && _mirrorGazeEnabled)
            {
                var (kubi, kao, kaoRefMs) = GazeBodyBones(dPose->Skeleton);
                diagKubi = kubi;
                diagKao = kao;
                if (kao >= 0 && kao < dstBoneCount)
                {
                    var kaoMs = dPose->AccessBoneModelSpace(kao, hkaPose.PropagateOrNot.DontPropagate);
                    if (kaoMs != null)
                    {
                        var qCurMs = new Quaternion(kaoMs->Rotation.X, kaoMs->Rotation.Y, kaoMs->Rotation.Z, kaoMs->Rotation.W);
                        var qHeadPose = Quaternion.Normalize(Quaternion.Multiply(qCurMs, Quaternion.Conjugate(kaoRefMs)));
                        var curFwd = Vector3.Transform(Vector3.UnitZ, qHeadPose);
                        if (curFwd.LengthSquared() > 1e-6f)
                        {
                            curFwd = Vector3.Normalize(curFwd);
                            // FFXIV portrait SetHeadDirection/SetEyeDirection uses ~0.55 rad/unit horizontally
                            // (measured from own's solved LookAt target: d.X=0.35 -> atan2(-1.70, 9.87) = -0.17 rad).
                            var wantYaw = Math.Clamp(-_mirrorGazeDir.X * 0.58f, -0.95f, 0.95f);
                            var wantPitch = Math.Clamp(_mirrorGazeDir.Y * 0.85f, -0.55f, 0.55f);
                            var cosP = MathF.Cos(wantPitch);
                            var wantDir = new Vector3(MathF.Sin(wantYaw) * cosP, MathF.Sin(wantPitch), MathF.Cos(wantYaw) * cosP);
                            diagCurFwd = curFwd;
                            diagWantDir = wantDir;

                            var qTurn = FromToRotation(curFwd, wantDir, 1.05f); // up to ~60 deg total
                            if (_mirrorGazeHead)
                            {
                                if (kubi >= 0 && kubi < dstBoneCount)
                                    RotateBoneModelSpace(dPose, kubi, Quaternion.Slerp(Quaternion.Identity, qTurn, 0.35f), hkaPose.PropagateOrNot.Propagate);
                                RotateBoneModelSpace(dPose, kao, Quaternion.Slerp(Quaternion.Identity, qTurn, 0.55f), hkaPose.PropagateOrNot.Propagate);
                                dPose->SyncLocalSpace();
                                dPose->SyncModelSpace();
                                // Eyes lead slightly further toward the gaze target so pupils aim clearly at the camera.
                                var eyeYaw = Math.Clamp(-_mirrorGazeDir.X * 0.85f, -1.05f, 1.05f);
                                var eyePitch = Math.Clamp(_mirrorGazeDir.Y * 1.10f, -0.60f, 0.60f);
                                var eyeCosP = MathF.Cos(eyePitch);
                                var eyeWant = new Vector3(MathF.Sin(eyeYaw) * eyeCosP, MathF.Sin(eyePitch), MathF.Cos(eyeYaw) * eyeCosP);
                                eyeTurn = FromToRotation(wantDir, eyeWant, 0.35f);
                            }
                            else
                            {
                                // Eyes-only gaze (e.g. GazeHead off, or poses where FFXIV's CharaViewPortrait keeps
                                // "base" off and only aims eyes): aim eyeballs straight at the gaze direction.
                                var eyeYaw = Math.Clamp(-_mirrorGazeDir.X * 0.90f, -0.45f, 0.45f);
                                var eyePitch = Math.Clamp(_mirrorGazeDir.Y * 0.90f, -0.35f, 0.35f);
                                var eyeCosP = MathF.Cos(eyePitch);
                                var eyeWant = new Vector3(MathF.Sin(eyeYaw) * eyeCosP, MathF.Sin(eyePitch), MathF.Cos(eyeYaw) * eyeCosP);
                                diagWantDir = eyeWant;
                                eyeTurn = FromToRotation(curFwd, eyeWant, 0.42f); // up to ~24 deg
                            }
                            hasEyeTurn = true;
                        }
                    }
                }
            }

            // face / hair / tail partials hang from a bone of the body: re-anchor them like ApplyPoseToGameSkeleton
            if (p > 0 && dPart->ConnectedParentBoneIndex >= 0 && dPart->ConnectedBoneIndex >= 0 && dst->PartialSkeletons[0].HavokPoses.Length > 0)
            {
                var root = dst->PartialSkeletons[0].GetHavokPose(0);
                if (root != null && root->Skeleton != null && dPart->ConnectedParentBoneIndex < root->Skeleton->Bones.Length
                    && dPart->ConnectedBoneIndex < dPose->Skeleton->Bones.Length)
                {
                    var parentMs = root->AccessBoneModelSpace(dPart->ConnectedParentBoneIndex, hkaPose.PropagateOrNot.DontPropagate);
                    var childMs = dPose->AccessBoneModelSpace(dPart->ConnectedBoneIndex, hkaPose.PropagateOrNot.Propagate);
                    if (parentMs != null && childMs != null)
                    {
                        childMs->Translation = parentMs->Translation;
                        childMs->Rotation = parentMs->Rotation;
                        childMs->Scale = parentMs->Scale;
                    }
                    dPose->SyncLocalSpace();
                }
            }

            if (mirrorMode && p == 1 && hasEyeTurn)
            {
                var (eyeL, eyeR, eyeNames) = GazeFaceEyeBones(dPose->Skeleton);
                if (eyeL >= 0 || eyeR >= 0)
                {
                    dPose->SyncModelSpace();
                    if (eyeL >= 0 && eyeL < dstBoneCount) RotateBoneModelSpace(dPose, eyeL, eyeTurn, hkaPose.PropagateOrNot.DontPropagate);
                    if (eyeR >= 0 && eyeR < dstBoneCount) RotateBoneModelSpace(dPose, eyeR, eyeTurn, hkaPose.PropagateOrNot.DontPropagate);
                    dPose->SyncLocalSpace();
                }
                if (++_mirrorGazeDiag == 1)
                    gazeDiagMsg = $"[Gearlight] Vitrine gaze ossos: dir=({_mirrorGazeDir.X:F2},{_mirrorGazeDir.Y:F2}), head={_mirrorGazeHead}, curFwd=({diagCurFwd.X:F2},{diagCurFwd.Y:F2},{diagCurFwd.Z:F2}) -> wantDir=({diagWantDir.X:F2},{diagWantDir.Y:F2},{diagWantDir.Z:F2}), kubi={diagKubi}, kao={diagKao}, eyes=({eyeL},{eyeR})[{eyeNames}].";
            }
        }
    }

    private nint UpdateBonePhysicsDetour(nint a1)
    {
        var result = _updateBonePhysicsHook!.Original(a1);
        if (_disposed) return result;

        string? diagMsg = null;
        string? gazeDiagMsg = null;
        lock (_targetLock)
        {
            if (_disposed) return result;

            if (_mirrorSrc != null && _mirrorDst != null)
            {
                try
                {
                    var scSkel = _mirrorScaleSrc != null ? _mirrorScaleSrc->Skeleton : null;
                    if (_mirrorSrc->Skeleton != null && _mirrorDst->Skeleton != null)
                        CopyLivePose(_mirrorSrc->Skeleton, _mirrorDst->Skeleton, 1f, mirrorMode: true, copyAllTranslations: false, scaleSrc: scSkel, ref gazeDiagMsg);
                    string? ignored = null;
                    if (_mirrorMhSrc != null && _mirrorMhDst != null && _mirrorMhSrc->Skeleton != null && _mirrorMhDst->Skeleton != null)
                        CopyLivePose(_mirrorMhSrc->Skeleton, _mirrorMhDst->Skeleton, 1f, mirrorMode: false, copyAllTranslations: true, scaleSrc: null, ref ignored);
                    if (_mirrorOhSrc != null && _mirrorOhDst != null && _mirrorOhSrc->Skeleton != null && _mirrorOhDst->Skeleton != null)
                        CopyLivePose(_mirrorOhSrc->Skeleton, _mirrorOhDst->Skeleton, 1f, mirrorMode: false, copyAllTranslations: true, scaleSrc: null, ref ignored);
                    if (_mirrorPropSrc != null && _mirrorPropDst != null && _mirrorPropSrc->Skeleton != null && _mirrorPropDst->Skeleton != null)
                        CopyLivePose(_mirrorPropSrc->Skeleton, _mirrorPropDst->Skeleton, 1f, mirrorMode: false, copyAllTranslations: true, scaleSrc: null, ref ignored);

                    if (++_mirrorDiag == 1)
                        diagMsg = $"[Gearlight] Vitrine: espelhamento de ossos ativo (src partials={(_mirrorSrc->Skeleton != null ? _mirrorSrc->Skeleton->PartialSkeletonCount : -1)}, dst partials={(_mirrorDst->Skeleton != null ? _mirrorDst->Skeleton->PartialSkeletonCount : -1)}, mapas={_boneMaps.Count}).";
                }
                catch
                {
                    // transient teardown pointers must never break the frame
                }
            }

            if (_liveSource != null && _targetBody != null)
            {
                try
                {
                    if (_liveSource->Skeleton != null && _targetBody->Skeleton != null)
                        CopyLivePose(_liveSource->Skeleton, _targetBody->Skeleton);
                    if (_liveHiddenProp != null)
                    {
                        // Runs after the emote timeline updates, so re-hiding the prop here beats timeline visibility resets.
                        _liveHiddenProp->IsVisible = false;
                        _liveHiddenProp->Object.Scale = new FFXIVClientStructs.FFXIV.Common.Math.Vector3(0f, 0f, 0f);
                    }
                }
                catch
                {
                    // transient teardown pointers must never break the frame
                }
                if (diagMsg != null) _log.Information(diagMsg);
                return result; // the live pose wins over a .pose file while it runs
            }

            var poseData = _activePose;
            if (poseData != null && _targetBody != null)
            {
                try
                {
                    if (_targetBody->Skeleton != null && poseData.Bones.Count > 0)
                        ApplyPoseToGameSkeleton(_targetBody->Skeleton, poseData.Bones, _applyPosition, _applyScale, reparentPartials: true);
                    if (_targetMainHand != null && _targetMainHand->Skeleton != null && poseData.MainHand.Count > 0)
                        ApplyPoseToGameSkeleton(_targetMainHand->Skeleton, poseData.MainHand, _applyPosition, _applyScale, reparentPartials: false);
                    if (_targetOffHand != null && _targetOffHand->Skeleton != null && poseData.OffHand.Count > 0)
                        ApplyPoseToGameSkeleton(_targetOffHand->Skeleton, poseData.OffHand, _applyPosition, _applyScale, reparentPartials: false);
                }
                catch
                {
                    // Never allow transient teardown pointers to disrupt frame rendering
                }
            }
        }

        if (diagMsg != null) _log.Information(diagMsg);
        if (gazeDiagMsg != null) _log.Information(gazeDiagMsg);
        return result;
    }

    private static void ApplyPoseToGameSkeleton(
        GameSkeleton* gameSkel,
        Dictionary<string, BoneTransformData> boneMap,
        bool applyPosition,
        bool applyScale,
        bool reparentPartials)
    {
        var partialCount = gameSkel->PartialSkeletonCount;
        var partials = gameSkel->PartialSkeletons;
        if (partialCount == 0 || partialCount > 16 || partials == null) return;

        for (var pIdx = 0; pIdx < partialCount; pIdx++)
        {
            var partial = &partials[pIdx];
            if (partial->HavokPoses.Length == 0) continue;
            var hkPose = partial->GetHavokPose(0);
            if (hkPose == null || hkPose->Skeleton == null) continue;

            var boneCount = hkPose->Skeleton->Bones.Length;
            if (boneCount <= 0 || boneCount > 512) continue;

            hkPose->SyncModelSpace();

            for (var bIdx = 0; bIdx < boneCount; bIdx++)
            {
                var boneName = hkPose->Skeleton->Bones[bIdx].Name.String;
                if (string.IsNullOrEmpty(boneName)) continue;

                if (!boneMap.TryGetValue(boneName, out var target)) continue;

                var ms = hkPose->AccessBoneModelSpace(bIdx, hkaPose.PropagateOrNot.Propagate);
                if (ms == null) continue;

                if (applyPosition && target.Position is { } pos && IsFinite(pos))
                {
                    ms->Translation.X = pos.X;
                    ms->Translation.Y = pos.Y;
                    ms->Translation.Z = pos.Z;
                    ms->Translation.W = 0f;
                }

                if (target.Rotation is { } rot && IsFinite(rot))
                {
                    var norm = Quaternion.Normalize(rot);
                    ms->Rotation.X = norm.X;
                    ms->Rotation.Y = norm.Y;
                    ms->Rotation.Z = norm.Z;
                    ms->Rotation.W = norm.W;
                }

                if (applyScale && target.Scale is { } scl && IsFinite(scl))
                {
                    ms->Scale.X = scl.X;
                    ms->Scale.Y = scl.Y;
                    ms->Scale.Z = scl.Z;
                    ms->Scale.W = 0f;
                }
            }

            // Re-anchor face/hair/tail partial skeletons onto root partial's connected parent bone
            if (reparentPartials && pIdx > 0 && partial->ConnectedParentBoneIndex >= 0 && partial->ConnectedBoneIndex >= 0 && partials[0].HavokPoses.Length > 0)
            {
                var rootPose = partials[0].GetHavokPose(0);
                if (rootPose != null && rootPose->Skeleton != null && partial->ConnectedParentBoneIndex < rootPose->Skeleton->Bones.Length && partial->ConnectedBoneIndex < boneCount)
                {
                    var parentMs = rootPose->AccessBoneModelSpace(partial->ConnectedParentBoneIndex, hkaPose.PropagateOrNot.DontPropagate);
                    var childMs = hkPose->AccessBoneModelSpace(partial->ConnectedBoneIndex, hkaPose.PropagateOrNot.Propagate);
                    if (parentMs != null && childMs != null)
                    {
                        childMs->Translation = parentMs->Translation;
                        childMs->Rotation = parentMs->Rotation;
                        childMs->Scale = parentMs->Scale;
                    }
                }
            }

            hkPose->SyncLocalSpace();
        }
    }

    private static Dictionary<string, BoneTransformData> ParseBoneDictionary(JObject? obj)
    {
        var dict = new Dictionary<string, BoneTransformData>(StringComparer.OrdinalIgnoreCase);
        if (obj == null) return dict;

        foreach (var prop in obj.Properties())
        {
            if (prop.Value is not JObject bObj) continue;

            var gameName = ConvertBoneName(prop.Name);
            var pos = ParseVector3(bObj["Position"] ?? bObj["position"]);
            var rot = ParseQuaternion(bObj["Rotation"] ?? bObj["rotation"]);
            var scl = ParseVector3(bObj["Scale"] ?? bObj["scale"]);

            if (pos != null || rot != null || scl != null)
                dict[gameName] = new BoneTransformData(pos, rot, scl);
        }

        return dict;
    }

    private static Vector3? ParseVector3(JToken? tok)
    {
        if (tok == null || tok.Type == JTokenType.Null) return null;

        if (tok.Type == JTokenType.String)
        {
            var parts = (tok.Value<string>() ?? string.Empty).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3
                && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            {
                return new Vector3(x, y, z);
            }
            return null;
        }

        if (tok is JObject o)
        {
            var x = (float?)(o["X"] ?? o["x"]);
            var y = (float?)(o["Y"] ?? o["y"]);
            var z = (float?)(o["Z"] ?? o["z"]);
            if (x.HasValue && y.HasValue && z.HasValue)
                return new Vector3(x.Value, y.Value, z.Value);
        }

        return null;
    }

    private static Quaternion? ParseQuaternion(JToken? tok)
    {
        if (tok == null || tok.Type == JTokenType.Null) return null;

        if (tok.Type == JTokenType.String)
        {
            var parts = (tok.Value<string>() ?? string.Empty).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 4
                && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z)
                && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var w))
            {
                return new Quaternion(x, y, z, w);
            }
            return null;
        }

        if (tok is JObject o)
        {
            var x = (float?)(o["X"] ?? o["x"]);
            var y = (float?)(o["Y"] ?? o["y"]);
            var z = (float?)(o["Z"] ?? o["z"]);
            var w = (float?)(o["W"] ?? o["w"]);
            if (x.HasValue && y.HasValue && z.HasValue && w.HasValue)
                return new Quaternion(x.Value, y.Value, z.Value, w.Value);
        }

        return null;
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool IsFinite(Quaternion q) =>
        float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W)
        && q.LengthSquared() > 1e-6f;

    // Anamnesis Legacy friendly bone names -> Native FFXIV Skeleton bone names
    private static readonly Dictionary<string, string> AnamnesisToGame = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Root"] = "n_root",
        ["Abdomen"] = "n_hara",
        ["Throw"] = "n_throw",
        ["Waist"] = "j_kosi",
        ["SpineA"] = "j_sebo_a",
        ["LegLeft"] = "j_asi_a_l",
        ["LegRight"] = "j_asi_a_r",
        ["HolsterLeft"] = "j_buki2_kosi_l",
        ["HolsterRight"] = "j_buki2_kosi_r",
        ["SheatheLeft"] = "j_buki_kosi_l",
        ["SheatheRight"] = "j_buki_kosi_r",
        ["SpineB"] = "j_sebo_b",
        ["ClothBackALeft"] = "j_sk_b_a_l",
        ["ClothBackARight"] = "j_sk_b_a_r",
        ["ClothFrontALeft"] = "j_sk_f_a_l",
        ["ClothFrontARight"] = "j_sk_f_a_r",
        ["ClothSideALeft"] = "j_sk_s_a_l",
        ["ClothSideARight"] = "j_sk_s_a_r",
        ["KneeLeft"] = "j_asi_b_l",
        ["KneeRight"] = "j_asi_b_r",
        ["BreastLeft"] = "j_mune_l",
        ["BreastRight"] = "j_mune_r",
        ["SpineC"] = "j_sebo_c",
        ["ClothBackBLeft"] = "j_sk_b_b_l",
        ["ClothBackBRight"] = "j_sk_b_b_r",
        ["ClothFrontBLeft"] = "j_sk_f_b_l",
        ["ClothFrontBRight"] = "j_sk_f_b_r",
        ["ClothSideBLeft"] = "j_sk_s_b_l",
        ["ClothSideBRight"] = "j_sk_s_b_r",
        ["CalfLeft"] = "j_asi_c_l",
        ["CalfRight"] = "j_asi_c_r",
        ["ScabbardLeft"] = "j_buki_sebo_l",
        ["ScabbardRight"] = "j_buki_sebo_r",
        ["Neck"] = "j_kubi",
        ["ClavicleLeft"] = "j_sako_l",
        ["ClavicleRight"] = "j_sako_r",
        ["ClothBackCLeft"] = "j_sk_b_c_l",
        ["ClothBackCRight"] = "j_sk_b_c_r",
        ["ClothFrontCLeft"] = "j_sk_f_c_l",
        ["ClothFrontCRight"] = "j_sk_f_c_r",
        ["ClothSideCLeft"] = "j_sk_s_c_l",
        ["ClothSideCRight"] = "j_sk_s_c_r",
        ["PoleynLeft"] = "n_hizasoubi_l",
        ["PoleynRight"] = "n_hizasoubi_r",
        ["FootLeft"] = "j_asi_d_l",
        ["FootRight"] = "j_asi_d_r",
        ["Head"] = "j_kao",
        ["ArmLeft"] = "j_ude_a_l",
        ["ArmRight"] = "j_ude_a_r",
        ["PauldronLeft"] = "n_kataarmor_l",
        ["PauldronRight"] = "n_kataarmor_r",
        ["ToesLeft"] = "j_asi_e_l",
        ["ToesRight"] = "j_asi_e_r",
        ["HairA"] = "j_kami_a",
        ["HairFrontLeft"] = "j_kami_f_l",
        ["HairFrontRight"] = "j_kami_f_r",
        ["EarLeft"] = "j_mimi_l",
        ["EarRight"] = "j_mimi_r",
        ["ForearmLeft"] = "j_ude_b_l",
        ["ForearmRight"] = "j_ude_b_r",
        ["ShoulderLeft"] = "n_hkata_l",
        ["ShoulderRight"] = "n_hkata_r",
        ["HairB"] = "j_kami_b",
        ["HandLeft"] = "j_te_l",
        ["HandRight"] = "j_te_r",
        ["ShieldLeft"] = "n_buki_tate_l",
        ["ShieldRight"] = "n_buki_tate_r",
        ["EarringALeft"] = "n_ear_a_l",
        ["EarringARight"] = "n_ear_a_r",
        ["ElbowLeft"] = "n_hhiji_l",
        ["ElbowRight"] = "n_hhiji_r",
        ["CouterLeft"] = "n_hijisoubi_l",
        ["CouterRight"] = "n_hijisoubi_r",
        ["WristLeft"] = "n_hte_l",
        ["WristRight"] = "n_hte_r",
        ["IndexALeft"] = "j_hito_a_l",
        ["IndexARight"] = "j_hito_a_r",
        ["PinkyALeft"] = "j_ko_a_l",
        ["PinkyARight"] = "j_ko_a_r",
        ["RingALeft"] = "j_kusu_a_l",
        ["RingARight"] = "j_kusu_a_r",
        ["MiddleALeft"] = "j_naka_a_l",
        ["MiddleARight"] = "j_naka_a_r",
        ["ThumbALeft"] = "j_oya_a_l",
        ["ThumbARight"] = "j_oya_a_r",
        ["WeaponLeft"] = "n_buki_l",
        ["WeaponRight"] = "n_buki_r",
        ["EarringBLeft"] = "n_ear_b_l",
        ["EarringBRight"] = "n_ear_b_r",
        ["IndexBLeft"] = "j_hito_b_l",
        ["IndexBRight"] = "j_hito_b_r",
        ["PinkyBLeft"] = "j_ko_b_l",
        ["PinkyBRight"] = "j_ko_b_r",
        ["RingBLeft"] = "j_kusu_b_l",
        ["RingBRight"] = "j_kusu_b_r",
        ["MiddleBLeft"] = "j_naka_b_l",
        ["MiddleBRight"] = "j_naka_b_r",
        ["ThumbBLeft"] = "j_oya_b_l",
        ["ThumbBRight"] = "j_oya_b_r",
        ["TailA"] = "n_sippo_a",
        ["TailB"] = "n_sippo_b",
        ["TailC"] = "n_sippo_c",
        ["TailD"] = "n_sippo_d",
        ["TailE"] = "n_sippo_e",
        ["RootHead"] = "j_kao",
        ["Jaw"] = "j_ago",
        ["EyelidLowerLeft"] = "j_f_dmab_l",
        ["EyelidLowerRight"] = "j_f_dmab_r",
        ["EyeLeft"] = "j_f_eye_l",
        ["EyeRight"] = "j_f_eye_r",
        ["Nose"] = "j_f_hana",
        ["CheekLeft"] = "j_f_hoho_l",
        ["CheekRight"] = "j_f_hoho_r",
        ["LipsLeft"] = "j_f_lip_l",
        ["LipsRight"] = "j_f_lip_r",
        ["EyebrowLeft"] = "j_f_mayu_l",
        ["EyebrowRight"] = "j_f_mayu_r",
        ["Bridge"] = "j_f_memoto",
        ["BrowLeft"] = "j_f_miken_l",
        ["BrowRight"] = "j_f_miken_r",
        ["LipUpperA"] = "j_f_ulip_a",
        ["EyelidUpperLeft"] = "j_f_umab_l",
        ["EyelidUpperRight"] = "j_f_umab_r",
        ["LipLowerA"] = "j_f_dlip_a",
        ["LipUpperB"] = "j_f_ulip_b",
        ["LipLowerB"] = "j_f_dlip_b",
        ["VieraEar01ALeft"] = "j_zera_a_l",
        ["VieraEar01ARight"] = "j_zera_a_r",
        ["VieraEar01BLeft"] = "j_zera_b_l",
        ["VieraEar01BRight"] = "j_zera_b_r",
        ["VieraEar02ALeft"] = "j_zerb_a_l",
        ["VieraEar02ARight"] = "j_zerb_a_r",
        ["VieraEar02BLeft"] = "j_zerb_b_l",
        ["VieraEar02BRight"] = "j_zerb_b_r",
        ["VieraEar03ALeft"] = "j_zerc_a_l",
        ["VieraEar03ARight"] = "j_zerc_a_r",
        ["VieraEar03BLeft"] = "j_zerc_b_l",
        ["VieraEar03BRight"] = "j_zerc_b_r",
        ["VieraEar04ALeft"] = "j_zerd_a_l",
        ["VieraEar04ARight"] = "j_zerd_a_r",
        ["VieraEar04BLeft"] = "j_zerd_b_l",
        ["VieraEar04BRight"] = "j_zerd_b_r",
        ["VieraLipLowerA"] = "j_f_dlip_a",
        ["VieraLipUpperB"] = "j_f_ulip_b",
        ["VieraLipLowerB"] = "j_f_dlip_b",
        ["HrothWhiskersLeft"] = "j_f_hige_l",
        ["HrothWhiskersRight"] = "j_f_hige_r",
        ["HrothEyebrowLeft"] = "j_f_mayu_l",
        ["HrothEyebrowRight"] = "j_f_mayu_r",
        ["HrothBridge"] = "j_f_memoto",
        ["HrothBrowLeft"] = "j_f_miken_l",
        ["HrothBrowRight"] = "j_f_miken_r",
        ["HrothJawUpper"] = "j_f_uago",
        ["HrothLipUpper"] = "j_f_ulip",
        ["HrothEyelidUpperLeft"] = "j_f_umab_l",
        ["HrothEyelidUpperRight"] = "j_f_umab_r",
        ["HrothLipsLeft"] = "n_f_lip_l",
        ["HrothLipsRight"] = "n_f_lip_r",
        ["HrothLipUpperLeft"] = "n_f_ulip_l",
        ["HrothLipUpperRight"] = "n_f_ulip_r",
        ["HrothLipLower"] = "j_f_dlip",
    };

    private static string ConvertBoneName(string name) =>
        AnamnesisToGame.TryGetValue(name, out var mapped) ? mapped : name;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearTargetCharacterBase();
        _activePose = null;
        _updateBonePhysicsHook?.Dispose();
    }
}
