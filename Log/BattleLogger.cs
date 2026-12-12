using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AstralPartyBattleLog.Net;
using AstralPartyBattleLog.Proto;
using BepInEx.Logging;

namespace AstralPartyBattleLog.Log;

/// <summary>허용목록 프레임을 디코딩해 로그 줄로 만든다. 소켓 IO 스레드에서 호출된다.</summary>
internal sealed partial class BattleLogger
{
    private readonly ManualLogSource _log;
    private readonly LogFileWriter? _file;
    private readonly bool _traceUnknown;
    private readonly HashSet<int> _hexDump;
    private readonly bool _logPlayerIds;
    private readonly bool _logCards;

    public bool LogChat { get; init; } = true;

    // 시험이 시간 창(SaidWindow 등)을 실제로 기다리지 않게 바꿔 끼운다.
    internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    // 마지막 값은 주사위 줄이면 캐릭터 주사위 눈을 두 자리씩 담은 값("5+2" → 205, 모르면 0),
    // PK 줄이면 반격 여부(1/0), 차례 시작 줄이면 차례 배너가 뜨지 않는지(1/0)다. 화면 신호 짝짓기용(docs/SIGNAL-GATING.md).
    public Action<string, LineKind, long, int, int>? Mirror;
    public Action<LineKind, long, int>? MirrorAdvance;
    public Action<int, long>? MirrorNewPage;
    public Action? MirrorClear;
    public Action<int, int>? MirrorSync;

    // 켜면 파일 기록과 비우기를 오버레이 예약 큐(OverlaySchedule.AttachFile)가 맡는다.
    public bool FileFollowsOverlay;
    public LogFileWriter? File => _file;

    private LineKind _kind;
    private long _group;
    private long _groupSeq;
    private int _units;
    private int _detail;
    private bool _kindFromCause;

    // PK 피해를 PK 줄과 같은 그룹에 넣는다. 따로 두면 PK 연출이 끝난 뒤에야 피해가 보인다.
    private long _battleGroup = -1;

    private readonly NameTable _names;
    private readonly Roster _roster;
    private readonly RosterCache? _cache;

    private long _cacheRoom;
    private readonly LandMap _lands = new();
    private int _round;
    private string RoundTag => _round > 0 ? $"[R{_round}]" : "[R?]";
    private long _turnOwner;
    private long _roomId;

    private long _finishGroup = -1;
    private LineKind _finishKind;

    private readonly Hands _hands = new();

    private readonly HashSet<long> _msgTargets = new();

    private readonly Queue<(byte[] Body, long Group, LineKind Kind, int Units, long BattleGroup, long Frame, DateTime At)>
        _deferred = new();
    // 판이 바뀌어도 Reset에서 일부러 안 비운다 — 큐도 함께 비워지므로 값 자체는 무의미해지고,
    // 계속 늘기만 해야 다음 판 첫 항목의 "프레임 0 경과"와 헷갈리지 않는다.
    private long _frameSeq;

    // 기한 근거는 docs/ARCHITECTURE.md "플레이어 이름". 등록은 같은 묶음 안에 따라오므로 짧게 둔다 —
    // 길수록 뒤 프레임의 줄이 앞질러 나오고, 붙들린 줄은 바뀐 차례 문맥으로 풀린다.
    internal const int DeferFrames = 8;
    internal static readonly TimeSpan DeferWindow = TimeSpan.FromMilliseconds(300);
    private const int DeferCapacity = 16;

    public BattleLogger(ManualLogSource log, string? filePath, bool traceUnknown,
                        HashSet<int> hexDump, bool logPlayerIds, bool logCards,
                        NameTable names, RosterCache? cache = null)
    {
        _log = log;
        if (filePath is not null) _file = new LogFileWriter(filePath, log.LogWarning);
        _traceUnknown = traceUnknown;
        _hexDump = hexDump;
        _logPlayerIds = logPlayerIds;
        _logCards = logCards;
        _names = names;
        _cache = cache;
        _cache?.Load();
        _cacheRoom = cache?.RoomId ?? 0;
        _roster = new Roster(names);
        _roster.Cache = cache;
    }

    // 들여쓴 줄은 위 줄 사건의 결과다.
    internal const string Sub = "    ";

    private enum PartKind { Other, Hp, Hand, Gold, Stat, Buff, BuffBare, Skill }

    // 한 사람에게 일어난 일 하나. 같은 메시지의 조각을 사람별로 모아 한 줄로 쓴다(docs/ARCHITECTURE.md "줄 형식").
    private sealed class Part
    {
        public readonly long Pid;
        public readonly string Text;
        public readonly PartKind Kind;
        public string? Tag;
        public string Tail = "";
        // 값이 그대로인 버프 갱신이 능력치 원인으로 붙을 때 괄호 안에 쓸 것: "이름"(창에서는 버프 아이콘).
        public string? CauseNote;

        public Part(long pid, string text, PartKind kind = PartKind.Other)
        {
            Pid = pid; Text = text; Kind = kind;
        }

        public string Full => Tag is null ? Text + Tail : $"{Text} [{Tag}]{Tail}";
    }

    private static void Add(List<Part> parts, Part? part)
    {
        if (part is not null) parts.Add(part);
    }

    private static bool IsNumber(int wire) =>
        wire == ProtoReader.WireVarint || wire == ProtoReader.WireFixed32 || wire == ProtoReader.WireFixed64;

    private IReadOnlyList<(int CmdId, byte[] Body)>? _ahead;
    private int _aheadFrom;

    // 소켓이 OnFrame 직전에 부른다. 같은 읽기에서 이 프레임 뒤에 온 프레임들이다.
    public void SetLookahead(IReadOnlyList<(int CmdId, byte[] Body)>? frames, int from)
    {
        _ahead = frames;
        _aheadFrom = from;
    }

    private IEnumerable<byte[]> UpcomingHandLists()
    {
        if (_ahead is null) yield break;
        for (int i = _aheadFrom; i < _ahead.Count; i++)
            if (_ahead[i].CmdId == Op.RoomHeroCardChange) yield return _ahead[i].Body;
    }

    public void OnFrame(FrameHeader header, byte[] body)
    {
        int cmdId = header.CmdId;
        int errId = header.ErrId;
        // 허용목록 밖(걷기 등)이나 일찍 돌아가는 프레임도 게임 대기열에는 들어가므로, 어떤 분기보다 먼저 도착을 센다.
        long arrival = QueueTracker.Arrive(cmdId, header.DownSn, errId);

        if (_goldHold is { } waiting && Now() - waiting.At > GoldPairWindow) FlushGold();

        bool updatesRoster = cmdId is Op.MonsterRefresh or Op.RunningGame or Op.StartGame;
        if (cmdId != Op.MonsterRefresh) _frameSeq++;
        // 1109는 미뤄 둔 1040이 기다리는 목록이므로 먼저 반영한 뒤 푼다(아래 분기).
        if (!updatesRoster && cmdId != Op.RoomHeroCardChange) DrainDeferred();

        _group = ++_groupSeq;
        QueueTracker.NoteGroup(_group, arrival, cmdId);

        if (TimingTrace.Enabled)
            TimingTrace.Write($"frame cmd={cmdId} {Op.Name(cmdId)} up={header.UpSn} "
                              + $"down={header.DownSn} err={errId} len={body.Length} "
                              + $"seq={QueueTracker.ArrivalText(arrival)} grp={_group}");

        _kind = KindOf(cmdId);
        _units = 0;
        _detail = 0;
        _kindFromCause = cmdId == Op.UpdateHeroAttr;

        if (_finishGroup >= 0 && cmdId is not (Op.UpdateHeroAttr or Op.HeroSkillMoveEffect or Op.LandBuffs))
        {
            long finishGroup = _finishGroup;
            _finishGroup = -1;
            FlushGold();
            EmitLine("──────── 게임 종료 ────────", _finishKind, finishGroup);
        }

        if (header.UpSn != 0 && Op.TimingSync.Contains(cmdId)) MirrorSync?.Invoke(cmdId, body.Length);

        if (Op.GameEntry.Contains(cmdId))
        {
            if (errId == 0) BeginGame(Op.Name(cmdId));
            else Diag($"[game] {Op.Name(cmdId)}({cmdId}) err={errId}, ignored");
            return;
        }

        // 허용목록·덤프보다 먼저 가로챈다. 이 메시지에서는 내 id 말고 아무것도 읽지 않는다.
        if (cmdId == Op.Connect)
        {
            if (errId != 0 || !_logCards) return;
            long self = ReadConnectSelfId(body);
            _hands.SetMe(self);
            Diag($"[self] connect reply {body.Length} bytes, own id {(self != 0 ? "found" : "missing")}");
            return;
        }

        if (cmdId == Op.RoomHeroCardChange)
        {
            if (errId == 0 && _logCards) _hands.UpdateOwnList(body);
            DrainDeferred();
            return;
        }

        if (cmdId == Op.Move)
        {
            // 게임도 UpSn이 0인 것만 걷는다(내 요청의 메아리는 건너뜀).
            if (errId == 0 && header.UpSn == 0) DecodeMove(body);
            return;
        }

        if (!Op.Allowed.Contains(cmdId))
        {
            if (_traceUnknown) Diag($"skip cmd={cmdId,-5} len={body.Length}");
            return;
        }

        if (cmdId != Op.UpdateHeroAttr) _battleGroup = -1;

        // 허용목록 검사 뒤에 있어야 카드 메시지가 덤프되지 않는다.
        if (_hexDump.Contains(cmdId))
            Diag($"dump {Op.Name(cmdId)}({cmdId}) len={body.Length} {Hex(body, 96)}");

        switch (cmdId)
        {
            case Op.StartGame:
                if (errId != 0)
                {
                    Diag($"[game] StartGame(5020) err={errId}, ignored");
                    break;
                }
                // StartGameS2C가 이번 판 Room을 싣고 오므로 먼저 비우고 읽는다.
                BeginGame("StartGame");
                goto case Op.RunningGame;
            case Op.RunningGame:
                if (errId != 0)
                {
                    Diag($"[game] RunningGame(1003) err={errId}, ignored");
                    break;
                }
                TrackRoom(Roster.ReadRoomId(body));
                _lands.Update(body);
                if (_logCards) _hands.UpdateRoom(body);
                int printed = 0;
                if (_roster.Update(body))
                    foreach (long id in _roster.LastChanged)
                    {
                        if (!_roster.HasHero(id)) continue;
                        string skills = _roster.Skills(id);
                        Emit($"· 참가자 {_roster.Describe(id, _logPlayerIds)}"
                             + (skills.Length > 0 ? $"  [{skills}]" : ""));
                        printed++;
                    }
                Diag($"[game] {Op.Name(cmdId)}({cmdId}) roster changed={_roster.LastChanged.Count} printed={printed}");
                if (_roster.LastChanged.Count > 0 && _cache is not null)
                {
                    _cache.RoomId = _roomId;
                    _cache.Save();
                }
                break;
            case Op.MonsterRefresh:
                if (_roster.UpdateMonster(body)) _cache?.Save();
                if (_logCards) _hands.UpdateMonster(body);
                break;
            case Op.BattleUseCard: DecodeBattleUseCard(body); break;
            case Op.UseEffectCard: DecodeUseEffectCard(body); break;
            case Op.SelectRelic: DecodeSelectRelic(body); break;
            case Op.RoundStart: DecodeRoundStart(body); break;
            case Op.GameRoundChange:
                _round = (int)ReadNumberField(body, 1);
                NewPage();
                break;
            case Op.ActionStartNotify: DecodeActionStart(body); break;
            case Op.Battle: DecodeBattle(body); break;
            case Op.GameFinish:
                Diag("[game] GameFinish(1016)");
                _finishGroup = _group;
                _finishKind = _kind;
                break;
            case Op.UpdateHeroAttr:
                if (HasUnknownTarget(body) || NeedsOwnList(body))
                {
                    Defer(body);
                    break;
                }
                DecodeUpdateHeroAttr(new ProtoReader(body, 0, body.Length));
                break;
            case Op.HeroSkillMoveEffect: DecodeSkillMoveEffect(body); break;
            case Op.LandBuffs: DecodeLandBuffs(body); break;
            case Op.ThrowDice: DecodeThrowDice(body); break;
            case Op.MoveAgain: DecodeMoveAgain(body); break;
            case Op.TriggerEvent: DecodeTriggerEvent(body); break;
            case Op.RoomShortChat: if (LogChat) DecodeShortChat(body); break;
            case Op.ChatMapMarkers: if (LogChat) DecodeMapMarker(body); break;
        }

        if (updatesRoster) DrainDeferred();
    }

    private void Defer(byte[] body)
    {
        if (_deferred.Count >= DeferCapacity)
        {
            _deferred.Dequeue();
            Diag("[game] deferred UpdateHeroAttr queue full, dropped 1");
        }
        _deferred.Enqueue((body, _group, _kind, _units, _battleGroup, _frameSeq, Now()));
    }

    // 앞 항목이 풀려야 뒤 항목도 나간다. 기한은 도착 순서대로 단조라 앞이 안 끝났으면 뒤도 안 끝났다.
    private void DrainDeferred()
    {
        DateTime now = Now();
        while (_deferred.Count > 0)
        {
            var d = _deferred.Peek();
            bool waiting = _frameSeq - d.Frame < DeferFrames && now - d.At < DeferWindow;
            if (waiting && (HasUnknownTarget(d.Body) || NeedsOwnList(d.Body))) break;
            _deferred.Dequeue();
            FlushDeferred(d);
        }
    }

    private void FlushDeferred((byte[] Body, long Group, LineKind Kind, int Units, long BattleGroup, long Frame, DateTime At) d)
    {
        (long group, LineKind kind, int units, bool fromCause, long battleGroup) =
            (_group, _kind, _units, _kindFromCause, _battleGroup);
        (_group, _kind, _units, _kindFromCause, _battleGroup) = (d.Group, d.Kind, d.Units, true, d.BattleGroup);
        DecodeUpdateHeroAttr(new ProtoReader(d.Body, 0, d.Body.Length));
        (_group, _kind, _units, _kindFromCause, _battleGroup) = (group, kind, units, fromCause, battleGroup);
    }

    // 1040은 내 손패도 가려 오고 실제 목록 1109가 뒤따른다. 둘이 다른 읽기로 나뉘면 1109가 올 때까지 미룬다.
    private bool NeedsOwnList(byte[] body)
    {
        if (!_logCards) return false;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field != 4 || wire != ProtoReader.WireLength) { if (!r.Skip(wire)) return false; continue; }
            if (!r.TryReadMessage(out var effect)) return false;
            long target = 0;
            while (effect.NextField(out int f, out int w))
            {
                if (f == 1 && IsNumber(w))
                {
                    if (!effect.TryReadNumber(w, out target)) return false;
                }
                else if (f == HandField && w == ProtoReader.WireLength)
                {
                    if (!effect.TryReadMessage(out var hand)) return false;
                    if (_hands.WaitsForOwnList(target, hand, UpcomingHandLists())) return true;
                }
                else if (!effect.Skip(w))
                {
                    return false;
                }
            }
        }
        return false;
    }

    private bool HasUnknownTarget(byte[] body)
    {
        if (_roster.IsEmpty) return false;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 4 && wire == ProtoReader.WireLength && r.TryReadMessage(out var effect))
            {
                while (effect.NextField(out int f, out int w))
                {
                    if (f == 1 && IsNumber(w))
                    {
                        if (effect.TryReadNumber(w, out long target) && target != 0 && !_roster.Knows(target))
                            return true;
                        break;
                    }
                    if (!effect.Skip(w)) break;
                }
            }
            else if (!r.Skip(wire))
            {
                break;
            }
        }
        return false;
    }

    // ConnectS2C {4: Player {1: Id}}. 다른 필드는 열지 않고 건너뛴다.
    private static long ReadConnectSelfId(byte[] body)
    {
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 4 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var player)) return 0;
                while (player.NextField(out int f, out int w))
                {
                    if (f == 1 && IsNumber(w)) return player.TryReadNumber(w, out long id) ? id : 0;
                    if (!player.Skip(w)) return 0;
                }
                return 0;
            }
            if (!r.Skip(wire)) return 0;
        }
        return 0;
    }

    private string CardLabel(long cardId, string unnamed = "카드 #") =>
        _names.Lookup("card", cardId) is { } n ? CardText(cardId, n) : $"{unnamed}{cardId}";

    // 앞에 이미 "카드"가 붙는 줄이라 이름표에 없는 카드는 #id만 쓴다.
    private string CardNames(List<long> ids) => string.Join(", ", ids.Select(id => CardLabel(id, "#")));

    private string CardText(long cardId, string name) =>
        Palette.Card($"\"{name}\"", _names.Lookup("cardtype", cardId));

    private static string Hex(byte[] b, int max)
    {
        int n = Math.Min(b.Length, max);
        var sb = new StringBuilder(n * 2 + 8);
        for (int i = 0; i < n; i++) sb.Append(b[i].ToString("x2"));
        if (n < b.Length) sb.Append("...");
        return sb.ToString();
    }

    private void NewPage()
    {
        FlushGold();
        Diag($"[game] round {_round}");
        try { MirrorNewPage?.Invoke(_round, _group); } catch { }
        if (!FileFollowsOverlay) WriteFile(LogFileWriter.RoundRule(_round));
    }

    public void LeftGame() => _cache?.Discard();

    private void BeginGame(string why)
    {
        Diag($"[game] new game ({why}); roster/round/state reset");
        _cache?.Discard();
        Reset();
        _roomId = 0;
        MirrorClear?.Invoke();
    }

    private void TrackRoom(long roomId)
    {
        if (roomId == 0)
        {
            Diag("[game] room message without room id");
            return;
        }
        if (_roomId == roomId) return;

        if (_roomId == 0)
        {
            Diag("[game] room adopted for this game");
            if (_cacheRoom != roomId) _cache?.Discard();
        }
        else
        {
            BeginGame("room changed without a start signal");
        }
        _roomId = roomId;
        _cacheRoom = roomId;
    }


    private void Reset()
    {
        _roster.Clear();
        _lands.Clear();
        _round = 0;
        _turnOwner = 0;
        _finishGroup = -1;
        _hands.Clear();
        if (_deferred.Count > 0)
        {
            Diag($"[game] dropped {_deferred.Count} deferred UpdateHeroAttr on reset");
            _deferred.Clear();
        }
        ResetSaid();
        ResetTurn();
        ResetCards();
        ResetEffects();
        ResetLand();
        ResetBuffs();
        if (!FileFollowsOverlay) _file?.Truncate();
    }

    public void Close() => _file?.Close();

    private void Emit(string line) => EmitIn(line, _group);

    private void AdvanceOverlay(LineKind kind)
    {
        try { MirrorAdvance?.Invoke(kind, _group, _units); } catch { }
    }

    private void EmitLine(string line, LineKind kind, long group, int units = 0)
    {
        try { Mirror?.Invoke(line, kind, group, units, kind == _kind ? _detail : 0); } catch { }
        if (!FileFollowsOverlay) WriteFile(Palette.Strip(line));
    }

    private static LineKind KindOf(int cmdId) => cmdId switch
    {
        Op.RoundStart or Op.GameRoundChange => LineKind.Round,
        Op.ActionStartNotify => LineKind.Turn,
        Op.ThrowDice => LineKind.Dice,
        Op.MoveAgain => LineKind.Move,
        Op.TriggerEvent => LineKind.Land,
        Op.Battle => LineKind.Attack,
        Op.BattleUseCard => LineKind.Submit,
        Op.UseEffectCard => LineKind.Card,
        Op.LandBuffs => LineKind.Skill,
        Op.SelectRelic => LineKind.Relic,
        Op.UpdateHeroAttr => LineKind.Effect,
        _ => LineKind.Immediate,
    };

    // 결과에 행동의 연출 길이를 또 붙이면 같은 연출을 두 번 기다리게 된다.
    private static LineKind KindOfCause(long causeSource) => causeSource switch
    {
        BattleCause => LineKind.Hit,
        LandCause or LandBuffCause => LineKind.Land,
        _ => LineKind.Effect,
    };

    private void Diag(string line) => _log.LogInfo(line);

    // 진단 줄에도 playerId(영구 계정 uid)를 원문으로 찍지 않는다.
    private string Who(long id) => Palette.Strip(_roster.Name(id));

    private void WriteFile(string plain) => _file?.Append(plain);
}
