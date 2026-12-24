using System;
using System.Collections.Generic;
using System.IO;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using BepInEx.Logging;

// 빠른 대화와 지도 마커(M1~M11).
partial class Program
{
    static int RunChat(ManualLogSource log, string dir)
    {
        int fails = 0;
        Console.WriteLine();
        Console.WriteLine("=== 빠른 대화 / 마커 ===");
        string chatPath = Path.Combine(dir, "names-chat.tsv");
        File.WriteAllText(chatPath, "card\t42\t폭탄\ncardtype\t42\tAttack\nchat\t10001\t준비!\n"
            + "chat\t40010\t스킬 준비 완료!\nchat\t40011\t스킬 쿨타임 {0}턴 남았어\n"
            + "chat\t40021\t{0}의 스킬 준비 완료!\nchat\t40022\t{0}의 스킬 쿨타임 {1}턴 남았어\n"
            + "chatmark\t40002\t이쪽으로 이동해!\nchatmark\t40018\t나 {0} 있어\nchatmark\t40099\t{0} 새 마커 {1}\n"
            + "chat\t40015\t{0} 미션을 먼저 하자\nmission\t321220\t죄많은 찻주전자 처치\n"
            + "chatmark\t40030\t진행도 {0}의 {1} 주의해!\neventcard\t32133\t잠복\n",
            new System.Text.UTF8Encoding(false));
        var chatNames = NameTable.Load(chatPath, _ => { });
        var said = new List<string>();
        var cl = new BattleLogger(log, null, false, new HashSet<int>(), false, true, chatNames);
        cl.Mirror = (s, k, g, u, _) => said.Add($"{k} {Palette.Strip(s)}");
        byte[] Str(int f, string s) => Frame.Msg(f, System.Text.Encoding.UTF8.GetBytes(s));
        void Marker(long pid, string msg) =>
            cl.OnFrame(new FrameHeader(Op.ChatMapMarkers, 0, 0, 0), Frame.Cat(Frame.Fix64(1, pid), Str(2, msg)));
        void ExpectChat(string label, string want)
        {
            bool ok = want.Length == 0 ? said.Count == 0 : said.Count == 1 && said[0] == want;
            Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} {label}: {(said.Count > 0 ? string.Join(" | ", said) : "(출력 없음)")}");
            if (!ok) fails++;
            said.Clear();
        }

        cl.OnFrame(new FrameHeader(Op.RoomShortChat, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 5), Frame.Fix32(2, 10001)));
        ExpectChat("M1 빠른 대화", "Immediate [R?] ?1 빠른 대화: \"준비!\"");
        Marker(5, "3, 40002, 17");
        ExpectChat("M2 땅 마커", "Immediate [R?] ?1 마커: 이쪽으로 이동해! (17번 칸)");
        Marker(5, "10, 6, 40008");
        ExpectChat("M3 같은 팀 지목", "Immediate [R?] ?1 -> ?2 치유 예정");
        Marker(5, "10, 5, 40017");
        ExpectChat("M4 나 자신 지목", "Immediate [R?] ?1 카드 요청");
        Marker(5, "10, 6, 40099");
        ExpectChat("M5 표에 없는 마커는 게임 대사", "Immediate [R?] ?1 마커: ?2 새 마커 {1}");
        Marker(5, "8, 42");
        ExpectChat("M6 카드 공유", "Immediate [R?] ?1 공유: 나 \"폭탄\" 있어");
        Marker(5, "9, 2");
        ExpectChat("M7 스킬 쿨타임 공유", "Immediate [R?] ?1 공유: 스킬 쿨타임 2턴 남았어");
        Marker(5, "9, 0");
        ExpectChat("M8 스킬 준비 공유", "Immediate [R?] ?1 공유: 스킬 준비 완료!");
        Marker(5, "9, 5, 3");
        ExpectChat("M8a 새 형식: 자기 스킬 쿨타임", "Immediate [R?] ?1 공유: 스킬 쿨타임 3턴 남았어");
        Marker(5, "9, 6, 0");
        ExpectChat("M8b 새 형식: 다른 플레이어 스킬 준비", "Immediate [R?] ?1 공유: ?2의 스킬 준비 완료!");
        Marker(5, "9, 2233445, 2");
        ExpectChat("M8c 새 형식: 대상 uid를 숫자로 남기지 않음", "Immediate [R?] ?1 공유: ?3의 스킬 쿨타임 2턴 남았어");
        Marker(5, "99, 1");
        ExpectChat("M9 모르는 종류는 남기지 않음", "");
        Marker(5, "7, 321220");
        ExpectChat("M9a 임무 공유는 임무 제목", "Immediate [R?] ?1 공유: \"죄많은 찻주전자 처치\" 미션을 먼저 하자");
        Marker(5, "7, 999999");
        ExpectChat("M9b 이름표에 없는 임무는 id", "Immediate [R?] ?1 공유: #999999 미션을 먼저 하자");
        Marker(5, "6, 40030, 7, 32133|");
        ExpectChat("M9c 이벤트 카드 공유는 카드 이름, 빈 칸은 버린다", "Immediate [R?] ?1 공유: 진행도 7의 \"잠복\" 주의해!");
        Marker(5, "6, 40030, 7, 32133|40000");
        ExpectChat("M9d 이름표에 없는 이벤트 카드는 id", "Immediate [R?] ?1 공유: 진행도 7의 \"잠복\" & #40000 주의해!");
        var muted = new BattleLogger(log, null, false, new HashSet<int>(), false, true, chatNames) { LogChat = false };
        muted.Mirror = (s, k, g, u, _) => said.Add(s);
        muted.OnFrame(new FrameHeader(Op.RoomShortChat, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 5), Frame.Fix32(2, 10001)));
        ExpectChat("M10 LogChat=false면 남기지 않음", "");

        var diagLog = new ManualLogSource("chat-diag");
        var diag = new List<string>();
        diagLog.LogEvent += (_, e) => diag.Add(e.Data?.ToString() ?? "");
        var dl2 = new BattleLogger(diagLog, null, false, new HashSet<int>(), false, true, chatNames);
        dl2.OnFrame(new FrameHeader(Op.ChatMapMarkers, 0, 0, 0), Frame.Cat(Frame.Fix64(1, 1451909), Str(2, "99,2233445,40002")));
        string unhandled = diag.Find(l => l.Contains("unhandled marker")) ?? "";
        bool m11 = unhandled.Contains("from ?1") && unhandled.Contains("40002")
                   && !unhandled.Contains("1451909") && !unhandled.Contains("2233445");
        Console.WriteLine($"  {(m11 ? "OK  " : "FAIL")} M11 처리 못 한 마커 진단에 계정 uid를 남기지 않음: {unhandled}");
        if (!m11) fails++;
        return fails;
    }
}
