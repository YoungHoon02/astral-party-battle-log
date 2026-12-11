using System.Collections.Generic;
using System.Linq;
using AstralPartyBattleLog.Proto;

namespace AstralPartyBattleLog.Log;

/// <summary>참가자별 손패 장수와 내 손패. 경계는 <c>CONTRIBUTING.md</c> "카드에 그은 선".</summary>
internal sealed class Hands
{
    public readonly struct Change
    {
        public readonly long Pid;
        public readonly int? Before;
        public readonly int Count;
        public readonly List<long>? Gained, Lost;

        public Change(long pid, int? before, int count, List<long>? gained = null, List<long>? lost = null)
        {
            Pid = pid; Before = before; Count = count; Gained = gained; Lost = lost;
        }
    }

    // 남의 손패는 장수만 센다. 카드 id는 mine 목록에만 담고, 그 목록은 내 id일 때만 만든다.
    private readonly Dictionary<long, int> _counts = new();

    // 1040의 손패 목록은 내 것도 대부분 -1로 가려 오고 실제 목록은 1109로 따로 온다(2026-12-11 실측).
    // _known은 가장 최근에 받은 실제 목록, _said는 마지막으로 적은 내 손패 줄 시점의 목록이다. 둘의 차이가 이번 변화다.
    private List<(long Uid, long CardId)>? _known, _said;

    // 접속 응답(ConnectS2C)에서 받는다. 판 상태가 아니라 계정이라 Clear에서 지우지 않는다.
    // 남의 손패도 실제 카드 id로 오므로(2026-12-11 확인) 이 값이 손패를 가르는 유일한 기준이다.
    private long _me;

    public void Clear()
    {
        _counts.Clear();
        _known = _said = null;
    }

    public void SetMe(long id)
    {
        if (id == 0 || id == _me) return;
        _me = id;
        _known = _said = null;
    }

    public bool IsMe(long pid) => pid != 0 && pid == _me;

    // 게임도 명단을 받을 때마다 Hero.Cards의 장수로 손패 수를 다시 잡는다(RoomPlayer.UpdateBattleData).
    public void UpdateRoom(byte[] body)
    {
        var outer = new ProtoReader(body, 0, body.Length);
        if (!outer.NextField(out int f, out int w) || f != 1 || w != ProtoReader.WireLength) return;
        if (!outer.TryReadMessage(out var room)) return;

        while (room.NextField(out int field, out int wire))
        {
            if (wire == ProtoReader.WireLength && field is 9 or 10)
            {
                if (!room.TryReadMessage(out var player)) return;
                UpdatePlayer(player);
            }
            else if (!room.Skip(wire))
            {
                return;
            }
        }
    }

    public void UpdateMonster(byte[] body)
    {
        var outer = new ProtoReader(body, 0, body.Length);
        if (outer.NextField(out int f, out int w) && f == 1 && w == ProtoReader.WireLength
            && outer.TryReadMessage(out var player))
            UpdatePlayer(player);
    }

    // Player {1: Id, 10: Hero {8: repeated CardInfo}}
    private void UpdatePlayer(ProtoReader player)
    {
        long id = 0;
        ProtoReader hero = default;
        bool haveHero = false;
        while (player.NextField(out int field, out int wire))
        {
            if (field == 1 && IsNumber(wire))
            {
                if (!player.TryReadNumber(wire, out id)) return;
            }
            else if (field == 10 && wire == ProtoReader.WireLength)
            {
                if (!player.TryReadMessage(out hero)) return;
                haveHero = true;
            }
            else if (!player.Skip(wire))
            {
                return;
            }
        }
        if (id == 0 || !haveHero) return;

        var mine = id == _me ? new List<(long Uid, long CardId)>() : null;
        int count = 0;
        while (hero.NextField(out int field, out int wire))
        {
            if (field != 8 || wire != ProtoReader.WireLength) { if (!hero.Skip(wire)) return; continue; }
            if (!hero.TryReadMessage(out var card)) return;
            count++;
            mine?.Add(ReadCard(card));
        }
        _counts[id] = count;
        if (mine is not null && Unmasked(mine) is { } real) _known = _said = real;
    }

    // 내 손패 변화인데 가려진 목록만 왔고 실제 목록(1109)을 아직 모르면 true. 1040을 잠깐 미뤄 뒤따르는 1109를 기다린다.
    // 같은 읽기에 내 1109가 이미 있으면 Apply가 그것을 쓰므로 기다리지 않는다.
    public bool WaitsForOwnList(long target, ProtoReader hand, IEnumerable<byte[]> upcoming)
    {
        long pid = target != 0 ? target : Owner(hand);
        var mine = IsMe(pid) ? new List<(long Uid, long CardId)>() : null;
        if (mine is null) return false;
        while (hand.NextField(out int field, out int wire))
        {
            if (field != 2 || wire != ProtoReader.WireLength) { if (!hand.Skip(wire)) return false; continue; }
            if (!hand.TryReadMessage(out var card)) return false;
            mine?.Add(ReadCard(card));
        }
        if (mine is null || Unmasked(mine) is not null) return false;
        if (_known is not null && _known.Count == mine.Count) return false;
        foreach (byte[] next in upcoming)
            if (ReadOwnList(next) is not null) return false;
        return true;
    }

    public bool UpdateOwnList(byte[] body)
    {
        if (ReadOwnList(body) is not { } real) return false;
        _known = real;
        // 기준을 잃은 뒤 마지막 줄의 장수와 같은 목록이 오면 그 줄 시점의 목록이므로 기준으로 삼는다.
        if (_said is null && _counts.TryGetValue(_me, out int said) && said == real.Count) _said = real;
        return true;
    }

    // RoomHeroCardChangeS2C {1: repeated CardInfo, 2: PlayerId}. 목록이 주인보다 앞에 있어 주인을 먼저 찾고,
    // 내 것일 때만 처음부터 다시 읽어 목록을 연다. 남의 목록은 길이만 보고 건너뛴다.
    private List<(long Uid, long CardId)>? ReadOwnList(byte[] body)
    {
        var r = new ProtoReader(body, 0, body.Length);
        long owner = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (field == 2 && IsNumber(wire))
            {
                if (!r.TryReadNumber(wire, out owner)) return null;
            }
            else if (!r.Skip(wire))
            {
                return null;
            }
        }
        var mine = IsMe(owner) ? new List<(long Uid, long CardId)>() : null;
        if (mine is null) return null;

        r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field != 1 || wire != ProtoReader.WireLength) { if (!r.Skip(wire)) return null; continue; }
            if (!r.TryReadMessage(out var card)) return null;
            mine?.Add(ReadCard(card));
        }
        return mine is null ? null : Unmasked(mine);
    }

    // HeroCardChangeS2C {1: PlayerId, 2: repeated CardInfo} — 그 사람 손패 전체다.
    // 게임은 효과 대상(HeroAttrEffect 필드 1)의 손패로 반영하므로 그 id를 먼저 쓴다(BattleLogic.UpdateAllHeroAttr).
    // upcoming: 같은 읽기에서 이 1040 뒤에 온 1109 본문들. 1040이 먼저 오고 실제 목록이 뒤따르므로(2026-12-11 실측) 미리 본다.
    public Change? Apply(long target, ProtoReader hand, IEnumerable<byte[]>? upcoming = null)
    {
        long pid = target != 0 ? target : Owner(hand);
        if (pid == 0) return null;

        var mine = IsMe(pid) ? new List<(long Uid, long CardId)>() : null;
        int count = 0;
        while (hand.NextField(out int field, out int wire))
        {
            if (field != 2 || wire != ProtoReader.WireLength) { if (!hand.Skip(wire)) return null; continue; }
            if (!hand.TryReadMessage(out var card)) return null;
            count++;
            mine?.Add(ReadCard(card));
        }

        int? before = _counts.TryGetValue(pid, out int known) ? known : null;
        _counts[pid] = count;
        if (mine is null) return new Change(pid, before, count);

        if (Unmasked(mine) is { } real) _known = real;
        if ((_known is null || _known.Count != count) && upcoming is not null)
        {
            foreach (byte[] next in upcoming)
            {
                // 남의 1109는 주인만 보고 건너뛴다. 내 첫 목록의 장수가 다르면 사이에 다른 변화가 있었으므로 쓰지 않는다.
                if (ReadOwnList(next) is not { } list) continue;
                if (list.Count == count) _known = list;
                break;
            }
        }
        var said = _said ?? (before == 0 ? new List<(long Uid, long CardId)>() : null);
        // 이번 변화의 실제 목록을 아직 모르면 장수만 쓴다. 이때 옛 기준을 남기면 다음 줄에 이번 몫이 섞이므로,
        // 지금 장수와 맞는 실제 목록이 있을 때만 그것을 새 기준으로 둔다.
        if (said is null || _known is null || _known.Count != count)
        {
            _said = _known is not null && _known.Count == count ? _known : null;
            return new Change(pid, before, count);
        }
        _said = _known;
        var (gained, lost) = Diff(said, _known);
        return new Change(pid, before, count, gained, lost);
    }

    private static long Owner(ProtoReader hand)
    {
        while (hand.NextField(out int field, out int wire))
        {
            if (field == 1 && IsNumber(wire)) return hand.TryReadNumber(wire, out long id) ? id : 0;
            if (!hand.Skip(wire)) break;
        }
        return 0;
    }

    // CardInfo {1: UniqueId, 2: CardId}
    private static (long Uid, long CardId) ReadCard(ProtoReader card)
    {
        long uid = 0, id = 0;
        while (card.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!card.Skip(wire)) break; continue; }
            if (!card.TryReadNumber(wire, out long v)) break;
            if (field == 1) uid = v;
            else if (field == 2) id = v;
        }
        return (uid, id);
    }

    // 0 이하는 실제 카드가 아니다. 게임도 음수가 섞인 목록은 내용을 버리고 장수만 반영한다(docs/FINDINGS.md 1).
    private static List<(long Uid, long CardId)>? Unmasked(List<(long Uid, long CardId)> cards) =>
        cards.TrueForAll(c => c.CardId > 0) ? cards : null;

    // uid로 맞춰야 같은 카드가 종류만 바뀐 것(변환)을 얻거나 잃은 것으로 세지 않는다. uid가 비었거나 겹치면 카드 id로 맞춘다.
    private static (List<long> Gained, List<long> Lost) Diff(List<(long Uid, long CardId)> before,
                                                             List<(long Uid, long CardId)> after)
    {
        bool byUid = Keyed(before) && Keyed(after);
        var left = new List<(long Uid, long CardId)>(before);
        var gained = new List<long>();
        foreach (var c in after)
        {
            int i = left.FindIndex(p => byUid ? p.Uid == c.Uid : p.CardId == c.CardId);
            if (i >= 0) left.RemoveAt(i);
            else gained.Add(c.CardId);
        }
        return (gained, left.ConvertAll(c => c.CardId));
    }

    private static bool Keyed(List<(long Uid, long CardId)> cards) =>
        cards.TrueForAll(c => c.Uid != 0) && cards.Select(c => c.Uid).Distinct().Count() == cards.Count;

    private static bool IsNumber(int wire) =>
        wire is ProtoReader.WireVarint or ProtoReader.WireFixed32 or ProtoReader.WireFixed64;
}
