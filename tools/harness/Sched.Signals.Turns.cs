using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.UI;
using BepInEx.Logging;

// 라운드 팁(RT1~RT4)과 차례 배너(TB1~TB6).
static partial class Sched
{
    static void RoundTips(ManualLogSource log)
    {
        // 라운드 끝 몬스터 주사위(눈 없음)가 다음 캐릭터 신호까지 라운드 페이지를 붙잡던 문제.
        Setup(log, signals: true);
        OverlaySchedule.Line("m", Dice, 1, 3, 0);
        OverlaySchedule.Page(2, 2);
        OverlaySchedule.Line("turn", LineKind.Turn, 3, 0, 0);
        Advance(7.0);
        Expect("RT1 라운드 팁 전에는 몬스터 주사위도 페이지도 기다린다");
        Sig(ScreenSignal.RoundTip, true);
        Advance(0.001);
        Expect("RT1 라운드 팁이 켜지면 앞 대기 줄을 먼저 내고 페이지를 연다", "m", "<page 2>", "turn");

        Setup(log, signals: true);
        Sig(ScreenSignal.RoundTip, true);
        Advance(0.1);
        OverlaySchedule.Page(3, 1);
        OverlaySchedule.Line("turn", LineKind.Turn, 2, 0, 0);
        Advance(1.0);
        Expect("RT2 페이지보다 먼저 켜진 공용 팁은 짝짓지 않는다");
        Sig(ScreenSignal.RoundTip, true);
        Advance(0.001);
        Expect("RT2 뒤에 켜진 팁에 짝짓는다", "<page 3>", "turn");

        Setup(log, signals: true);
        OverlaySchedule.Line("d", Dice, 1, 3, 4);
        OverlaySchedule.Page(4, 2);
        Advance(1.0);
        Sig(ScreenSignal.DiceFace, false, 4);
        Advance(0.001);
        Expect("RT3 페이지는 앞 주사위 신호로 풀리지 않는다", "d");
        Advance(59.1);
        Expect("RT3 팁이 끝내 없으면 상한(60초)에 연다", "<page 4>");

        Setup(log, signals: true);
        OverlaySchedule.Page(1, 1);
        Advance(0.001);
        Expect("RT4 1라운드 페이지는 신호를 기다리지 않는다", "<page 1>");
    }

    static void TurnBanners(ManualLogSource log)
    {
        // 이동만 한 몬스터 주사위(눈 없음)가 다음 차례 시작 줄까지 붙잡던 문제. 배너 인스턴스 7, 생각 중 팁 8.
        Setup(log, signals: true);
        OverlaySchedule.Line("t0", LineKind.Turn, 1, 0, 0);
        Advance(0.001);
        Expect("TB1 배너를 배우기 전의 차례 줄은 지금처럼 추정으로 낸다", "t0");
        LearnBanner();
        OverlaySchedule.Line("m", Dice, 2, 3, 0);
        OverlaySchedule.Line("t1", LineKind.Turn, 3, 0, 0);
        OverlaySchedule.Line("d", Dice, 4, 3, 5);
        Advance(10.0);
        Expect("TB1 배너 전에는 몬스터 주사위도 다음 차례 줄도 기다린다");
        Sig(ScreenSignal.TopTip, true, instance: 8);
        Advance(0.001);
        Expect("TB2 같은 이름의 생각 중 팁은 신호가 아니다");
        Sig(ScreenSignal.TopTip, true, instance: 7);
        Advance(0.001);
        Expect("TB3 배너가 켜지면 앞 몬스터 주사위를 먼저 내고 차례 줄을 낸다", "m", "t1");
        Sig(ScreenSignal.TopTip, false, instance: 7);
        Sig(ScreenSignal.DiceFace, false, 5);
        Advance(0.001);
        Expect("TB3 뒤 캐릭터 주사위는 자기 신호로", "d");

        Setup(log, signals: true);
        LearnBanner();
        OverlaySchedule.Line("h", LineKind.Turn, 1, 0, 1);
        Advance(0.001);
        Expect("TB4 회복 중 차례는 배너가 없어 기다리지 않는다", "h");

        Setup(log, signals: true);
        for (int i = 0; i < 2; i++)
        {
            Sig(ScreenSignal.TopTip, true, instance: 8);
            Advance(0.7);
            Sig(ScreenSignal.TopTip, false, instance: 8);
            Advance(0.1);
        }
        OverlaySchedule.Line("t", LineKind.Turn, 1, 0, 0);
        Advance(0.001);
        Expect("TB5 2초가 아닌 팁으로는 배너를 배우지 않는다", "t");

        // 넷째 수집 21:35:27: 화면이 밀린 채 배너를 배우면, 배우기 전에 받은 차례 줄의 배너가 나중에 뜬다.
        // 그 배너를 뒤 차례 줄에 짝지으면 앞 주사위·PK를 화면보다 먼저 푼다.
        Setup(log, signals: true);
        OverlaySchedule.Line("a", LineKind.Turn, 1, 0, 0);
        OverlaySchedule.Line("b", LineKind.Turn, 2, 0, 0);
        OverlaySchedule.Line("c", LineKind.Turn, 3, 0, 0);
        Advance(0.001);
        Out.Clear();
        LearnBanner();
        OverlaySchedule.Line("dc", Dice, 4, 3, 807);
        OverlaySchedule.Line("t", LineKind.Turn, 5, 0, 0);
        Advance(0.1);
        Sig(ScreenSignal.TopTip, true, instance: 7);
        Advance(0.001);
        Expect("TB6 배우기 전 차례 줄(c)의 배너는 장부가 소비하고 뒤 줄을 풀지 않는다");
        Sig(ScreenSignal.TopTip, false, instance: 7);
        Sig(ScreenSignal.DiceFace, false, 7);
        Sig(ScreenSignal.DiceFace, false, 8);
        Advance(0.001);
        Expect("TB6 주사위는 자기 신호로", "dc");
        Sig(ScreenSignal.TopTip, true, instance: 7);
        Advance(0.001);
        Expect("TB6 다음 배너가 뒤 차례 줄을 푼다", "t");
    }
}
