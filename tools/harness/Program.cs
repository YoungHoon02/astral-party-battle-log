using System;
using System.IO;
using AstralPartyBattleLog.Log;
using BepInEx.Logging;

partial class Program
{
    static void Main(string[] args)
    {
        // 재생 기록 검증용 자식 프로세스 모드(sched / scenario / replay). 사람이 직접 재생할 때도 쓴다:
        //   harness replay <기록.jsonl> [--lenient]
        //   harness compare <기록.jsonl>   (다른 스케줄러 버전의 기록에 현재 규칙을 돌려 공개 시각 차이를 본다)
        if (args.Length > 0) Environment.Exit(ReplayTests.ChildMain(args));

        string dir = Path.GetTempPath() + "apbl-h";
        Directory.CreateDirectory(dir);
        string namesPath = Path.Combine(dir, "names.tsv");
        File.WriteAllText(namesPath, "skill\t777\t훔치기\ncard\t42\t폭탄\ncard\t43\t질주 버섯\ncardtype\t43\tBuild\nbuff\t4200\t폭탄\nbuff\t4300\t광폭\nbuff\t10006\t【표식】\n"
            + "monster\t3187\t도둑\nmonster\t3190\t타락한 봉황\nmonster\t3191\t마법 찻주전자\n"
            + "character\t1001\t패니\ncharacter\t1002\t루루\n", new System.Text.UTF8Encoding(false));
        var names = NameTable.Load(namesPath, _ => { });

        var log = new ManualLogSource("h");
        int fails = 0;
        fails += RunEffects(log, names);
        fails += RunRoster(log, names, dir, namesPath);
        fails += Sched.Run();
        fails += RunFrameHeaders();
        fails += RunNameConfig();
        fails += RunChat(log, dir);
        fails += RunFileRecord(log, names, dir);
        fails += Sched.FileTiming(Path.Combine(dir, "battle-log-sync.txt"));
        fails += RunReleaseIndex();

        fails += HandTests.Run(dir);
        fails += FormatTests.Run(dir);
        fails += QueueTests.Run();
        fails += HealthTests.Run();
        fails += ReplayTests.Run(dir);
        Environment.Exit(fails);
    }
}
