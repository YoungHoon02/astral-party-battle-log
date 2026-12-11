using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using BepInEx.Logging;

// 손패 장수·내 손패 카드, PK 결과 카드, 그리고 CONTRIBUTING의 감사 grep을 자동 판정한다.
static class HandTests
{
    const long Me = 5001, Other = 5002, Seller = 5003;

    static int _fail;

    static void Check(string label, bool ok, string got)
    {
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} {label}: {got}");
        if (!ok) _fail++;
    }

    static byte[] Card(int uid, int cardId) => Frame.Cat(Frame.Fix32(1, uid), Frame.Fix32(2, cardId));

    // HeroAttrEffect { 1:target, 9:HeroCardChangeS2C{1:pid, 2:repeated CardInfo} }
    static byte[] HandEffect(long pid, params byte[][] cards) =>
        Frame.Msg(4, Frame.Cat(Frame.Fix64(1, pid),
            Frame.Msg(9, Frame.Cat(new[] { Frame.Fix64(1, pid) }.Concat(cards.Select(c => Frame.Msg(2, c))).ToArray()))));

    static byte[] GoldEffect(long pid, int ori, int curr) =>
        Frame.Msg(4, Frame.Cat(Frame.Fix64(1, pid), Frame.Msg(2, Frame.Cat(
            Frame.Fix64(1, pid), Frame.Fix32(2, curr - ori), Frame.Fix32(3, ori), Frame.Fix32(4, curr)))));

    static byte[] HpEffect(long pid, int ori, int curr) =>
        Frame.Msg(4, Frame.Cat(Frame.Fix64(1, pid), Frame.Msg(3, Frame.Cat(
            Frame.Fix64(1, pid), Frame.Fix32(2, curr - ori), Frame.Fix32(3, ori), Frame.Fix32(4, curr),
            Frame.Fix32(5, curr - ori), Frame.Fix32(6, curr), Frame.Fix32(7, 10)))));

    static byte[] Cause(long source, long id) =>
        Frame.Msg(2, Frame.Cat(Frame.Varint(1, (ulong)source), Frame.Fix64(3, id)));

    // Player {1:id, 6:slot, 10:Hero{2:heroId, 8:repeated CardInfo}}
    static byte[] Player(long pid, int slot, int heroId, params byte[][] cards) =>
        Frame.Msg(9, Frame.Cat(Frame.Fix64(1, pid), Frame.Varint(6, (ulong)slot),
            Frame.Msg(10, Frame.Cat(new[] { Frame.Fix32(2, heroId) }.Concat(cards.Select(c => Frame.Msg(8, c))).ToArray()))));

    static byte[] Room(long roomId, params byte[][] players) =>
        Frame.Msg(1, Frame.Cat(new[] { Frame.Fix64(1, roomId) }.Concat(players).ToArray()));

    // BattleRole {1:pid, 2:atk, 3:def, 6:point, 7:dodge, 23:repeated cardCombat{1:CardId, 2:CardBonus}}
    static byte[] Role(long pid, int atk, int def, int point, bool dodge, params int[] cards)
    {
        var parts = new List<byte[]> { Frame.Fix64(1, pid), Frame.Fix32(2, atk), Frame.Fix32(3, def), Frame.Fix32(6, point) };
        if (dodge) parts.Add(Frame.Varint(7, 1));
        parts.AddRange(cards.Select(c => Frame.Msg(23, Frame.Cat(Frame.Fix32(1, c), Frame.Fix32(2, 2)))));
        return Frame.Cat(parts.ToArray());
    }

    static byte[] Battle(byte[] attacker, byte[] defender, bool end) =>
        Frame.Msg(1, Frame.Cat(Frame.Fix64(1, 77), Frame.Msg(2, attacker), Frame.Msg(3, defender), Frame.Varint(5, end ? 1UL : 0UL)));

    public static int Run(string dir)
    {
        _fail = 0;
        string namesPath = Path.Combine(dir, "names-hand.tsv");
        File.WriteAllText(namesPath, "card\t42\t폭탄\ncard\t43\t질주 버섯\ncard\t10001\t공격(중)\ncard\t10002\t방어(중)\n"
            + "cardtype\t10001\tAttack\ncardtype\t10002\tDefend\n"
            + "character\t1001\t패니\ncharacter\t1002\t루루\n", new System.Text.UTF8Encoding(false));
        var names = NameTable.Load(namesPath, _ => { });
        var log = new ManualLogSource("hand");

        Console.WriteLine();
        Console.WriteLine("=== 손패 장수와 내 손패 ===");
        var got = new List<(string Text, LineKind Kind, long Group)>();
        var lg = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        lg.Mirror = (s, k, g, u, _) => got.Add((Palette.Strip(s).Trim(), k, g));
        string Lines() => string.Join(" / ", got.Select(x => x.Text));
        string Hand(params byte[][] effects)
        {
            got.Clear();
            lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(effects));
            return Lines();
        }

        // 접속 전에는 내가 누군지 몰라 내 손패도 장수만 쓴다.
        var early = new List<string>();
        var pre = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        pre.Mirror = (s, k, g, u, _) => early.Add(Palette.Strip(s).Trim());
        pre.OnFrame(new FrameHeader(Op.StartGame, 0, 0, 0), Room(899, Player(Me, 0, 1001, Card(1, 42))));
        pre.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(HandEffect(Me, Card(1, 42), Card(2, 43))));
        string h0 = string.Join(" / ", early);
        Check("HD0 접속 응답을 받기 전에는 내 손패도 장수만", h0.EndsWith("패니 카드 +1 (손패 2)") && !h0.Contains("질주"), h0);

        // 접속 응답 {1:암호 키, 2:세션, 3:계정, 4:Player{1:id, 2:닉네임}}. 내 id 말고는 건너뛰기만 한다.
        lg.OnFrame(new FrameHeader(Op.Connect, 0, 0, 0), Frame.Cat(
            Frame.Msg(1, System.Text.Encoding.UTF8.GetBytes("cipher")), Frame.Msg(2, System.Text.Encoding.UTF8.GetBytes("session")),
            Frame.Msg(3, Frame.Fix64(1, 99)), Frame.Msg(4, Frame.Cat(Frame.Fix64(1, Me), Frame.Msg(2, System.Text.Encoding.UTF8.GetBytes("nick"))))));

        // 판 시작 명단: 내 손패 2장, 남의 손패 3장. 남의 손패도 실제 카드 id로 온다(2026-12-11 연습 판 확인).
        lg.OnFrame(new FrameHeader(Op.StartGame, 0, 0, 0), Room(900,
            Player(Me, 0, 1001, Card(1, 42), Card(2, 10001)),
            Player(Other, 1, 1002, Card(11, 42), Card(12, 10001), Card(13, 43)),
            Player(Seller, 2, 0)));
        // 라운드 시작의 필드 5는 내 id로 쓰지 않는다. 남의 id가 와도 그 사람 손패가 열리면 안 된다.
        lg.OnFrame(new FrameHeader(Op.RoundStart, 0, 0, 0), Frame.Cat(Frame.Fix32(1, 1), Frame.Fix64(5, Other)));

        string h1 = Hand(Frame.Fix64(1, Other), Cause(14, 0),
            HandEffect(Other, Card(11, 42), Card(12, 10001), Card(13, 43), Card(14, 10002), Card(15, 777777)));
        Check("HD1 남의 손패는 실제 카드 id가 와도 장수 변화만", h1 == "[R1] 루루 상점 구매 → 카드 +2 (손패 5)"
              && !h1.Contains("방어") && !h1.Contains('#'), h1);

        string h2 = Hand(HandEffect(Other, Card(11, 42), Card(12, 10001), Card(13, 43), Card(15, 777777)));
        Check("HD2 남의 손패가 줄면 줄어든 장수", h2.EndsWith("루루 카드 -1 (손패 4)"), h2);

        // 접속 응답으로 나를 알고 받은 명단이라 첫 변화부터 이름을 쓴다.
        string h3 = Hand(HandEffect(Me, Card(1, 42), Card(2, 10001), Card(3, 43)));
        Check("HD3 명단의 내 손패가 기준이라 첫 변화부터 이름", h3.EndsWith("패니 카드 +1 \"질주 버섯\" (손패 3)"), h3);

        string h4 = Hand(HandEffect(Me, Card(1, 42), Card(2, 10001), Card(3, 43), Card(4, 10002), Card(5, 777777)));
        Check("HD4 내 손패는 얻은 카드 이름까지 (이름표에 없으면 #id)",
              h4.EndsWith("패니 카드 +2 \"방어(중)\", #777777 (손패 5)"), h4);

        string h5 = Hand(HandEffect(Me, Card(2, 10001), Card(4, 10002)));
        Check("HD5 내 손패는 잃은 카드 이름까지", h5.EndsWith("패니 카드 -3 \"폭탄\", \"질주 버섯\", #777777 (손패 2)"), h5);

        string h6 = Hand(HandEffect(Me, Card(2, 10001), Card(6, 42)));
        Check("HD6 장수가 같아도 내 손패가 바뀌면 둘 다", h6.EndsWith("패니 카드 +1 \"폭탄\" · -1 \"방어(중)\" (손패 2)"), h6);

        string h7 = Hand(HandEffect(Me, Card(2, 10002), Card(6, 42)));
        Check("HD7 같은 카드의 종류만 바뀐 것(변환)은 얻거나 잃은 게 아니다", h7.Length == 0, h7.Length == 0 ? "(출력 없음)" : h7);

        got.Clear();
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), HandEffect(Me, Card(2, 10002), Card(6, 42), Card(7, -5)));
        for (int i = 0; i <= BattleLogger.DeferFrames; i++) lg.OnFrame(new FrameHeader(9999, 0, 0, 0), Array.Empty<byte>());
        string h8 = Lines();
        Check("HD8 내 목록이라도 0 이하 id가 섞이면 1109를 기다리다 이름 없이 장수만",
              h8.EndsWith("패니 카드 +1 (손패 3)") && !h8.Contains("폭탄") && !h8.Contains("방어"), h8);

        got.Clear();
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, Other), Cause(14, 0),
            HandEffect(Other, Card(11, 42), Card(12, 10001), Card(13, 43))));
        bool sameGroup = got.Count == 1 && got[0].Kind == LineKind.Effect && got[0].Text.Contains("손패");
        Check("HD9 손패 조각은 원인과 한 줄로 결과 줄(Effect)이 된다", sameGroup,
              string.Join(" / ", got.Select(x => $"{x.Kind}#{x.Group} {x.Text}")));

        got.Clear();
        lg.OnFrame(new FrameHeader(Op.Battle, 0, 0, 0), Battle(Role(Me, 5, 0, 1, false), Role(Other, 0, 1, 1, false), end: true));
        long pk = got[0].Group;
        got.Clear();
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, Me), Cause(12, 1),
            HpEffect(Other, 10, 6), HandEffect(Other, Card(11, 42), Card(12, 10001))));
        bool hpInPk = got.Exists(x => x.Text.Contains("HP") && x.Group == pk);
        bool handOwn = got.Exists(x => x.Text.Contains("손패") && x.Group != pk);
        Check("HD10 PK 결과의 손패 줄은 타격 그룹이 아니라 1040 처리 그룹으로", hpInPk && handOwn,
              string.Join(" / ", got.Select(x => $"{(x.Group == pk ? "pk" : "own")} {x.Text}")));

        // 골드와 손패가 한 메시지로 와도 송금 합치기는 그대로다. 손패 줄은 송금 줄 뒤에 붙는다.
        got.Clear();
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, Other), Cause(14, 0),
            GoldEffect(Other, 12, 7), HandEffect(Other, Card(11, 42), Card(12, 10001), Card(16, 43))));
        bool held = got.Count == 0;
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, Seller), Cause(14, 0),
            GoldEffect(Seller, 7, 12)));
        Check("HD11 상점 구매 송금은 손패 줄이 있어도 한 줄로 합친다", held && Lines() ==
              "[R1] 루루 → 3P 골드 5 (송금) [12→7, 7→12] / 루루 카드 +1 (손패 3)", Lines());

        // 새 판: 장수 기준은 버리고, 나는 기억한다(라운드 시작 전에 온 명단에서도 내 손패를 기준으로 삼는다).
        lg.OnFrame(new FrameHeader(Op.MatchSuccess, 0, 0, 0), Array.Empty<byte>());
        string h12 = Hand(HandEffect(Other, Card(11, 42)));
        Check("HD12 새 판이면 장수 기준이 없어 손패 장수만", h12.EndsWith(" 손패 1") && !h12.Contains("카드"), h12);
        lg.OnFrame(new FrameHeader(Op.RunningGame, 0, 0, 0), Room(901,
            Player(Me, 0, 1001, Card(21, 42), Card(22, 43)), Player(Other, 1, 1002, Card(31, 10002))));
        string h13 = Hand(HandEffect(Me, Card(21, 42), Card(22, 43), Card(23, 10001)));
        Check("HD13 다음 판에서는 명단의 내 손패가 기준이라 첫 변화부터 이름", h13.EndsWith("패니 카드 +1 \"공격(중)\" (손패 3)"), h13);

        var hidden = new List<string>();
        var off = new BattleLogger(log, null, false, new HashSet<int>(), false, false, names);
        off.Mirror = (s, k, g, u, _) => hidden.Add(Palette.Strip(s).Trim());
        off.OnFrame(new FrameHeader(Op.Connect, 0, 0, 0), Frame.Msg(4, Frame.Fix64(1, Me)));
        off.OnFrame(new FrameHeader(Op.StartGame, 0, 0, 0), Room(902, Player(Me, 0, 1001, Card(1, 42)), Player(Other, 1, 1002, Card(11, 10001))));
        off.OnFrame(new FrameHeader(Op.RoundStart, 0, 0, 0), Frame.Cat(Frame.Fix32(1, 1), Frame.Fix64(5, Me)));
        hidden.Clear();
        off.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, Me), Cause(14, 0),
            HandEffect(Me, Card(1, 42), Card(2, 43)), HandEffect(Other, Card(11, 10001), Card(12, 10002))));
        off.OnFrame(new FrameHeader(Op.Battle, 0, 0, 0), Battle(Role(Me, 5, 0, 1, false, 10001), Role(Other, 0, 3, 1, false, 10002), end: true));
        string offText = string.Join(" / ", hidden);
        Check("HD14 카드 기록을 끄면 손패 줄도, PK 카드 이름도 없다",
              offText == "[R1] PK 패니 4+1 vs 루루 2+1", offText);

        // 실게임에서는 1040의 내 목록도 대부분 -1로 가려 오고, 실제 목록이 바로 뒤 1109로 온다(2026-12-11 실측).
        Console.WriteLine();
        Console.WriteLine("=== 1040 뒤에 오는 실제 목록(1109) ===");
        var seq = new List<string>();
        var sl = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        sl.Mirror = (s, k, g, u, _) => seq.Add(Palette.Strip(s).Trim());
        sl.OnFrame(new FrameHeader(Op.Connect, 0, 0, 0), Frame.Msg(4, Frame.Fix64(1, Me)));
        sl.OnFrame(new FrameHeader(Op.StartGame, 0, 0, 0), Room(903,
            Player(Me, 0, 1001, Card(1, 42), Card(2, 10001)), Player(Other, 1, 1002, Card(11, 43))));
        byte[] Hidden() => Card(-1, -1);
        // RoomHeroCardChangeS2C {1: repeated CardInfo, 2: PlayerId} — 목록이 주인보다 앞이다.
        byte[] OwnList(long pid, params byte[][] cards) =>
            Frame.Cat(cards.Select(c => Frame.Msg(1, c)).Append(Frame.Fix64(2, pid)).ToArray());
        string Step(byte[] hand, byte[]? next)
        {
            seq.Clear();
            sl.SetLookahead(next is null ? null : new List<(int, byte[])> { (Op.RoomHeroCardChange, next) }, 0);
            sl.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), hand);
            sl.SetLookahead(null, 0);
            if (next is not null) sl.OnFrame(new FrameHeader(Op.RoomHeroCardChange, 0, 0, 0), next);
            return string.Join(" / ", seq);
        }

        string s1 = Step(HandEffect(Me, Hidden(), Hidden(), Hidden()), OwnList(Me, Card(1, 42), Card(2, 10001), Card(3, 10002)));
        Check("HD15 가려진 내 1040 뒤에 내 1109가 붙어 오면 그 목록으로 이름", s1.EndsWith("패니 카드 +1 \"방어(중)\" (손패 3)"), s1);

        seq.Clear();
        sl.SetLookahead(null, 0);
        sl.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), HandEffect(Me, Hidden(), Hidden()));
        bool waited = seq.Count == 0;
        sl.OnFrame(new FrameHeader(Op.RoomHeroCardChange, 0, 0, 0), OwnList(Me, Card(1, 42), Card(3, 10002)));
        string s2 = string.Join(" / ", seq);
        Check("HD16 1109가 다음 읽기로 나뉘어 오면 1040을 잠깐 미뤘다가 이름",
              waited && s2.EndsWith("패니 카드 -1 \"공격(중)\" (손패 2)"), s2);

        string s3 = Step(HandEffect(Me, Hidden(), Hidden(), Hidden()), OwnList(Me, Card(1, 42), Card(3, 10002), Card(4, 43)));
        Check("HD17 다음 변화도 이어서 이름", s3.EndsWith("패니 카드 +1 \"질주 버섯\" (손패 3)"), s3);

        string s4 = Step(HandEffect(Other, Hidden(), Hidden()), OwnList(Other, Card(11, 43), Card(12, 10001)));
        Check("HD18 남의 1109는 실제 id가 와도, 미리 보기로도 열지 않는다", s4.EndsWith("루루 카드 +1 (손패 2)") && !s4.Contains('"'), s4);

        string s5 = Step(HandEffect(Me, Hidden(), Hidden()), OwnList(Me, Card(1, 42), Card(3, 10002), Card(4, 43), Card(5, 10001)));
        Check("HD19 장수가 다른 1109는 이번 변화의 목록으로 쓰지 않는다", s5.EndsWith("패니 카드 -1 (손패 2)") && !s5.Contains('"'), s5);

        // 모두가 한꺼번에 카드를 받을 때처럼 내 1040과 내 1109 사이에 남의 프레임이 끼어 와도 같은 읽기 안이면 찾는다.
        sl.OnFrame(new FrameHeader(Op.RoomHeroCardChange, 0, 0, 0), OwnList(Me, Card(1, 42), Card(4, 43)));
        byte[] mineBody = HandEffect(Me, Hidden(), Hidden(), Hidden());
        byte[] otherBody = HandEffect(Other, Hidden(), Hidden(), Hidden());
        byte[] otherList = OwnList(Other, Card(11, 43), Card(12, 10001), Card(13, 10002));
        byte[] ownList = OwnList(Me, Card(1, 42), Card(4, 43), Card(6, 10001));
        var batch = new List<(int, byte[])>
        {
            (Op.UpdateHeroAttr, mineBody), (Op.UpdateHeroAttr, otherBody),
            (Op.RoomHeroCardChange, otherList), (Op.RoomHeroCardChange, ownList),
        };
        seq.Clear();
        for (int i = 0; i < batch.Count; i++)
        {
            sl.SetLookahead(batch, i + 1);
            sl.OnFrame(new FrameHeader(batch[i].Item1, 0, 0, 0), batch[i].Item2);
        }
        sl.SetLookahead(null, 0);
        string s6 = string.Join(" / ", seq);
        Check("HD20 사이에 남의 프레임이 끼어도 같은 읽기의 내 1109로 이름",
              s6.Contains("패니 카드 +1 \"공격(중)\" (손패 3)") && s6.Contains("루루 카드 +1 (손패 3)")
              && !s6.Contains("루루 카드 +1 \""), s6);

        seq.Clear();
        sl.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), HandEffect(Me, Hidden(), Hidden(), Hidden(), Hidden()));
        bool waitedLong = seq.Count == 0;
        for (int i = 0; i <= BattleLogger.DeferFrames; i++) sl.OnFrame(new FrameHeader(9999, 0, 0, 0), Array.Empty<byte>());
        string s7 = string.Join(" / ", seq);
        Check("HD21 1109가 끝내 안 오면 기다리다 장수만", waitedLong && s7.EndsWith("패니 카드 +1 (손패 4)") && !s7.Contains('"'), s7);

        Console.WriteLine();
        Console.WriteLine("=== PK 결과 카드 ===");
        string Pk(byte[] attacker, byte[] defender, bool end = true)
        {
            got.Clear();
            lg.OnFrame(new FrameHeader(Op.Battle, 0, 0, 0), Battle(attacker, defender, end));
            return Lines();
        }
        string p1 = Pk(Role(Me, 8, 0, 3, false, 10001, 42), Role(Other, 0, 6, 2, false, 10002));
        Check("PC1 끝 프레임의 카드를 공격자·방어자 줄에 붙인다",
              p1 == "[R?] PK 패니 5+3 \"공격(중)\", \"폭탄\" vs 루루 4+2 \"방어(중)\"", p1);
        string p2 = Pk(Role(Me, 8, 0, 3, false, 10001), Role(Other, 0, 6, 2, false, 10002), end: false);
        Check("PC2 진행 중 프레임은 카드가 실려 와도 내보내지 않는다", p2.Length == 0, p2.Length == 0 ? "(출력 없음)" : p2);
        string p3 = Pk(Role(Me, 8, 0, 3, false, 10001), Role(Other, 0, 6, 2, true, 10002));
        Check("PC3 방어자가 회피를 고르면 공격자 카드는 뺀다",
              p3 == "[R?] PK 패니 5+3 vs 루루 4+2 [회피] \"방어(중)\"", p3);
        string p4 = Pk(Role(Me, 8, 0, 3, false, 777777, -5), Role(Other, 0, 6, 2, false, -3));
        Check("PC4 이름표에 없는 카드는 #id, 0 이하 id는 버린다",
              p4 == "[R?] PK 패니 5+3 #777777 vs 루루 4+2", p4);
        string p5 = Pk(Role(Me, 8, 0, 3, false, 1, 2, 3, 4, 5, 6, 7, 8), Role(Other, 0, 6, 2, false));
        Check("PC5 결과 창 칸 수(7)를 넘는 카드는 게임처럼 적지 않는다",
              p5 == "[R?] PK 패니 5+3 #1, #2, #3, #4, #5, #6, #7 vs 루루 4+2", p5);

        Console.WriteLine();
        Console.WriteLine("=== 감사 grep (CONTRIBUTING) ===");
        string root = SourceRoot();
        bool found = File.Exists(Path.Combine(root, "Log", "BattleLogger.cs"));
        IEnumerable<(string File, string Line)> Grep(string sub, string pattern) =>
            Directory.EnumerateFiles(Path.Combine(root, sub), "*.cs", SearchOption.AllDirectories)
                .SelectMany(f => File.ReadLines(f).Where(l => l.Contains(pattern)).Select(l => (Path.GetRelativePath(root, f), l.Trim())));

        var cardLookup = found ? Grep("Log", "Lookup(\"card\"").ToList() : new();
        Check("AU1 Lookup(\"card\"는 CardLabel 한 곳", found && cardLookup.Count == 1 && cardLookup[0].File.EndsWith("BattleLogger.cs"),
              found ? string.Join(" | ", cardLookup.Select(x => $"{x.File}: {x.Line}")) : $"소스를 못 찾음: {root}");

        bool rosterStrings = found && File.ReadLines(Path.Combine(root, "Log", "Roster.cs")).Any(l => l.Contains("TryReadString"));
        Check("AU2 Roster는 Player의 문자열 필드를 읽지 않는다", found && !rosterStrings, rosterStrings ? "TryReadString 있음" : "없음");

        // 원래 grep처럼 tools/는 빼고, 리포에 들어가지 않는 폴더(ref/, 빌드 출력, 숨김 폴더)도 뺀다.
        string[] skip = { "tools", "ref", "bin", "obj" };
        var il2cpp = found
            ? Directory.EnumerateFiles(root, "*.cs")
                .Concat(Directory.EnumerateDirectories(root)
                    .Where(d => !skip.Contains(Path.GetFileName(d)) && !Path.GetFileName(d).StartsWith('.'))
                    .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories)))
                .Where(f => File.ReadAllText(f).Contains("il2cpp_"))
                .Select(f => Path.GetRelativePath(root, f))
                .ToList()
            : new List<string>();
        Check("AU3 IL2CPP 읽기 함수는 Net/QueueReader.cs 한 곳", found && il2cpp.Count == 1
              && il2cpp[0] == Path.Combine("Net", "QueueReader.cs"), string.Join(" | ", il2cpp));

        var readCard = found ? Grep("Log", "ReadCard(").Where(x => !x.Line.Contains("static")).ToList() : new();
        bool onlyMine = readCard.Count > 0 && readCard.TrueForAll(x => x.File.EndsWith("Hands.cs") && x.Line.StartsWith("mine?.Add(ReadCard("));
        Check("AU4 카드 id를 읽는 곳(ReadCard)은 Hands.cs의 내 목록(mine)뿐", found && onlyMine,
              string.Join(" | ", readCard.Select(x => $"{x.File}: {x.Line}")));

        return _fail;
    }

    static string SourceRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here) ?? ".", "..", ".."));
}
