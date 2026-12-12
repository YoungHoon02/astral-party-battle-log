using System;
using System.Collections.Generic;
using AstralPartyBattleLog.Log;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace AstralPartyBattleLog.UI;

// 아틀라스의 한 칸이 아니라 게임 에셋 이름 그대로 불러오는 낱장 텍스처(버프 아이콘 UT_Buff_… 등).
// 줄에 처음 나올 때 부르고 다음 프레임부터 그린다. 실패한 이름은 다시 부르지 않고 글자로 둔다
// (docs/ARCHITECTURE.md "버프 아이콘").
internal static class TextureIcons
{
    private const int MaxLoaded = 256;

    private static ManualLogSource? _log;

    // 콜백은 등록하지 않고 매 프레임 IsDone을 본다. IL2CPP 델리게이트 등록은 이 게임에서 크래시다.
#pragma warning disable CS8618
    private static readonly Dictionary<string, AsyncOperationHandle<Texture>> Pending = new();
#pragma warning restore CS8618
    private static readonly Dictionary<string, (Texture Texture, float Aspect)> Loaded = new();
    private static readonly HashSet<string> Missing = new();

    public static void Init(ManualLogSource log) => _log = log;

    public static bool TryGet(string key, out Texture texture, out Rect uv, out float aspect)
    {
        uv = new Rect(0f, 0f, 1f, 1f);
        if (Loaded.TryGetValue(key, out var icon))
        {
            texture = icon.Texture;
            aspect = icon.Aspect;
            return true;
        }
        Request(key);
        texture = null!;
        aspect = 1f;
        return false;
    }

    // 새 텍스처가 들어온 프레임에만 true다(다시 그리라는 뜻).
    public static bool Poll()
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
                Loaded[key] = (texture, (float)texture.width / texture.height);
                added = true;
                continue;
            }
            Missing.Add(key);
            IconAtlas.Release(handle);
            _log?.LogWarning($"Overlay icon {key} did not load; its words are shown instead.");
        }
        if (done is not null) foreach (string key in done) Pending.Remove(key);
        return added;
    }

    private static void Request(string key)
    {
        if (Pending.ContainsKey(key) || Missing.Contains(key)) return;
        if (Loaded.Count + Pending.Count >= MaxLoaded)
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
}
