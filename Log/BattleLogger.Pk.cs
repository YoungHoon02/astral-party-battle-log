using System;
using System.Collections.Generic;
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
        long battleId = 0, isEnd = 0, isPursuit = 0, fightBack = 0;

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

    // 낸 카드는 장수만 적는다: 카드 x2. 이름을 늘어놓으면 창 폭을 넘어 잘리고, 장마다 더한 값(+3+3)은
    // 낸 장수로 읽혔다(사용자 요청, 2026-12-12). 더한 값은 앞 능력치에 이미 들어 있다.
    private string PkCards(Role role) =>
        role.Cards is { Count: > 0 } cards
            ? $" {Palette.Icon("card", "카드 ")}x{Math.Min(cards.Count, PkCardSlots)}"
            : "";

    private readonly struct Role
    {
        public readonly long PlayerId, Atk, Def, Dodge, HeroId, ChainAttacker, ChainDamage;
        public readonly List<long>? Cards;

        public Role(long playerId, long atk, long def, long dodge,
                    long heroId, long chainAttacker, long chainDamage, List<long>? cards)
        {
            PlayerId = playerId; Atk = atk; Def = def; Dodge = dodge;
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
            // isEnd 프레임의 Atk/Def는 능력치·카드·주사위를 모두 더한 최종 값이다. 나눠 적지 않는다(사용자 요청, 2026-12-12).
            string value = $"{(attacking ? Atk : Def)}";
            sb.Append(' ').Append(Palette.Icon(attacking ? "atk" : "def", ""))
              .Append(attacking ? Palette.Attack(value) : Palette.Defense(value));
            if (Dodge != 0) sb.Append(" [회피]");
            if (ChainDamage != 0) sb.Append($" 연계{ChainDamage}({roster.Name(ChainAttacker)})");
            return sb.ToString();
        }
    }

    private static Role DecodeRole(ProtoReader r, bool withCards)
    {
        long pid = 0, atk = 0, def = 0, dodge = 0, heroId = 0, chain = 0, chainDmg = 0;
        List<long>? cards = null;
        while (r.NextField(out int field, out int wire))
        {
            // 필드 23 = repeated cardCombat {1: CardId, 2: CardBonus}. 필드 5(useCards)와 달리 uid가 아니라 설정 id다.
            if (field == 23 && wire == ProtoReader.WireLength && withCards)
            {
                if (!r.TryReadMessage(out var combat)) break;
                long cardId = ReadNumberField(combat, 1);
                if (cardId > 0) (cards ??= new()).Add(cardId);
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: atk = v; break;
                case 3: def = v; break;
                case 7: dodge = v; break;
                case 13: heroId = v; break;
                case 15: chain = v; break;
                case 16: chainDmg = v; break;
            }
        }
        return new Role(pid, atk, def, dodge, heroId, chain, chainDmg, cards);
    }
}
