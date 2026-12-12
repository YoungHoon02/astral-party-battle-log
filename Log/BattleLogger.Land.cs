using System.Collections.Generic;
using AstralPartyBattleLog.Proto;

namespace AstralPartyBattleLog.Log;

// 땅 버프·소환·스킬 이동 (docs/ARCHITECTURE.md "원인 이름").
internal sealed partial class BattleLogger
{
    private readonly Dictionary<long, (long Node, long BuffId)> _landSummons = new();
    private long _saidSkillUse;
    private void DecodeSkillMoveEffect(byte[] body)
    {
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field != 2 || wire != ProtoReader.WireLength) { if (!r.Skip(wire)) return; continue; }
            if (!r.TryReadMessage(out var entry)) return;   // 맵 항목 {1:key, 2:value}

            while (entry.NextField(out int ef, out int ew))
            {
                if (ef != 2 || ew != ProtoReader.WireLength) { if (!entry.Skip(ew)) return; continue; }
                if (!entry.TryReadMessage(out var effect)) return;

                while (effect.NextField(out int xf, out int xw))
                {
                    if (xf == 1 && xw == ProtoReader.WireLength)
                    {
                        if (!effect.TryReadMessage(out var update)) return;
                        DecodeUpdateHeroAttr(update);
                    }
                    else if (!effect.Skip(xw)) return;
                }
            }
        }
    }

    private void DecodeLandBuffs(byte[] body)
    {
        bool added = false;
        long sourceKind = 0, sourceId = 0;

        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 1 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var wrap)) break;
                if (DecodeLandBuffWrap(wrap, ref sourceKind, ref sourceId)) added = true;
            }
            else if (!r.Skip(wire))
            {
                break;
            }
        }

        if (!added) return;
        if (sourceKind == CardOrigin || sourceKind == EventOrigin) return;

        long who = _turnOwner;
        if (who == 0) return;
        // 땅 버프를 놓은 출처로 행동 이름을 정한다. 예전에는 칩·소환 출처도 모두 "스킬 사용"으로 적었다.
        if (sourceKind is 0 or SkillOrigin)
        {
            if (who == _saidSkillUse) return;
            _saidSkillUse = who;
            string skill = _names.Lookup("skill", sourceId) is { } name ? $" \"{name}\"" : "";
            Emit($"{RoundTag} {_roster.Name(who)} 스킬 사용{skill}");
            return;
        }
        string text = sourceKind == RelicOrigin && RelicText(sourceId) is { Length: > 0 } relic
            ? $"칩 효과 {relic}"
            : $"{BuffOrigin.Describe(sourceKind).Label} 효과";
        Emit($"{RoundTag} {_roster.Name(who)} {text}");
    }

    private bool DecodeLandBuffWrap(ProtoReader wrap, ref long sourceKind, ref long sourceId)
    {
        long node = 0;
        bool haveArray = false;
        var seen = new List<BuffInfo>();

        while (wrap.NextField(out int field, out int wire))
        {
            if (field == 1 && IsNumber(wire))
            {
                if (!wrap.TryReadNumber(wire, out node)) return false;
            }
            else if (field == 2 && wire == ProtoReader.WireLength)
            {
                if (!wrap.TryReadMessage(out var array)) return false;
                haveArray = true;
                while (array.NextField(out int af, out int aw))
                {
                    if (af != 1 || aw != ProtoReader.WireLength) { if (!array.Skip(aw)) return false; continue; }
                    if (!array.TryReadMessage(out var entry)) return false;
                    while (entry.NextField(out int ef, out int ew))
                    {
                        if (ef == 2 && ew == ProtoReader.WireLength)
                        {
                            if (!entry.TryReadMessage(out var buff)) return false;
                            seen.Add(ReadBuff(buff));
                        }
                        else if (!entry.Skip(ew))
                        {
                            return false;
                        }
                    }
                }
            }
            else if (!wrap.Skip(wire))
            {
                return false;
            }
        }

        // 필드 2가 없는 wrap은 빈 목록이 아니다. 빈 목록으로 보면 멀쩡한 소환물을 지운다.
        // 칸 번호 0은 proto3가 생략해 보내므로 필드가 없으면 0번 칸이다.
        if (!haveArray) return false;

        var now = new HashSet<long>();
        foreach (var b in seen) if (b.Uid != 0) now.Add(b.Uid);

        var gone = new List<long>();
        foreach (var known in _landSummons)
            if (known.Value.Node == node && !now.Contains(known.Key)) gone.Add(known.Key);
        foreach (long uid in gone) _landSummons.Remove(uid);

        bool added = false;
        foreach (var b in seen)
        {
            if (b.Uid == 0 || !_landSummons.TryAdd(b.Uid, (node, b.Id))) continue;
            added = true;
            if (sourceKind == 0) { sourceKind = b.SourceKind; sourceId = b.SourceId; }
        }
        return added;
    }


    private void ResetLand()
    {
        _landSummons.Clear();
        _saidSkillUse = 0;
    }
}
