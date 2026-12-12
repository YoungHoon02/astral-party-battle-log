using System;
using System.Collections.Generic;
using System.Linq;
using AstralPartyBattleLog.Proto;

namespace AstralPartyBattleLog.Log;

// 빠른 대화와 핑 (docs/ARCHITECTURE.md "빠른 대화와 핑").
internal sealed partial class BattleLogger
{
    // GameLogic.MessageType — 맵 마커 문자열 "종류, 인자, ..."의 첫 값
    private const long LandMarkMsg = 3, RelicMsg = 4, PveEventMsg = 6, PveTaskMsg = 7,
                       CardMsg = 8, SkillMsg = 9, PlayerMarkMsg = 10;

    // 카드·칩 공유가 함께 쓰는 마커(BattleCardMessage.MarkId), 스킬·미션 공유가 쓰는 문구 id
    private const long ItemShareMark = 40018;
    private const long SkillReadyChat = 40010, SkillCooldownChat = 40011, PveTaskChat = 40015;
    private const long OtherSkillReadyChat = 40021, OtherSkillCooldownChat = 40022;

    // 플레이어 마커는 게임 대사 대신 "누가 누구에게 무엇을"로 적는다. 표에 없는 마커는 게임 대사를 쓴다.
    private static readonly Dictionary<long, string> PlayerMarks = new()
    {
        [40008] = "치유 예정",
        [40009] = "코인 전송 예정",
        [40007] = "카드 수 지목",
        [40012] = "경계",
        [40013] = "집중 공격",
        [40014] = "담당",
        [40005] = "치료 요청",
        [40006] = "코인 요청",
        [40017] = "카드 요청",
    };

    private void DecodeShortChat(byte[] body)
    {
        (long pid, long chatId, _) = ReadChat(body);
        if (pid == 0 || chatId == 0) return;
        Emit($"{RoundTag} {_roster.Name(pid)} 빠른 대화: \"{_names.Lookup("chat", chatId) ?? $"#{chatId}"}\"");
    }

    private void DecodeMapMarker(byte[] body)
    {
        (long pid, _, string? msg) = ReadChat(body);
        if (pid == 0 || string.IsNullOrEmpty(msg)) return;

        string[] parts = msg.Split(',');
        long Arg(int i) => i < parts.Length && long.TryParse(parts[i].Trim(), out long v) ? v : 0;

        string who = _roster.Name(pid);
        string? line = Arg(0) switch
        {
            LandMarkMsg => ChatText("chatmark", Arg(1)) is { } t ? $"{who} 마커: {t} ({LandText(Arg(2))})" : null,
            PlayerMarkMsg => PlayerMarkLine(who, pid, Arg(1), Arg(2)),
            CardMsg => Shared(who, ChatText("chatmark", ItemShareMark, CardLabel(Arg(1)))),
            RelicMsg => Shared(who, ChatText("chatmark", ItemShareMark,
                RelicText(Arg(1)) is { Length: > 0 } relic ? relic : $"칩 #{Arg(1)}")),
            // 2026-11-12부터 "9, 대상 id, 쿨타임"이고 대상 id는 계정 uid다. 그 전 형식 "9, 쿨타임"도 받는다.
            SkillMsg => parts.Length >= 3 ? SkillShare(who, pid, Arg(1), Arg(2)) : SkillShare(who, pid, pid, Arg(1)),
            PveEventMsg => Shared(who, ChatText("chatmark", Arg(1), Arg(2).ToString(),
                parts.Length > 3 ? EventCardsText(parts[3]) : "?")),
            PveTaskMsg => Shared(who, ChatText("chat", PveTaskChat,
                _names.Lookup("mission", Arg(1)) is { } title ? $"\"{title}\"" : $"#{Arg(1)}")),
            _ => null,
        };

        if (line is null)
        {
            Diag($"[chat] unhandled marker from {Who(pid)}: '{MaskIds(parts)}'");
            return;
        }
        Emit($"{RoundTag} {line}");
    }

    private string? PlayerMarkLine(string who, long pid, long target, long markId)
    {
        string whom = _roster.Name(target);
        if (PlayerMarks.TryGetValue(markId, out string? action))
            return target == pid ? $"{who} {action}" : $"{who} -> {whom} {action}";
        return ChatText("chatmark", markId, whom) is { } t ? $"{who} 마커: {t}" : null;
    }

    // 처리하지 못한 마커는 인자 모양을 봐야 하지만, 플레이어 마커의 대상 인자가 계정 uid다.
    // 마커 인자로 오는 설정 id(마커 문구·칸·카드·칩·이벤트)는 모두 100만 미만이라, 명단에 없는 큰 수는 uid로 보고 가린다.
    private string MaskIds(string[] parts) => string.Join(",", parts.Select(p =>
        !long.TryParse(p.Trim(), out long v) ? p
        : _roster.IsCharacter(v) ? Who(v)
        : Math.Abs(v) >= 1_000_000 ? "#"
        : p));

    private string? SkillShare(string who, long pid, long target, long cooldown)
    {
        string turns = cooldown.ToString();
        if (target == pid)
            return Shared(who, cooldown == 0 ? ChatText("chat", SkillReadyChat) : ChatText("chat", SkillCooldownChat, turns));
        string whom = _roster.Name(target);
        return Shared(who, cooldown == 0
            ? ChatText("chat", OtherSkillReadyChat, whom)
            : ChatText("chat", OtherSkillCooldownChat, whom, turns));
    }

    // 이벤트 카드 목록은 "a|b" 꼴이고 끝에 빈 칸이 붙어 오기도 한다. 게임처럼 빈 칸은 버린다.
    private string EventCardsText(string list)
    {
        var cards = list.Split('|')
            .Select(e => e.Trim())
            .Where(e => e.Length > 0)
            .Select(e => long.TryParse(e, out long id) && _names.Lookup("eventcard", id) is { } name ? $"\"{name}\"" : $"#{e}")
            .ToList();
        return cards.Count > 0 ? string.Join(" & ", cards) : "?";
    }

    private static string? Shared(string who, string? text) => text is null ? null : $"{who} 공유: {text}";

    // string.Format을 쓰지 않는다 — 번역문에 짝 없는 중괄호가 하나만 있어도 예외가 난다.
    private string? ChatText(string kind, long id, params string[] args)
    {
        if (_names.Lookup(kind, id) is not { } text) return null;
        for (int i = 0; i < args.Length; i++) text = text.Replace($"{{{i}}}", args[i]);
        return text;
    }

    // RoomShortChatS2C {1:PlayerId, 2:Index} / ChatMapMarkersS2C {1:PlayerId, 2:Msg}
    private static (long Pid, long Number, string? Text) ReadChat(byte[] body)
    {
        long pid = 0, number = 0;
        string? text = null;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (wire == ProtoReader.WireLength)
            {
                if (field == 2) { if (!r.TryReadString(out string s)) break; text = s; }
                else if (!r.Skip(wire)) break;
                continue;
            }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == 2) number = v;
        }
        return (pid, number, text);
    }
}
