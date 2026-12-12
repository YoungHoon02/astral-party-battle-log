using System;
using System.Collections.Generic;
using System.Text;
using AstralPartyBattleLog.Proto;

namespace AstralPartyBattleLog.Log;

// 1040 효과 조각 해석 — 원인·HP·골드·손패·능력치·레벨 (docs/ARCHITECTURE.md "원인 이름").
internal sealed partial class BattleLogger
{
    private static readonly Dictionary<int, (long BuffId, string Fallback)> Stacks = new()
    {
        [15] = (10004, "치유"),
        [16] = (10005, "스타라이트"),
        [17] = (10006, "표식"),
        [21] = (10008, "반격"),
        [22] = (10009, "개조"),
        [28] = (10012, "정신"),
        [31] = (10014, "에너지"),
        [32] = (10013, "증거"),
    };

    private const long SkillCause = 1;
    private const long CardCause = 2;
    private const long HeroBuffCause = 7;
    private const long EventCause = 3;
    private const long ShopBuyCause = 14;
    private const string BuffCauseLabel = "버프";
    private const long RelicCause = 17;
    private const long LandBuffCause = 8;
    private const long LandCause = 9;
    private const long BattleCause = 12;

    private (string Text, long Source, long Id) DecodeCause(ProtoReader r)
    {
        long s = 0, id = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) s = v;
            else if (field == 3) id = v;
        }
        (string label, string? table) = CauseSource.Describe(s);
        if (label.Length == 0) return ("", s, id);

        // 버프 원인의 id는 설정 id가 아니라 그 버프의 고유 번호다(게임 RegisterBoardManager도 GetBuffById로 찾는다).
        if (s == HeroBuffCause)
            return (_buffs.TryGetValue(id, out var owned) ? BuffLabel(owned.Info) : label, s, id);

        // land의 id는 LandType이 아니라 맵 칸 번호다.
        if (table == "land") return ($"{label} {LandText(id)}", s, id);
        if (table is null) return (label, s, id);
        if (_names.Lookup(table, id) is { } name)
        {
            string text = table switch
            {
                "card" => CardText(id, name),
                "event" => Palette.Event($"\"{name}\""),
                "relic" => RelicText(id),
                _ => $"\"{name}\"",
            };
            return ($"{label} {text}", s, id);
        }
        // 이름표에 없는 설정 id는 숫자를 남긴다 — names.tsv를 갱신해야 한다는 신호다.
        return (id != 0 ? $"{label} #{id}" : label, s, id);
    }

    // 창에서는 이름 앞에 게임 칩 아이콘을 붙인다. 파일에는 이름만 남는다.
    private string RelicText(long id)
    {
        if (_names.Lookup("relic", id) is not { } name) return "";
        string icon = _names.Lookup("relicicon", id) is { } asset ? Palette.TextureIcon(asset, "") : "";
        return icon + Palette.Relic($"\"{name}\"", _names.Lookup("relicgrade", id));
    }

    private string LandText(long node) =>
        _lands.TypeOf(node) is { } landType && _names.Lookup("land", landType) is { } name
            ? $"\"{name}\""
            : $"{node}번 칸";

    private void DecodeEffect(ProtoReader r, List<Part> parts, long causeSource, long causeId)
    {
        long target = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (field == 1 && IsNumber(wire))
            {
                if (!r.TryReadNumber(wire, out target)) return;
                if (target != 0) _msgTargets.Add(target);
            }
            else if (wire == ProtoReader.WireLength && (field is 2 or 3 or 4 or 5 or 6 or HandField or 11 or LandChangeField || Stacks.ContainsKey(field)))
            {
                if (!r.TryReadMessage(out var sub)) return;
                switch (field)
                {
                    case 2: Add(parts, DecodeGold(sub, target)); break;
                    case 3: Add(parts, DecodeHp(sub, target, causeSource)); break;
                    case 4: Add(parts, DecodeStat(sub, target, 5, attack: true)); break;
                    case 5: Add(parts, DecodeStat(sub, target, 5, attack: false)); break;
                    case 6: DecodeBuff(sub, target, causeSource, causeId, parts); break;
                    case HandField: Add(parts, DecodeHand(sub, target)); break;
                    case 11: Add(parts, DecodeLevel(sub, target)); break;
                    case LandChangeField: Add(parts, DecodeLandChange(sub)); break;
                    default:
                        var (buffId, fallback) = Stacks[field];
                        Add(parts, DecodeNum(sub, target, _names.Lookup("buff", buffId) ?? fallback));
                        break;
                }
            }
            else if (!r.Skip(wire))
            {
                return;
            }
        }
    }

    // HeroAttrEffect 필드 9 — 손패 변경. 무엇을 읽는지는 Hands가 정한다(남의 손패는 장수만).
    private const int HandField = 9;

    // 이름은 한 장일 때만 적는다. 여러 장을 늘어놓으면 창 폭을 넘어 잘린다(사용자 요청, 2026-12-12).
    private string HandNames(List<long> cards) => cards.Count == 1 ? " " + CardNames(cards) : "";

    private Part? DecodeHand(ProtoReader r, long target)
    {
        if (!_logCards || _hands.Apply(target, r, UpcomingHandLists()) is not { } c) return null;

        string card = Palette.Icon("card", "카드 ");
        string total = $"(손패 {c.Count})";
        if (c.Gained is { } gained && c.Lost is { } lost && gained.Count + lost.Count > 0)
        {
            var changes = new List<string>();
            if (gained.Count > 0) changes.Add($"+{gained.Count}{HandNames(gained)}");
            if (lost.Count > 0) changes.Add($"-{lost.Count}{HandNames(lost)}");
            return new Part(c.Pid, $"{card}{string.Join(" · ", changes)} {total}", PartKind.Hand);
        }
        if (c.Before is not { } before) return new Part(c.Pid, $"손패 {c.Count}", PartKind.Hand);
        int delta = c.Count - before;
        return delta > 0 ? new Part(c.Pid, $"{card}+{delta} {total}", PartKind.Hand)
             : delta < 0 ? new Part(c.Pid, $"{card}{delta} {total}", PartKind.Hand)
             : null;
    }

    // HeroAttrEffect 필드 33 — 카드가 칸의 종류를 바꿨다. {1: 칸 번호, 2: 이전 종류, 3: 새 종류}.
    // 이 메시지가 아니면 칸 종류는 판 시작 때 받은 표에서 바뀌지 않는다.
    private const int LandChangeField = 33;

    private Part? DecodeLandChange(ProtoReader r)
    {
        long node = 0, from = 0, to = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: node = v; break;
                case 2: from = v; break;
                case 3: to = v; break;
            }
        }
        if (to == 0) return null;

        _lands.Set(node, to);
        string Name(long type) => _names.Lookup("land", type) is { } n ? $"\"{n}\"" : $"땅 {type}";
        return new Part(0, $"발판 변경 {node}번 칸 {Name(from)} → {Name(to)}");
    }

    private Part? DecodeGold(ProtoReader r, long fallbackTarget)
    {
        long pid = fallbackTarget, change = 0, ori = 0, curr = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: change = v; break;
                case 3: ori = v; break;
                case 4: curr = v; break;
            }
        }
        if (change == 0 && ori == curr) return null;

        if (_goldSeen is null && !_goldSeenMany) _goldSeen = (pid, change, ori, curr);
        else { _goldSeen = null; _goldSeenMany = true; }

        return new Part(pid, $"{Palette.Icon("coin", "골드 ")}{Palette.Gold($"{curr}")} "
                             + Palette.Delta($"{change:+0;-0}", change < 0), PartKind.Gold);
    }

    // 증감은 게임이 화면에 띄우는 RealChangeHp를 쓴다 (BattleProperty.OnLifeChanged).
    private Part? DecodeHp(ProtoReader r, long fallbackTarget, long causeSource)
    {
        long pid = fallbackTarget, change = 0, ori = 0, curr = 0, max = 0, kind = 0, killer = 0;
        long real = 0, realHp = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: change = v; break;
                case 3: ori = v; break;
                case 4: curr = v; break;
                case 5: real = v; break;
                case 6: realHp = v; break;
                case 7: max = v; break;
                case 8: kind = v; break;
                case 9: killer = v; break;
            }
        }

        // 최대 체력에서 회복을 받아도 real이 0이 아니다(실측 10건 전부 +2/+3). 넘친 회복만 버리고
        // 전후가 같은 그 밖의 경우는 정체를 몰라 남긴다.
        string filtered = ori != curr ? ""
            : real == 0 ? "no-change"
            : real > 0 && max > 0 && curr >= max ? "max-heal"
            : "";

        // 걸러낸 메시지야말로 원본 값을 봐야 하므로 진단은 필터보다 먼저 남긴다.
        if (_traceUnknown && (filtered.Length > 0 || ori == curr || change != real
                              || (realHp != 0 && realHp != curr)))
            Diag($"hp filtered={(filtered.Length > 0 ? filtered : "no")} pid={Who(pid)} "
                 + $"ori={ori} curr={curr} change={change} real={real} realHp={realHp} "
                 + $"max={max} dmg={kind} killer={Who(killer)}");

        if (filtered.Length > 0) return null;

        if (curr <= 0 && ori > 0) _downAt[pid] = Now();
        else if (curr > 0) _downAt.Remove(pid);

        // RealChangeHp 없이 HP만 움직였다면 전후 차이가 유일한 사실이다.
        long delta = real != 0 ? real : curr - ori;

        var sb = new StringBuilder($"{Palette.Icon("hp", "HP ")}{curr}");
        if (max > 0) sb.Append($"/{max}");
        sb.Append($" {Palette.Delta($"{delta:+0;-0}", delta < 0)}");
        var part = new Part(pid, sb.ToString(), PartKind.Hp);
        bool sameAsCause = kind == 0 || Array.IndexOf(DamageKind.EquivalentCause(kind), causeSource) >= 0;
        if (!sameAsCause) part.Tag = DamageKind.Name(kind);
        if (killer != 0 && killer != pid && killer != _saidActor)
            part.Tail = $" ← {_roster.Name(killer)}";
        return part;
    }

    private Part DecodeStat(ProtoReader r, long fallbackTarget, int valueField, bool attack)
    {
        long pid = fallbackTarget, curr = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == valueField) curr = v;
        }
        string tinted = attack
            ? Palette.Icon("atk", "ATK ") + Palette.Attack($"{curr}")
            : Palette.Icon("def", "DEF ") + Palette.Defense($"{curr}");
        return new Part(pid, tinted, PartKind.Stat);
    }

    private Part DecodeNum(ProtoReader r, long fallbackTarget, string label)
    {
        long pid = fallbackTarget, change = 0, ori = 0, curr = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: change = v; break;
                case 3: ori = v; break;
                case 4: curr = v; break;
            }
        }
        return new Part(pid, change != 0 ? $"{label} {curr} {change:+0;-0}" : $"{label} {curr}", PartKind.Buff);
    }

    private Part DecodeLevel(ProtoReader r, long fallbackTarget)
    {
        long pid = fallbackTarget, lv = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == 2) lv = v;
        }
        return new Part(pid, $"레벨 업 Lv{lv}");
    }

    private static long ReadNumberField(byte[] body, int wanted) =>
        ReadNumberField(new ProtoReader(body, 0, body.Length), wanted);

    private static long ReadNumberField(ProtoReader r, int wanted)
    {
        while (r.NextField(out int field, out int wire))
        {
            if (field == wanted && IsNumber(wire))
                return r.TryReadNumber(wire, out long v) ? v : 0;
            if (!r.Skip(wire)) break;
        }
        return 0;
    }
}
