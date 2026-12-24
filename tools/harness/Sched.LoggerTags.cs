using System;
using System.Collections.Generic;
using System.IO;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using AstralPartyBattleLog.UI;
using BepInEx.Logging;

// 로거가 스케줄러에 넘기는 값: 눈·반격 표시(L1, L2)와 PK 원인 1040의 그룹 나누기(PK1~PK6).
static partial class Sched
{
    // 실제 패킷 → BattleLogger → Mirror → 게이트 → 화면 신호까지 한 경로로 확인한다.
    static void RunLoggerTags(ManualLogSource log)
    {
        const long Char = 100, Monster = 200;
        var names = NameTable.Load(Path.Combine(Path.GetTempPath(), "apbl-harness-no-names.tsv"), _ => { });
        var lg = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        var tags = new List<string>();
        lg.Mirror = (s, k, g, u, d) =>
        {
            if (k is LineKind.Dice or LineKind.Attack) tags.Add($"{k}:{d}");
            OverlaySchedule.Line(k.ToString(), k, g, u, d);
        };

        Setup(log, signals: true);
        lg.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), Frame.Msg(1, Frame.Cat(
            Frame.Fix64(1, 77),
            Frame.Msg(9, Frame.Cat(Frame.Fix64(1, Char), Frame.Varint(6, 0), Frame.Msg(10, Frame.Fix64(2, 1001)))),
            Frame.Msg(10, Frame.Cat(Frame.Fix64(1, Monster), Frame.Msg(10, Frame.Fix64(2, 5001)))))));
        Advance(0.001);
        Out.Clear();

        void Dice(long pid, params int[] pips)
        {
            var parts = new List<byte[]>();
            foreach (int p in pips) parts.Add(Frame.Varint(1, (ulong)p));
            parts.Add(Frame.Fix64(3, pid));
            lg.OnFrame(new FrameHeader(Op.ThrowDice, 0, 0, 0), Frame.Cat(parts.ToArray()));
        }
        void Battle(long attacker, long defender, bool counter) =>
            lg.OnFrame(new FrameHeader(Op.Battle, 0, 0, 0), Frame.Msg(1, Frame.Cat(
                Frame.Fix64(1, 1), Frame.Msg(2, Frame.Fix64(1, attacker)), Frame.Msg(3, Frame.Fix64(1, defender)),
                Frame.Varint(5, 1), Frame.Varint(8, counter ? 1UL : 0UL))));

        Dice(Char, 6);
        Dice(Monster, 4);
        Dice(Char, 3, 2);
        Battle(Char, Monster, counter: false);
        Battle(Monster, Char, counter: true);
        bool ok = string.Join(",", tags) == "Dice:6,Dice:0,Dice:203,Attack:0,Attack:1";
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} L1 로거가 캐릭터 주사위 눈(두 개는 3+2 → 203)·몬스터 0·반격 여부를 넘긴다: "
                          + $"[{string.Join(", ", tags)}]");
        if (!ok) _fail++;

        Advance(1.0);
        Expect("L2 로거 경로로 들어온 결과는 신호 전에는 공개하지 않는다");
        Sig(ScreenSignal.DiceFace, false, 6);
        Advance(0.001);
        Expect("L2 캐릭터 주사위 눈 신호로 공개", "Dice");
        Sig(ScreenSignal.DiceFace, false, 3);
        Advance(0.001);
        Expect("L2 두 개 주사위는 눈 하나만 꺼져서는 공개하지 않고, 앞의 몬스터 주사위만 늦은 경로로", "Dice");
        Sig(ScreenSignal.DiceFace, false, 2);
        Advance(0.001);
        Expect("L2 두 눈이 모두 꺼지면 공개", "Dice");
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("L2 PK 타격에 공개", "Attack");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Advance(7.0);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("L2 반격 표시로 같은 창의 다음 타격에 공개", "Attack");
    }

    static byte[] PkEffect(long target, bool hp, bool gold)
    {
        var parts = new List<byte[]> { Frame.Fix64(1, target) };
        if (gold) parts.Add(Frame.Msg(2, Frame.Cat(Frame.Fix64(1, target), Frame.Fix32(2, 5), Frame.Fix32(3, 10), Frame.Fix32(4, 15))));
        if (hp) parts.Add(Frame.Msg(3, Frame.Cat(Frame.Fix64(1, target), Frame.Fix32(2, -3), Frame.Fix32(3, 10),
                                                 Frame.Fix32(4, 7), Frame.Fix32(5, -3), Frame.Fix32(6, 7), Frame.Fix32(7, 10))));
        return Frame.Msg(4, Frame.Cat(parts.ToArray()));
    }

    static byte[] PkCause() => Frame.Msg(2, Frame.Cat(Frame.Varint(1, 12), Frame.Fix64(3, 1)));

    static byte[] PkBattle() => Frame.Msg(1, Frame.Cat(
        Frame.Fix64(1, 1), Frame.Msg(2, Frame.Fix64(1, 100)), Frame.Msg(3, Frame.Fix64(1, 200)), Frame.Varint(5, 1)));

    // PK 원인 1040: 머리줄·체력 줄은 PK 그룹, 나머지는 자기 그룹. 효과 순서와 무관해야 한다.
    static void RunPkSplit(ManualLogSource log)
    {
        var names = NameTable.Load(Path.Combine(Path.GetTempPath(), "apbl-harness-no-names.tsv"), _ => { });
        var got = new List<(long Group, string Text)>();
        var lg = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        lg.Mirror = (s, k, g, u, d) => got.Add((g, Palette.Strip(s).Trim()));

        void Hit(byte[] first, byte[] second) =>
            lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 100), PkCause(), first, second));

        string Seq(long? pkGroup = null) => string.Join("|", got.ConvertAll(x =>
            (pkGroup is null ? "" : x.Group == pkGroup ? "pk:" : "own:")
            + (x.Text.Contains("HP") ? "hp" : x.Text.Contains("골드") ? "gold" : "head")));

        lg.OnFrame(new FrameHeader(Op.Battle, 0, 0, 0), PkBattle());
        long pk = got[0].Group;
        got.Clear();

        Hit(PkEffect(200, hp: false, gold: true), PkEffect(200, hp: true, gold: false));
        string seq = Seq(pk);
        bool ok = seq == "pk:hp|own:gold" && got[1].Group == pk + 1;
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} PK1 골드→체력 순서로 와도 체력은 PK 그룹으로 먼저, 골드는 자기 그룹으로 뒤에: {seq}");
        if (!ok) _fail++;

        got.Clear();
        Hit(PkEffect(200, hp: true, gold: false), PkEffect(200, hp: false, gold: true));
        seq = Seq(pk);
        ok = seq == "pk:hp|own:gold";
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} PK2 체력→골드 순서도 같다: {seq}");
        if (!ok) _fail++;

        got.Clear();
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0),
                   Frame.Cat(Frame.Fix64(1, 100), PkCause(), PkEffect(200, hp: false, gold: true), PkEffect(100, hp: false, gold: true)));
        ok = got.Count > 0 && got.TrueForAll(x => x.Group != pk && x.Group == got[0].Group);
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} PK3 체력 줄이 없으면 모두 자기 그룹");
        if (!ok) _fail++;

        got.Clear();
        lg.OnFrame(new FrameHeader(Op.GameFinish, 0, 0, 0), Array.Empty<byte>());
        lg.OnFrame(new FrameHeader(5004, 0, 0, 0), Array.Empty<byte>());
        ok = got.Count == 1 && got[0].Text.Contains("게임 종료") && got[0].Group == pk + 4;
        got.Clear();
        lg.OnFrame(new FrameHeader(Op.GameFinish, 0, 0, 0), Array.Empty<byte>());
        lg.OnFrame(new FrameHeader(5004, 0, 0, 0), Array.Empty<byte>());
        ok &= got.Count == 1 && got[0].Group == pk + 6;
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} PK4 게임 종료 구분선은 1016 프레임의 그룹으로 나간다 (하트비트 프레임 그룹이 아니다)");
        if (!ok) _fail++;

        got.Clear();
        byte[] cardCause = Frame.Msg(2, Frame.Cat(Frame.Varint(1, 7), Frame.Fix64(3, 0)));
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 100), cardCause,
                   PkEffect(100, hp: true, gold: true), PkEffect(200, hp: true, gold: true)));
        seq = Seq();
        // 사람별 한 줄로 모으되 그 안의 순서는 원래대로(골드 → 체력)다.
        ok = seq == "head|hp|hp" && got.TrueForAll(x => x.Group == got[0].Group)
             && got.GetRange(1, 2).TrueForAll(x => x.Text.IndexOf("골드", StringComparison.Ordinal) >= 0
                                                 && x.Text.IndexOf("골드", StringComparison.Ordinal) < x.Text.IndexOf("HP", StringComparison.Ordinal));
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} PK5 PK가 아닌 원인은 사람별 한 줄(원래 순서)로 자기 그룹을 그대로 둔다: {seq}");
        if (!ok) _fail++;

        got.Clear();
        lg.OnFrame(new FrameHeader(Op.Battle, 0, 0, 0), PkBattle());
        long pk2 = got[0].Group;
        got.Clear();
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 100), PkCause(),
                   PkEffect(100, hp: false, gold: true), PkEffect(200, hp: true, gold: false)));
        seq = Seq(pk2);
        ok = seq == "pk:hp|own:gold";
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} PK6 PK 원인 단독 1040에서도 체력만 PK 그룹: {seq}");
        if (!ok) _fail++;
    }
}
