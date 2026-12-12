using System.Collections.Generic;
using System.Linq;
using System.Text;
using AstralPartyBattleLog.Proto;

namespace AstralPartyBattleLog.Log;

// 라운드·차례·주사위·이동·추가 이동 (docs/ARCHITECTURE.md "추가 이동").
internal sealed partial class BattleLogger
{
    private void DecodeRoundStart(byte[] body)
    {
        var r = new ProtoReader(body, 0, body.Length);
        long round = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) round = v;
        }
        _round = (int)round;
        // 필드 5(PlayerId)는 내 id로 쓰지 않는다. 2026-12-11 연습 판에서 내 id가 아니었고, 남의 손패는 실제 카드 id로 오므로
        // 잘못 잡으면 남의 카드 이름이 찍힌다.
        _turnOwner = 0;
        _saidSkillUse = 0;
        _cardSubmits.Clear();
        _triggered = default;
        NewPage();
    }

    private void DecodeActionStart(byte[] body)
    {
        var r = new ProtoReader(body, 0, body.Length);
        long pid = 0, die = 0, hospital = 0, stop = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: die = v; break;
                case 3: hospital = v; break;
                case 4: stop = v; break;
            }
        }
        _turnOwner = pid;
        _walk = null;
        Said(-1, 0, 0);
        _saidSkillUse = 0;
        _cardSubmits.Clear();
        _triggered = default;
        var note = new StringBuilder();
        if (die != 0) note.Append(" [기절]");
        if (hospital != 0) note.Append(" [회복]");
        if (stop != 0) note.Append(" [턴중단]");
        // 회복 중인 차례는 게임이 차례 배너 대신 생각 중 팁을 띄운다. 화면 신호 짝짓기에서 뺀다.
        _detail = hospital != 0 ? 1 : 0;
        Emit($"{RoundTag} ▶ {_roster.Name(pid)}{note}");
    }

    private void DecodeThrowDice(byte[] body)
    {
        long movePoint = 0, pid = 0;
        var vals = new List<long>();
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 1 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var packed)) break;
                while (packed.HasMore && packed.TryReadFixed32(out long v)) vals.Add(v);
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long n)) break;
            switch (field)
            {
                case 1: vals.Add(n); break;
                case 2: movePoint = n; break;
                case 3: pid = n; break;
            }
        }

        var sb = new StringBuilder($"{RoundTag} {_roster.Name(pid)} ");
        sb.Append(vals.Count > 0 ? $"{Palette.Icon("move", "주사위 ")}{string.Join("+", vals)}" : "주사위");

        long sum = 0;
        foreach (long v in vals) sum += v;
        long steps = movePoint != 0 ? movePoint : sum;
        _units = (int)steps;
        // 화면 오브젝트 이름에 눈이 실리는 것은 캐릭터 주사위에서만 확인했다. 여러 개면 눈마다 따로 실린다.
        if (vals.Count is >= 1 and <= 4 && vals.All(v => v is > 0 and < 100) && _roster.IsCharacter(pid))
        {
            int code = 0;
            for (int i = vals.Count - 1; i >= 0; i--) code = code * 100 + (int)vals[i];
            _detail = code;
        }
        // 칸 수는 주사위 눈의 합과 다를 때만 적는다.
        if (steps != 0 && steps != sum) sb.Append($" → {steps}칸");
        Emit(sb.ToString());
        _walk = new Walk { Pid = pid, Said = steps };
    }

    private void DecodeMoveAgain(byte[] body)
    {
        long pid = 0, movePoint = 0;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == 2) movePoint = v;
        }
        _units = (int)movePoint;
        if (movePoint != 0) Emit($"{RoundTag} {_roster.Name(pid)} 추가 이동 {movePoint}칸");
        if (_walk is { } w && w.Pid == pid) w.Said += movePoint;
        else _walk = new Walk { Pid = pid, Said = movePoint };
    }

    // 주사위·재이동이 알린 칸 수와 실제로 걸은 칸 수(MoveS2C 칸 목록의 합). 걷기가 끝난 뒤 스킬·칩 효과로 경로가
    // 덧붙으면 게임은 MoveS2C만 더 보낸다(CharacterMove가 남은 칸 0에서 새 목록 길이로 다시 걷는다).
    private sealed class Walk
    {
        public long Pid, Said, Walked;
        public bool Ended;
        public string Cause = "";
    }

    private Walk? _walk;

    // MoveS2C {1: PlayerId, 2: NodeIds(packed sfixed32, 출발 칸 제외), 3: End}
    private void DecodeMove(byte[] body)
    {
        long pid = 0, end = 0, nodes = 0;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 2 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var packed)) return;
                while (packed.HasMore && packed.TryReadFixed32(out _)) nodes++;
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) return; continue; }
            if (!r.TryReadNumber(wire, out long v)) return;
            if (field == 1) pid = v;
            else if (field == 2) nodes++;
            else if (field == 3) end = v;
        }
        if (_walk is not { } w || w.Pid != pid || pid == 0) return;

        w.Walked += nodes;
        if (end == 0) return;
        w.Ended = true;
        // 알린 칸 수보다 더 걸었을 때만 적는다. 덜 걸은 경우(바리케이드 등)는 이어 걷기도 있어 끝을 확정할 수 없다.
        if (w.Walked <= w.Said) return;
        long extra = w.Walked - w.Said;
        string why = w.Cause.Length > 0 ? $" ({w.Cause})" : "";
        Emit($"{RoundTag} {_roster.Name(pid)} 추가 이동 {extra}칸 → 총 {w.Walked}칸{why}");
        w.Said = w.Walked;
        w.Cause = "";
    }


    private void ResetTurn()
    {
        _walk = null;
    }
}
