using System;
using System.Collections.Generic;
using System.IO;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using BepInEx.Logging;

// 로거 앞뒤의 입출력: 소켓 프레임(H1, H2), 로그 파일 스레드(F1~F3), 릴리스 알림 인덱스(U1~U5).
partial class Program
{
    static int RunFrameHeaders()
    {
        int fails = 0;
        Console.WriteLine();
        Console.WriteLine("=== 프레임 헤더 ===");
        var rs = new FrameReassembler();
        byte[] fr = new byte[35 + 3];
        fr[3] = 3;                                    // LENGTH = 3
        fr[12] = 0x04; fr[13] = 0x10;                 // CMDID = 1040
        long up = 0x0102030405060708, down = 0x7F00000000000042;
        for (int i = 0; i < 8; i++) { fr[17 + i] = (byte)(up >> (56 - 8 * i)); fr[25 + i] = (byte)(down >> (56 - 8 * i)); }
        fr[33] = 0xFF; fr[34] = 0xFE;                 // ERR = -2
        rs.Append(fr, 0, 20);
        bool none = !rs.TryDequeue(out _, out _);
        rs.Append(fr, 20, fr.Length - 20);
        bool hgot = rs.TryDequeue(out FrameHeader fh, out byte[] fb);
        bool hok = none && hgot && fh.CmdId == 1040 && fh.ErrId == -2 && fh.UpSn == up && fh.DownSn == down && fb.Length == 3;
        Console.WriteLine($"  {(hok ? "OK  " : "FAIL")} H1 cmd={fh.CmdId} err={fh.ErrId} up=0x{fh.UpSn:X} down=0x{fh.DownSn:X} len={fb.Length}");
        if (!hok) fails++;

        var reasm = new FrameReassembler();
        reasm.Append(fr, 0, 20);
        bool fp0 = !reasm.TryDequeue(out _, out _) && !reasm.Produced;
        reasm.Append(fr, 20, fr.Length - 20);
        bool fp1 = reasm.TryDequeue(out _, out _) && reasm.Produced;
        var httpStream = new FrameReassembler();
        byte[] httpBytes = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n");
        httpStream.Append(httpBytes, 0, httpBytes.Length);
        bool fp2 = !httpStream.TryDequeue(out _, out _) && httpStream.Rejected && !httpStream.Produced;
        bool fpok = fp0 && fp1 && fp2;
        Console.WriteLine($"  {(fpok ? "OK  " : "FAIL")} H2 프레임을 낸 스트림만 게임 소켓으로 표시한다: {fp0}/{fp1}/{fp2}");
        if (!fpok) fails++;
        return fails;
    }

    static int RunFileRecord(ManualLogSource log, NameTable names, string dir)
    {
        int fails = 0;
        Console.WriteLine();
        Console.WriteLine("=== 파일 기록 (전용 스레드) ===");
        string file = Path.Combine(dir, "battle-log-test.txt");
        File.WriteAllText(file, "지난 판 내용\n");
        var fl = new BattleLogger(log, file, false, new HashSet<int>(), false, true, names);
        fl.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 1));            // 줄 1
        fl.OnFrame(new FrameHeader(Op.StartGame, 0, 0, 0), Array.Empty<byte>());                  // 새 판 → 비우기
        fl.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 2));            // 줄 2
        for (int i = 0; i < 500; i++) fl.OnFrame(new FrameHeader(Op.ThrowDice, 0, 0, 0), Frame.Cat(Frame.Fix32(1, 3), Frame.Fix64(3, 2)));
        fl.Close();
        string[] got = File.ReadAllLines(file);
        // 새 판은 명단 번호도 다시 매기므로 줄 2의 대상이 ?1이다. 비우기 전의 줄 1이 남았다면 차례 줄이 둘이 된다.
        bool clean = got.Length == 501 && got[0].EndsWith("[R?] ▶ ?1")
                     && Array.FindAll(got, l => l.Contains("▶ ")).Length == 1 && !Array.Exists(got, l => l.Contains("지난 판"));
        bool stamped = Array.TrueForAll(got, l => l.Length > 13 && l[2] == ':' && l[12] == ' ');
        Console.WriteLine($"  {(clean ? "OK  " : "FAIL")} F1 비우기 뒤의 줄만 남고 순서 유지 ({got.Length}줄, 첫 줄: {got[0]})");
        Console.WriteLine($"  {(stamped ? "OK  " : "FAIL")} F2 모든 줄에 시각이 찍힘");
        if (!clean) fails++;
        if (!stamped) fails++;
        fl.OnFrame(new FrameHeader(Op.ActionStartNotify, 0, 0, 0), Frame.Fix64(1, 3));   // 닫은 뒤: 예외 없이 무시
        Console.WriteLine("  OK   F3 닫은 뒤 넣어도 예외 없음");
        return fails;
    }

    static int RunReleaseIndex()
    {
        int fails = 0;
        Console.WriteLine();
        Console.WriteLine("=== 릴리스 알림 인덱스 ===");
        string Index(string version, string? url = null, int schema = 1, string sha = "ab12", long size = 1) =>
            $"{{\"schemaVersion\":{schema},\"version\":\"{version}\",\"downloadUrl\":\""
            + (url ?? $"https://github.com/{AstralParty.Updater.Product.Repository}/releases/download/v{version}/AstralPartyBattleLog-v{version}.zip")
            + $"\",\"sha256\":\"{(sha == "ab12" ? new string('a', 64) : sha)}\",\"size\":{size}}}";
        var running = new Version(0, 3, 2, 0);
        string Verdict(string json)
        {
            try { return AstralParty.Updater.ReleaseIndex.Newer(System.Text.Encoding.UTF8.GetBytes(json), running)?.Version ?? "같거나 이전"; }
            catch (InvalidDataException e) { return $"무시: {e.Message}"; }
        }
        void ExpectRelease(string label, string json, string want)
        {
            string got = Verdict(json);
            bool ok = got == want;
            Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} {label}: {got}");
            if (!ok) fails++;
        }
        ExpectRelease("U1 더 새 버전이면 알림", Index("0.3.3"), "0.3.3");
        ExpectRelease("U2 같은 버전(어셈블리 0.3.2.0)이면 알리지 않음", Index("0.3.2"), "같거나 이전");
        ExpectRelease("U3 다른 주소를 가리키면 무시", Index("0.4.0", url: "https://example.com/x.zip"), "무시: unexpected download url");
        ExpectRelease("U4 모르는 스키마는 무시", Index("0.4.0", schema: 2), "무시: unknown index schema");
        ExpectRelease("U5 해시 형식이 틀리면 무시", Index("0.4.0", sha: "zz"), "무시: bad package digest");
        return fails;
    }
}
