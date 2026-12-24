using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using BepInEx.Logging;

// 줄 형식(사람별 한 줄, 버프 스택·남은 턴, 원인 이름, 0번 칸, 송금, 주사위 칸, 땅 버프 행동 이름)을 판정한다.
static class FormatTests
{
    const long Me = 6001, Other = 6002;
    const int Copy = 7001, Countdown = 7002, Chip = 9001, Steal = 501, Taunt = 502, Swap = 3101;

    static int _fail;

    static void Check(string label, bool ok, string got)
    {
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} {label}: {got}");
        if (!ok) _fail++;
    }

    // Buff {1:uid, 2:buffId, 5:keepRound, 11:progress, 50:source{1:kind, 2:id}}
    static byte[] Buff(long uid, int buffId, int keep, int progress, long srcKind = 0, long srcId = 0)
    {
        var parts = new List<byte[]> { Frame.Fix64(1, uid), Frame.Fix32(2, buffId) };
        if (keep != 0) parts.Add(Frame.Fix32(5, keep));
        if (progress != 0) parts.Add(Frame.Fix32(11, progress));
        if (srcKind != 0) parts.Add(Frame.Msg(50, Frame.Cat(Frame.Varint(1, (ulong)srcKind), Frame.Fix64(2, srcId))));
        return Frame.Cat(parts.ToArray());
    }

    // HeroAttrEffect {1:target, 6:HeroBuffChangeS2C{1:pid, 2:Buff, 3:op}}
    static byte[] BuffOp(long pid, byte[] buff, int op) =>
        Frame.Msg(4, Frame.Cat(Frame.Fix64(1, pid), Frame.Msg(6, Frame.Cat(
            Frame.Fix64(1, pid), Frame.Msg(2, buff), Frame.Varint(3, (ulong)op)))));

    // 전체 목록: HeroBuffChangeS2C{1:pid, 4:map<uid, Buff>} (op 0)
    static byte[] BuffList(long pid, params (long Uid, byte[] Buff)[] items) =>
        Frame.Msg(4, Frame.Cat(Frame.Fix64(1, pid), Frame.Msg(6, Frame.Cat(
            new[] { Frame.Fix64(1, pid) }.Concat(items.Select(i =>
                Frame.Msg(4, Frame.Cat(Frame.Fix64(1, i.Uid), Frame.Msg(2, i.Buff))))).ToArray()))));

    static byte[] Stat(long pid, int field, int value) =>
        Frame.Msg(4, Frame.Cat(Frame.Fix64(1, pid), Frame.Msg(field, Frame.Cat(Frame.Fix64(1, pid), Frame.Fix32(5, value)))));

    static byte[] Hp(long pid, int ori, int curr, int kind = 0) =>
        Frame.Msg(4, Frame.Cat(Frame.Fix64(1, pid), Frame.Msg(3, Frame.Cat(
            Frame.Fix64(1, pid), Frame.Fix32(2, curr - ori), Frame.Fix32(3, ori), Frame.Fix32(4, curr),
            Frame.Fix32(5, curr - ori), Frame.Fix32(6, curr), Frame.Fix32(7, 10), Frame.Fix32(8, kind)))));

    static byte[] Gold(long pid, int ori, int curr) =>
        Frame.Msg(4, Frame.Cat(Frame.Fix64(1, pid), Frame.Msg(2, Frame.Cat(
            Frame.Fix64(1, pid), Frame.Fix32(2, curr - ori), Frame.Fix32(3, ori), Frame.Fix32(4, curr)))));

    static byte[] Cause(long source, long id) =>
        Frame.Msg(2, Frame.Cat(Frame.Varint(1, (ulong)source), Frame.Fix64(3, id)));

    static byte[] Player(long pid, int slot, int heroId) =>
        Frame.Msg(9, Frame.Cat(Frame.Fix64(1, pid), Frame.Varint(6, (ulong)slot), Frame.Msg(10, Frame.Fix32(2, heroId))));

    // Room.Lands(12) 항목 {1:칸 번호, 2:Land{2:종류}}. 0번 칸은 proto3가 번호를 생략해 보낸다.
    static byte[] Land(int node, int type) =>
        Frame.Msg(12, node == 0
            ? Frame.Msg(2, Frame.Fix32(2, type))
            : Frame.Cat(Frame.Fix32(1, node), Frame.Msg(2, Frame.Cat(Frame.Fix32(1, node), Frame.Fix32(2, type)))));

    public static int Run(string dir)
    {
        _fail = 0;
        string namesPath = Path.Combine(dir, "names-format.tsv");
        File.WriteAllText(namesPath, "character\t1001\t패니\ncharacter\t1002\t루루\n"
            + $"buff\t{Copy}\t카피 닌자\nbuff\t{Countdown}\t마지막 카운트다운\n"
            + "bufficon\t9900\tUT_Relic_Other\nbufficon\t9901\tUT_Relic_Other\n"
            + $"bufficon\t{Copy}\tUT_Buff_Copy\nbufficon\t{Countdown}\tUT_Buff_Countdown\nrelicicon\t{Chip}\tUT_Relic_Chip\n"
            + $"relic\t{Chip}\t숫돌\nskill\t{Steal}\t훔치기\nskill\t{Taunt}\t얕보지 마!\n"
            + $"event\t{Swap}\t장점 교환\n"
            + "land\t3\t체크 포인트\nland\t4\t재앙\n", new System.Text.UTF8Encoding(false));
        var names = NameTable.Load(namesPath, _ => { });
        var log = new ManualLogSource("format");

        var got = new List<string>();
        var raw = new List<string>();
        var lg = new BattleLogger(log, null, false, new HashSet<int>(), false, true, names);
        lg.Mirror = (s, k, g, u, _) => { got.Add(Palette.Strip(s).Trim()); raw.Add(s); };
        lg.OnFrame(new FrameHeader(Op.StartGame, 0, 0, 0), Frame.Msg(1, Frame.Cat(Frame.Fix64(1, 990),
            Player(Me, 0, 1001), Player(Other, 1, 1002), Land(0, 3), Land(5, 4))));

        string Attr(params byte[][] parts)
        {
            got.Clear();
            raw.Clear();
            lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(parts));
            return string.Join(" / ", got);
        }

        Console.WriteLine("=== 줄 형식 ===");
        string f1 = Attr(Frame.Fix64(1, Me), BuffOp(Me, Buff(81, Copy, 2, 1), 1));
        Check("FM1 버프를 받으면 스택과 남은 턴을 게임 아이콘 숫자대로", f1 == "[R?] 패니 +버프 \"카피 닌자\" 스택 1 2턴", f1);
        string copyIcon = Palette.TextureIcon("UT_Buff_Copy", "버프 \"카피 닌자\"");
        Check("FM1b 창에는 버프 이름 자리에 게임 버프 아이콘 자리표", raw.Count == 1 && raw[0].Contains("+" + copyIcon + " 스택 1"),
              raw.Count == 1 ? raw[0] : $"{raw.Count}줄");

        string f2 = Attr(Frame.Fix64(1, Me), BuffOp(Me, Buff(81, Copy, 2, 2), 3));
        Check("FM2 버프 갱신은 바뀐 스택을 화살표로", f2 == "[R?] 패니 버프 \"카피 닌자\" 스택 1→2 2턴", f2);

        string f3 = Attr(Frame.Fix64(1, Me), BuffOp(Me, Buff(81, Copy, 1, 2), 3));
        Check("FM3 남은 턴만 바뀌면 턴을 화살표로", f3 == "[R?] 패니 버프 \"카피 닌자\" 스택 2 2→1턴", f3);

        Attr(Frame.Fix64(1, Me), BuffOp(Me, Buff(82, Countdown, 0, 0), 1));
        string f4 = Attr(Frame.Fix64(1, Me), Stat(Me, 4, 4), BuffOp(Me, Buff(82, Countdown, 0, 0), 3));
        Check("FM4 값이 그대로인 갱신은 능력치 변화의 원인으로 붙인다", f4 == "[R?] 패니 ATK 4 (\"마지막 카운트다운\")", f4);
        Check("FM4b 원인으로 붙인 버프도 아이콘은 남기고 \"버프\" 글자만 뗀다",
              raw.Count == 1 && raw[0].Contains("(" + Palette.TextureIcon("UT_Buff_Countdown", "\"마지막 카운트다운\"") + ")"),
              raw.Count == 1 ? raw[0] : $"{raw.Count}줄");

        string f5 = Attr(Frame.Fix64(1, Me), BuffList(Me, (81, Buff(81, Copy, 1, 3)), (82, Buff(82, Countdown, 0, 0))));
        Check("FM5 전체 목록에서는 스택이 바뀐 버프만", f5 == "[R?] 패니 버프 \"카피 닌자\" 스택 2→3 1턴", f5);

        string f5b = Attr(Frame.Fix64(1, Me), BuffList(Me, (81, Buff(81, Copy, 0, 3)), (82, Buff(82, Countdown, 0, 0))));
        Check("FM6 전체 목록에서 남은 턴만 준 것은 적지 않는다", f5b.Length == 0, f5b.Length == 0 ? "(출력 없음)" : f5b);

        Attr(Frame.Fix64(1, Me), BuffOp(Me, Buff(83, 9900, 0, 1, 6, Chip), 1));
        string f6 = Attr(Frame.Fix64(1, Me), BuffOp(Me, Buff(83, 9900, 0, 2, 6, Chip), 3));
        Check("FM7 칩 버프는 스택이 바뀔 때만", f6 == "[R?] 패니 칩 \"숫돌\" 스택 1→2", f6);
        Check("FM7e 창에서는 칩 이름 앞에 게임 칩 아이콘", raw.Count == 1 && raw[0].Contains(Palette.TextureIcon("UT_Relic_Chip", "")),
              raw.Count == 1 ? raw[0] : $"{raw.Count}줄");

        got.Clear();
        lg.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, Me));
        got.Clear();
        lg.OnFrame(new FrameHeader(Op.TriggerEvent, 0, 0, 0), Frame.Cat(Frame.Fix64(1, Me), Frame.Fix32(2, Swap),
            Frame.Msg(3, Frame.Cat(BitConverter.GetBytes(Me), BitConverter.GetBytes(Other)))));
        string ev1 = string.Join(" / ", got);
        Check("FM7c 이벤트 칸 발동은 이벤트 이름을 줄 앞에", ev1 == "[R?] 패니 이벤트 \"장점 교환\" → 루루", ev1);
        DateTime later = DateTime.UtcNow.AddSeconds(5);
        lg.Now = () => later;
        string ev2 = Attr(Frame.Fix64(1, Me), Cause(3, Swap), Hp(Other, 8, 4), Hp(Me, 4, 8));
        lg.Now = () => DateTime.UtcNow;
        Check("FM7d 이벤트 결과는 늦게 와도 발동 줄 아래에 이벤트 이름 없이", !ev2.Contains("이벤트") && ev2.Contains("루루 HP 4/10 -4"), ev2);

        var advanced = new List<LineKind>();
        lg.MirrorAdvance = (k, g, u) => advanced.Add(k);
        got.Clear();
        lg.OnFrame(new FrameHeader(Op.BattleUseCard, 0, 0, 0), Frame.Cat(Frame.Fix64(1, Me), Frame.Fix32(2, 77)));
        lg.MirrorAdvance = null;
        Check("FM7b PK에 카드를 내면 \"카드 제출\" 줄 없이 창 진행만", got.Count == 0 && advanced.SequenceEqual(new[] { LineKind.Submit }),
              got.Count == 0 ? string.Join(",", advanced) : string.Join(" / ", got));

        string f7 = Attr(Frame.Fix64(1, Me), Cause(7, 81), Hp(Me, 8, 9));
        Check("FM8 버프 원인은 버프 고유 번호로 이름을 찾는다", f7 == "[R?] 패니 HP 9/10 +1 (버프 \"카피 닌자\")", f7);
        Check("FM8b 원인 자리의 버프도 아이콘", raw.Count == 1 && raw[0].Contains("(" + copyIcon + ")"),
              raw.Count == 1 ? raw[0] : $"{raw.Count}줄");

        string f8c = Attr(Frame.Fix64(1, Me), Cause(7, 83), Hp(Me, 8, 9));
        Check("FM8c 이름 없는 칩 버프가 원인이면 버프 설정의 아이콘이 아니라 그 칩의 아이콘",
              f8c == "[R?] 패니 HP 9/10 +1 (버프 [숫돌])" && raw.Count == 1
              && raw[0].Contains("(" + Palette.TextureIcon("UT_Relic_Chip", "버프 [숫돌]") + ")"),
              raw.Count == 1 ? raw[0] : $"{raw.Count}줄");

        Attr(Frame.Fix64(1, Me), BuffOp(Me, Buff(84, 9901, 0, 0, 1, Steal), 1));
        string f8d = Attr(Frame.Fix64(1, Me), Cause(7, 84), Hp(Me, 8, 9));
        Check("FM8d 이름 없는 스킬 버프는 아이콘 없이 글자로",
              f8d == "[R?] 패니 HP 9/10 +1 (버프 [훔치기])" && raw.Count == 1 && !raw[0].Contains("UT_Relic_Other"),
              raw.Count == 1 ? raw[0] : $"{raw.Count}줄");

        string f8 = Attr(Frame.Fix64(1, Me), Cause(9, 0), Hp(Me, 8, 10));
        Check("FM9 0번 칸도 칸 이름으로", f8 == "[R?] 패니 HP 10/10 +2 (땅 \"체크 포인트\")", f8);

        string f9 = Attr(Frame.Fix64(1, Me), Cause(9, 5), Hp(Me, 10, 8));
        Check("FM10 번호가 있는 칸은 그대로", f9 == "[R?] 패니 HP 8/10 -2 (땅 \"재앙\")", f9);

        got.Clear();
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, Other), Cause(1, Steal), Gold(Me, 10, 6)));
        lg.OnFrame(new FrameHeader(Op.UpdateHeroAttr, 0, 0, 0), Frame.Cat(Frame.Fix64(1, Other), Cause(1, Steal), Gold(Other, 3, 7)));
        string f10 = string.Join(" / ", got);
        Check("FM11 상점 구매가 아닌 송금은 원인을 덧붙인다", f10 == "[R?] 패니 → 루루 골드 4 (송금, 스킬 \"훔치기\") [10→6, 3→7]", f10);

        string f11 = Attr(Frame.Fix64(1, Me), Cause(7, 0), Frame.Msg(4, Frame.Cat(Frame.Fix64(1, Other), Frame.Msg(6, Frame.Cat(
            Frame.Fix64(1, Other), Frame.Msg(2, Buff(84, 9901, 2, 0, 1, Taunt)), Frame.Varint(3, 1))))), Stat(Other, 5, 2));
        Check("FM12 원인이 \"버프\"뿐이면 함께 온 스킬 발동을 원인 자리로", f11 == "[R?] 패니 스킬 \"얕보지 마!\" 2턴 → 루루 DEF 2", f11);

        string f12 = Attr(Frame.Fix64(1, Other), Cause(7, 0), Hp(Other, 9, 8, kind: 5));
        Check("FM13 피해 종류 꼬리표는 원인과 한 괄호로", f12 == "[R?] 루루 HP 8/10 -1 (버프, 이벤트)", f12);

        string Dice(int value, int move)
        {
            got.Clear();
            lg.OnFrame(new FrameHeader(Op.ThrowDice, 0, 0, 0), Frame.Cat(Frame.Fix32(1, value), Frame.Fix32(2, move), Frame.Fix64(3, Me)));
            return string.Join(" / ", got);
        }
        string d1 = Dice(4, 4);
        Check("FM14 주사위 눈과 칸 수가 같으면 칸 수를 적지 않는다", d1 == "[R?] 패니 주사위 4", d1);
        string d2 = Dice(4, 6);
        Check("FM15 칸 수가 다르면 적는다", d2 == "[R?] 패니 주사위 4 → 6칸", d2);

        string LandBuff(long srcKind, long srcId)
        {
            lg.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, Me));
            got.Clear();
            // LandBuffsS2C {1: wrap{1:칸, 2:BuffArray{1: entry{2: Buff}}}}
            lg.OnFrame(new FrameHeader(Op.LandBuffs, 0, 0, 0), Frame.Msg(1, Frame.Cat(Frame.Fix32(1, 5),
                Frame.Msg(2, Frame.Msg(1, Frame.Msg(2, Buff(900 + srcKind, 9910, 0, 0, srcKind, srcId)))))));
            return string.Join(" / ", got);
        }
        string l1 = LandBuff(6, Chip);
        Check("FM16 칩이 놓은 땅 버프는 \"칩 효과\"로(예전에는 스킬 사용)", l1 == "[R?] 패니 칩 효과 \"숫돌\"", l1);
        string l2 = LandBuff(1, Steal);
        Check("FM17 스킬이 놓은 땅 버프는 스킬 이름까지", l2 == "[R?] 패니 스킬 사용 \"훔치기\"", l2);

        // MoveS2C {1: pid, 2: NodeIds(packed sfixed32), 3: End}
        string Walk(int cells, bool end, long upSn = 0)
        {
            got.Clear();
            var nodes = Frame.Cat(Enumerable.Range(1, cells).Select(i => BitConverter.GetBytes(i)).ToArray());
            lg.OnFrame(new FrameHeader(Op.Move, 0, upSn, 0),
                Frame.Cat(Frame.Fix64(1, Me), Frame.Msg(2, nodes), Frame.Varint(3, end ? 1UL : 0UL)));
            return string.Join(" / ", got);
        }
        lg.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, Me));
        Dice(4, 4);
        string w1 = Walk(2, false) + Walk(2, true);
        Check("FM18 주사위만큼 걸으면 이동 줄이 없다", w1.Length == 0, w1.Length == 0 ? "(출력 없음)" : w1);
        string w2 = Walk(3, true, upSn: 9);
        Check("FM19 내 요청의 메아리(UpSn≠0)는 세지 않는다", w2.Length == 0, w2.Length == 0 ? "(출력 없음)" : w2);
        Attr(Frame.Fix64(1, Me), Cause(17, Chip), Stat(Me, 4, 5));
        string w3 = Walk(2, true);
        Check("FM20 걷기가 끝난 뒤 덧붙은 경로는 추가 이동으로(원인 포함)", w3 == "[R?] 패니 추가 이동 2칸 → 총 6칸 (칩 \"숫돌\")", w3);
        string w4 = Walk(1, true);
        Check("FM21 또 덧붙으면 그만큼만", w4 == "[R?] 패니 추가 이동 1칸 → 총 7칸", w4);

        Console.WriteLine();
        Console.WriteLine("=== 창에서 합치기·아이콘 자르기 ===");
        string Overlay(params string[] raw)
        {
            var lines = new List<string>();
            foreach (string l in raw) AstralPartyBattleLog.UI.OverlayLines.Append(lines, l);
            return string.Join(" / ", lines.Select(Palette.Strip));
        }
        string Name(string n, string hex = "FF4646") => $"<color=#{hex}>{n}</color>";
        string dice = $"[R1] {Name("미미")} {Palette.Icon("move", "주사위 ")}10";
        string o1 = Overlay($"[R1] ▶ {Name("미미")}", dice);
        Check("OV1 창에서는 [R]을 빼고 차례 표시를 다음 줄 앞에", o1 == "▶ 미미 주사위 10", o1);
        string o2 = Overlay($"[R1] ▶ {Name("미미")}", $"[R1] {Name("코마치", "94FF46")} {Palette.Icon("move", "주사위 ")}3");
        Check("OV2 다른 사람 줄은 합치지 않는다", o2 == "▶ 미미 / 코마치 주사위 3", o2);
        string o3 = Overlay($"[R1] ▶ {Name("미미")} [기절]", dice);
        Check("OV3 꼬리표가 붙은 차례는 따로", o3 == "▶ 미미 [기절] / 미미 주사위 10", o3);
        string o4 = Overlay($"[R1] {Name("코마치", "94FF46")} 주사위 3", $"[R1] {Name("코마치", "94FF46")} {Palette.Icon("card", "카드 ")}-1 (손패 2)");
        Check("OV4 PK에 낸 카드의 손패 줄은 따로 남는다(앞 줄에 붙이지 않는다)", o4 == "코마치 주사위 3 / 코마치 카드 -1 (손패 2)", o4);
        string o5 = Overlay($"[R1] {Name("코마치", "94FF46")} 효과카드 \"폭탄\" → {Name("루루", "4386F4")}",
                            $"    {Name("코마치", "94FF46")} {Palette.Icon("card", "카드 ")}-1 (손패 3)", $"    {Name("루루", "4386F4")} HP 3/8 -5");
        Check("OV5 효과카드 뒤 제 손패 들여쓴 줄도", o5 == "코마치 효과카드 \"폭탄\" → 루루 (손패 3) /     루루 HP 3/8 -5", o5);
        string buff = "+버프 \"치명적 바이러스\" 2턴";
        string o6 = Overlay($"[R1] {Name("파파라", "4386F4")} {buff}", $"[R1] {Name("판다맨", "FFB346")} {buff}", $"[R1] {Name("미미")} +버프 \"치명적 바이러스\" 1턴");
        Check("OV6 같은 버프를 잇달아 받은 사람은 한 줄로", o6 == "파파라·판다맨 +버프 \"치명적 바이러스\" 2턴 / 미미 +버프 \"치명적 바이러스\" 1턴", o6);
        string o7 = Overlay($"[R1] {Name("파파라", "4386F4")} HP 9/10 -1", $"[R1] {Name("판다맨", "FFB346")} HP 9/10 -1");
        Check("OV7 버프가 아닌 같은 결과는 묶지 않는다", o7 == "파파라 HP 9/10 -1 / 판다맨 HP 9/10 -1", o7);

        var cut = AstralPartyBattleLog.UI.OverlayLines.SplitIcons($"{Name("미미")} <color=#D9A441>{Palette.Icon("coin", "골드 ")}18</color> +6");
        string c1 = string.Join(" | ", cut.Select(c => c.IsIcon ? $"[{c.Value}]" : c.Value));
        Check("OV8 색 태그 안의 아이콘은 조각마다 태그를 닫고 다시 연다",
              c1 == "<color=#FF4646>미미</color> <color=#D9A441></color> | [coin] | <color=#D9A441>18</color> +6", c1);

        string? fuiDir = Environment.GetEnvironmentVariable("BATTLELOG_FUI_DIR");
        if (fuiDir is null || !File.Exists(Path.Combine(fuiDir, "Common_fui.bytes")))
        {
            Console.WriteLine("  SKIP OV9 게임 UI 설명 파일 해석 (BATTLELOG_FUI_DIR 없음)");
        }
        else
        {
            var common = AstralPartyBattleLog.UI.FguiPackage.Read(File.ReadAllBytes(Path.Combine(fuiDir, "Common_fui.bytes")),
                new HashSet<string> { "血", "攻", "反击", "移动", "卡", "星币" });
            var fight = AstralPartyBattleLog.UI.FguiPackage.Read(File.ReadAllBytes(Path.Combine(fuiDir, "Fight_fui.bytes")),
                new HashSet<string> { "防御图标" });
            string Rect(Dictionary<string, AstralPartyBattleLog.UI.FguiPackage.Sprite> d, string n) =>
                d.TryGetValue(n, out var sp) ? $"{n}={sp.AtlasFile}:{sp.X},{sp.Y},{sp.W},{sp.H}" : $"{n}=없음";
            string f = string.Join(" ", new[] { Rect(common, "血"), Rect(common, "攻"), Rect(common, "反击"), Rect(common, "星币"), Rect(fight, "防御图标") });
            Check("OV9 게임 UI 설명 파일에서 아이콘 위치를 읽는다(파이썬 해석과 같은 값)",
                  f == "血=atlas0.png:379,1316,125,111 攻=atlas0.png:497,1699,122,122 反击=atlas0.png:621,1699,116,122 星币=atlas0.png:1174,1746,118,120 防御图标=atlas0.png:1341,1424,82,103", f);
        }

        Console.WriteLine();
        return _fail;
    }
}
