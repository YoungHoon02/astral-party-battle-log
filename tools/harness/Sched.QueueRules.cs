using System;
using System.Collections.Generic;
using System.IO;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using AstralPartyBattleLog.UI;
using BepInEx.Logging;

// 대기열 공개 규칙 사례 QS1~QS20 (QS16은 이 묶음의 기록 재생이라 ReplayTests에 있다).
static partial class Sched
{
    static void Qs1(ManualLogSource log)
    {
        QStart(log);
        QFill(1);
        QLine("card", LineKind.Card, QMsg(5056));
        QHead(1);
        for (int i = 0; i < 10; i++) Advance(1.0);
        QExpect("QS1 하한: 맨 앞이 앞 메시지(1)에 머문 10초 동안 카드 줄(도착 2)을 내지 않는다");
        QHead(2);
        QExpect("QS1 맨 앞이 그 메시지(2)가 되면 처리 시작으로 낸다", "card:queue-start");
    }

    static void Qs2(ManualLogSource log)
    {
        QStart(log);
        QFill(2);
        long attr = QMsg(1040);
        QFill(1);
        QLine("gold", LineKind.Effect, attr);
        QHead(3);
        Advance(5.0);
        QExpect("QS2 결과 줄(1040, 도착 3)은 그 메시지가 처리 중이면 내지 않는다");
        QHead(4);
        QExpect("QS2 처리가 끝나면(맨 앞 4) 처리 끝으로 낸다", "gold:queue-end");
    }

    static void Qs3(ManualLogSource log)
    {
        QStart(log);
        QFill(4);
        long pk = QMsg(1007);
        long attr = QMsg(1040);
        QFill(1);
        QLine("pk", LineKind.Attack, pk);
        QLine("hp", LineKind.Hit, pk);
        QLine("gold", LineKind.Effect, attr);
        QHead(4);
        Sig(ScreenSignal.Window, true);
        Advance(2.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.01);
        QExpect("QS3 PK 결과(도착 5)가 시작되기 전(맨 앞 4)의 창 켜짐·타격으로는 아무것도 내지 않는다");
        Sig(ScreenSignal.Hit, false, instance: 1);
        Sig(ScreenSignal.Window, false);
        QHead(5);
        Sig(ScreenSignal.Window, true);
        Advance(2.0);
        Sig(ScreenSignal.Hit, true, instance: 2);
        Advance(0.01);
        QExpect("QS3 처리 중(맨 앞 5) 타격에 PK 줄과 체력 줄을 함께 내고 골드 줄(도착 6)은 남긴다",
                "pk:own-signal", "hp:group-follow");
        QHead(7);
        QExpect("QS3 골드 줄은 그 1040의 처리 끝(맨 앞 7)에 낸다", "gold:queue-end");
    }

    static void Qs4(ManualLogSource log)
    {
        QStart(log);
        QFill(5);
        long dice = QMsg(5022);
        QMsg(1002);
        QMsg(5028);
        QLine("m", LineKind.Dice, dice);
        QHead(8);
        Advance(5.0);
        QExpect("QS4 눈을 모르는 주사위(도착 6)는 끝 기준인 걷기(도착 8)가 처리 중이면 내지 않는다");
        QEmpty(6);
        QExpect("QS4 걷기 처리가 끝나면(빈 목록 6틱) 신호 없이 처리 끝으로 낸다", "m:queue-end");
    }

    static void Qs5(ManualLogSource log)
    {
        QStart(log);
        QFill(8);
        QLine("pk", LineKind.Attack, QMsg(1007));
        QHead(8);
        for (int i = 0; i < 70; i++) Advance(1.0);
        QExpect("QS5 대기열 규칙 적용 중에는 PK 줄(도착 9)에 60초 상한을 걸지 않는다 (70초)");
        QFrame(QueueObservation.Unreadable);
        for (int i = 0; i < 59; i++) Advance(1.0);
        QExpect("QS5 추적이 멈춘 지 59초까지는 멈춘 경계로 판단한다");
        Advance(1.0);
        QExpect("QS5 멈춤을 처음 본 펌프부터 60초가 지나면 지금 방식으로 돌아가 상한으로 낸다", "pk:cap");
    }

    static void Qs6(ManualLogSource log)
    {
        QStart(log);
        QFill(3);
        QHead(1);
        const long Chat = 1999;
        QueueTracker.NoteGroup(Chat, -1, 5150);
        QLine("chat", LineKind.Immediate, Chat);
        Advance(0.01);
        QExpect("QS6 기준이 없는 줄(즉시 처리 5150)은 맨 앞과 상관없이 지금 방식으로 낸다", "chat:model");
    }

    static void Qs7(ManualLogSource log)
    {
        QStart(log);
        QFill(1);
        long round = QMsg(1015);
        QHead(1);
        OverlaySchedule.Page(1, round);
        Advance(0.01);
        QExpect("QS7 1라운드 페이지는 맨 앞과 상관없이 낸다", "<page 1>");
    }

    static void Qs8(ManualLogSource log)
    {
        QStart(log, queueSync: false);
        QFill(1);
        QLine("card", LineKind.Card, QMsg(5056));
        QHead(1);
        QExpect("QS8 대기열 동기화를 끄면 줄에 기준이 없어 모델 기한에 낸다", "card:model");

        QStart(log, enabled: false);
        QFill(1);
        QLine("pk", LineKind.Attack, QMsg(1007));
        QHead(1);
        QExpect("QS8 화면 동기화를 끄면 맨 앞과 상관없이 바로 낸다", "pk:model");
    }

    static void Qs9(ManualLogSource log)
    {
        QStart(log);
        long pk = QMsg(1007);
        QLine("pk", LineKind.Attack, pk);
        QHead(1);
        Sig(ScreenSignal.Window, true);
        Advance(2.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.01);
        QExpect("QS9 PK 줄은 처리 중 타격에", "pk:own-signal");
        QLine("hp", LineKind.Hit, pk);
        Advance(0.01);
        QExpect("QS9 신호로 나간 PK 뒤에 온 같은 그룹 체력 줄은 창 장벽을 기다리지 않고 바로 낸다", "hp:queue-start");
    }

    static void Qs10(ManualLogSource log)
    {
        QStart(log);
        long card = QMsg(5056);
        long dice = QMsg(5022);
        QLine("card", LineKind.Card, card);
        QLine("d", LineKind.Dice, dice, 3);
        QHead(1);
        QExpect("QS10 앞 카드(도착 1)는 처리 시작에", "card:queue-start");
        Sig(ScreenSignal.DiceFace, false, 3);
        Advance(0.01);
        QExpect("QS10 카드가 처리 중일 때 꺼진 눈 3은 뒤 주사위(도착 2)에 짝짓지 않는다");
        QHead(2);
        Advance(0.01);
        QExpect("QS10 주사위가 시작돼도 앞서 버린 신호로는 내지 않는다");
        Sig(ScreenSignal.DiceFace, false, 3);
        Advance(0.01);
        QExpect("QS10 주사위가 처리 중일 때 꺼진 눈 3에 낸다", "d:own-signal");

        // 신호는 지난 펌프 뒤에 보였다. 그 사이 맨 앞이 바뀌었어도 신호 뒤에 시작한 메시지에 짝짓지 않는다.
        QStart(log);
        long weak = QMsg(1007);
        QMsg(1040);
        long next = QMsg(1007);
        QLine("weak", LineKind.Attack, weak);
        QLine("next", LineKind.Attack, next);
        QHead(1);
        Sig(ScreenSignal.Window, true);
        Advance(2.0);
        Sig(ScreenSignal.Window, false);
        QHead(3);
        QExpect("QS10 약한 창이 닫힌 프레임에 다음 PK(도착 3)가 시작돼도 그 닫힘은 앞 PK(도착 1)에만 짝짓는다",
                "weak:window-close");
        Sig(ScreenSignal.Window, true);
        Advance(2.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.01);
        QExpect("QS10 다음 PK는 자기 처리 중 타격에", "next:own-signal");
    }

    static void Qs11(ManualLogSource log)
    {
        QStart(log);
        long a = QMsg(5022);
        long b = QMsg(5022);
        QLine("a", LineKind.Dice, a, 3);
        QLine("b", LineKind.Dice, b, 3);
        QHead(1);
        Advance(1.0);
        QExpect("QS11 주사위 A(도착 1)는 처리 중 신호를 기다린다");
        QHead(2);
        QExpect("QS11 신호 없이 A의 처리가 끝나면(맨 앞 2) 처리 끝으로 낸다", "a:queue-end");
        Sig(ScreenSignal.DiceFace, false, 3);
        Advance(0.01);
        QExpect("QS11 장부를 쓰지 않아 B(도착 2)가 처리 중일 때 꺼진 눈 3은 B를 낸다", "b:own-signal");
    }

    static void Qs12(ManualLogSource log)
    {
        QStart(log);
        long move = QMsg(1096);
        QMsg(1002);
        QLine("move", LineKind.Effect, move);
        QHead(2);
        Advance(1.0);
        QExpect("QS12 이동 효과(1096, 도착 1)는 끝 기준인 걷기가 아직 오지 않아 처리가 끝나도 내지 않는다");
        QMsg(5028);
        QHead(3);
        Advance(1.0);
        QExpect("QS12 걷기(도착 3)가 오면 그 걷기가 끝 기준이고, 걷기가 처리 중이면 내지 않는다");
        QEmpty(6);
        QExpect("QS12 걷기 처리가 끝나면 처리 끝으로 낸다", "move:queue-end");
    }

    static void Qs13(ManualLogSource log)
    {
        QStart(log, signals: false);
        long pk = QMsg(1007);
        long card = QMsg(5056);
        QLine("pk", LineKind.Attack, pk);
        QLine("hp", LineKind.Hit, pk);
        QLine("card", LineKind.Card, card);
        QHead(1);
        Advance(5.0);
        QExpect("QS13 모델 경로에서도 PK 줄(도착 1)은 처리 중이면 내지 않는다");
        QHead(2);
        QExpect("QS13 PK 처리가 끝나면 같은 펌프에 PK·체력 줄은 처리 끝, 카드 줄은 처리 시작으로",
                "pk:queue-end", "hp:queue-end", "card:queue-start");
    }

    static void Qs14(ManualLogSource log)
    {
        QStart(log);
        QFill(2);
        QLine("card", LineKind.Card, QMsg(5056));
        QHead(2);
        QueueTracker.Arrive(5008, 900, 0);
        Advance(1.0);
        QHead(3);
        Advance(1.0);
        QExpect("QS14 방 동기화(5008)로 멈추면 맨 앞이 기준점 이하(3)로 와도 멈춘 경계로 판단해 카드 줄을 내지 않는다");
        QMsg(1002);
        QHead(4);
        QExpect("QS14 기준점 뒤에 도착한 항목(4)과 맞으면 다시 맞음이 되어 낸다", "card:queue-start");
    }

    static void Qs15(ManualLogSource log)
    {
        string[] got = WithFileClock(Path.Combine(Path.GetTempPath(), "apbl-harness-queue-file.txt"), writer =>
        {
            QStart(log);
            OverlaySchedule.AttachFile(writer);
            QFill(1);
            QLine("R", LineKind.Effect, QMsg(1040));
            QHead(1);
            for (int i = 0; i < 130; i++)
            {
                _fileUs += 1_000_000;
                Advance(1.0);
            }
            QLine("X", LineKind.Card, QMsg(5056));
            QExpect("QS15 결과 줄(도착 2)은 130초 동안 처리 전이라 오버레이에 내지 않는다");
            QHead(3);
            QExpect("QS15 처리가 끝나면 결과 줄, 시작되면 카드 줄", "R:queue-end", "X:queue-start");
            QLine("A", LineKind.Card, QMsg(5056));
            _fileUs += 121_000_000;
            QLine("B", LineKind.Card, QMsg(5056));
            QHead(5);
        });

        string Shape(string l) => Body(ShownLine, l) is { } s ? "shown " + s : Body(UnshownLine, l) is { } u ? "unshown " + u : l;
        string seq = string.Join(", ", Array.ConvertAll(got, Shape));
        bool ok = seq == "shown R, shown X, unshown A, shown B";
        Console.WriteLine($"  {(ok ? "OK  " : "FAIL")} QS15 펌프가 도는 동안 130초 기다린 결과 줄은 미표시로 쓰지 않고 나갈 때 쓰며, "
                          + $"펌프가 멈춘 채 121초 된 앞 대기 줄은 다음 줄이 들어올 때 미표시로 쓴다: [{seq}]");
        if (!ok)
        {
            _fail++;
            Console.WriteLine("       기대: [shown R, shown X, unshown A, shown B]");
        }
    }

    // 오류 응답(도착 24)으로 추적이 60초 넘게 멈춘 동안 PK 줄이 상한으로 해결됐지만 모델 대기 카드 줄에 막혀 남았다.
    static void Qs17(ManualLogSource log)
    {
        QStart(log);
        QFill(1);
        QHead(1);
        QLine("m", LineKind.Dice, QMsg(5022));
        for (int i = 1; i <= 21; i++) QLine("c" + i, LineKind.Card, QMsg(5056));
        QueueTracker.Arrive(5036, 9999, 1);
        QArrivals.Add((5036, 9999));
        long pk = QMsg(1007);
        QLine("pk", LineKind.Attack, pk);
        QHead(1);
        for (int i = 0; i < 61; i++) Advance(1.0);
        QExpect("QS17 멈춘 지 60초가 지나 지금 방식으로 돌아가면 상한과 모델 기한으로 낸다", "m:cap", "c1:model");
        QHead(25);
        var cards = new List<string>();
        for (int i = 2; i <= 21; i++) cards.Add("c" + i + ":queue-start");
        QExpect("QS17 PK 메시지(도착 25)가 시작돼 규칙이 돌아오면 카드 줄은 처리 시작에 내고 규칙 밖에서 해결된 PK 줄은 남긴다",
                cards.ToArray());
        Sig(ScreenSignal.Window, true);
        Advance(2.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.01);
        QExpect("QS17 그 PK의 처리 중 타격으로도 내지 않는다");
        QMsg(1002);
        QHead(26);
        QExpect("QS17 PK 메시지의 처리가 끝나면 낸다", "pk:cap");
    }

    static void Qs18(ManualLogSource log)
    {
        // 타격 없는 PK(도착 1)의 창 꺼짐이 다음 PK(도착 3)가 시작된 펌프보다 늦게 왔다.
        QStart(log);
        long p0 = QMsg(1007);
        QMsg(1040);
        long p1 = QMsg(1007);
        QLine("p0", LineKind.Attack, p0);
        QLine("p1", LineKind.Attack, p1);
        QHead(1);
        Sig(ScreenSignal.Window, true);
        Advance(2.0);
        QHead(3);
        QExpect("QS18 타격 없는 PK는 처리가 끝나면 처리 끝으로 낸다", "p0:queue-end");
        Sig(ScreenSignal.Window, false);
        Advance(0.016);
        QExpect("QS18 그 창의 꺼짐이 다음 PK가 시작된 뒤에 와도 다음 PK를 내지 않는다");
        Sig(ScreenSignal.Window, true);
        Advance(2.0);
        Sig(ScreenSignal.Hit, true, instance: 1);
        Advance(0.01);
        QExpect("QS18 다음 PK는 자기 창의 타격에 낸다", "p1:own-signal");

        // 타격 없는 PK의 창 꺼짐을 놓쳐 다음 PK의 창 켜짐이 그 창을 닫는다.
        QStart(log);
        p0 = QMsg(1007);
        QMsg(1040);
        p1 = QMsg(1007);
        QLine("p0", LineKind.Attack, p0);
        QLine("p1", LineKind.Attack, p1);
        QHead(1);
        Sig(ScreenSignal.Window, true);
        Advance(2.0);
        QHead(3);
        Advance(1.0);
        QExpect("QS18 창 꺼짐을 놓친 PK도 처리가 끝나면 처리 끝으로 낸다", "p0:queue-end");
        Sig(ScreenSignal.Window, true);
        Advance(0.016);
        QExpect("QS18 다음 PK의 창 켜짐이 열린 창을 닫아도 다음 PK를 내지 않는다");
        QMsg(1002);
        QHead(4);
        QExpect("QS18 타격이 없으면 다음 PK는 처리 끝에 낸다", "p1:queue-end");
    }

    static void Qs19(ManualLogSource log)
    {
        QStart(log);
        QFill(1);
        long round = QMsg(1015);
        QMsg(1002);
        OverlaySchedule.Page(2, round);
        QIds["<page 2>"] = _qTee!.LastItem;
        QHead(1);
        QExpect("QS19 라운드 페이지(도착 2)는 처리 전에는 내지 않는다");
        Sig(ScreenSignal.RoundTip, true);
        QHead(2);
        QExpect("QS19 라운드 시작(1015)의 처리 시작과 팁 켜짐이 같은 펌프 사이에 오면 그 펌프에 낸다", "<page 2>:own-signal");

        QStart(log);
        LearnBanner();
        QFill(1);
        long turn = QMsg(1026);
        QMsg(1002);
        QLine("turn", LineKind.Turn, turn);
        QHead(1);
        QExpect("QS19 차례 줄(도착 2)은 처리 전에는 내지 않는다");
        Sig(ScreenSignal.TopTip, true, instance: 7);
        QHead(2);
        QExpect("QS19 차례 시작(1026)의 처리 시작과 배너 켜짐이 같은 펌프 사이에 와도 그 펌프에 낸다", "turn:own-signal");
    }

    static void Qs20(ManualLogSource log)
    {
        QStart(log);
        QFill(3);
        QHead(1);
        const long Dice = 1999;
        QueueTracker.NoteGroup(Dice, -1, 5022);
        QLine("d", LineKind.Dice, Dice, 3);
        Advance(1.0);
        QExpect("QS20 기준이 없는 주사위 줄은 신호를 기다린다");
        Sig(ScreenSignal.DiceFace, false, 3);
        Advance(0.01);
        QExpect("QS20 대기열 규칙 적용 중에도 기준이 없는 주사위 줄은 지금처럼 자기 눈 신호에 낸다", "d:own-signal");
    }
}
