using System.Collections.Generic;
using System.Linq;
using System.Text;
using AstralPartyBattleLog.Proto;

namespace AstralPartyBattleLog.Log;

// PK 줄과 PK 결과 카드 (docs/ARCHITECTURE.md "PK 결과 카드").
internal sealed partial class BattleLogger
{
    private void DecodeBattle(byte[] body)
    {
        var outer = new ProtoReader(body, 0, body.Length);
        if (!outer.NextField(out int f, out int w) || f != 1 || w != ProtoReader.WireLength) return;
        if (!outer.TryReadMessage(out var b)) return;

        ProtoReader atk = default, def = default;
        long battleId = 0, isEnd = 0, isPursuit = 0, fightBack = 0, skillPlayer = 0;

        while (b.NextField(out int field, out int wire))
        {
            if (wire == ProtoReader.WireLength && field is 2 or 3)
            {
                if (!b.TryReadMessage(out var role)) return;
                if (field == 2) atk = role;
                else def = role;
            }
            else if (IsNumber(wire))
            {
                if (!b.TryReadNumber(wire, out long v)) return;
                switch (field)
                {
                    case 1: battleId = v; break;
                    case 5: isEnd = v; break;
                    case 7: isPursuit = v; break;
                    case 8: fightBack = v; break;
                    case 9: skillPlayer = v; break;
                }
            }
            else if (!b.Skip(wire)) return;
        }

        // PK 카드(BattleRole 필드 23)는 끝 프레임에서만 읽는다. 게임도 그 프레임에서만 결과 창에 그린다
        // (FightLogic → PlayBattleResult). 진행 중 프레임에 실려 와도 화면에는 아직 없다.
        bool withCards = isEnd != 0 && _logCards;
        Role attacker = DecodeRole(atk, withCards), defender = DecodeRole(def, withCards);

        if (TimingTrace.Enabled)
            TimingTrace.Write($"battle id={battleId} end={isEnd} "
                              + $"{Palette.Strip(_roster.Name(attacker.PlayerId))} vs "
                              + $"{Palette.Strip(_roster.Name(defender.PlayerId))} pursuit={isPursuit} back={fightBack}");

        if (isEnd == 0)
        {
            if (_traceUnknown) Diag($"battle #{battleId} in progress, len={body.Length}");
            return;
        }

        var tags = new StringBuilder();
        if (fightBack != 0) tags.Append(' ').Append(Palette.Icon("counter", "반격"));
        _detail = fightBack != 0 ? 1 : 0;
        if (isPursuit != 0) tags.Append(" 추격");
        if (skillPlayer != 0) tags.Append($" [스킬 {_roster.Name(skillPlayer)}]");

        // 방어자가 회피를 고르면 게임은 회피가 성공했을 때 공격자 카드를 그리지 않는다(BattleShowDirector.DodgePoint_Show).
        // 성공 여부는 이 프레임에 없어서 공격자 카드를 뺀다.
        string attackerCards = defender.Dodge != 0 ? "" : PkCards(attacker);
        Emit($"{RoundTag} {Palette.Icon("pk", "PK")}{tags} {attacker.Format(_roster, _names, attacking: true)}{attackerCards}"
             + $" vs {defender.Format(_roster, _names, attacking: false)}{PkCards(defender)}");
        Said(BattleCause, 0, attacker.PlayerId);
        _battleGroup = _group;
    }

    // 결과 창의 카드 칸 수(FightWindow.RefreshCardList). 여덟째부터는 게임도 그리지 않는다.
    private const int PkCardSlots = 7;

    // 한 장은 이름을, 여러 장은 이름 대신 장마다 더한 값을 적는다. 이름을 늘어놓으면 창 폭을 넘어 잘린다.
    // 게임 PK 화면도 능력치 뒤에 카드마다 +N을 쌓아 보여 준다(BattleShowDirector.GetPointInfos).
    // 그 값은 앞 능력치에 이미 들어 있다.
    private string PkCards(Role role)
    {
        if (role.Cards is not { Count: > 0 } cards) return "";
        var shown = cards.Take(PkCardSlots).ToList();
        if (shown.Count == 1) return $" {CardNames(shown.Select(c => c.Id).ToList())}";
        string bonuses = string.Concat(shown.Select(c => c.Bonus < 0 ? $"{c.Bonus}" : $"+{c.Bonus}"));
        return $" ({Palette.Icon("card", "카드 ")}{bonuses})";
    }

    private readonly struct Role
    {
        public readonly long PlayerId, Atk, Def, Point, Dodge, HeroId, ChainAttacker, ChainDamage;
        public readonly List<(long Id, long Bonus)>? Cards;

        public Role(long playerId, long atk, long def, long point, long dodge,
                    long heroId, long chainAttacker, long chainDamage, List<(long Id, long Bonus)>? cards)
        {
            PlayerId = playerId; Atk = atk; Def = def; Point = point; Dodge = dodge;
            HeroId = heroId; ChainAttacker = chainAttacker; ChainDamage = chainDamage; Cards = cards;
        }

        public string Format(Roster roster, NameTable names, bool attacking)
        {
            string who = roster.Name(PlayerId);
            var sb = new StringBuilder(who);
            if (HeroId != 0 && Palette.Strip(who).StartsWith("?", System.StringComparison.Ordinal))
            {
                string? hero = names.Lookup("character", HeroId) ?? names.Lookup("monster", HeroId);
                sb.Append(hero is null ? $"(hero{HeroId})" : $"({hero})");
            }
            // isEnd 프레임의 Atk/Def에는 주사위(Point)가 이미 합산돼 있다. "능력치+주사위"로 적는다.
            long stat = (attacking ? Atk : Def) - Point;
            string value = Point != 0 ? $"{stat}+{Point}" : $"{stat}";
            sb.Append(' ').Append(Palette.Icon(attacking ? "atk" : "def", ""))
              .Append(attacking ? Palette.Attack(value) : Palette.Defense(value));
            if (Dodge != 0) sb.Append(" [회피]");
            if (ChainDamage != 0) sb.Append($" 연계{ChainDamage}({roster.Name(ChainAttacker)})");
            return sb.ToString();
        }
    }

    private static Role DecodeRole(ProtoReader r, bool withCards)
    {
        long pid = 0, atk = 0, def = 0, point = 0, dodge = 0, heroId = 0, chain = 0, chainDmg = 0;
        List<(long Id, long Bonus)>? cards = null;
        while (r.NextField(out int field, out int wire))
        {
            // 필드 23 = repeated cardCombat {1: CardId, 2: CardBonus}. 필드 5(useCards)와 달리 uid가 아니라 설정 id다.
            if (field == 23 && wire == ProtoReader.WireLength && withCards)
            {
                if (!r.TryReadMessage(out var combat)) break;
                long cardId = ReadNumberField(combat, 1);
                if (cardId > 0) (cards ??= new()).Add((cardId, ReadNumberField(combat, 2)));
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: atk = v; break;
                case 3: def = v; break;
                case 6: point = v; break;
                case 7: dodge = v; break;
                case 13: heroId = v; break;
                case 15: chain = v; break;
                case 16: chainDmg = v; break;
            }
        }
        return new Role(pid, atk, def, point, dodge, heroId, chain, chainDmg, cards);
    }
}
