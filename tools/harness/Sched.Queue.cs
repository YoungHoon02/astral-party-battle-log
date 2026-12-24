using System;
using System.Collections.Generic;
using AstralPartyBattleLog.Log;
using AstralPartyBattleLog.Net;
using AstralPartyBattleLog.UI;
using BepInEx.Logging;

// 대기열 시험의 실행 순서와 도우미. 사례는 Sched.QueueRules.cs, 줄 기준 연결은 Sched.QueueRefs.cs.
static partial class Sched
{
    // 기록 켜기/끄기와 무관하게 이 시험이 낸 레코드를 읽기 위해, 있던 sink 앞에 끼워 넣는다.
    sealed class TeeSink : IReplaySink
    {
        readonly IReplaySink? _inner;
        readonly System.Text.StringBuilder _sb = new();
        public readonly List<System.Text.Json.JsonElement> Records = new();
        public long LastItem;

        public TeeSink(IReplaySink? inner) => _inner = inner;

        public void Add(ReplayRecord r)
        {
            _sb.Clear().Append('{');
            OverlaySchedule.FormatRecord(_sb, r);
            var e = System.Text.Json.JsonDocument.Parse(_sb.ToString()).RootElement.Clone();
            Records.Add(e);
            if (e.GetProperty("type").GetString() == "item") LastItem = e.GetProperty("itemId").GetInt64();
            _inner?.Add(r);
        }
    }

    // ── 대기열 공개 규칙 (docs/QUEUE-SYNC.md "2단계: 공개 규칙") ──
    // 시험마다 추적기를 비우므로 도착 번호는 시험 안에서 1부터 센다. 나간 줄 뒤에 공개 사유를 붙여 비교한다.

    static TeeSink? _qTee;
    static readonly Dictionary<string, long> QIds = new();
    static readonly List<(int Cmd, long Down)> QArrivals = new();
    static int _qFrame;

    static void RunQueueRules(ManualLogSource log)
    {
        Console.WriteLine("=== 대기열 공개 규칙 ===");
        WithQueueTee(() =>
        {
            Qs1(log); Qs2(log); Qs3(log); Qs4(log); Qs5(log); Qs6(log); Qs7(log); Qs8(log);
            Qs9(log); Qs10(log); Qs11(log); Qs12(log); Qs13(log); Qs14(log); Qs15(log);
            Qs17(log); Qs18(log); Qs19(log); Qs20(log);
        });
    }

    // QS16: 이 묶음을 따로 기록해 새 프로세스에서 재생한다(ReplayTests).
    public static int RunQueueReplayCases()
    {
        var log = new ManualLogSource("queue-replay");
        WithQueueTee(() =>
        {
            Qs1(log); Qs2(log); Qs3(log); Qs4(log); Qs5(log);
            Qs10(log); Qs11(log); Qs12(log); Qs13(log); Qs14(log);
            Qs17(log); Qs18(log); Qs19(log); Qs20(log);
        });
        return _fail;
    }

    static void WithQueueTee(Action body)
    {
        IReplaySink? previous = OverlaySchedule.ReplayPort.Current;
        _qTee = new TeeSink(previous);
        OverlaySchedule.ReplayPort.Swap(_qTee);
        try
        {
            body();
        }
        finally
        {
            OverlaySchedule.ReplayPort.Swap(previous);
            _qTee = null;
            QueueTracker.ResetForTest();
        }
    }

    static void QStart(ManualLogSource log, bool queueSync = true, bool enabled = true, bool signals = true)
    {
        QueueTracker.ResetForTest();
        QueueTracker.Configure(queueSync);
        Setup(log, enabled: enabled, signals: signals);
        _qTee!.Records.Clear();
        QIds.Clear();
        QArrivals.Clear();
    }

    // 메시지 하나를 받는다. 반환값은 로거가 그 프레임에 연 그룹 번호다.
    static long QMsg(int cmd)
    {
        long down = 500 + QArrivals.Count;
        long arrival = QueueTracker.Arrive(cmd, down, 0);
        QArrivals.Add((cmd, down));
        long group = 1000 + QArrivals.Count;
        QueueTracker.NoteGroup(group, arrival, cmd);
        return group;
    }

    static void QFill(int count)
    {
        for (int i = 0; i < count; i++) QMsg(1002);
    }

    static void QLine(string text, LineKind kind, long group, int detail = 0)
    {
        OverlaySchedule.Line(text, kind, group, 0, detail);
        QIds[text] = _qTee!.LastItem;
    }

    // 게임 프레임 하나: 펌프 직전에 대기열을 읽고 스케줄러를 돌린다.
    static void QFrame(QueueObservation obs, double seconds = 0.01)
    {
        QueueTracker.BeginFrame(++_qFrame);
        QueueTracker.Apply(obs);
        Advance(seconds);
    }

    static void QHead(int arrival, double seconds = 0.01)
    {
        (int cmd, long down) = QArrivals[arrival - 1];
        QFrame(new QueueObservation(QueueRead.Head, cmd, down, 1), seconds);
    }

    static void QEmpty(int frames)
    {
        for (int i = 0; i < frames; i++) QFrame(new QueueObservation(QueueRead.Empty));
    }

    static string QWhy(long id)
    {
        for (int i = _qTee!.Records.Count - 1; i >= 0; i--)
        {
            var e = _qTee.Records[i];
            if (e.GetProperty("type").GetString() == "decision" && e.GetProperty("action").GetString() == "release"
                && e.GetProperty("itemRef").GetInt64() == id)
                return e.GetProperty("reason").GetString()!;
        }
        return "?";
    }

    static void QExpect(string label, params string[] want)
    {
        for (int i = 0; i < Out.Count; i++)
            if (QIds.TryGetValue(Out[i], out long id)) Out[i] += ":" + QWhy(id);
        Expect(label, want);
    }
}
