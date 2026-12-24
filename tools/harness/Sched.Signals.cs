using System;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using AstralPartyBattleLog.UI;
using BepInEx.Logging;

// 화면 신호 공개: 묶음 순서와 주사위·동기화·지연 상한·모델 복귀. PK 타격은 Sched.Signals.Pk.cs,
// 약한 창·창 통과는 Sched.Signals.Windows.cs, 라운드·차례는 Sched.Signals.Turns.cs.
static partial class Sched
{
    const LineKind Dice = LineKind.Dice, Pk = LineKind.Attack;

    // docs/SIGNAL-GATING.md 6절 검증 계획
    static void RunScreenSignals(ManualLogSource log)
    {
        Console.WriteLine("=== 화면 신호 공개 ===");

        SignalDiceFaces(log);
        SignalPkHits(log);
        SignalCounters(log);
        SignalPkWindows(log);
        SignalWaitLimits(log);
        SignalMissedHitOff(log);
        SignalDoubleDice(log);
        SignalCounterPastSync(log);
        WeakWindowPk(log);
        WeakWindowCounters(log);
        WeakWindowOrder(log);
        WeakWindowLedger(log);
        PkWindowPasses(log);
        SignalFallback(log);
        SignalPullsModel(log);
        RoundTips(log);
        TurnBanners(log);

        RunLoggerTags(log);
        RunPkSplit(log);
        RunQueueRefs(log);

        SignalHookFailure(log);
    }

    static void SignalDiceFaces(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("d1", Dice, 1, 3, 6);
        OverlaySchedule.Line("d2", Dice, 2, 3, 6);
        Advance(1.0);
        Expect("G1 신호 전에는 주사위를 공개하지 않는다");
        Sig(ScreenSignal.DiceFace, false, 6);
        Advance(0.001);
        Expect("G1 같은 눈 첫 신호", "d1");
        Advance(1.0);
        Sig(ScreenSignal.DiceFace, false, 6);
        Advance(0.001);
        Expect("G1 같은 눈 둘째 신호", "d2");

        Setup(log, signals: true);
        OverlaySchedule.Line("d1", Dice, 1, 3, 3);
        OverlaySchedule.Line("d2", Dice, 2, 5, 5);
        Advance(0.5);
        Sig(ScreenSignal.DiceFace, false, 5);
        Advance(0.001);
        Expect("G2 앞 주사위 신호가 빠지면 뒤 신호에 함께 공개", "d1", "d2");
        OverlaySchedule.Line("d3", Dice, 3, 3, 3);
        Advance(0.5);
        Sig(ScreenSignal.DiceFace, false, 3);
        Advance(0.001);
        Expect("G2 늦게 온 앞 신호는 장부에서 소비되어 다음 주사위를 공개하지 않는다");
        Sig(ScreenSignal.DiceFace, false, 3);
        Advance(0.001);
        Expect("G2 제 신호", "d3");
    }

    static void SignalWaitLimits(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("d", Dice, 1, 2, 2);
        Advance(0.1);
        OverlaySchedule.Sync(Op.TimeWasting, 9);
        OverlaySchedule.Sync(Op.TimeWasting, 14);
        OverlaySchedule.Sync(5036, 14);
        Advance(1.0);
        Expect("G12 동기화는 신호 대기 주사위를 내보내지 않는다");
        Sig(ScreenSignal.DiceFace, false, 2);
        Advance(0.001);
        Expect("G12 신호", "d");

        Setup(log, maxLagMs: 1000, signals: true);
        OverlaySchedule.Line("d", Dice, 1, 6, 6);
        OverlaySchedule.Line("turn", LineKind.Turn, 2, 0);
        OverlaySchedule.Sync(Op.TimeWasting, 14);
        OverlaySchedule.Line("card", LineKind.Card, 3, 0);
        OverlaySchedule.Line("eff", LineKind.Effect, 4, 0);
        Advance(10.0);
        Expect("G13 주사위 장벽 뒤 줄은 보류");
        Sig(ScreenSignal.DiceFace, false, 6);
        Advance(0.001);
        Expect("G13 주사위만 공개", "d");
        Advance(1.5);
        Expect("G13 뒤 줄은 앵커(신호+1.56초) 전에는 안 뜬다 — 동기화·지연 상한도 못 당긴다 (t=11.50)");
        Advance(0.1);
        Expect("G13 앵커에서 재예약 (t=11.60)", "turn", "card");
        Advance(0.9);
        Expect("G13 한꺼번에 몰리지 않는다 (t=12.50)");
        Advance(0.1);
        Expect("G13 지연 상한(1초)은 수신이 아니라 앵커부터 센다 (t=12.60)", "eff");

        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        Advance(59.9);
        Expect("G14 상한 전");
        Advance(0.2);
        Expect("G14 상한 60초에 공개(장부 등록)", "pk");
        OverlaySchedule.Line("pk2", Pk, 2, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("G14 상한 공개 뒤 늦은 타격은 장부에서 소비");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Sig(ScreenSignal.Window, false);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("G14 다음 PK는 제 타격에", "pk2");

        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(1.0);
        OverlaySchedule.Discard();
        Advance(0.001);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Sig(ScreenSignal.Hit, false, instance: 1);
        Advance(0.001);
        Expect("G15 이탈하면 대기 줄·창을 버린다");
        OverlaySchedule.Line("pk2", Pk, 2, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("G15 새 세대는 정상", "pk2");
    }

    static void SignalDoubleDice(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("single", Dice, 1, 5, 5);
        OverlaySchedule.Line("double", Dice, 2, 7, 205);
        Advance(1.0);
        Sig(ScreenSignal.DiceFace, false, 5);
        Advance(0.001);
        Expect("G18 같은 눈은 수신 순서상 앞의 한 개짜리 주사위가 먼저", "single");
        Advance(1.0);
        Sig(ScreenSignal.DiceFace, false, 5);
        Sig(ScreenSignal.DiceFace, false, 2);
        Advance(0.001);
        Expect("G18 두 개 주사위(5+2)는 두 눈이 모두 꺼지면 공개", "double");

        Setup(log, signals: true);
        OverlaySchedule.Line("double", Dice, 1, 7, 205);
        OverlaySchedule.Line("after", Dice, 2, 4, 4);
        Advance(0.5);
        Sig(ScreenSignal.DiceFace, false, 5);
        Advance(0.001);
        Expect("G18 눈 하나만 꺼진 두 개 주사위는 기다린다");
        Sig(ScreenSignal.DiceFace, false, 4);
        Advance(0.001);
        Expect("G18 뒤 주사위 신호가 오면 늦은 경로로 함께", "double", "after");
        OverlaySchedule.Line("next", Dice, 3, 2, 2);
        Advance(0.5);
        Sig(ScreenSignal.DiceFace, false, 2);
        Advance(0.001);
        Expect("G18 못 받은 눈(2)은 장부에 남아 늦은 신호를 소비한다");
        Sig(ScreenSignal.DiceFace, false, 2);
        Advance(0.001);
        Expect("G18 제 신호", "next");
    }

    static void SignalFallback(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("d", Dice, 1, 3, 3);
        OverlaySchedule.Line("card", LineKind.Card, 2, 0, 0);
        Advance(1.0);
        Expect("G21 신호 대기 중");
        OverlaySchedule.FallBackToModel();
        Advance(0.55);
        Expect("G21 신호가 끊기면 대기 줄을 모델 예약으로 넘긴다 (t=1.55)");
        Advance(0.1);
        Expect("G21 쉬는 화면 주사위 1.60초", "d");
        Advance(1.1);
        Expect("G21 뒤 줄은 주사위 연출 뒤 (t=2.75)", "card");
        Sig(ScreenSignal.DiceFace, false, 3);
        OverlaySchedule.Line("d2", Dice, 3, 3, 3);
        Advance(2.7);
        Expect("G21 이후 신호는 무시하고 카드 연출 뒤까지 기다린다 (t=5.45)");
        Advance(0.2);
        Expect("G21 모델 예약 (t=5.65)", "d2");
    }

    static void SignalPullsModel(ManualLogSource log)
    {
        // 측정 4 여덟째 판: 신호를 받은 주사위가 앞 일반 줄의 모델 대기(카드 2.87초) 뒤에 나왔다.
        Setup(log, signals: true);
        OverlaySchedule.Line("card", LineKind.Card, 1, 0, 0);
        OverlaySchedule.Line("eff", LineKind.Effect, 2, 0, 0);
        OverlaySchedule.Line("d", Dice, 3, 3, 3);
        Advance(0.1);
        Expect("G22 카드", "card");
        Advance(1.1);
        Sig(ScreenSignal.DiceFace, false, 3);
        Advance(0.001);
        Expect("G22 뒤 주사위 신호가 오면 앞 일반 줄의 모델 대기를 풀고 함께 (t=1.2)", "eff", "d");
        OverlaySchedule.Line("after", LineKind.Effect, 4, 0, 0);
        Advance(1.5);
        Expect("G22 뒤 줄은 여전히 앵커(신호+1.56초) 전에는 안 뜬다 (t=2.7)");
        Advance(0.1);
        Expect("G22 앵커 뒤 (t=2.8)", "after");

        Setup(log, signals: true);
        OverlaySchedule.Line("card", LineKind.Card, 1, 0, 0);
        OverlaySchedule.Line("eff", LineKind.Effect, 2, 0, 0);
        OverlaySchedule.Line("m", Dice, 3, 3, 0);
        OverlaySchedule.Line("d", Dice, 4, 3, 5);
        Advance(1.2);
        Expect("G23 카드", "card");
        Sig(ScreenSignal.DiceFace, false, 5);
        Advance(0.001);
        Expect("G23 늦은 경로로 풀린 줄도 뒤 신호 앞이면 함께", "eff", "m", "d");

        Setup(log, signals: true);
        OverlaySchedule.Line("card", LineKind.Card, 1, 0, 0);
        OverlaySchedule.Line("eff", LineKind.Effect, 2, 0, 0);
        OverlaySchedule.Line("m", Dice, 3, 3, 0);
        Advance(60.1);
        Expect("G24 상한 공개는 화면 위치를 모르므로 앞 줄을 당기지 않는다 — 앞 줄은 모델대로 먼저", "card", "eff", "m");
    }

    static void SignalHookFailure(ManualLogSource log)
    {
        Setup(log, signals: false);
        OverlaySchedule.Line("d", Dice, 1, 3, 3);
        Advance(1.55);
        Expect("G16 후킹 실패로 모델로 돌아가면 기존 모델(쉬는 화면 1.60초)");
        Advance(0.1);
        Expect("G16 t=1.65", "d");
    }
}
