using System;
using System.IO;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.UI;
using BepInEx.Logging;

// battle-log.txt 기록 시점(F4~F7)과 파일 시계 도우미.
static partial class Sched
{
    static readonly System.Text.RegularExpressions.Regex ShownLine =
        new(@"^\d\d:\d\d:\d\d\.\d{3} \(수신 \d\d:\d\d:\d\d\.\d{3}\) (.+)$");
    static readonly System.Text.RegularExpressions.Regex UnshownLine =
        new(@"^미표시 \(수신 \d\d:\d\d:\d\d\.\d{3}\) (.+)$");

    static string? Body(System.Text.RegularExpressions.Regex shape, string line) =>
        shape.Match(line) is { Success: true } m ? m.Groups[1].Value : null;

    static long _fileUs;

    // 파일을 닫고 읽은 뒤에 보류 줄을 비우므로, 끝까지 보류된 줄은 돌려준 내용에 없다.
    static string[] WithFileClock(string path, Action<LogFileWriter> body)
    {
        File.WriteAllText(path, "");
        var writer = new LogFileWriter(path, _ => { });
        Func<long> real = OverlaySchedule.FileClockUs;
        _fileUs = 0;
        OverlaySchedule.FileClockUs = () => _fileUs;
        try
        {
            body(writer);
            writer.Close();
            return File.ReadAllLines(path);
        }
        finally
        {
            writer.Close();
            OverlaySchedule.FileClockUs = real;
            OverlaySchedule.FlushFile();
            OverlaySchedule.AttachFile(null);
            Out.Clear();
        }
    }

    // battle-log.txt가 받은 즉시가 아니라 오버레이에 나간 순서·시각으로 쓰이는지.
    public static int FileTiming(string file)
    {
        var log = new ManualLogSource("file-sync");
        int fail = 0;
        void Check(string label, bool ok)
        {
            Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} {label}");
            if (!ok) fail++;
        }

        File.WriteAllText(file, "지난 판 내용\n");
        var writer = new LogFileWriter(file, _ => { });
        Setup(log);
        OverlaySchedule.AttachFile(writer);

        OverlaySchedule.Line("old", LineKind.Immediate, 1, 0);
        Advance(0.01);
        OverlaySchedule.Reset();
        Advance(0.01);
        Out.Clear();
        OverlaySchedule.Line("atk", LineKind.Attack, 2, 0);
        Advance(1.0);
        bool heldOnScreen = Out.Count == 0;
        Advance(4.0);
        OverlaySchedule.Page(2, 9);
        Advance(10.0);
        OverlaySchedule.Line("left", LineKind.Attack, 3, 0);
        Advance(0.1);
        OverlaySchedule.Discard();
        Advance(0.1);
        OverlaySchedule.Line("exit", LineKind.Attack, 4, 0);
        Advance(0.1);
        OverlaySchedule.FlushFile();
        OverlaySchedule.AttachFile(null);
        writer.Close();
        Out.Clear();

        string[] got = File.ReadAllLines(file);
        Check($"F4 새 판 비우기는 큐 순서대로 — 지난 판 줄이 남지 않음 ({got.Length}줄)",
              got.Length == 4 && !Array.Exists(got, l => l.Contains("지난 판") || l.EndsWith(" old")));
        Check($"F5 출력된 줄과 라운드 구분선은 출력 시각과 수신 시각을 함께 적음: {(got.Length > 1 ? got[1] : "")}",
              heldOnScreen && got.Length == 4 && Body(ShownLine, got[0]) == "atk"
              && System.Text.RegularExpressions.Regex.IsMatch(Body(ShownLine, got[1]) ?? "", "^─+ Round 2 ─+$"));
        Check("F6 판을 나가 버려진 줄과 종료 때 대기 중인 줄은 미표시로 남음",
              got.Length == 4 && Body(UnshownLine, got[2]) == "left" && Body(UnshownLine, got[3]) == "exit");

        string[] stalled = WithFileClock(file + ".stall", stallWriter =>
        {
            Setup(log);
            OverlaySchedule.AttachFile(stallWriter);
            OverlaySchedule.Line("OLD", LineKind.Attack, 1, 0);
            _fileUs = 75_000_000;
            OverlaySchedule.Line("YOUNG", LineKind.Attack, 2, 0);
            _fileUs = 130_000_000;
            OverlaySchedule.Line("NEW", LineKind.Attack, 3, 0);
        });
        Check($"F7 펌프가 60초 넘게 멈춰도 130초 된 줄만 미표시로 쓰고 55초 된 줄은 보류한다 ({string.Join(" | ", stalled)})",
              stalled.Length == 1 && stalled[0].StartsWith("미표시 (수신 ") && stalled[0].EndsWith(" OLD"));
        return fail;
    }
}
