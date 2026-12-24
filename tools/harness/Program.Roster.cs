using System;
using System.Collections.Generic;
using System.IO;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using BepInEx.Logging;

// 이름과 명단: 새 몬스터(O), 자리표시자(U), 이름표 캐시(Q, R), 라운드 번호(T), 차례 주인(RS).
partial class Program
{
    // 명단에 없는 id는 "?번호"로 찍힌다. "[R?]"는 라운드 표시라 숫자가 붙지 않는다.
    static bool Unresolved(string line) => System.Text.RegularExpressions.Regex.IsMatch(line, @"\?\d");

    // Room { 1:roomId, 9:Player{1:id, 2:nick, 6:slot, 10:Hero{2:heroId}} }
    static byte[] Room(long roomId, long pid, string nick, int slot, long heroId) =>
        Frame.Msg(1, Frame.Cat(
            Frame.Fix64(1, roomId),
            Frame.Msg(9, Frame.Cat(
                Frame.Fix64(1, pid),
                Frame.Msg(2, System.Text.Encoding.UTF8.GetBytes(nick)),
                Frame.Varint(6, (ulong)slot),
                Frame.Msg(10, Frame.Fix64(2, heroId))))));

    // 방·몬스터 닉네임이 새지 않는지는 새 몬스터 사례의 줄까지 모아 자리표시자 사례(Ue)에서 본다.
    static int RunRoster(ManualLogSource log, NameTable names, string dir, string namesPath)
    {
        int fails = 0;
        var oAll = new List<string>();
        fails += SpawnedMonsters(log, names, oAll);
        fails += Placeholders(log, names, dir, oAll);

        string cachePath = Path.Combine(dir, "roster-cache.tsv");
        var qNames = NameTable.Load(namesPath, _ => { });
        fails += RosterCacheReconnect(log, qNames, cachePath);
        fails += RosterCacheGuards(log, qNames, cachePath);
        fails += UnknownRound(log, qNames);
        fails += RoundStartOwner(log, qNames);
        return fails;
    }

    static int SpawnedMonsters(ManualLogSource log, NameTable names, List<string> oAll)
    {
        int fails = 0;
        // O. 등록보다 먼저 버프를 받은 새 몬스터 — 등록이 따라오면 이름이 붙는다
        var spawn = new List<string>();
        var ol = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        ol.Mirror = (s, k, g, u, _) => { string l = Palette.Strip(s).Trim(); spawn.Add(l); oAll.Add(l); };
        // MonsterRefreshS2C { 1: Player{1:id, 2:nick, 10:Hero{2:heroId}} } — 닉네임은 무시되어야 한다
        void Monster(long id, long heroId) => ol.OnFrame(new FrameHeader(Op.MonsterRefresh, 0, 0, 0),
            Frame.Msg(1, Frame.Cat(Frame.Fix64(1, id), Frame.Msg(2, System.Text.Encoding.UTF8.GetBytes("몹닉")),
                                   Frame.Msg(10, Frame.Fix64(2, heroId)))));
        void Beat() => ol.OnFrame(new FrameHeader(5004, 0, 7, 0), Array.Empty<byte>());
        void Hit(long target, long uid) => ol.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0),
            Frame.Cat(Frame.Fix64(1, 830), Cause(1, SkillId), SkillEffect(target, uid)));
        int At(string s) => spawn.FindIndex(l => l.Contains(s));
        Console.WriteLine("=== 새로 등장한 몬스터 ===");

        Monster(830, 0);
        Hit(3187, 9300);
        bool o1 = spawn.Count == 0;
        Monster(3187, 3187);
        bool o2 = At("→ 도둑") >= 0 && !spawn.Exists(Unresolved);
        var o2Lines = new List<string>(spawn);

        spawn.Clear();
        Hit(3190, 9301);
        Hit(3191, 9302);
        Monster(3191, 3191);
        bool o3a = spawn.Count == 0;
        Monster(3190, 3190);
        bool o3 = o3a && At("→ 타락한 봉황") >= 0 && At("→ 타락한 봉황") < At("→ 마법 찻주전자");
        var o3Lines = new List<string>(spawn);

        spawn.Clear();
        Hit(3500, 9303);
        for (int i = 1; i < BattleLogger.DeferFrames; i++) Beat();
        bool o4a = !spawn.Exists(Unresolved);
        Beat();
        bool o4 = o4a && spawn.Exists(Unresolved) && At("3500") < 0;
        var o4Lines = new List<string>(spawn);

        spawn.Clear();
        Hit(3501, 9304);
        System.Threading.Thread.Sleep(BattleLogger.DeferWindow + TimeSpan.FromMilliseconds(50));
        Monster(3502, 0);
        bool o5 = spawn.Exists(Unresolved);
        var o5Lines = new List<string>(spawn);

        spawn.Clear();
        Hit(3503, 9305);
        ol.OnFrame(new FrameHeader(Op.MatchSuccess, 0, 0, 0), Array.Empty<byte>());
        for (int i = 0; i <= BattleLogger.DeferFrames; i++) Beat();
        bool o6 = !spawn.Exists(Unresolved);

        spawn.Clear();
        Monster(830, 0);
        Hit(4343, 9306);
        ol.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), Room(4000, 4343, "방닉", 1, 1002));
        bool o7 = At("→ 루루") >= 0 && !spawn.Exists(Unresolved);
        var o7Lines = new List<string>(spawn);

        Console.WriteLine($"  {(o1 ? "OK  " : "FAIL")} O1 모르는 대상이 든 결과는 등록을 기다린다");
        Console.WriteLine($"  {(o2 ? "OK  " : "FAIL")} O2 등록이 온 그 프레임에 이름을 붙여 나온다: [{string.Join(" / ", o2Lines)}]");
        Console.WriteLine($"  {(o3 ? "OK  " : "FAIL")} O3 연속 미확정은 뒤가 먼저 풀려도 도착 순서대로: [{string.Join(" / ", o3Lines)}]");
        Console.WriteLine($"  {(o4 ? "OK  " : "FAIL")} O4 {BattleLogger.DeferFrames}프레임 안에 등록이 없으면 id 대신 ?번호로 확정:[{string.Join(" / ", o4Lines)}]");
        Console.WriteLine($"  {(o5 ? "OK  " : "FAIL")} O5 몬스터 등록만 이어져도 {BattleLogger.DeferWindow.TotalMilliseconds}ms가 지나면 확정: [{string.Join(" / ", o5Lines)}]");
        Console.WriteLine($"  {(o6 ? "OK  " : "FAIL")} O6 새 판이 시작되면 대기 항목은 넘어가지 않는다");
        Console.WriteLine($"  {(o7 ? "OK  " : "FAIL")} O7 명단(RunningGame)으로 풀려도 그 프레임에 나온다: [{string.Join(" / ", o7Lines)}]");
        Console.WriteLine();
        foreach (bool ok in new[] { o1, o2, o3, o4, o5, o6, o7 }) if (!ok) fails++;
        return fails;
    }

    static int Placeholders(ManualLogSource log, NameTable names, string dir, List<string> oAll)
    {
        int fails = 0;
        // U. 자리표시자 → 확정 이름. 닉네임은 표시명·캐시 어디에도 쓰이지 않는다
        Console.WriteLine("=== 자리표시자와 닉네임 ===");
        string pCachePath = Path.Combine(dir, "roster-cache-p.tsv");
        if (File.Exists(pCachePath)) File.Delete(pCachePath);
        var pCache = new RosterCache(pCachePath, _ => { });
        var roster = new Roster(names) { Cache = pCache };
        var pLines = new List<string>();
        var pl = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names, pCache);
        pl.Mirror = (s, k, g, u, _) => pLines.Add(Palette.Strip(s).Trim());
        (bool Changed, string Name, int Cached, List<string> Lines) Step(long heroId)
        {
            pLines.Clear();
            byte[] body = Room(5000, 5252, "비밀닉", 1, heroId);
            bool changed = roster.Update(body) && roster.LastChanged.Contains(5252);
            pl.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), body);
            return (changed, Palette.Strip(roster.Name(5252)), pCache.Count, new List<string>(pLines));
        }
        var p0 = Step(0);
        var p1 = Step(9999);
        var p2 = Step(1001);
        var p3 = Step(1001);
        string pFile = File.Exists(pCachePath) ? File.ReadAllText(pCachePath) : "";
        bool pa = p0.Changed && p0.Name == "2P" && p0.Cached == 0 && p0.Lines.Count == 0;
        bool pb = p1.Changed && p1.Name == "2P" && p1.Cached == 0 && p1.Lines.Exists(l => l == "· 참가자 2P");
        bool pc = p2.Changed && p2.Name == "패니" && p2.Cached == 1 && p2.Lines.Exists(l => l == "· 참가자 패니")
                  && pFile.Contains("패니");
        bool pd = !p3.Changed && p3.Lines.Count == 0;
        var allP = new List<string>();
        foreach (var p in new[] { p0, p1, p2, p3 }) allP.AddRange(p.Lines);
        bool pe = !allP.Exists(l => l.Contains("비밀닉")) && !pFile.Contains("비밀닉")
                  && !oAll.Exists(l => l.Contains("몹닉") || l.Contains("방닉"));
        Console.WriteLine($"  {(pa ? "OK  " : "FAIL")} Ua 선택 전: 2P, 참가자 줄·캐시 없음");
        Console.WriteLine($"  {(pb ? "OK  " : "FAIL")} Ub 이름표 없는 HeroId: 이름이 같아도 갱신, 2P로 참가자 줄, 캐시 없음: [{string.Join(" / ", p1.Lines)}]");
        Console.WriteLine($"  {(pc ? "OK  " : "FAIL")} Uc 확정 이름: 갱신·참가자 줄·캐시 1건: [{string.Join(" / ", p2.Lines)}]");
        Console.WriteLine($"  {(pd ? "OK  " : "FAIL")} Ud 같은 명단이 다시 오면 바뀐 것 없음");
        Console.WriteLine($"  {(pe ? "OK  " : "FAIL")} Ue 닉네임이 줄·캐시 파일에 나오지 않는다");
        Console.WriteLine();
        foreach (bool ok in new[] { pa, pb, pc, pd, pe }) if (!ok) fails++;
        return fails;
    }

    static int RosterCacheReconnect(ManualLogSource log, NameTable qNames, string cachePath)
    {
        int fails = 0;
        // Q. 이름표 캐시: 재접속으로 명단을 놓쳐도 이름이 되살아난다
        Console.WriteLine("=== 이름표 캐시 (재접속) ===");
        if (File.Exists(cachePath)) File.Delete(cachePath);

        var q1Lines = new List<string>();
        var cacheA = new RosterCache(cachePath, _ => { });
        var q1 = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames, cacheA);
        q1.Mirror = (s, k, g, u, _) => q1Lines.Add(Palette.Strip(s).Trim());
        q1.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), Room(555, 4242, "테스터", 0, 1001));
        bool q1ok = cacheA.Count > 0 && File.Exists(cachePath);

        string cacheText = File.ReadAllText(cachePath);
        bool q2ok = !cacheText.Contains("4242") && !cacheText.Contains("테스터") && cacheText.Contains("패니")
                    && cacheText.StartsWith("# roster cache v3");

        var q3Lines = new List<string>();
        var cacheB = new RosterCache(cachePath, _ => { });
        var q3 = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames, cacheB);
        q3.Mirror = (s, k, g, u, _) => q3Lines.Add(Palette.Strip(s).Trim());
        q3.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 4242));
        bool q3ok = q3Lines.Exists(l => l.Contains("▶ 패니"));

        q3.OnFrame(new FrameHeader(Op.MatchSuccess, 0, 0, 0), Array.Empty<byte>());
        bool q4ok = !File.Exists(cachePath) && cacheB.Count == 0;

        // 이전 버전 파일: v3가 만든 행을 그대로 두고 헤더만 바꾼다. 값은 v2 시절처럼 닉네임으로 바꿔 둔다.
        (bool Gone, List<string> Lines) Legacy(string? header)
        {
            if (File.Exists(cachePath)) File.Delete(cachePath);
            var make = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames,
                                        new RosterCache(cachePath, _ => { }));
            make.Mirror = (s, k, g, u, _) => { };
            make.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), Room(555, 4242, "테스터", 0, 1001));
            var rows = new List<string>(File.ReadAllLines(cachePath));
            rows.RemoveAt(0);
            if (header is not null) rows.Insert(0, header);
            File.WriteAllText(cachePath, string.Join("\n", rows).Replace("패니", "테스터") + "\n");

            var legacy = new RosterCache(cachePath, _ => { });
            var got = new List<string>();
            var lg = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames, legacy);
            lg.Mirror = (s, k, g, u, _) => got.Add(Palette.Strip(s).Trim());
            bool gone = legacy.Count == 0 && legacy.RoomId == 0 && !File.Exists(cachePath);
            lg.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 4242));
            return (gone && got.Exists(Unresolved) && !got.Exists(l => l.Contains("4242") || l.Contains("테스터")), got);
        }
        var q5 = Legacy("# roster cache v2 (keys are hashed; see RosterCache.cs)");
        var q6 = Legacy(null);

        Console.WriteLine($"  {(q1ok ? "OK  " : "FAIL")} Q1 명단을 받으면 캐시에 쌓인다 ({cacheA.Count}건)");
        Console.WriteLine($"  {(q2ok ? "OK  " : "FAIL")} Q2 v3 파일에 원본 id·닉네임이 없고 캐릭터 이름만 있다");
        Console.WriteLine($"  {(q3ok ? "OK  " : "FAIL")} Q3 v3 재접속은 명단 없이도 이름이 되살아난다: [{string.Join(" / ", q3Lines)}]");
        Console.WriteLine($"  {(q4ok ? "OK  " : "FAIL")} Q4 새 판이 시작되면 캐시를 버린다");
        Console.WriteLine($"  {(q5.Gone ? "OK  " : "FAIL")} Q5 v2 파일은 읽지 않고 지운다: [{string.Join(" / ", q5.Lines)}]");
        Console.WriteLine($"  {(q6.Gone ? "OK  " : "FAIL")} Q6 헤더 없는 파일도 지운다: [{string.Join(" / ", q6.Lines)}]");
        Console.WriteLine();
        foreach (bool ok in new[] { q1ok, q2ok, q3ok, q4ok, q5.Gone, q6.Gone }) if (!ok) fails++;
        return fails;
    }

    static int RosterCacheGuards(ManualLogSource log, NameTable qNames, string cachePath)
    {
        int fails = 0;
        // R. 안전장치 둘: 판 이탈(씬)과 최초 캐싱 전(다른 방)
        Console.WriteLine("=== 캐시 안전장치 ===");
        if (File.Exists(cachePath)) File.Delete(cachePath);

        var cacheC = new RosterCache(cachePath, _ => { });
        var r1 = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames, cacheC);
        r1.Mirror = (s, k, g, u, _) => { };
        r1.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), Room(777, 5151, "나간이", 0, 1001));
        bool r1had = File.Exists(cachePath);
        r1.LeftGame();
        bool r1ok = r1had && !File.Exists(cachePath) && cacheC.Count == 0;

        var cacheD = new RosterCache(cachePath, _ => { });
        var r2 = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames, cacheD);
        r2.Mirror = (s, k, g, u, _) => { };
        r2.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), Room(888, 6161, "옛방", 0, 1001));

        var cacheE = new RosterCache(cachePath, _ => { });
        var r3 = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames, cacheE);
        var r3Lines = new List<string>();
        r3.Mirror = (s, k, g, u, _) => r3Lines.Add(Palette.Strip(s).Trim());
        r3.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), Room(999, 7171, "새방", 0, 1001));
        r3.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 6161));
        bool r2ok = r3Lines.Exists(l => Unresolved(l) && l.Contains("▶ "));

        if (File.Exists(cachePath)) File.Delete(cachePath);
        var cacheF = new RosterCache(cachePath, _ => { });
        var r4 = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames, cacheF);
        r4.Mirror = (s, k, g, u, _) => { };
        r4.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), Room(1234, 8181, "지킴이", 0, 1001));

        var cacheG = new RosterCache(cachePath, _ => { });
        var r5 = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames, cacheG);
        var r5Lines = new List<string>();
        r5.Mirror = (s, k, g, u, _) => r5Lines.Add(Palette.Strip(s).Trim());
        r5.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 8181));
        bool r3ok = r5Lines.Count > 0 && !r5Lines.Exists(Unresolved);

        Console.WriteLine($"  {(r1ok ? "OK  " : "FAIL")} R1 판을 나가면 캐시 파일이 사라진다");
        Console.WriteLine($"  {(r2ok ? "OK  " : "FAIL")} R2 다른 방이면 지난 판 캐시를 쓰지 않는다: [{string.Join(" / ", r3Lines)}]");
        Console.WriteLine($"  {(r3ok ? "OK  " : "FAIL")} R3 같은 방 재접속은 캐시로 되살린다: [{string.Join(" / ", r5Lines)}]");
        Console.WriteLine();
        if (!r1ok) fails++;
        if (!r2ok) fails++;
        if (!r3ok) fails++;
        return fails;
    }

    static int UnknownRound(ManualLogSource log, NameTable qNames)
    {
        int fails = 0;
        Console.WriteLine("=== 라운드를 모를 때 ===");
        var rtLines = new List<string>();
        var rt = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames);
        rt.Mirror = (s, k, g, u, _) => rtLines.Add(Palette.Strip(s).Trim());
        rt.OnFrame(new FrameHeader(Op.ThrowDice, 0, 0, 0), Frame.Cat(Frame.Fix32(1, 3), Frame.Fix64(3, 2)));
        bool t1 = rtLines.Exists(l => l.StartsWith("[R?]"));
        rt.OnFrame(new FrameHeader(Op.RoundStart, 0, 0, 0), Frame.Cat(Frame.Fix32(1, 4), Frame.Fix64(5, 700)));
        rtLines.Clear();
        rt.OnFrame(new FrameHeader(Op.ThrowDice, 0, 0, 0), Frame.Cat(Frame.Fix32(1, 3), Frame.Fix64(3, 2)));
        bool t2 = rtLines.Exists(l => l.StartsWith("[R4]"));
        Console.WriteLine($"  {(t1 ? "OK  " : "FAIL")} T1 라운드를 못 받았으면 [R?]");
        Console.WriteLine($"  {(t2 ? "OK  " : "FAIL")} T2 전환을 받으면 실제 번호: [{string.Join(" / ", rtLines)}]");
        Console.WriteLine();
        if (!t1) fails++;
        if (!t2) fails++;
        return fails;
    }

    static int RoundStartOwner(ManualLogSource log, NameTable qNames)
    {
        int fails = 0;
        Console.WriteLine("=== 라운드 시작 직후의 주인 없는 효과 ===");
        var owner = new List<string>();
        var ro = new BattleLogger(log, null, false, new HashSet<int>(), false, true, qNames);
        ro.Mirror = (s, k, g, u, _) => owner.Add(Palette.Strip(s).Trim());
        ro.OnFrame(new FrameHeader(Op.RoundStart, 0, 0, 0), Frame.Cat(Frame.Fix32(1, 1), Frame.Fix64(5, 700)));
        ro.OnFrame(new FrameHeader(Op.LandBuffs, 0, 0, 0), Frame.Msg(1, Frame.Cat(
            Frame.Fix32(1, 12), Frame.Msg(2, Frame.Msg(1, Frame.Msg(2, Frame.Cat(Frame.Fix64(1, 55), Frame.Fix32(2, 9))))))));
        bool rs1 = !owner.Exists(l => l.Contains("스킬 사용"));
        Console.WriteLine($"  {(rs1 ? "OK  " : "FAIL")} RS1 라운드 시작 패킷의 받는 사람을 차례 주인으로 보지 않는다: [{string.Join(" / ", owner)}]");
        Console.WriteLine();
        if (!rs1) fails++;
        return fails;
    }
}
