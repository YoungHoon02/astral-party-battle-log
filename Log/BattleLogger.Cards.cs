using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AstralPartyBattleLog.Proto;

namespace AstralPartyBattleLog.Log;

// 이벤트 칸·PK 카드 제출·효과카드·칩 선택 (docs/ARCHITECTURE.md "이벤트 칸 발동").
internal sealed partial class BattleLogger
{
    // 한 PK에 여러 장 낼 수 있으므로(RoundStartS2C.useCardMaxNum) 같은 uid 반복만 막는다.
    private readonly HashSet<(long Pid, long CardUid)> _cardSubmits = new();
    // 이 차례에 발동한 이벤트 칸. 결과가 몇 초 뒤에 와도 발동 줄 아래에 머리줄 없이 붙인다.
    private (long Pid, long EventId) _triggered;
    private string? _saidCardName;
    // 이벤트 이름을 줄 맨 앞에 먼저 적는다. 결과 줄 끝의 (이벤트 "…")는 창 폭을 넘으면 잘려 보이지 않았다.
    // 뒤따르는 1040(원인 이벤트)은 Said로 머리줄 없이 이 줄 아래에 붙는다.
    private void DecodeTriggerEvent(byte[] body)
    {
        long pid = 0, eventId = 0;
        var targets = new List<long>();
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 3 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var packed)) break;
                while (packed.HasMore && packed.TryReadFixed64(out long t))
                    if (t != 0 && !targets.Contains(t)) targets.Add(t);
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == 2) eventId = v;
        }
        if (pid == 0 || eventId <= 0) return;

        string name = _names.Lookup("event", eventId) is { } n ? Palette.Event($"\"{n}\"") : $"#{eventId}";
        targets.Remove(pid);
        string to = targets.Count > 0 ? " → " + string.Join(", ", targets.Select(_roster.Name)) : "";
        Emit($"{RoundTag} {_roster.Name(pid)} 이벤트 {name}{to}");
        Said(EventCause, eventId, pid);
        _triggered = (pid, eventId);
    }

    // 공개 전에는 cardId가 0으로 오므로 0 이하는 버린다.
    private void DecodeBattleUseCard(byte[] body)
    {
        long pid = 0, cardId = 0, noCard = 0;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: cardId = v; break;
                case 3: noCard = v; break;
            }
        }
        // uid는 종류를 알 수 없는 런타임 값이라 진단에만 남긴다.
        if (_traceUnknown) Diag($"battle-card pid={Who(pid)} cardUid={cardId} noCard={noCard}");

        if (noCard != 0)
        {
            if (_logCards) Emit($"{RoundTag} {_roster.Name(pid)} 카드 안 냄");
            else AdvanceOverlay(_kind);
            return;
        }
        // 낸 사실은 뒤따르는 손패 줄(카드 -1 (손패 3))이 알린다. "카드 제출" 줄은 같은 일을 두 줄로 적어 뺐다(사용자 요청).
        if (cardId > 0 && _cardSubmits.Add((pid, cardId))) AdvanceOverlay(_kind);
    }

    private void DecodeUseEffectCard(byte[] body)
    {
        long pid = 0, cardId = 0, skillId = 0, useSkill = 0;
        var targets = new List<long>();
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            // 필드 3은 packed repeated sfixed64다. 숫자 wire로만 읽으면 통째로 건너뛴다.
            if (field == 3 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var packed)) break;
                while (packed.HasMore && packed.TryReadFixed64(out long t)) targets.Add(t);
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: cardId = v; break;
                case 3: targets.Add(v); break;
                case 8: useSkill = v; break;
                case 9: skillId = v; break;
            }
        }

        if (useSkill != 0)
        {
            // 스킬은 카드가 아니다 — LogCards와 무관하게 남긴다.
            var skill = new StringBuilder($"{RoundTag} {_roster.Name(pid)} 스킬 사용");
            if (_names.Lookup("skill", skillId) is { } name) skill.Append($" \"{name}\"");
            AppendTargets(skill, targets);
            _kind = LineKind.Skill;
            Emit(skill.ToString());
            _saidSkillUse = pid;
            _activeSkillId = skillId;
            _activeSkillCaster = pid;
            _activeSkillAt = DateTime.UtcNow;
            Said(SkillCause, skillId, pid);
            return;
        }

        if (cardId <= 0) return;
        // LogCards가 꺼져 있어도 발표한 것으로 둬야 뒤따르는 머리줄이 카드를 드러내지 않는다.
        Said(CardCause, cardId, pid);
        _saidCardName = _logCards ? Palette.Strip(CardLabel(cardId)) : null;
        if (!_logCards) { AdvanceOverlay(_kind); return; }
        string label = _names.Lookup("cardtype", cardId) == "Build" ? "건물카드" : "효과카드";
        var sb = new StringBuilder($"{RoundTag} {_roster.Name(pid)} {label} {CardLabel(cardId)}");
        AppendTargets(sb, targets);
        Emit(sb.ToString());
    }

    private void DecodeSelectRelic(byte[] body)
    {
        long pid = 0, relicId = 0, reroll = 0;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: relicId = v; break;
                case 3: reroll = v; break;
            }
        }
        if (reroll != 0 || relicId == 0) return;

        string text = RelicText(relicId);
        Emit($"{RoundTag} {_roster.Name(pid)} 칩 획득 "
             + (text.Length > 0 ? text : $"#{relicId}"));
        Said(RelicCause, relicId, pid);
    }

    private void AppendTargets(StringBuilder sb, List<long> targets)
    {
        if (targets.Count == 0) return;
        sb.Append(" → ");
        for (int i = 0; i < targets.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(_roster.Name(targets[i]));
        }
    }


    private void ResetCards()
    {
        _cardSubmits.Clear();
        _triggered = default;
        _saidCardName = null;
    }
}
