using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.UI;
using BepInEx.Logging;

// PK 줄을 타격 신호에 공개하는 규칙(G3~G11, G17, G19, G20).
static partial class Sched
{
    static void SignalPkHits(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        OverlaySchedule.Line("dmg", LineKind.Hit, 1, 0);
        OverlaySchedule.Line("after", LineKind.Effect, 2, 0);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Sig(ScreenSignal.Hit, true, instance: 3);
        Advance(0.001);
        Expect("G3 연타(겹친 인스턴스 3개)는 스트라이크 하나, 피해 줄은 함께", "pk", "dmg");
        Advance(1.0);
        Expect("G3 뒤 줄은 창 꺼짐까지 기다린다");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Sig(ScreenSignal.Hit, false, instance: 2);
        Sig(ScreenSignal.Hit, false, instance: 3);
        Sig(ScreenSignal.Window, false);
        Advance(0.001);
        Expect("G3 창 꺼짐 뒤", "after");

        Setup(log, signals: true);
        OverlaySchedule.Line("pk1", Pk, 1, 0, 0);
        OverlaySchedule.Line("pk2", Pk, 2, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("G4 연타 둘째 인스턴스는 다음 PK를 공개하지 않는다", "pk1");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Sig(ScreenSignal.Hit, false, instance: 2);
        Advance(1.0);
        Sig(ScreenSignal.Hit, true, instance: 3);
        Advance(0.001);
        Expect("G4 반격이 아닌 다음 PK는 두 번째 스트라이크로 공개하지 않는다");
        Sig(ScreenSignal.Hit, false, instance: 3);
        Sig(ScreenSignal.Window, false);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 4);
        Advance(0.001);
        Expect("G4 다음 창의 첫 스트라이크", "pk2");
    }

    static void SignalCounters(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        OverlaySchedule.Line("ctr", Pk, 2, 0, 1);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("G5 원래 PK는 첫 스트라이크", "pk");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Advance(7.0);
        Expect("G5 반격은 아직");
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("G5 반격은 같은 창의 다음 스트라이크", "ctr");

        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("G6 원래 PK", "pk");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Advance(7.0);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Sig(ScreenSignal.Hit, false, instance: 2);
        OverlaySchedule.Line("ctr", Pk, 2, 0, 1);
        OverlaySchedule.Line("d", Dice, 3, 4, 4);
        Advance(1.0);
        Expect("G6 스트라이크보다 늦게 받은 반격은 그 스트라이크로 공개하지 않는다");
        Sig(ScreenSignal.Window, false);
        Advance(0.001);
        Expect("G6 창이 닫혀도 공개하지 않는다");
        Sig(ScreenSignal.DiceFace, false, 4);
        Advance(0.001);
        Expect("G6 뒤 사건의 신호에 늦게 공개", "ctr", "d");

        Setup(log, signals: true);
        OverlaySchedule.Line("old", Pk, 1, 0, 0);
        OverlaySchedule.Line("d", Dice, 2, 2, 2);
        Advance(0.5);
        Sig(ScreenSignal.DiceFace, false, 2);
        Advance(0.001);
        Expect("G7 앞 PK는 뒤 주사위 신호로 늦게 공개(장부 등록)", "old", "d");
        OverlaySchedule.Line("pk", Pk, 3, 0, 0);
        OverlaySchedule.Line("ctr", Pk, 4, 0, 1);
        Advance(0.5);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("G7 첫 스트라이크는 장부 항목에 소비");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Advance(7.0);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("G7 그 창의 두 번째 스트라이크는 다음 결과를 공개하지 않는다");
        Sig(ScreenSignal.Hit, false, instance: 2);
        Sig(ScreenSignal.Window, false);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 3);
        Advance(0.001);
        Expect("G7 다음 창에서 제 순서로", "pk");
    }

    static void SignalPkWindows(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(10.0);
        Sig(ScreenSignal.Window, false);
        Advance(0.001);
        Expect("G8 결과 수신 뒤 10초 유지된 타격 없는 창은 꺼질 때 공개", "pk");
        OverlaySchedule.Line("d", Dice, 2, 5, 5);
        Advance(0.5);
        Sig(ScreenSignal.DiceFace, false, 5);
        Advance(0.001);
        Expect("G8 뒤 주사위는 제 신호에", "d");

        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        Advance(3.0);
        Sig(ScreenSignal.Window, false);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("G9 켜짐 없는 꺼짐과 창 밖 타격은 무시");

        Setup(log, signals: true);
        Sig(ScreenSignal.Window, true);
        Advance(5.0);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        Advance(2.7);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("G10 수신보다 먼저 열린 창도 수신 뒤 첫 스트라이크로 공개", "pk");

        Setup(log, signals: true);
        Advance(0.001, 2f);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(0.5, 2f);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001, 2f);
        Expect("G11 2배속, 켜짐 뒤 0.5초의 타격도 공개(시간 문턱 없음)", "pk");
    }

    static void SignalMissedHitOff(ManualLogSource log)
    {
        Setup(log, signals: true);
        OverlaySchedule.Line("pk1", Pk, 1, 0, 0);
        OverlaySchedule.Line("pk2", Pk, 2, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("G17 첫 PK", "pk1");
        Sig(ScreenSignal.Window, false);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("G17 타격 꺼짐을 놓쳐도 다음 창의 첫 타격은 스트라이크", "pk2");
    }

    static void SignalCounterPastSync(ManualLogSource log)
    {
        // 측정 4 다섯째 판 재생: 원래 PK와 반격 사이의 5036이 창 장벽에 걸려 반격이 창 종료까지 밀렸다.
        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        OverlaySchedule.Line("pkhit", LineKind.Hit, 1, 0);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("G19 원래 PK는 첫 스트라이크", "pk", "pkhit");
        Sig(ScreenSignal.Hit, false, instance: 1);
        OverlaySchedule.Sync(5036, 9);
        Advance(2.0);
        OverlaySchedule.Line("ctr", Pk, 2, 0, 1);
        OverlaySchedule.Line("ctrhit", LineKind.Hit, 2, 0);
        OverlaySchedule.Line("after", LineKind.Skill, 3, 0);
        Advance(3.0);
        Expect("G19 반격은 아직");
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("G19 5036을 넘어 반격·피해를 타격 시점에", "ctr", "ctrhit");
        Sig(ScreenSignal.Hit, false, instance: 2);
        Advance(1.5);
        Expect("G19 뒤 줄은 창 장벽이 유지돼 기다린다");
        Sig(ScreenSignal.Window, false);
        Advance(0.001);
        Expect("G19 창 종료 뒤 뒤 줄", "after");

        Setup(log, signals: true);
        OverlaySchedule.Line("pk", Pk, 1, 0, 0);
        Sig(ScreenSignal.Window, true);
        Advance(3.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.001);
        Expect("G20 원래 PK", "pk");
        Sig(ScreenSignal.Hit, false, instance: 1);
        OverlaySchedule.Line("card", LineKind.Card, 2, 0);
        OverlaySchedule.Line("ctr", Pk, 3, 0, 1);
        Advance(5.0);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.001);
        Expect("G20 앞에 보이는 줄이 있으면 이번 규칙으로 당기지 않는다");
        Sig(ScreenSignal.Window, false);
        Advance(0.001);
        Expect("G20 창 종료 뒤 기존대로", "card", "ctr");
    }
}
