using System;
using System.Collections.Generic;
using AstralPartyBattleLog.UI;
using BepInEx.Logging;

// 순차 재생 큐 검증. 시계는 Tick으로 직접 돌린다 (1틱 = 인자로 준 초).
static partial class Sched
{
    static readonly List<string> Out = new();
    static int _fail;

    static void Pump() => OverlaySchedule.Pump(
        s => Out.Add(s), r => Out.Add($"<page {r}>"), () => Out.Add("<clear>"));

    static void Advance(double seconds, float speed = 1f)
    {
        OverlaySchedule.Tick((float)seconds, 0f, speed);
        Pump();
    }

    static void Expect(string label, params string[] want)
    {
        bool ok = Out.Count == want.Length;
        for (int i = 0; ok && i < want.Length; i++) ok = Out[i] == want[i];
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} {label}: [{string.Join(", ", Out)}]");
        if (!ok) { _fail++; Console.WriteLine($"       기대: [{string.Join(", ", want)}]"); }
        Out.Clear();
    }

    static void Sig(ScreenSignal kind, bool on, int pip = 0, int instance = 0) =>
        OverlaySchedule.Screen(kind, pip, on, (IntPtr)instance);

    // 게임은 차례 배너를 2초 띄운다. 두 번 보여 주면 인스턴스 7을 배너로 배운다.
    static void LearnBanner()
    {
        for (int i = 0; i < 2; i++)
        {
            // 실게임처럼 다른 팁(8)이 함께 켜져 1.9초 뒤 먼저 꺼진다.
            Sig(ScreenSignal.TopTip, true, instance: 7);
            Sig(ScreenSignal.TopTip, true, instance: 8);
            Advance(1.9);
            Sig(ScreenSignal.TopTip, false, instance: 8);
            Advance(0.1);
            Sig(ScreenSignal.TopTip, false, instance: 7);
            Advance(0.1);
        }
        Out.Clear();
    }

    static void Setup(ManualLogSource log, bool enabled = true, int maxLagMs = 60000, bool signals = false)
    {
        OverlaySchedule.Init(log, enabled, maxLagMs, false);
        OverlaySchedule.Discard();
        OverlaySchedule.ForgetBanner();
        if (!signals) OverlaySchedule.FallBackToModel();
        Advance(0.001);
        Out.Clear();
    }

    public static int Run()
    {
        var log = new ManualLogSource("sched");

        RunModel(log);
        RunScreenSignals(log);
        RunQueueRules(log);

        Console.WriteLine(_fail == 0 ? "=== 전부 통과 ===" : $"=== 실패 {_fail}건 ===");
        return _fail;
    }
}
