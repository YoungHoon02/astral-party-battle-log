using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using AstralPartyBattleLog.Proto;

namespace AstralPartyBattleLog.Log;

// 버프 추적과 표기 (docs/ARCHITECTURE.md "버프 스택과 남은 턴", "버프 아이콘").
internal sealed partial class BattleLogger
{
    private readonly Dictionary<long, (long Pid, BuffInfo Info)> _buffs = new();
    private readonly Dictionary<long, DateTime> _downAt = new();
    private readonly Dictionary<long, (int Index, int Count)> _downFold = new();
    private static readonly TimeSpan DownWindow = TimeSpan.FromSeconds(3);
    private void DecodeBuff(ProtoReader r, long fallbackTarget, long causeSource, long causeId,
                            List<Part> parts)
    {
        long pid = fallbackTarget, op = 0;
        BuffInfo? single = null;
        var list = new List<BuffInfo>();
        bool haveList = false;

        while (r.NextField(out int field, out int wire))
        {
            if (field == 2 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var buff)) break;
                single = ReadBuff(buff);
            }
            else if (field == 4 && wire == ProtoReader.WireLength)
            {
                // map 항목 {1:key, 2:value}라 한 겹 벗겨야 한다. 바로 읽으면 BuffId가 0이 된다.
                if (!r.TryReadMessage(out var entry)) break;
                haveList = true;
                long key = 0;
                while (entry.NextField(out int ef, out int ew))
                {
                    if (ef == 2 && ew == ProtoReader.WireLength)
                    {
                        if (!entry.TryReadMessage(out var buff)) break;
                        var info = ReadBuff(buff);
                        list.Add(info.Uid != 0 ? info : info.WithUid(key));
                    }
                    else if (IsNumber(ew))
                    {
                        if (!entry.TryReadNumber(ew, out key)) break;
                    }
                    else if (!entry.Skip(ew)) break;
                }
            }
            else if (IsNumber(wire))
            {
                if (!r.TryReadNumber(wire, out long v)) break;
                if (field == 1) pid = v;
                else if (field == 3) op = v;
            }
            else if (!r.Skip(wire)) break;
        }

        // 줄은 버리되 기억은 한다. 안 그러면 다음 전체 목록 갱신에서 `버프 부여`로 다시 나온다.
        if (causeSource == RelicCause && _causeNamesRelic)
        {
            Remember(pid, single);
            foreach (var b0 in list) Remember(pid, b0);
            return;
        }

        // Oper { 0:Noop, 1:Insert, 2:Delete, 3:Update } — Noop은 필드 4로 온 전체 목록이다.
        if (op == 0 && haveList) { RefreshBuffs(pid, list, causeSource, causeId, parts); return; }

        if (single is not { } b) return;

        // Delete는 uid만 온다.
        if (op == 2)
        {
            if (b.Id == 0 && _buffs.TryGetValue(b.Uid, out var known)) b = known.Info;
            _buffs.Remove(b.Uid);
            AddLose(parts, pid, b, causeSource, causeId);
            return;
        }

        BuffInfo? prev = b.Uid != 0 && _buffs.TryGetValue(b.Uid, out var old) ? old.Info : null;
        // 갱신이 종류 없이 오면 앞서 받은 것으로 채운다. 안 그러면 이름 없는 "버프"로 나온다.
        if (b.Id == 0 && prev is { } p0) b = b.WithOrigin(p0);
        bool isNew = prev is null;
        Remember(pid, b);
        // op 0이 목록 없이 오기도 한다. 그땐 처음 보는 것이면 획득으로 친다.
        Add(parts, BuffPart(pid, b, op == 3 ? BuffEvent.Update
                                  : op == 1 || isNew ? BuffEvent.Gain
                                  : BuffEvent.Update, prev, causeSource, causeId));
    }

    private enum BuffEvent { Gain, Update, Lose }

    private void AddLose(List<Part> parts, long pid, BuffInfo b, long causeSource, long causeId)
    {
        if (BuffPart(pid, b, BuffEvent.Lose, null, causeSource, causeId) is not { } part) return;
        bool down = _downAt.TryGetValue(pid, out var at) && DateTime.UtcNow - at < DownWindow;
        if (!down || b.SourceKind == RelicOrigin)
        {
            parts.Add(part);
            return;
        }

        if (!_downFold.TryGetValue(pid, out var fold))
        {
            parts.Add(part);
            _downFold[pid] = (parts.Count - 1, 1);
            return;
        }
        _downFold[pid] = (fold.Index, fold.Count + 1);
        parts[fold.Index] = new Part(pid, $"-{BuffWord} {fold.Count + 1}개 (쓰러짐)", PartKind.Buff);
    }

    private void Remember(long pid, BuffInfo? info)
    {
        if (info is { } b && b.Uid != 0 && b.Id != 0) _buffs[b.Uid] = (pid, b);
    }

    private const string BuffWord = "버프";

    private Part? BuffPart(long pid, BuffInfo b, BuffEvent kind, BuffInfo? prev, long causeSource, long causeId)
    {
        if (b.SourceKind == RelicOrigin)
        {
            string chip = _names.Lookup("relic", b.SourceId) is { } relic
                ? " " + Palette.Relic($"\"{relic}\"", _names.Lookup("relicgrade", b.SourceId))
                : "";
            // 칩 버프의 갱신은 쌓인 수가 바뀔 때만 적는다. 그 밖의 갱신은 화면에 바뀌는 것이 없다.
            if (kind == BuffEvent.Update)
                return prev is { } before && before.Progress != b.Progress
                    ? new Part(pid, $"칩{chip} 스택 {before.Progress}→{b.Progress}", PartKind.Buff)
                    : null;
            if (kind == BuffEvent.Gain && AlreadySaidRelic(b.SourceId, pid)) return null;
            return new Part(pid, (kind == BuffEvent.Gain ? "칩 획득" : "칩 잃음") + chip);
        }

        // 서버가 패시브 발동을 따로 알리지 않으므로 새로 걸린 스킬 출처 버프가 유일한 신호다.
        // 이름은 시전자가 아니라 버프 대상이라 주어 자리에 두지 않는다.
        if (b.SourceKind == SkillOrigin && kind == BuffEvent.Gain
            && _names.Lookup("skill", b.SourceId) is { } skill)
        {
            if (AlreadySaidSkill(b.SourceId)) return null;
            if (!_skillFired.Add((b.SourceId, pid))) return null;

            string counters = Counters(null, b);
            var part = new Part(pid, $"스킬 \"{skill}\"{counters}", PartKind.Skill);
            if (causeSource == SkillCause && causeId == b.SourceId && _causeSkillLine is null)
            {
                _causeSkillLine = $"스킬 발동 \"{skill}\" → {_roster.Name(pid)}{counters}";
                _causeSkillPart = part;
            }
            return part;
        }

        string label = BuffLabel(b);
        if (kind == BuffEvent.Gain) return new Part(pid, $"+{label}{Counters(null, b)}", PartKind.Buff);
        if (kind == BuffEvent.Lose) return new Part(pid, $"-{label}", PartKind.Buff);
        string changed = Counters(prev, b);
        return new Part(pid, $"{label}{changed}", changed.Length > 0 ? PartKind.Buff : PartKind.BuffBare);
    }

    // 창에서는 게임 버프 아이콘 하나가 `버프 "이름"`을 대신한다. 파일에는 글자가 그대로 남는다.
    private string BuffLabel(BuffInfo b)
    {
        string text = BuffWord + DescribeBuff(b);
        return _names.Lookup("bufficon", b.Id) is { } icon ? Palette.TextureIcon(icon, text) : text;
    }

    // `버프 "이름"`에서 앞 단어를 뗀다. 아이콘 자리표면 그림은 두고 글자에서만 뗀다.
    private static string WithoutBuffWord(string label)
    {
        Match m = Palette.NextIcon(label, 0);
        if (m.Success && m.Index == 0)
            return Palette.Icon(m.Groups[1].Value, m.Groups[2].Value.Substring(BuffWord.Length).Trim())
                   + label.Substring(m.Length);
        return label.Substring(BuffWord.Length).Trim();
    }

    // 게임 버프 아이콘의 두 숫자다(UIButton_Buff): 쌓인 수 Progress와 남은 턴 KeepRound. 0이면 게임도 숨긴다.
    // 직전 값을 알면 바뀐 것을 화살표로 적는다.
    private static string Counters(BuffInfo? prev, BuffInfo b)
    {
        var sb = new StringBuilder();
        if (prev is { } p && p.Progress != b.Progress) sb.Append($" 스택 {p.Progress}→{b.Progress}");
        else if (b.Progress > 0) sb.Append($" 스택 {b.Progress}");
        if (prev is { } q && q.KeepRound != b.KeepRound && (q.KeepRound > 0 || b.KeepRound > 0))
            sb.Append($" {q.KeepRound}→{b.KeepRound}턴");
        else if (b.KeepRound > 0) sb.Append($" {b.KeepRound}턴");
        return sb.ToString();
    }

    // buff_source.source 값. CauseOrigin.source와 다른 열거형이다 (relic이 여기선 6, 저기선 17).
    private const long SkillOrigin = 1;
    private const long CardOrigin = 2;
    private const long EventOrigin = 3;
    private const long RelicOrigin = 6;

    private void RefreshBuffs(long pid, List<BuffInfo> now, long causeSource, long causeId,
                              List<Part> parts)
    {
        var present = new HashSet<long>();
        foreach (var b in now) if (b.Uid != 0) present.Add(b.Uid);

        var gone = new List<BuffInfo>();
        foreach (var known in _buffs)
            if (known.Value.Pid == pid && !present.Contains(known.Key)) gone.Add(known.Value.Info);
        foreach (var b in gone)
        {
            _buffs.Remove(b.Uid);
            AddLose(parts, pid, b, causeSource, causeId);
        }

        foreach (var b in now)
        {
            if (b.Uid == 0 || b.Id == 0) continue;
            bool known = _buffs.TryGetValue(b.Uid, out var old);
            _buffs[b.Uid] = (pid, b);
            if (!known)
            {
                Add(parts, BuffPart(pid, b, BuffEvent.Gain, null, causeSource, causeId));
                continue;
            }
            // 전체 목록에서는 남은 턴만 준 것까지 적으면 라운드마다 모든 버프가 줄을 차지한다. 쌓인 수가 바뀐 것만 적는다.
            if (old.Info.Progress != b.Progress)
                Add(parts, BuffPart(pid, b, BuffEvent.Update, old.Info, causeSource, causeId));
        }
    }

    private readonly struct BuffInfo
    {
        public readonly long Uid, Id, KeepRound, SourceKind, SourceId, Progress;

        public BuffInfo(long uid, long id, long keepRound, long srcKind, long srcId, long progress)
        {
            Uid = uid; Id = id; KeepRound = keepRound; SourceKind = srcKind; SourceId = srcId; Progress = progress;
        }

        public BuffInfo WithUid(long uid) => new(uid, Id, KeepRound, SourceKind, SourceId, Progress);

        public BuffInfo WithOrigin(BuffInfo known) =>
            new(Uid, known.Id, KeepRound, SourceKind != 0 ? SourceKind : known.SourceKind,
                SourceId != 0 ? SourceId : known.SourceId, Progress);
    }

    private static BuffInfo ReadBuff(ProtoReader buff)
    {
        long uid = 0, id = 0, keep = 0, srcKind = 0, srcId = 0, progress = 0;
        while (buff.NextField(out int bf, out int bw))
        {
            if (bf == 50 && bw == ProtoReader.WireLength)
            {
                if (!buff.TryReadMessage(out var src)) break;
                while (src.NextField(out int sf, out int sw))
                {
                    if (!IsNumber(sw)) { if (!src.Skip(sw)) break; continue; }
                    if (!src.TryReadNumber(sw, out long sv)) break;
                    if (sf == 1) srcKind = sv;
                    else if (sf == 2) srcId = sv;
                }
                continue;
            }
            if (!IsNumber(bw)) { if (!buff.Skip(bw)) break; continue; }
            if (!buff.TryReadNumber(bw, out long bv)) break;
            switch (bf)
            {
                case 1: uid = bv; break;
                case 2: id = bv; break;
                case 5: keep = bv; break;
                case 11: progress = bv; break;
            }
        }
        return new BuffInfo(uid, id, keep, srcKind, srcId, progress);
    }

    private string DescribeBuff(BuffInfo b)
    {
        if (_names.Lookup("buff", b.Id) is { } name) return $" \"{name}\"";

        (_, string? table) = BuffOrigin.Describe(b.SourceKind);
        if (table is not null && _names.Lookup(table, b.SourceId) is { } from) return $" [{from}]";

        // 이름표에 없는 버프 id는 `출처id * 100 + 일련번호` 꼴이다.
        long guess = b.Id / 100;
        foreach (string t in BuffSourceTables)
            if (_names.Lookup(t, guess) is { } origin) return $" [{origin}]";
        return "";
    }

    private static readonly string[] BuffSourceTables = { "skill", "card", "relic", "event" };


    private void ResetBuffs()
    {
        _buffs.Clear();
        _downAt.Clear();
        _downFold.Clear();
    }
}
