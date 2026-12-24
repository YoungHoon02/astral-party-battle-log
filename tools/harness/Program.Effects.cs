using System;
using System.Collections.Generic;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using BepInEx.Logging;

// 디코더 출력: 눈으로 보는 예시 A~I와 카드 기록 끔·동기화 신호·쓰러짐·종료 구분선·주어(J~N).
partial class Program
{
    const long SkillId = 777;

    static byte[] BuffMsg(long uid, int buffId, long srcKind, long srcId) =>
        Frame.Cat(Frame.Fix64(1, uid), Frame.Fix32(2, buffId),
                  Frame.Msg(50, Frame.Cat(Frame.Varint(1, (ulong)srcKind), Frame.Fix64(2, srcId))));

    // HeroAttrEffect { 1:playerId, 6:HeroBuffChangeS2C{1:pid,2:Buff,3:op} }
    static byte[] SkillEffect(long target, long uid) =>
        Frame.Msg(4, Frame.Cat(
            Frame.Fix64(1, target),
            Frame.Msg(6, Frame.Cat(
                Frame.Fix64(1, target),
                Frame.Msg(2, BuffMsg(uid, 5, 1, SkillId)),
                Frame.Varint(3, 1)))));   // Oper.Insert

    static byte[] HpEffect(long target, int ori, int curr, int change, int real, int realHp, int max) =>
        Frame.Msg(4, Frame.Cat(
            Frame.Fix64(1, target),
            Frame.Msg(3, Frame.Cat(
                Frame.Fix64(1, target), Frame.Fix32(2, change), Frame.Fix32(3, ori),
                Frame.Fix32(4, curr), Frame.Fix32(5, real), Frame.Fix32(6, realHp),
                Frame.Fix32(7, max)))));

    static byte[] Cause(long source, long id) =>
        Frame.Msg(2, Frame.Cat(Frame.Varint(1, (ulong)source), Frame.Fix64(3, id)));

    // A~I는 로거 하나를 이어 쓴다. 앞 사례가 남긴 상태(명단 번호, 스킬 메아리, 그룹 번호)가 뒤 사례의 출력에 나온다.
    static int RunEffects(ManualLogSource log, NameTable names)
    {
        var lines = new List<string>();

        var logger = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        logger.Mirror = (s, k, g, u, _) => lines.Add(Palette.Strip(s));

        AttrEffects(logger, lines);
        EchoAndSubmit(logger, lines);
        LineTags(logger);

        int fails = 0;
        fails += HiddenCards(log, names);
        fails += SyncSignals(log, names);
        fails += FallenBuffs(log, names);
        fails += GameFinishLine(log, names);
        fails += LineSubjects(log, names);
        return fails;
    }

    static void AttrEffects(BattleLogger logger, List<string> lines)
    {
        void Run(string label, byte[] body)
        {
            lines.Clear();
            logger.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), body);
            Console.WriteLine($"--- {label} ---");
            if (lines.Count == 0) Console.WriteLine("   (출력 없음)");
            foreach (var l in lines) Console.WriteLine("   " + l);
            Console.WriteLine();
        }

        // A. 원인이 스킬 + 같은 스킬 버프 하나 → 사건이 남아야 한다 (회귀 검사)
        Run("A 스킬 원인 + 같은 스킬 버프 1개 (효과 줄 없음)",
            Frame.Cat(Frame.Fix64(1, 200), Cause(1, SkillId), SkillEffect(200, 9001)));

        // B. 같은 스킬·같은 대상이 두 번 → 한 줄
        Run("B 같은 스킬·같은 대상 2개",
            Frame.Cat(Frame.Fix64(1, 200), Cause(1, SkillId),
                      SkillEffect(200, 9002), SkillEffect(200, 9003)));

        // C. 같은 스킬·다른 대상 → 각각
        Run("C 같은 스킬·다른 대상 2개",
            Frame.Cat(Frame.Fix64(1, 200), Cause(1, SkillId),
                      SkillEffect(200, 9004), SkillEffect(300, 9005)));

        // D. 최대 체력 회복 → 걸러져야 한다
        Run("D 최대 체력 회복 (ori==curr==max, real=+2)",
            Frame.Cat(Frame.Fix64(1, 400), Cause(7, 0), HpEffect(400, 9, 9, 2, 2, 9, 9)));

        // E. 평범한 피해 → 남아야 한다
        Run("E 평범한 피해 (10→7, real=-3)",
            Frame.Cat(Frame.Fix64(1, 401), Cause(7, 0), HpEffect(401, 10, 7, -3, -3, 7, 10)));

        // F. 전후 같은데 최대 체력이 아님 → 미확정이라 남긴다
        Run("F 전후 동일·최대 체력 아님 (5→5/10, real=+2)",
            Frame.Cat(Frame.Fix64(1, 402), Cause(7, 0), HpEffect(402, 5, 5, 2, 2, 5, 10)));
    }

    static void EchoAndSubmit(BattleLogger logger, List<string> lines)
    {
        // G. 액티브 사용 직후의 메아리 → 스킬 사용만 남고 버프 줄은 사라진다
        lines.Clear();
        // UseEffectCardS2C { 1:pid, 8:useSkill, 9:skillId }
        logger.OnFrame(new FrameHeader(Op.UseEffectCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 500), Frame.Varint(8, 1), Frame.Fix64(9, SkillId)));
        logger.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 500), Cause(1, SkillId), SkillEffect(500, 9100)));
        Console.WriteLine("--- G 액티브 사용 → 메아리 ---");
        foreach (var l in lines) Console.WriteLine("   " + l);
        Console.WriteLine();

        // H. 카드 제출: 같은 uid 반복은 한 번, 다른 uid는 각각
        lines.Clear();
        void Card(long pid, int uid) => logger.OnFrame(new FrameHeader(Op.BattleUseCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, pid), Frame.Fix32(2, uid)));
        logger.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 600));
        Card(600, 11); Card(600, 11); Card(600, 12);
        logger.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 600));   // 행동이 바뀌면 초기화
        Card(600, 11);
        Console.WriteLine("--- H 카드 제출 (uid 11, 11, 12 | 행동 전환 | 11) ---");
        foreach (var l in lines) Console.WriteLine("   " + l);
        Console.WriteLine();
    }

    static void LineTags(BattleLogger logger)
    {
        // I. 로거가 줄마다 종류·그룹을 제대로 붙이는가
        var tagged = new List<string>();
        logger.Mirror = (s, k, g, u, _) => tagged.Add($"{k}#{g}u{u} {Palette.Strip(s).Trim()}");
        logger.MirrorNewPage = (r, g) => tagged.Add($"Page#{g} R{r}");
        // PK 결과 (Battle {1: {1:id, 2:atk{1:pid}, 3:def{1:pid}, 5:isEnd}})
        logger.OnFrame(new FrameHeader(Op.Battle, 0, 0, 0), Frame.Msg(1, Frame.Cat(
            Frame.Fix64(1, 1), Frame.Msg(2, Frame.Fix64(1, 700)), Frame.Msg(3, Frame.Fix64(1, 701)),
            Frame.Varint(5, 1))));
        // PK가 원인인 HP 변화 두 줄
        logger.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 700), Cause(12, 1),
            HpEffect(701, 10, 7, -3, -3, 7, 10), HpEffect(700, 10, 9, -1, -1, 9, 10)));
        // 스킬이 원인
        logger.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 800), Cause(1, SkillId),
            SkillEffect(800, 9200)));
        // 라운드 전환
        logger.OnFrame(new FrameHeader(Op.RoundStart, 0, 0, 0), Frame.Cat(Frame.Fix32(1, 3), Frame.Fix64(5, 700)));
        Console.WriteLine("--- I 종류·그룹 태깅 ---");
        foreach (var t in tagged) Console.WriteLine("   " + t);
        Console.WriteLine();
    }

    static int HiddenCards(ManualLogSource log, NameTable names)
    {
        int fails = 0;
        // J. 카드 기록을 꺼도 오버레이 커서는 카드·제출 연출만큼 진행해야 한다
        var hidden = new List<string>();
        var adv = new List<string>();
        var noCards = new BattleLogger(log, null, false, new HashSet<int>(), false, false, names);
        noCards.Mirror = (s, k, g, u, _) => hidden.Add($"{k} {Palette.Strip(s).Trim()}");
        noCards.MirrorAdvance = (k, g, u) => adv.Add(k.ToString());
        noCards.OnFrame(new FrameHeader(Op.BattleUseCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 900), Frame.Fix32(2, 31)));
        noCards.OnFrame(new FrameHeader(Op.BattleUseCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 901), Frame.Varint(3, 1)));
        noCards.OnFrame(new FrameHeader(Op.UseEffectCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 902), Frame.Varint(8, 1), Frame.Fix64(9, SkillId)));
        noCards.OnFrame(new FrameHeader(Op.UseEffectCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 900), Frame.Fix32(2, 42)));
        noCards.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 900), Cause(2, 42),
            HpEffect(903, 10, 7, -3, -3, 7, 10)));
        Console.WriteLine("=== 카드 기록 끔 ===");
        bool j1 = string.Join(",", adv) == "Submit,Submit,Card";
        bool j2 = hidden.Exists(l => l.StartsWith("Skill ") && l.Contains("스킬 사용"));
        bool j3 = !hidden.Exists(l => l.Contains("폭탄"));
        Console.WriteLine($"  {(j1 ? "OK  " : "FAIL")} J1 카드·제출은 출력 없이 예약만: [{string.Join(",", adv)}]");
        Console.WriteLine($"  {(j2 ? "OK  " : "FAIL")} J2 스킬 사용은 스킬 종류로 남는다");
        Console.WriteLine($"  {(j3 ? "OK  " : "주의")} J3 카드 이름이 결과 머리줄로 새지 않는다");
        foreach (var l in hidden) Console.WriteLine("       " + l);
        Console.WriteLine();
        if (!j1) fails++;
        if (!j2) fails++;
        return fails;
    }

    static int SyncSignals(ManualLogSource log, NameTable names)
    {
        int fails = 0;
        // K. 화면 동기화 신호는 실측으로 화면 단계와 대응한 응답에만 붙는다.
        //    하트비트처럼 화면과 무관한 응답까지 동기화로 보면 로그가 화면보다 먼저 나온다.
        var sync = new List<string>();
        var sl = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        sl.Mirror = (s, k, g, u, _) => { };
        sl.MirrorClear = () => sync.Add("clear");
        sl.MirrorSync = (cmd, len) => sync.Add($"sync{cmd}:{len}");
        string SyncOf(int cmdId, long upSn, int bodyLen = 0)
        {
            sync.Clear();
            sl.OnFrame(new FrameHeader(cmdId, 0, upSn, 0), new byte[bodyLen]);
            return string.Join(",", sync);
        }
        Console.WriteLine("=== 화면 동기화 신호 ===");
        // opcode와 본문 길이를 그대로 넘겨야 한다. 분석기가 "결정 창 열림"(5308, 본문 14)만
        // 연출 길이를 배우는 관측으로 쓰고 나머지는 커서 맞추기에만 쓰기 때문이다.
        var kCases = new (string Label, int Cmd, long Up, int Len, string Want)[]
        {
            ("TimeWasting(5308) 결정 창 열림", Op.TimeWasting, 7, 14, "sync5308:14"),
            ("TimeWasting(5308) 닫힘", Op.TimeWasting, 7, 9, "sync5308:9"),
            ("TimeWasting 방송(up=0)", Op.TimeWasting, 0, 14, ""),
            ("BattleUseCard(5036) 응답", Op.BattleUseCard, 7, 0, "sync5036:0"),
            ("BattleChoice(5040) 응답", Op.BattleChoice, 7, 0, "sync5040:0"),
            ("Heartbeat(5004) 응답", 5004, 7, 0, ""),
            ("RoundStart(1015) 응답", Op.RoundStart, 7, 0, ""),
        };
        int kn = 0;
        foreach (var c in kCases)
        {
            string res = SyncOf(c.Cmd, c.Up, c.Len);
            bool ok = res == c.Want;
            Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} K{++kn} {c.Label} → [{res}]");
            if (!ok) { fails++; Console.WriteLine($"       기대: [{c.Want}]"); }
        }
        Console.WriteLine();
        return fails;
    }

    static int FallenBuffs(ManualLogSource log, NameTable names)
    {
        int fails = 0;
        // L. 쓰러진 대상의 버프 해제는 대상별 한 줄로 합친다
        var fell = new List<string>();
        var dl = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        dl.Mirror = (s, k, g, u, _) => fell.Add(Palette.Strip(s).Trim());
        static byte[] BuffOp(long target, long uid, int buffId, int op) =>
            Frame.Msg(4, Frame.Cat(
                Frame.Fix64(1, target),
                Frame.Msg(6, Frame.Cat(
                    Frame.Fix64(1, target),
                    Frame.Msg(2, BuffMsg(uid, buffId, 0, 0)),
                    Frame.Varint(3, (ulong)op)))));
        void Attr(params byte[][] parts) =>
            dl.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(parts));
        Attr(Frame.Fix64(1, 950), Cause(7, 0),
             BuffOp(950, 31, 101, 1), BuffOp(950, 32, 102, 1), BuffOp(950, 33, 103, 1),
             BuffOp(951, 34, 104, 1), BuffOp(952, 35, 105, 1));
        Attr(Frame.Fix64(1, 900), Cause(12, 1),
             HpEffect(950, 5, 0, -5, -5, 0, 10), HpEffect(952, 4, 0, -4, -4, 0, 10));
        fell.Clear();
        Attr(Frame.Fix64(1, 900),
             BuffOp(950, 31, 101, 2), BuffOp(950, 32, 102, 2), BuffOp(950, 33, 103, 2),
             BuffOp(951, 34, 104, 2), BuffOp(952, 35, 105, 2));
        Console.WriteLine("=== 쓰러짐 버프 해제 묶기 ===");
        bool l1 = fell.Exists(l => l == "?1 -버프 3개 (쓰러짐)") && !fell.Exists(l => l.StartsWith("?1 -버프") && !l.EndsWith("(쓰러짐)"));
        bool l2 = fell.Exists(l => l.StartsWith("?2 -버프") && !l.Contains("쓰러짐"));
        bool l3 = fell.Exists(l => l.StartsWith("?3 -버프") && !l.Contains("개 (쓰러짐)"));
        Console.WriteLine($"  {(l1 ? "OK  " : "FAIL")} L1 쓰러진 대상의 해제 3개 → 한 줄");
        Console.WriteLine($"  {(l2 ? "OK  " : "FAIL")} L2 살아 있는 대상은 그대로");
        Console.WriteLine($"  {(l3 ? "OK  " : "FAIL")} L3 해제가 하나면 원래 줄 유지");
        foreach (var l in fell) Console.WriteLine("       " + l);
        Console.WriteLine();
        if (!l1) fails++;
        if (!l2) fails++;
        if (!l3) fails++;
        return fails;
    }

    static int GameFinishLine(ManualLogSource log, NameTable names)
    {
        int fails = 0;
        // M. 게임 종료 구분선은 뒤따르는 정리성 갱신 다음에 나온다
        var end = new List<string>();
        var el = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        el.Mirror = (s, k, g, u, _) => end.Add(Palette.Strip(s).Trim());
        el.OnFrame(new FrameHeader(Op.GameFinish, 0, 0, 0), Array.Empty<byte>());
        el.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 960), HpEffect(960, 3, 2, -1, -1, 2, 10)));
        bool m1 = !end.Exists(l => l.Contains("게임 종료"));
        el.OnFrame(new FrameHeader(5004, 0, 7, 0), Array.Empty<byte>());
        bool m2 = end.Count > 0 && end[^1].Contains("게임 종료") && end.FindIndex(l => l.Contains("HP 3→2")) < end.Count - 1;
        Console.WriteLine("=== 게임 종료 구분선 ===");
        Console.WriteLine($"  {(m1 ? "OK  " : "FAIL")} M1 종료 직후의 갱신이 끝날 때까지 구분선을 미룬다");
        Console.WriteLine($"  {(m2 ? "OK  " : "FAIL")} M2 다른 메시지가 오면 마지막 줄로 나온다: [{string.Join(" | ", end)}]");
        Console.WriteLine();
        if (!m1) fails++;
        if (!m2) fails++;
        return fails;
    }

    static int LineSubjects(ManualLogSource log, NameTable names)
    {
        int fails = 0;
        // N. 행위자 없는 메시지의 주어, 스택 이름, 레벨 업, 효과카드 버프
        var subj = new List<string>();
        var sj = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        sj.Mirror = (s, k, g, u, _) => subj.Add(Palette.Strip(s).Trim());
        static byte[] Counter(int field, long target, int ori, int curr) =>
            Frame.Msg(4, Frame.Cat(Frame.Fix64(1, target), Frame.Msg(field, Frame.Cat(
                Frame.Fix64(1, target), Frame.Fix32(2, curr - ori), Frame.Fix32(3, ori), Frame.Fix32(4, curr)))));
        static byte[] Gold(long target, int ori, int curr) =>
            Frame.Msg(4, Frame.Cat(Frame.Fix64(1, target), Frame.Msg(2, Frame.Cat(
                Frame.Fix64(1, target), Frame.Fix32(2, curr - ori), Frame.Fix32(3, ori), Frame.Fix32(4, curr)))));
        static byte[] Level(long target, int lv) =>
            Frame.Msg(4, Frame.Cat(Frame.Fix64(1, target), Frame.Msg(11, Frame.Cat(Frame.Fix64(1, target), Frame.Fix32(2, lv)))));
        static byte[] Gain(long target, long uid, int buffId) =>
            Frame.Msg(4, Frame.Cat(Frame.Fix64(1, target), Frame.Msg(6, Frame.Cat(
                Frame.Fix64(1, target), Frame.Msg(2, BuffMsg(uid, buffId, 0, 0)), Frame.Varint(3, 1)))));
        List<string> Case(Action act) { subj.Clear(); act(); return new List<string>(subj); }
        void Attr2(params byte[][] parts) => sj.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(parts));
        sj.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 830));

        Console.WriteLine("=== 주어·스택·레벨·효과카드 버프 ===");
        // 골드 한 줄짜리는 송금 짝을 기다리느라 다음 줄이 나올 때 함께 나온다.
        var n1 = Case(() => { Attr2(Gold(831, 8, 15)); sj.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 830)); });
        var n2 = Case(() => Attr2(Counter(15, 830, 3, 1)));
        var n3 = Case(() => Attr2(Cause(11, 0), Gold(832, 4, 10), Gold(833, 14, 19)));
        var n4 = Case(() => Attr2(Counter(17, 831, 0, 2)));
        var n5 = Case(() => Attr2(Gold(830, 18, 3), Level(830, 1)));
        var n6 = Case(() =>
        {
            sj.OnFrame(new FrameHeader(Op.UseEffectCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 830), Frame.Fix32(2, 42)));
            Attr2(Gain(830, 71, 4200));
        });
        var n7 = Case(() =>
        {
            sj.OnFrame(new FrameHeader(Op.UseEffectCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 830), Frame.Fix32(2, 42)));
            Attr2(Gain(830, 72, 4300));
        });
        var n8 = Case(() =>
            sj.OnFrame(new FrameHeader(Op.UseEffectCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 830), Frame.Fix32(2, 43))));
        var nCases = new (string Label, List<string> Got, string[] Want)[]
        {
            ("N1 차례 주인이 아닌 사람이 받은 골드 → 받은 사람이 주어", n1, new[] { "[R?] ?2 골드 15 +7", "[R?] ▶ ?1" }),
            ("N2 차례 주인이 받은 것 → 그대로 차례 주인", n2, new[] { "[R?] ?1 치유 1 -2" }),
            ("N3 여러 명이 받은 것 → 주어 없이 원인만", n3, new[] { "[R?] (라운드 보상)", "?3 골드 10 +6", "?4 골드 19 +5" }),
            ("N4 스택 이름은 게임 버프 이름", n4, new[] { "[R?] ?2 【표식】 2 +2" }),
            ("N5 레벨 업은 같은 사람의 다른 결과와 한 줄", n5, new[] { "[R?] ?1 골드 3 -15 · 레벨 업 Lv1" }),
            ("N6 카드 이름과 같은 버프는 카드 줄에 잇는다", n6, new[] { "[R?] ?1 효과카드 \"폭탄\"", "?1 +버프 \"폭탄\"" }),
            ("N7 다른 이름의 버프는 따로 줄", n7, new[] { "[R?] ?1 효과카드 \"폭탄\"", "[R?] ?1 +버프 \"광폭\"" }),
            ("N8 건물 카드는 건물카드로 적는다", n8, new[] { "[R?] ?1 건물카드 \"질주 버섯\"" }),
        };
        foreach (var c in nCases)
        {
            bool ok = string.Join("|", c.Got) == string.Join("|", c.Want);
            Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} {c.Label}: [{string.Join(" / ", c.Got)}]");
            if (!ok) { fails++; Console.WriteLine($"       기대: [{string.Join(" / ", c.Want)}]"); }
        }
        Console.WriteLine();
        return fails;
    }
}
