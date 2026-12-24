using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.UI;
using BepInEx.Logging;

// 타격 없는(약한) PK 창(W1~W10)과 창이 열릴 때 앞 사건을 내보내는 규칙(PS1~PS4).
static partial class Sched
{
    // 측정 4 일곱째 판: 타격 없는 캐릭터의 PK가 장부에 남아 뒤 PK 타격을 계속 소비했다.
    static void WeakWindow()
    {
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Window, false);
        Advance(0.001);
    }

    static void HitWindow(int instance)
    {
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: instance);
        Advance(0.001);
    }

    static void WeakWindowPk(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("p1", Pk, 1, 0, 0);
        OverlaySchedule.Line("p2", Pk, 2, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Expect("W1 타격 없는 창이 열려 있는 동안은 공개하지 않는다");
        Sig(ScreenSignal.Window, false);
        Advance(0.001);
        Expect("W1 창 꺼짐에 가장 오래된 PK 하나만 공개", "p1");
        WeakWindow();
        Expect("W1 연속 둘째 약한 창에 다음 PK", "p2");
        OverlaySchedule.Line("d", Dice, 3, 3, 3);
        Advance(0.5);
        Sig(ScreenSignal.DiceFace, false, 3);
        Advance(0.001);
        Expect("W1 뒤 주사위는 제 신호에", "d");
        OverlaySchedule.Line("p3", Pk, 4, 0, 0);
        HitWindow(1);
        Expect("W1 약한 창에 공개된 결과는 장부가 없어 다음 PK 타격이 바로 공개", "p3");

        Setup(log, signals: true);
        OverlaySchedule.Line("p1", Pk, 1, 0, 0);
        OverlaySchedule.Line("p2", Pk, 2, 0, 0);
        WeakWindow();
        Expect("W2 약한 창 꺼짐에 앞 PK", "p1");
        HitWindow(1);
        Expect("W2 다음 창의 타격은 다음 PK에", "p2");
        Sig(ScreenSignal.Window, false);
        OverlaySchedule.Line("p3", Pk, 3, 0, 0);
        HitWindow(2);
        Expect("W2 장부 소비 없이 다음 PK", "p3");

        Setup(log, signals: true);
        WeakWindow();
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        HitWindow(1);
        Expect("W3 결과 없는 약한 창은 뒤에 받은 결과를 미리 정산하지 않는다", "pk");

        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        Advance(60.1);
        Expect("W4 상한 공개(장부 등록)", "pk");
        WeakWindow();
        OverlaySchedule.Line("pk2", Pk, 2, 0, 0);
        HitWindow(1);
        Expect("W4 약한 창이 장부 항목을 정산하면 다음 타격은 소비되지 않는다", "pk2");
    }

    static void WeakWindowCounters(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        OverlaySchedule.Line("ctr", Pk, 2, 0, 1);
        HitWindow(1);
        Expect("W5 원래 PK", "pk");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Advance(7.0);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("W5 반격은 같은 창의 다음 타격", "ctr");
        Sig(ScreenSignal.Hit, false, instance: 2);
        Sig(ScreenSignal.Window, false);
        OverlaySchedule.Line("pk3", Pk, 3, 0, 0);
        HitWindow(3);
        Expect("W5 반격이 창을 따로 소비하지 않아 다음 PK는 제 타격에", "pk3");

        Setup(log, signals: true);
        OverlaySchedule.Line("ctr", Pk, 1, 0, 1);
        WeakWindow();
        OverlaySchedule.Line("pk", Pk, 2, 0, 0);
        HitWindow(1);
        Expect("W6 약한 창은 반격 결과를 정산하지 않는다 — 원래 PK 후보에서도 빠진다", "ctr", "pk");
    }

    static void WeakWindowOrder(ManualLogSource log)
    {
        // 측정 4 여덟째 판: 타격 없는 파파라 PK가 창 꺼짐 뒤 다음 주사위 신호까지 +8.2초 늦었다.
        Setup(log, signals: true);
        OverlaySchedule.Line("card", LineKind.Card, 1, 0, 0);
        OverlaySchedule.Line("eff", LineKind.Effect, 2, 0, 0);
        OverlaySchedule.Line("pk", Pk, 3, 0, 0);
        OverlaySchedule.Line("dmg", LineKind.Hit, 3, 0);
        OverlaySchedule.Line("after", LineKind.Effect, 4, 0, 0);
        Advance(0.1);
        Expect("W7 카드", "card");
        Sig(ScreenSignal.Window, true);
        Advance(1.0);
        Expect("W7 창이 열린 동안 앞 일반 줄은 모델 대기, PK·뒤 줄은 대기");
        Sig(ScreenSignal.Window, false);
        Advance(0.001);
        Expect("W7 창 꺼짐에 앞 일반 줄 → PK·피해 → 뒤 줄 순서로", "eff", "pk", "dmg", "after");

        Setup(log, signals: true);
        OverlaySchedule.Line("m", Dice, 1, 3, 0);
        OverlaySchedule.Line("pk", Pk, 2, 0, 0);
        OverlaySchedule.Line("card", LineKind.Card, 3, 0, 0);
        OverlaySchedule.Line("eff", LineKind.Effect, 4, 0, 0);
        WeakWindow();
        Expect("W8 앞 신호 대기 줄은 늦은 경로로 함께, 뒤 줄은 창 꺼짐부터 예약", "m", "pk", "card");
        Advance(2.8);
        Expect("W8 그다음 줄은 카드 연출 2.87초를 기다린다 (꺼짐+2.8)");
        Advance(0.1);
        Expect("W8 꺼짐+2.9", "eff");
    }

    static void WeakWindowLedger(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        HitWindow(1);
        Expect("W9 타격으로 공개", "pk");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Sig(ScreenSignal.Window, false);
        WeakWindow();
        Expect("W9 이미 공개된 결과는 약한 창이 다시 내보내지 않는다(weak-orphan)");
        OverlaySchedule.Line("p1", Pk, 2, 0, 0);
        OverlaySchedule.Line("d", Dice, 3, 4, 4);
        Advance(0.5);
        Sig(ScreenSignal.DiceFace, false, 4);
        Advance(0.001);
        Expect("W9 늦은 경로로 공개(장부 등록)", "p1", "d");
        WeakWindow();
        Expect("W9 약한 창은 장부 항목만 정산하고 아무것도 내보내지 않는다");
        OverlaySchedule.Line("p2", Pk, 4, 0, 0);
        HitWindow(2);
        Expect("W9 다음 PK는 제 타격에", "p2");

        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        OverlaySchedule.Line("ctr", Pk, 2, 0, 1);
        WeakWindow();
        Expect("W10 약한 창은 원래 PK만 공개하고 반격은 남긴다", "pk");
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Expect("W10 반격은 별도 약한 창의 결과가 아니다 — 다음 창이 열리면 화면이 지난 것이라 늦은 경로로 낸다", "ctr");
        Sig(ScreenSignal.Window, false);
        Advance(0.001);
        Expect("W10 그 창이 닫혀도 더 낼 것이 없다");
        OverlaySchedule.Line("pk2", Pk, 3, 0, 0);
        HitWindow(1);
        Expect("W10 다음 PK는 제 타격에", "pk2");
    }

    static void PkWindowPasses(ManualLogSource log)
    {
        // 2026-09-26 재생 기록: 신호 없는 몬스터 주사위가 몬스터와 부딪힌 PK의 타격까지 붙잡혀, 본인 카드 선택
        // 동안 +26초 늦었다. PK 창이 열리면 창보다 먼저 받은 앞 사건은 화면을 지났다.
        Setup(log, signals: true);
        OverlaySchedule.Line("m", Dice, 1, 10, 0);
        OverlaySchedule.Line("after", LineKind.Effect, 2, 0, 0);
        Advance(5.0);
        Expect("PS1 몬스터 주사위는 신호가 없어 기다린다");
        Sig(ScreenSignal.Window, true);
        Advance(0.001);
        Expect("PS1 PK 창이 열리면 결과가 아직 없어도 앞 몬스터 주사위를 늦은 경로로 낸다", "m", "after");
        Advance(20.0);
        OverlaySchedule.Line("pk", Pk, 3, 0, 0);
        OverlaySchedule.Line("dmg", LineKind.Hit, 3, 0);
        Advance(1.0);
        Expect("PS1 창보다 늦게 받은 PK 결과는 타격 전에는 내지 않는다");
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("PS1 PK는 제 타격에", "pk", "dmg");

        Setup(log, signals: true);
        OverlaySchedule.Line("m", Dice, 1, 7, 0);
        OverlaySchedule.Line("pk", Pk, 2, 0, 0);
        OverlaySchedule.Line("d", Dice, 3, 4, 4);
        Advance(3.0);
        Sig(ScreenSignal.Window, true);
        Advance(0.001);
        Expect("PS2 창 전에 받은 PK가 있으면 그 PK 앞 줄만 내고 PK와 그 뒤 주사위는 남긴다", "m");
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("PS2 PK는 제 타격에", "pk");
        Sig(ScreenSignal.DiceFace, false, 4);
        Advance(0.001);
        Expect("PS2 뒤 주사위는 제 신호에", "d");

        Setup(log, signals: true);
        OverlaySchedule.Line("old", Pk, 1, 0, 0);
        Advance(60.1);
        Expect("PS3 상한 공개(장부 등록)", "old");
        OverlaySchedule.Line("m", Dice, 2, 5, 0);
        Advance(1.0);
        Sig(ScreenSignal.Window, true);
        Advance(0.001);
        Expect("PS3 장부에 PK가 있으면 이 창이 그 PK 것일 수 있어 앞 줄을 풀지 않는다");

        Setup(log, signals: true);
        OverlaySchedule.Line("m1", Dice, 1, 5, 0);
        Advance(1.0);
        Sig(ScreenSignal.Window, true);
        OverlaySchedule.Line("m2", Dice, 2, 5, 0);
        Advance(0.001);
        Expect("PS4 창보다 늦게 받은 줄은 그 PK 뒤 사건일 수 있어 풀지 않는다", "m1");
    }
}
