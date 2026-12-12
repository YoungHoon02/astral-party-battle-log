using System;
using System.Collections.Generic;
using System.IO;
using AstralPartyBattleLog.Log;
using BepInEx.Logging;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace AstralPartyBattleLog.UI;

// 줄 안 아이콘 그림. 게임 전투 화면의 아이콘을 게임이 쓰는 에셋 이름 그대로 Addressables에서 빌려 쓴다.
// 그림을 모드에 담지 않고, 게임 코드도 부르지 않는다(이름표 수집 NameHarvest와 같은 방식, docs/ARCHITECTURE.md "줄 안 아이콘").
// 하나라도 못 구하면 그 아이콘 자리에 글자(HP, ATK…)가 그대로 나온다.
internal static class IconAtlas
{
    private static readonly (string Key, string Package, string Item)[] Wanted =
    {
        ("hp", "Common", "血"),
        ("atk", "Common", "攻"),
        ("counter", "Common", "反击"),
        // 전투 HUD의 방패는 검은 칸이 어두운 창에 묻혀 PK 화면의 밝은 방패를 쓴다.
        ("def", "Fight", "防御图标"),
        // PK 연출의 FIGHT! 글씨. 교차한 칼(攻击图标)은 글자 크기로 줄이면 ✗로 읽혀 쓰지 않는다.
        ("pk", "Fight", "文字1"),
        ("move", "Common", "移动"),
        ("card", "Common", "卡"),
        ("coin", "Common", "星币"),
    };

    private enum Phase { Idle, Descriptors, Atlases, Ready, Failed }

    private const int WarmupFrames = 600;
    private const int TimeoutFrames = 1800;

    private static ManualLogSource? _log;
    private static Phase _phase;
    private static int _startFrame;

    // 콜백은 등록하지 않고 매 프레임 IsDone을 본다. IL2CPP 델리게이트 등록은 이 게임에서 크래시다.
#pragma warning disable CS8618
    private static readonly Dictionary<string, AsyncOperationHandle<TextAsset>> Descs = new();
    private static readonly Dictionary<string, AsyncOperationHandle<Texture>> Atlases = new();
#pragma warning restore CS8618
    private static readonly Dictionary<string, (string AtlasKey, FguiPackage.Sprite Sprite)> Places = new();
    private static readonly Dictionary<string, (Texture Texture, Rect Uv, float Aspect)> Icons = new();

    // 버프 아이콘처럼 줄에 처음 나올 때 불러오는 텍스처. 실패한 이름은 다시 부르지 않고 글자로 둔다.
#pragma warning disable CS8618
    private static readonly Dictionary<string, AsyncOperationHandle<Texture>> Pending = new();
#pragma warning restore CS8618
    private static readonly HashSet<string> Missing = new();
    private const int MaxLoose = 256;

    public static bool Ready => _phase == Phase.Ready;

    public static void Init(ManualLogSource log) => _log = log;

    public static bool TryGet(string key, out Texture texture, out Rect uv, out float aspect)
    {
        if (_phase == Phase.Ready && !Icons.ContainsKey(key)) Request(key);
        if (_phase == Phase.Ready && Icons.TryGetValue(key, out var icon))
        {
            texture = icon.Texture;
            uv = icon.Uv;
            aspect = icon.Aspect;
            return true;
        }
        texture = null!;
        uv = default;
        aspect = 1f;
        return false;
    }

    // 다시 그려야 하는 프레임에만 true다(Ready가 됐거나 새 텍스처가 들어왔다).
    public static bool Tick()
    {
        if (_phase == Phase.Ready) return PollLoose();
        if (_phase == Phase.Failed) return false;
        int frame = Time.frameCount;
        if (frame < WarmupFrames) return false;

        try
        {
            switch (_phase)
            {
                case Phase.Idle:
                    _startFrame = frame;
                    foreach (var (_, package, _) in Wanted)
                        if (!Descs.ContainsKey(package))
                            Descs[package] = Addressables.LoadAssetAsync<TextAsset>((Il2CppSystem.String)(package + "_fui"));
                    _phase = Phase.Descriptors;
                    return false;
                case Phase.Descriptors:
                    if (TimedOut(frame)) return false;
                    foreach (var h in Descs.Values) if (!h.IsDone) return false;
                    ReadDescriptors();
                    return false;
                case Phase.Atlases:
                    if (TimedOut(frame)) return false;
                    foreach (var h in Atlases.Values) if (!h.IsDone) return false;
                    return Finish();
            }
        }
        catch (Exception e)
        {
            Fail($"icons unavailable, words are shown instead: {e.Message}");
        }
        return false;
    }

    private static bool TimedOut(int frame)
    {
        if (frame - _startFrame < TimeoutFrames) return false;
        Fail("icons did not load in time, words are shown instead");
        return true;
    }

    private static void ReadDescriptors()
    {
        foreach (var (package, handle) in Descs)
        {
            if (handle.Status != AsyncOperationStatus.Succeeded || handle.Result is not { } asset) continue;
            Il2CppStructArray<byte>? raw = asset.bytes;
            if (raw is null || raw.Length == 0) continue;
            var bytes = new byte[raw.Length];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = raw[i];

            var names = new HashSet<string>();
            foreach (var (_, p, item) in Wanted) if (p == package) names.Add(item);
            var sprites = FguiPackage.Read(bytes, names);
            foreach (var (key, p, item) in Wanted)
            {
                if (p != package || !sprites.TryGetValue(item, out var sprite)) continue;
                // 게임도 "<패키지>_<아틀라스 파일 이름>"으로 아틀라스를 불러온다(UIPackage.AddPackageAsync).
                string atlasKey = package + "_" + Path.GetFileNameWithoutExtension(sprite.AtlasFile);
                Places[key] = (atlasKey, sprite);
            }
        }
        // 설명 파일은 다 읽었으니 놓는다. 안 놓으면 번들이 메모리에 남는다.
        foreach (var h in Descs.Values) Release(h);
        Descs.Clear();

        if (Places.Count == 0)
        {
            Fail("icon descriptors had none of the wanted images; words are shown instead");
            return;
        }
        foreach (var (_, place) in Places)
            if (!Atlases.ContainsKey(place.AtlasKey))
                Atlases[place.AtlasKey] = Addressables.LoadAssetAsync<Texture>((Il2CppSystem.String)place.AtlasKey);
        _phase = Phase.Atlases;
    }

    private static bool Finish()
    {
        foreach (var (key, place) in Places)
        {
            if (!Atlases.TryGetValue(place.AtlasKey, out var handle)) continue;
            if (handle.Status != AsyncOperationStatus.Succeeded || handle.Result is not { } texture) continue;
            // 돌려 담긴 그림은 RawImage로 바로 그릴 수 없어 쓰지 않는다(지금 쓰는 그림은 모두 돌려져 있지 않다).
            if (place.Sprite.Rotated) continue;
            float w = texture.width, h = texture.height;
            var s = place.Sprite;
            // FairyGUI 아틀라스 좌표는 위가 0이고 UV는 아래가 0이다.
            var uv = new Rect(s.X / w, 1f - (s.Y + s.H) / h, s.W / w, s.H / h);
            Icons[key] = (texture, uv, s.H > 0 ? (float)s.W / s.H : 1f);
        }
        if (Icons.Count == 0)
        {
            Fail("icon atlases did not load; words are shown instead");
            return false;
        }
        _phase = Phase.Ready;
        _log?.LogInfo($"Overlay icons ready: {Icons.Count}/{Wanted.Length}.");
        return true;
    }

    private static void Request(string key)
    {
        if (!key.StartsWith(Palette.TexturePrefix, StringComparison.Ordinal)
            || Pending.ContainsKey(key) || Missing.Contains(key)) return;
        if (Icons.Count + Pending.Count >= MaxLoose)
        {
            Missing.Add(key);
            return;
        }
        try
        {
            // 게임 TextureManager.AsyncLoad와 같은 이름·형식으로 부른다.
            Pending[key] = Addressables.LoadAssetAsync<Texture>(
                (Il2CppSystem.String)key.Substring(Palette.TexturePrefix.Length));
        }
        catch (Exception e)
        {
            Missing.Add(key);
            _log?.LogWarning($"Overlay icon {key} could not be requested: {e.Message}");
        }
    }

    private static bool PollLoose()
    {
        if (Pending.Count == 0) return false;
        bool added = false;
        List<string>? done = null;
        foreach (var (key, handle) in Pending)
        {
            if (!handle.IsDone) continue;
            (done ??= new List<string>()).Add(key);
            if (handle.Status == AsyncOperationStatus.Succeeded && handle.Result is { } texture && texture.height > 0)
            {
                Icons[key] = (texture, new Rect(0f, 0f, 1f, 1f), (float)texture.width / texture.height);
                added = true;
                continue;
            }
            Missing.Add(key);
            Release(handle);
            _log?.LogWarning($"Overlay icon {key} did not load; its words are shown instead.");
        }
        if (done is not null) foreach (string key in done) Pending.Remove(key);
        return added;
    }

    private static void Fail(string why)
    {
        _phase = Phase.Failed;
        _log?.LogWarning($"Overlay {why}");
        foreach (var h in Descs.Values) Release(h);
        Descs.Clear();
    }

    private static void Release<T>(AsyncOperationHandle<T> handle)
    {
        try
        {
            if (handle.IsValid()) Addressables.Release(handle);
        }
        catch (Exception e)
        {
            _log?.LogWarning($"Releasing an icon handle failed: {e.Message}");
        }
    }
}
