using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AstralPartyBattleLog.Proto;

namespace AstralPartyBattleLog.Log;

// 1040 결과를 사람별 한 줄로 묶기와 송금 합치기 (docs/ARCHITECTURE.md "줄 형식").
internal sealed partial class BattleLogger
{
    private GoldHold? _goldHold;
    private static readonly TimeSpan GoldPairWindow = TimeSpan.FromMilliseconds(600);

    private sealed class GoldHold
    {
        public long Actor, Pid, Change, Ori, Curr, CauseSource, CauseId;
        public string CauseText = "";
        public List<string> Lines = new();
        public List<Part> Hands = new();
        public DateTime At;
        public LineKind Kind;
        public long Group;
    }
    private (long Pid, long Change, long Ori, long Curr)? _goldSeen;
    private bool _goldSeenMany;
    // 한 메시지에 같은 스킬·같은 대상이 두 번 오기도 한다(실측: `스킬 발동 "훔치기" → ?43838` 두 줄).
    private readonly HashSet<(long SkillId, long Pid)> _skillFired = new();
    private string? _causeSkillLine;
    private Part? _causeSkillPart;
    private bool _causeNamesRelic;
    // HeroSkillMoveEffectS2C가 이 메시지를 봉투에 담아 오므로 byte[]가 아니라 ProtoReader를 받는다.
    private void DecodeUpdateHeroAttr(ProtoReader r)
    {
        long actor = 0, causeSource = 0, causeId = 0;
        string cause = "";
        var parts = new List<Part>();
        _goldSeen = null;
        _goldSeenMany = false;
        _causeNamesRelic = false;
        _msgActor = 0;
        _skillFired.Clear();
        _causeSkillLine = null;
        _causeSkillPart = null;
        _downFold.Clear();
        _msgTargets.Clear();

        while (r.NextField(out int field, out int wire))
        {
            if (field == 1 && IsNumber(wire))
            {
                if (!r.TryReadNumber(wire, out actor)) return;
                _msgActor = actor;
            }
            else if (field == 2 && wire == ProtoReader.WireLength && r.TryReadMessage(out var causeMsg))
            {
                (cause, causeSource, causeId) = DecodeCause(causeMsg);
                _causeNamesRelic = causeSource == RelicCause && RelicText(causeId).Length > 0;
            }
            else if (field == 4 && wire == ProtoReader.WireLength && r.TryReadMessage(out var effect))
            {
                DecodeEffect(effect, parts, causeSource, causeId);
            }
            else if (!r.Skip(wire))
            {
                return;
            }
        }

        long pkGroup = -1;
        if (_kindFromCause)
        {
            _kind = KindOfCause(causeSource);
            if (causeSource == BattleCause) pkGroup = _battleGroup;
        }

        // 걷기가 끝난 뒤 온 효과의 원인은 뒤따르는 연장 이동의 원인 후보다.
        if (_walk is { Ended: true } walk && cause.Length > 0 && (actor == 0 || actor == walk.Pid)) walk.Cause = cause;

        if (parts.Count == 0 && _causeSkillLine is null) return;

        long who = actor != 0 ? actor
            : _msgTargets.Count == 0 || _msgTargets.Contains(_turnOwner) ? _turnOwner
            : _msgTargets.Count == 1 ? _msgTargets.First()
            : 0;
        // 원인 없는 메시지는 앞 줄의 결과가 아니다. 사람별 한 줄로 합친 뒤로는 들여쓰면 앞 줄 때문에 생긴 일처럼 읽힌다.
        bool alreadySaid = causeSource != 0 && causeSource == _saidSource
                           && (causeSource == BattleCause || (causeId == _saidId && who == _saidActor))
                           && DateTime.UtcNow - _saidAt < SaidWindow
                           || causeSource == EventCause && _triggered == (who, causeId);

        string? promoted = null;
        if (_causeSkillLine is { } skillLine)
        {
            if (_causeSkillPart is { } skillPart) parts.Remove(skillPart);
            promoted = $"{RoundTag} {skillLine}";
            alreadySaid = false;   // 사건 자체라 문맥 때문에 지우면 안 된다
        }

        if (!alreadySaid && cause.Length == 0 && _saidSource == CardCause && _saidCardName is { } card
            && DateTime.UtcNow - _saidAt < SaidWindow
            && parts.TrueForAll(p => p.Kind == PartKind.Hand || Palette.Strip(p.Full).Contains(card)))
            alreadySaid = true;

        // 손패 조각은 송금 판정에 세지 않는다. 골드와 손패가 한 메시지로 오면(상점 구매 등) 송금 한 줄로 합치지 못하게 된다.
        int hands = parts.Count(p => p.Kind == PartKind.Hand);
        if (!alreadySaid && parts.Count - hands == 1 && _goldSeen is { } gold)
        {
            var handParts = parts.FindAll(p => p.Kind == PartKind.Hand);
            if (TryMergeGold(gold, causeSource, causeId, handParts)) return;
            FlushGold();
            _goldHold = new GoldHold
            {
                Actor = who, Pid = gold.Pid, Change = gold.Change,
                Ori = gold.Ori, Curr = gold.Curr,
                CauseSource = causeSource, CauseId = causeId, CauseText = cause,
                Lines = FormatBlock(cause, who, parts, headerless: false, promoted),
                Hands = handParts,
                At = DateTime.UtcNow, Kind = _kind, Group = _group,
            };
            return;
        }

        // PK 화면은 타격 때 체력만 보여 준다. 골드·버프·처치·레벨은 PK 연출 뒤 1040 처리기가 보여 주므로 PK 그룹에 묶지 않는다.
        if (pkGroup >= 0 && parts.Exists(p => p.Kind == PartKind.Hp))
        {
            if (!alreadySaid)
            {
                EmitIn(promoted ?? Header(cause, who), pkGroup);
                Said(causeSource, causeId, who);
            }
            foreach (string line in SubLines(parts.FindAll(p => p.Kind == PartKind.Hp))) EmitIn(line, pkGroup);
            foreach (string line in SubLines(parts.FindAll(p => p.Kind != PartKind.Hp))) EmitIn(line, _group);
            return;
        }

        List<string> lines = FormatBlock(cause, who, parts, alreadySaid, promoted);
        for (int i = 0; i < lines.Count; i++)
        {
            EmitIn(lines[i], _group);
            if (i == 0 && !alreadySaid) Said(causeSource, causeId, who);
        }
    }

    private string Header(string cause, long who)
    {
        string subject = who != 0 ? $" {_roster.Name(who)}" : "";
        return cause.Length > 0 ? $"{RoundTag}{subject} ({cause})" : $"{RoundTag}{subject}";
    }

    // 머리줄 아래가 한 사람 몫이면 한 줄로 합치고, 여러 사람이면 머리줄 + 사람마다 한 줄로 쓴다.
    private List<string> FormatBlock(string cause, long who, List<Part> parts, bool headerless, string? promoted)
    {
        var groups = GroupParts(parts);
        var lines = new List<string>();
        if (promoted is null && !headerless && groups.Count == 1 && groups[0].Pid != 0)
        {
            lines.Add($"{RoundTag} {Single(cause, who, groups[0].Pid, groups[0].Parts)}");
            return lines;
        }
        if (promoted is not null) lines.Add(promoted);
        else if (!headerless) lines.Add(Header(cause, who));
        foreach (var g in groups) lines.Add(Sub + Body(g.Pid, g.Parts));
        return lines;
    }

    private List<string> SubLines(List<Part> parts)
    {
        var lines = new List<string>();
        foreach (var g in GroupParts(parts)) lines.Add(Sub + Body(g.Pid, g.Parts));
        return lines;
    }

    private static List<(long Pid, List<Part> Parts)> GroupParts(List<Part> parts)
    {
        var groups = new List<(long Pid, List<Part> Parts)>();
        foreach (Part p in parts)
        {
            int at = p.Pid == 0 ? -1 : groups.FindIndex(g => g.Pid == p.Pid);
            if (at < 0) groups.Add((p.Pid, new List<Part> { p }));
            else groups[at].Parts.Add(p);
        }
        return groups;
    }

    private string Body(long pid, List<Part> parts) =>
        pid == 0 ? string.Join(" · ", parts.Select(p => p.Full))
                 : $"{_roster.Name(pid)} {Join(MergeStatBuff(parts))}";

    private static string Join(List<Part> parts) => string.Join(" · ", parts.Select(p => p.Full));

    // 값이 그대로인 버프 갱신은 같은 사람의 능력치 변화 원인이다: ATK 4 ("마지막 카운트다운").
    private static List<Part> MergeStatBuff(List<Part> parts)
    {
        int bare = -1, bareCount = 0, stat = -1;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Kind == PartKind.BuffBare) { bare = i; bareCount++; }
            else if (parts[i].Kind == PartKind.Stat) stat = i;
        }
        if (stat < 0 || bareCount != 1) return parts;
        string name = WithoutBuffWord(parts[bare].Text);
        if (Palette.Words(name).Trim().Length == 0) return parts;

        var merged = new List<Part>(parts);
        merged[stat] = new Part(parts[stat].Pid, $"{parts[stat].Text} ({name})", PartKind.Stat);
        merged.RemoveAt(bare);
        return merged;
    }

    private string Single(string cause, long who, long pid, List<Part> parts)
    {
        parts = MergeStatBuff(parts);
        string name = _roster.Name(pid);
        bool other = who != 0 && who != pid;

        // 원인이 "버프"뿐이거나 스킬 발동이 다른 결과와 함께 오면, 그 이름을 원인 자리로 올린다.
        Part? lifted = null;
        var skills = parts.FindAll(p => p.Kind == PartKind.Skill);
        var gains = parts.FindAll(p => p.Kind == PartKind.Buff && p.Text.StartsWith("+", StringComparison.Ordinal));
        if (parts.Count > 1 && skills.Count == 1) lifted = skills[0];
        else if (parts.Count > 1 && cause == BuffCauseLabel && gains.Count == 1) lifted = gains[0];
        if (lifted is not null)
        {
            string rest = Join(parts.FindAll(p => !ReferenceEquals(p, lifted)));
            return other ? $"{_roster.Name(who)} {lifted.Full} → {name} {rest}" : $"{name} {lifted.Full} → {rest}";
        }

        string body = Join(parts);
        // 원인 버프와 같은 버프가 결과에 나오면 원인을 다시 적지 않는다.
        string plainCause = Palette.Strip(cause);
        if (plainCause.StartsWith(BuffCauseLabel + " \"", StringComparison.Ordinal)
            && Palette.Strip(body).Contains(plainCause.Substring(BuffCauseLabel.Length + 1)))
            cause = "";
        if (cause.Length == 0) return other ? $"{_roster.Name(who)} → {name} {body}" : $"{name} {body}";
        if (other) return $"{_roster.Name(who)} {cause} → {name} {body}";

        // 피해 종류 꼬리표는 원인과 한 괄호로 묶는다: HP 8/10 -1 (버프, 이벤트)
        Part last = parts[^1];
        if (last.Tag is { } tag)
        {
            string head = parts.Count > 1 ? Join(parts.GetRange(0, parts.Count - 1)) + " · " : "";
            return $"{name} {head}{last.Text}{last.Tail} ({cause}, {tag})";
        }
        // 손패처럼 괄호로 끝나는 결과 뒤에 괄호를 또 달지 않는다.
        if (Palette.Strip(body).EndsWith(")", StringComparison.Ordinal)) return $"{name} {cause} → {body}";
        return $"{name} {body} ({cause})";
    }

    private void EmitIn(string line, long group)
    {
        FlushGold();
        EmitLine(line, _kind, group, _units);
    }

    // 네 조건 중 하나라도 빼면 무관한 두 사람의 수입/지출로 없는 송금을 만들어낸다.
    private bool TryMergeGold((long Pid, long Change, long Ori, long Curr) g,
                              long causeSource, long causeId, List<Part> extra)
    {
        if (_goldHold is not { } held) return false;
        if (held.CauseSource != causeSource || held.CauseId != causeId) return false;
        if (held.Pid == g.Pid || g.Change == 0 || held.Change != -g.Change) return false;
        if (DateTime.UtcNow - held.At > GoldPairWindow) return false;

        _goldHold = null;

        bool heldPays = held.Change < 0;
        long fromPid = heldPays ? held.Pid : g.Pid;
        long toPid = heldPays ? g.Pid : held.Pid;
        string fromBal = heldPays ? $"{held.Ori}→{held.Curr}" : $"{g.Ori}→{g.Curr}";
        string toBal = heldPays ? $"{g.Ori}→{g.Curr}" : $"{held.Ori}→{held.Curr}";

        var sb = new StringBuilder($"{RoundTag} {_roster.Name(fromPid)} → {_roster.Name(toPid)} ");
        sb.Append($"{Palette.Icon("coin", "골드 ")}{Palette.Gold($"{Math.Abs(g.Change)}")}");
        // 사용자 요청(2026-12-11): 두 사람 사이 골드 이동은 "송금"으로 적는다. 상점 구매가 아닌 원인만 덧붙인다.
        sb.Append(held.CauseSource == ShopBuyCause || held.CauseText.Length == 0
            ? " (송금)" : $" (송금, {held.CauseText})");
        sb.Append($" [{fromBal}, {toBal}]");
        Emit(sb.ToString());
        foreach (string line in SubLines(held.Hands.Concat(extra).ToList())) Emit(line);
        Said(causeSource, causeId, fromPid);
        return true;
    }

    private void FlushGold()
    {
        if (_goldHold is not { } held) return;
        _goldHold = null;
        for (int i = 0; i < held.Lines.Count; i++)
        {
            EmitLine(held.Lines[i], held.Kind, held.Group);
            if (i == 0) Said(held.CauseSource, held.CauseId, held.Actor);
        }
    }


    private void ResetEffects()
    {
        _goldHold = null;   // 지난 판 줄이다. 파일을 비운 뒤에 나오면 안 된다
        _goldSeen = null;
        _goldSeenMany = false;
        _skillFired.Clear();
        _causeSkillLine = null;
        _causeSkillPart = null;
        _causeNamesRelic = false;
        _msgTargets.Clear();
    }
}
