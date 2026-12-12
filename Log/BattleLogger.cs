using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AstralPartyBattleLog.Net;
using AstralPartyBattleLog.Proto;
using BepInEx.Logging;

namespace AstralPartyBattleLog.Log;

/// <summary>허용목록 프레임을 디코딩해 로그 줄로 만든다. 소켓 IO 스레드에서 호출된다.</summary>
internal sealed class BattleLogger
{
    private readonly ManualLogSource _log;
    private readonly LogFileWriter? _file;
    private readonly bool _traceUnknown;
    private readonly HashSet<int> _hexDump;
    private readonly bool _logPlayerIds;
    private readonly bool _logCards;

    public bool LogChat { get; init; } = true;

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

    private readonly Dictionary<long, (long Node, long BuffId)> _landSummons = new();
    private readonly Dictionary<long, (long Pid, BuffInfo Info)> _buffs = new();
    private long _saidSkillUse;
    private GoldHold? _goldHold;

    private static readonly TimeSpan GoldPairWindow = TimeSpan.FromMilliseconds(600);

    private sealed class GoldHold
    {
        public long Actor, Pid, Change, Ori, Curr, CauseSource, CauseId;
        public string CauseText = "";
        public List<string> Lines = new();
        public List<Part> Hands = new();
        public DateTime At;
        public LineKind Kind;
        public long Group;
    }

    private (long Pid, long Change, long Ori, long Curr)? _goldSeen;
    private bool _goldSeenMany;

    // 한 메시지에 같은 스킬·같은 대상이 두 번 오기도 한다(실측: `스킬 발동 "훔치기" → ?43838` 두 줄).
    private readonly HashSet<(long SkillId, long Pid)> _skillFired = new();
    private string? _causeSkillLine;
    private Part? _causeSkillPart;

    // 한 PK에 여러 장 낼 수 있으므로(RoundStartS2C.useCardMaxNum) 같은 uid 반복만 막는다.
    private readonly HashSet<(long Pid, long CardUid)> _cardSubmits = new();
    // 이 차례에 발동한 이벤트 칸. 결과가 몇 초 뒤에 와도 발동 줄 아래에 머리줄 없이 붙인다.
    private (long Pid, long EventId) _triggered;
    private bool _causeNamesRelic;

    private long _saidSource = -1;
    private long _saidId;
    private long _saidActor;
    private DateTime _saidAt;

    // 한 행동의 메시지는 수 ms 안에 몰려 온다. 창이 없으면 한참 뒤의 무관한 줄이 머리줄 없이 붙는다.
    private static readonly TimeSpan SaidWindow = TimeSpan.FromSeconds(2);

    private readonly Dictionary<long, DateTime> _downAt = new();
    private readonly Dictionary<long, (int Index, int Count)> _downFold = new();
    private static readonly TimeSpan DownWindow = TimeSpan.FromSeconds(3);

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

    private string? _saidCardName;

    private static readonly Dictionary<int, (long BuffId, string Fallback)> Stacks = new()
    {
        [15] = (10004, "치유"),
        [16] = (10005, "스타라이트"),
        [17] = (10006, "표식"),
        [21] = (10008, "반격"),
        [22] = (10009, "개조"),
        [28] = (10012, "정신"),
        [31] = (10014, "에너지"),
        [32] = (10013, "증거"),
    };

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

        if (_goldHold is { } waiting && DateTime.UtcNow - waiting.At > GoldPairWindow) FlushGold();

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
        _deferred.Enqueue((body, _group, _kind, _units, _battleGroup, _frameSeq, DateTime.UtcNow));
    }

    // 앞 항목이 풀려야 뒤 항목도 나간다. 기한은 도착 순서대로 단조라 앞이 안 끝났으면 뒤도 안 끝났다.
    private void DrainDeferred()
    {
        DateTime now = DateTime.UtcNow;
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

    private void DecodeRoundStart(byte[] body)
    {
        var r = new ProtoReader(body, 0, body.Length);
        long round = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) round = v;
        }
        _round = (int)round;
        // 필드 5(PlayerId)는 내 id로 쓰지 않는다. 2026-12-11 연습 판에서 내 id가 아니었고, 남의 손패는 실제 카드 id로 오므로
        // 잘못 잡으면 남의 카드 이름이 찍힌다.
        _turnOwner = 0;
        _saidSkillUse = 0;
        _cardSubmits.Clear();
        _triggered = default;
        NewPage();
    }

    private void Said(long source, long id, long actor)
    {
        _saidSource = source;
        _saidId = id;
        _saidActor = actor;
        _saidAt = DateTime.UtcNow;
    }

    private void DecodeActionStart(byte[] body)
    {
        var r = new ProtoReader(body, 0, body.Length);
        long pid = 0, die = 0, hospital = 0, stop = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: die = v; break;
                case 3: hospital = v; break;
                case 4: stop = v; break;
            }
        }
        _turnOwner = pid;
        _walk = null;
        Said(-1, 0, 0);
        _saidSkillUse = 0;
        _cardSubmits.Clear();
        _triggered = default;
        var note = new StringBuilder();
        if (die != 0) note.Append(" [기절]");
        if (hospital != 0) note.Append(" [회복]");
        if (stop != 0) note.Append(" [턴중단]");
        // 회복 중인 차례는 게임이 차례 배너 대신 생각 중 팁을 띄운다. 화면 신호 짝짓기에서 뺀다.
        _detail = hospital != 0 ? 1 : 0;
        Emit($"{RoundTag} ▶ {_roster.Name(pid)}{note}");
    }

    private void DecodeThrowDice(byte[] body)
    {
        long movePoint = 0, pid = 0;
        var vals = new List<long>();
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 1 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var packed)) break;
                while (packed.HasMore && packed.TryReadFixed32(out long v)) vals.Add(v);
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long n)) break;
            switch (field)
            {
                case 1: vals.Add(n); break;
                case 2: movePoint = n; break;
                case 3: pid = n; break;
            }
        }

        var sb = new StringBuilder($"{RoundTag} {_roster.Name(pid)} ");
        sb.Append(vals.Count > 0 ? $"{Palette.Icon("move", "주사위 ")}{string.Join("+", vals)}" : "주사위");

        long sum = 0;
        foreach (long v in vals) sum += v;
        long steps = movePoint != 0 ? movePoint : sum;
        _units = (int)steps;
        // 화면 오브젝트 이름에 눈이 실리는 것은 캐릭터 주사위에서만 확인했다. 여러 개면 눈마다 따로 실린다.
        if (vals.Count is >= 1 and <= 4 && vals.All(v => v is > 0 and < 100) && _roster.IsCharacter(pid))
        {
            int code = 0;
            for (int i = vals.Count - 1; i >= 0; i--) code = code * 100 + (int)vals[i];
            _detail = code;
        }
        // 칸 수는 주사위 눈의 합과 다를 때만 적는다.
        if (steps != 0 && steps != sum) sb.Append($" → {steps}칸");
        Emit(sb.ToString());
        _walk = new Walk { Pid = pid, Said = steps };
    }

    private void DecodeMoveAgain(byte[] body)
    {
        long pid = 0, movePoint = 0;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == 2) movePoint = v;
        }
        _units = (int)movePoint;
        if (movePoint != 0) Emit($"{RoundTag} {_roster.Name(pid)} 추가 이동 {movePoint}칸");
        if (_walk is { } w && w.Pid == pid) w.Said += movePoint;
        else _walk = new Walk { Pid = pid, Said = movePoint };
    }

    // 주사위·재이동이 알린 칸 수와 실제로 걸은 칸 수(MoveS2C 칸 목록의 합). 걷기가 끝난 뒤 스킬·칩 효과로 경로가
    // 덧붙으면 게임은 MoveS2C만 더 보낸다(CharacterMove가 남은 칸 0에서 새 목록 길이로 다시 걷는다).
    private sealed class Walk
    {
        public long Pid, Said, Walked;
        public bool Ended;
        public string Cause = "";
    }

    private Walk? _walk;

    // MoveS2C {1: PlayerId, 2: NodeIds(packed sfixed32, 출발 칸 제외), 3: End}
    private void DecodeMove(byte[] body)
    {
        long pid = 0, end = 0, nodes = 0;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 2 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var packed)) return;
                while (packed.HasMore && packed.TryReadFixed32(out _)) nodes++;
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) return; continue; }
            if (!r.TryReadNumber(wire, out long v)) return;
            if (field == 1) pid = v;
            else if (field == 2) nodes++;
            else if (field == 3) end = v;
        }
        if (_walk is not { } w || w.Pid != pid || pid == 0) return;

        w.Walked += nodes;
        if (end == 0) return;
        w.Ended = true;
        // 알린 칸 수보다 더 걸었을 때만 적는다. 덜 걸은 경우(바리케이드 등)는 이어 걷기도 있어 끝을 확정할 수 없다.
        if (w.Walked <= w.Said) return;
        long extra = w.Walked - w.Said;
        string why = w.Cause.Length > 0 ? $" ({w.Cause})" : "";
        Emit($"{RoundTag} {_roster.Name(pid)} 추가 이동 {extra}칸 → 총 {w.Walked}칸{why}");
        w.Said = w.Walked;
        w.Cause = "";
    }

    // 이벤트 이름을 줄 맨 앞에 먼저 적는다. 결과 줄 끝의 (이벤트 "…")는 창 폭을 넘으면 잘려 보이지 않았다.
    // 뒤따르는 1040(원인 이벤트)은 Said로 머리줄 없이 이 줄 아래에 붙는다.
    private void DecodeTriggerEvent(byte[] body)
    {
        long pid = 0, eventId = 0;
        var targets = new List<long>();
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 3 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var packed)) break;
                while (packed.HasMore && packed.TryReadFixed64(out long t))
                    if (t != 0 && !targets.Contains(t)) targets.Add(t);
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == 2) eventId = v;
        }
        if (pid == 0 || eventId <= 0) return;

        string name = _names.Lookup("event", eventId) is { } n ? Palette.Event($"\"{n}\"") : $"#{eventId}";
        targets.Remove(pid);
        string to = targets.Count > 0 ? " → " + string.Join(", ", targets.Select(_roster.Name)) : "";
        Emit($"{RoundTag} {_roster.Name(pid)} 이벤트 {name}{to}");
        Said(EventCause, eventId, pid);
        _triggered = (pid, eventId);
    }

    // 공개 전에는 cardId가 0으로 오므로 0 이하는 버린다.
    private void DecodeBattleUseCard(byte[] body)
    {
        long pid = 0, cardId = 0, noCard = 0;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: cardId = v; break;
                case 3: noCard = v; break;
            }
        }
        // uid는 종류를 알 수 없는 런타임 값이라 진단에만 남긴다.
        if (_traceUnknown) Diag($"battle-card pid={Who(pid)} cardUid={cardId} noCard={noCard}");

        if (noCard != 0)
        {
            if (_logCards) Emit($"{RoundTag} {_roster.Name(pid)} 카드 안 냄");
            else AdvanceOverlay(_kind);
            return;
        }
        // 낸 사실은 뒤따르는 손패 줄(카드 -1 (손패 3))이 알린다. "카드 제출" 줄은 같은 일을 두 줄로 적어 뺐다(사용자 요청).
        if (cardId > 0 && _cardSubmits.Add((pid, cardId))) AdvanceOverlay(_kind);
    }

    private void DecodeUseEffectCard(byte[] body)
    {
        long pid = 0, cardId = 0, skillId = 0, useSkill = 0;
        var targets = new List<long>();
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            // 필드 3은 packed repeated sfixed64다. 숫자 wire로만 읽으면 통째로 건너뛴다.
            if (field == 3 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var packed)) break;
                while (packed.HasMore && packed.TryReadFixed64(out long t)) targets.Add(t);
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: cardId = v; break;
                case 3: targets.Add(v); break;
                case 8: useSkill = v; break;
                case 9: skillId = v; break;
            }
        }

        if (useSkill != 0)
        {
            // 스킬은 카드가 아니다 — LogCards와 무관하게 남긴다.
            var skill = new StringBuilder($"{RoundTag} {_roster.Name(pid)} 스킬 사용");
            if (_names.Lookup("skill", skillId) is { } name) skill.Append($" \"{name}\"");
            AppendTargets(skill, targets);
            _kind = LineKind.Skill;
            Emit(skill.ToString());
            _saidSkillUse = pid;
            _activeSkillId = skillId;
            _activeSkillCaster = pid;
            _activeSkillAt = DateTime.UtcNow;
            Said(SkillCause, skillId, pid);
            return;
        }

        if (cardId <= 0) return;
        // LogCards가 꺼져 있어도 발표한 것으로 둬야 뒤따르는 머리줄이 카드를 드러내지 않는다.
        Said(CardCause, cardId, pid);
        _saidCardName = _logCards ? Palette.Strip(CardLabel(cardId)) : null;
        if (!_logCards) { AdvanceOverlay(_kind); return; }
        string label = _names.Lookup("cardtype", cardId) == "Build" ? "건물카드" : "효과카드";
        var sb = new StringBuilder($"{RoundTag} {_roster.Name(pid)} {label} {CardLabel(cardId)}");
        AppendTargets(sb, targets);
        Emit(sb.ToString());
    }

    private void DecodeSelectRelic(byte[] body)
    {
        long pid = 0, relicId = 0, reroll = 0;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: relicId = v; break;
                case 3: reroll = v; break;
            }
        }
        if (reroll != 0 || relicId == 0) return;

        string text = RelicText(relicId);
        Emit($"{RoundTag} {_roster.Name(pid)} 칩 획득 "
             + (text.Length > 0 ? text : $"#{relicId}"));
        Said(RelicCause, relicId, pid);
    }

    // GameLogic.MessageType — 맵 마커 문자열 "종류, 인자, ..."의 첫 값
    private const long LandMarkMsg = 3, RelicMsg = 4, PveEventMsg = 6, PveTaskMsg = 7,
                       CardMsg = 8, SkillMsg = 9, PlayerMarkMsg = 10;

    // 카드·칩 공유가 함께 쓰는 마커(BattleCardMessage.MarkId), 스킬·미션 공유가 쓰는 문구 id
    private const long ItemShareMark = 40018;
    private const long SkillReadyChat = 40010, SkillCooldownChat = 40011, PveTaskChat = 40015;
    private const long OtherSkillReadyChat = 40021, OtherSkillCooldownChat = 40022;

    // 플레이어 마커는 게임 대사 대신 "누가 누구에게 무엇을"로 적는다. 표에 없는 마커는 게임 대사를 쓴다.
    private static readonly Dictionary<long, string> PlayerMarks = new()
    {
        [40008] = "치유 예정",
        [40009] = "코인 전송 예정",
        [40007] = "카드 수 지목",
        [40012] = "경계",
        [40013] = "집중 공격",
        [40014] = "담당",
        [40005] = "치료 요청",
        [40006] = "코인 요청",
        [40017] = "카드 요청",
    };

    private void DecodeShortChat(byte[] body)
    {
        (long pid, long chatId, _) = ReadChat(body);
        if (pid == 0 || chatId == 0) return;
        Emit($"{RoundTag} {_roster.Name(pid)} 빠른 대화: \"{_names.Lookup("chat", chatId) ?? $"#{chatId}"}\"");
    }

    private void DecodeMapMarker(byte[] body)
    {
        (long pid, _, string? msg) = ReadChat(body);
        if (pid == 0 || string.IsNullOrEmpty(msg)) return;

        string[] parts = msg.Split(',');
        long Arg(int i) => i < parts.Length && long.TryParse(parts[i].Trim(), out long v) ? v : 0;

        string who = _roster.Name(pid);
        string? line = Arg(0) switch
        {
            LandMarkMsg => ChatText("chatmark", Arg(1)) is { } t ? $"{who} 마커: {t} ({LandText(Arg(2))})" : null,
            PlayerMarkMsg => PlayerMarkLine(who, pid, Arg(1), Arg(2)),
            CardMsg => Shared(who, ChatText("chatmark", ItemShareMark, CardLabel(Arg(1)))),
            RelicMsg => Shared(who, ChatText("chatmark", ItemShareMark,
                RelicText(Arg(1)) is { Length: > 0 } relic ? relic : $"칩 #{Arg(1)}")),
            // 2026-11-12부터 "9, 대상 id, 쿨타임"이고 대상 id는 계정 uid다. 그 전 형식 "9, 쿨타임"도 받는다.
            SkillMsg => parts.Length >= 3 ? SkillShare(who, pid, Arg(1), Arg(2)) : SkillShare(who, pid, pid, Arg(1)),
            PveEventMsg => Shared(who, ChatText("chatmark", Arg(1), Arg(2).ToString(),
                parts.Length > 3 ? EventCardsText(parts[3]) : "?")),
            PveTaskMsg => Shared(who, ChatText("chat", PveTaskChat,
                _names.Lookup("mission", Arg(1)) is { } title ? $"\"{title}\"" : $"#{Arg(1)}")),
            _ => null,
        };

        if (line is null)
        {
            Diag($"[chat] unhandled marker from {Who(pid)}: '{MaskIds(parts)}'");
            return;
        }
        Emit($"{RoundTag} {line}");
    }

    private string? PlayerMarkLine(string who, long pid, long target, long markId)
    {
        string whom = _roster.Name(target);
        if (PlayerMarks.TryGetValue(markId, out string? action))
            return target == pid ? $"{who} {action}" : $"{who} -> {whom} {action}";
        return ChatText("chatmark", markId, whom) is { } t ? $"{who} 마커: {t}" : null;
    }

    // 처리하지 못한 마커는 인자 모양을 봐야 하지만, 플레이어 마커의 대상 인자가 계정 uid다.
    // 마커 인자로 오는 설정 id(마커 문구·칸·카드·칩·이벤트)는 모두 100만 미만이라, 명단에 없는 큰 수는 uid로 보고 가린다.
    private string MaskIds(string[] parts) => string.Join(",", parts.Select(p =>
        !long.TryParse(p.Trim(), out long v) ? p
        : _roster.IsCharacter(v) ? Who(v)
        : Math.Abs(v) >= 1_000_000 ? "#"
        : p));

    private string? SkillShare(string who, long pid, long target, long cooldown)
    {
        string turns = cooldown.ToString();
        if (target == pid)
            return Shared(who, cooldown == 0 ? ChatText("chat", SkillReadyChat) : ChatText("chat", SkillCooldownChat, turns));
        string whom = _roster.Name(target);
        return Shared(who, cooldown == 0
            ? ChatText("chat", OtherSkillReadyChat, whom)
            : ChatText("chat", OtherSkillCooldownChat, whom, turns));
    }

    // 이벤트 카드 목록은 "a|b" 꼴이고 끝에 빈 칸이 붙어 오기도 한다. 게임처럼 빈 칸은 버린다.
    private string EventCardsText(string list)
    {
        var cards = list.Split('|')
            .Select(e => e.Trim())
            .Where(e => e.Length > 0)
            .Select(e => long.TryParse(e, out long id) && _names.Lookup("eventcard", id) is { } name ? $"\"{name}\"" : $"#{e}")
            .ToList();
        return cards.Count > 0 ? string.Join(" & ", cards) : "?";
    }

    private static string? Shared(string who, string? text) => text is null ? null : $"{who} 공유: {text}";

    // string.Format을 쓰지 않는다 — 번역문에 짝 없는 중괄호가 하나만 있어도 예외가 난다.
    private string? ChatText(string kind, long id, params string[] args)
    {
        if (_names.Lookup(kind, id) is not { } text) return null;
        for (int i = 0; i < args.Length; i++) text = text.Replace($"{{{i}}}", args[i]);
        return text;
    }

    // RoomShortChatS2C {1:PlayerId, 2:Index} / ChatMapMarkersS2C {1:PlayerId, 2:Msg}
    private static (long Pid, long Number, string? Text) ReadChat(byte[] body)
    {
        long pid = 0, number = 0;
        string? text = null;
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (wire == ProtoReader.WireLength)
            {
                if (field == 2) { if (!r.TryReadString(out string s)) break; text = s; }
                else if (!r.Skip(wire)) break;
                continue;
            }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == 2) number = v;
        }
        return (pid, number, text);
    }

    private void AppendTargets(StringBuilder sb, List<long> targets)
    {
        if (targets.Count == 0) return;
        sb.Append(" → ");
        for (int i = 0; i < targets.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(_roster.Name(targets[i]));
        }
    }

    private void DecodeBattle(byte[] body)
    {
        var outer = new ProtoReader(body, 0, body.Length);
        if (!outer.NextField(out int f, out int w) || f != 1 || w != ProtoReader.WireLength) return;
        if (!outer.TryReadMessage(out var b)) return;

        ProtoReader atk = default, def = default;
        long battleId = 0, isEnd = 0, isPursuit = 0, fightBack = 0, skillPlayer = 0;

        while (b.NextField(out int field, out int wire))
        {
            if (wire == ProtoReader.WireLength && field is 2 or 3)
            {
                if (!b.TryReadMessage(out var role)) return;
                if (field == 2) atk = role;
                else def = role;
            }
            else if (IsNumber(wire))
            {
                if (!b.TryReadNumber(wire, out long v)) return;
                switch (field)
                {
                    case 1: battleId = v; break;
                    case 5: isEnd = v; break;
                    case 7: isPursuit = v; break;
                    case 8: fightBack = v; break;
                    case 9: skillPlayer = v; break;
                }
            }
            else if (!b.Skip(wire)) return;
        }

        // PK 카드(BattleRole 필드 23)는 끝 프레임에서만 읽는다. 게임도 그 프레임에서만 결과 창에 그린다
        // (FightLogic → PlayBattleResult). 진행 중 프레임에 실려 와도 화면에는 아직 없다.
        bool withCards = isEnd != 0 && _logCards;
        Role attacker = DecodeRole(atk, withCards), defender = DecodeRole(def, withCards);

        if (TimingTrace.Enabled)
            TimingTrace.Write($"battle id={battleId} end={isEnd} "
                              + $"{Palette.Strip(_roster.Name(attacker.PlayerId))} vs "
                              + $"{Palette.Strip(_roster.Name(defender.PlayerId))} pursuit={isPursuit} back={fightBack}");

        if (isEnd == 0)
        {
            if (_traceUnknown) Diag($"battle #{battleId} in progress, len={body.Length}");
            return;
        }

        var tags = new StringBuilder();
        if (fightBack != 0) tags.Append(' ').Append(Palette.Icon("counter", "반격"));
        _detail = fightBack != 0 ? 1 : 0;
        if (isPursuit != 0) tags.Append(" 추격");
        if (skillPlayer != 0) tags.Append($" [스킬 {_roster.Name(skillPlayer)}]");

        // 방어자가 회피를 고르면 게임은 회피가 성공했을 때 공격자 카드를 그리지 않는다(BattleShowDirector.DodgePoint_Show).
        // 성공 여부는 이 프레임에 없어서 공격자 카드를 뺀다.
        string attackerCards = defender.Dodge != 0 ? "" : PkCards(attacker);
        Emit($"{RoundTag} {Palette.Icon("pk", "PK")}{tags} {attacker.Format(_roster, _names, attacking: true)}{attackerCards}"
             + $" vs {defender.Format(_roster, _names, attacking: false)}{PkCards(defender)}");
        Said(BattleCause, 0, attacker.PlayerId);
        _battleGroup = _group;
    }

    // 결과 창의 카드 칸 수(FightWindow.RefreshCardList). 여덟째부터는 게임도 그리지 않는다.
    private const int PkCardSlots = 7;

    // 한 장은 이름을, 여러 장은 이름 대신 장마다 더한 값을 적는다. 이름을 늘어놓으면 창 폭을 넘어 잘린다.
    // 게임 PK 화면도 능력치 뒤에 카드마다 +N을 쌓아 보여 준다(BattleShowDirector.GetPointInfos).
    // 그 값은 앞 능력치에 이미 들어 있다.
    private string PkCards(Role role)
    {
        if (role.Cards is not { Count: > 0 } cards) return "";
        var shown = cards.Take(PkCardSlots).ToList();
        if (shown.Count == 1) return $" {CardNames(shown.Select(c => c.Id).ToList())}";
        string bonuses = string.Concat(shown.Select(c => c.Bonus < 0 ? $"{c.Bonus}" : $"+{c.Bonus}"));
        return $" ({Palette.Icon("card", "카드 ")}{bonuses})";
    }

    private readonly struct Role
    {
        public readonly long PlayerId, Atk, Def, Point, Dodge, HeroId, ChainAttacker, ChainDamage;
        public readonly List<(long Id, long Bonus)>? Cards;

        public Role(long playerId, long atk, long def, long point, long dodge,
                    long heroId, long chainAttacker, long chainDamage, List<(long Id, long Bonus)>? cards)
        {
            PlayerId = playerId; Atk = atk; Def = def; Point = point; Dodge = dodge;
            HeroId = heroId; ChainAttacker = chainAttacker; ChainDamage = chainDamage; Cards = cards;
        }

        public string Format(Roster roster, NameTable names, bool attacking)
        {
            string who = roster.Name(PlayerId);
            var sb = new StringBuilder(who);
            if (HeroId != 0 && Palette.Strip(who).StartsWith("?", System.StringComparison.Ordinal))
            {
                string? hero = names.Lookup("character", HeroId) ?? names.Lookup("monster", HeroId);
                sb.Append(hero is null ? $"(hero{HeroId})" : $"({hero})");
            }
            // isEnd 프레임의 Atk/Def에는 주사위(Point)가 이미 합산돼 있다. "능력치+주사위"로 적는다.
            long stat = (attacking ? Atk : Def) - Point;
            string value = Point != 0 ? $"{stat}+{Point}" : $"{stat}";
            sb.Append(' ').Append(Palette.Icon(attacking ? "atk" : "def", ""))
              .Append(attacking ? Palette.Attack(value) : Palette.Defense(value));
            if (Dodge != 0) sb.Append(" [회피]");
            if (ChainDamage != 0) sb.Append($" 연계{ChainDamage}({roster.Name(ChainAttacker)})");
            return sb.ToString();
        }
    }

    private static Role DecodeRole(ProtoReader r, bool withCards)
    {
        long pid = 0, atk = 0, def = 0, point = 0, dodge = 0, heroId = 0, chain = 0, chainDmg = 0;
        List<(long Id, long Bonus)>? cards = null;
        while (r.NextField(out int field, out int wire))
        {
            // 필드 23 = repeated cardCombat {1: CardId, 2: CardBonus}. 필드 5(useCards)와 달리 uid가 아니라 설정 id다.
            if (field == 23 && wire == ProtoReader.WireLength && withCards)
            {
                if (!r.TryReadMessage(out var combat)) break;
                long cardId = ReadNumberField(combat, 1);
                if (cardId > 0) (cards ??= new()).Add((cardId, ReadNumberField(combat, 2)));
                continue;
            }
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: atk = v; break;
                case 3: def = v; break;
                case 6: point = v; break;
                case 7: dodge = v; break;
                case 13: heroId = v; break;
                case 15: chain = v; break;
                case 16: chainDmg = v; break;
            }
        }
        return new Role(pid, atk, def, point, dodge, heroId, chain, chainDmg, cards);
    }

    // HeroSkillMoveEffectS2C가 이 메시지를 봉투에 담아 오므로 byte[]가 아니라 ProtoReader를 받는다.
    private void DecodeUpdateHeroAttr(ProtoReader r)
    {
        long actor = 0, causeSource = 0, causeId = 0;
        string cause = "";
        var parts = new List<Part>();
        _goldSeen = null;
        _goldSeenMany = false;
        _causeNamesRelic = false;
        _msgActor = 0;
        _skillFired.Clear();
        _causeSkillLine = null;
        _causeSkillPart = null;
        _downFold.Clear();
        _msgTargets.Clear();

        while (r.NextField(out int field, out int wire))
        {
            if (field == 1 && IsNumber(wire))
            {
                if (!r.TryReadNumber(wire, out actor)) return;
                _msgActor = actor;
            }
            else if (field == 2 && wire == ProtoReader.WireLength && r.TryReadMessage(out var causeMsg))
            {
                (cause, causeSource, causeId) = DecodeCause(causeMsg);
                _causeNamesRelic = causeSource == RelicCause && RelicText(causeId).Length > 0;
            }
            else if (field == 4 && wire == ProtoReader.WireLength && r.TryReadMessage(out var effect))
            {
                DecodeEffect(effect, parts, causeSource, causeId);
            }
            else if (!r.Skip(wire))
            {
                return;
            }
        }

        long pkGroup = -1;
        if (_kindFromCause)
        {
            _kind = KindOfCause(causeSource);
            if (causeSource == BattleCause) pkGroup = _battleGroup;
        }

        // 걷기가 끝난 뒤 온 효과의 원인은 뒤따르는 연장 이동의 원인 후보다.
        if (_walk is { Ended: true } walk && cause.Length > 0 && (actor == 0 || actor == walk.Pid)) walk.Cause = cause;

        if (parts.Count == 0 && _causeSkillLine is null) return;

        long who = actor != 0 ? actor
            : _msgTargets.Count == 0 || _msgTargets.Contains(_turnOwner) ? _turnOwner
            : _msgTargets.Count == 1 ? _msgTargets.First()
            : 0;
        // 원인 없는 메시지는 앞 줄의 결과가 아니다. 사람별 한 줄로 합친 뒤로는 들여쓰면 앞 줄 때문에 생긴 일처럼 읽힌다.
        bool alreadySaid = causeSource != 0 && causeSource == _saidSource
                           && (causeSource == BattleCause || (causeId == _saidId && who == _saidActor))
                           && DateTime.UtcNow - _saidAt < SaidWindow
                           || causeSource == EventCause && _triggered == (who, causeId);

        string? promoted = null;
        if (_causeSkillLine is { } skillLine)
        {
            if (_causeSkillPart is { } skillPart) parts.Remove(skillPart);
            promoted = $"{RoundTag} {skillLine}";
            alreadySaid = false;   // 사건 자체라 문맥 때문에 지우면 안 된다
        }

        if (!alreadySaid && cause.Length == 0 && _saidSource == CardCause && _saidCardName is { } card
            && DateTime.UtcNow - _saidAt < SaidWindow
            && parts.TrueForAll(p => p.Kind == PartKind.Hand || Palette.Strip(p.Full).Contains(card)))
            alreadySaid = true;

        // 손패 조각은 송금 판정에 세지 않는다. 골드와 손패가 한 메시지로 오면(상점 구매 등) 송금 한 줄로 합치지 못하게 된다.
        int hands = parts.Count(p => p.Kind == PartKind.Hand);
        if (!alreadySaid && parts.Count - hands == 1 && _goldSeen is { } gold)
        {
            var handParts = parts.FindAll(p => p.Kind == PartKind.Hand);
            if (TryMergeGold(gold, causeSource, causeId, handParts)) return;
            FlushGold();
            _goldHold = new GoldHold
            {
                Actor = who, Pid = gold.Pid, Change = gold.Change,
                Ori = gold.Ori, Curr = gold.Curr,
                CauseSource = causeSource, CauseId = causeId, CauseText = cause,
                Lines = FormatBlock(cause, who, parts, headerless: false, promoted),
                Hands = handParts,
                At = DateTime.UtcNow, Kind = _kind, Group = _group,
            };
            return;
        }

        // PK 화면은 타격 때 체력만 보여 준다. 골드·버프·처치·레벨은 PK 연출 뒤 1040 처리기가 보여 주므로 PK 그룹에 묶지 않는다.
        if (pkGroup >= 0 && parts.Exists(p => p.Kind == PartKind.Hp))
        {
            if (!alreadySaid)
            {
                EmitIn(promoted ?? Header(cause, who), pkGroup);
                Said(causeSource, causeId, who);
            }
            foreach (string line in SubLines(parts.FindAll(p => p.Kind == PartKind.Hp))) EmitIn(line, pkGroup);
            foreach (string line in SubLines(parts.FindAll(p => p.Kind != PartKind.Hp))) EmitIn(line, _group);
            return;
        }

        List<string> lines = FormatBlock(cause, who, parts, alreadySaid, promoted);
        for (int i = 0; i < lines.Count; i++)
        {
            EmitIn(lines[i], _group);
            if (i == 0 && !alreadySaid) Said(causeSource, causeId, who);
        }
    }

    private string Header(string cause, long who)
    {
        string subject = who != 0 ? $" {_roster.Name(who)}" : "";
        return cause.Length > 0 ? $"{RoundTag}{subject} ({cause})" : $"{RoundTag}{subject}";
    }

    // 머리줄 아래가 한 사람 몫이면 한 줄로 합치고, 여러 사람이면 머리줄 + 사람마다 한 줄로 쓴다.
    private List<string> FormatBlock(string cause, long who, List<Part> parts, bool headerless, string? promoted)
    {
        var groups = GroupParts(parts);
        var lines = new List<string>();
        if (promoted is null && !headerless && groups.Count == 1 && groups[0].Pid != 0)
        {
            lines.Add($"{RoundTag} {Single(cause, who, groups[0].Pid, groups[0].Parts)}");
            return lines;
        }
        if (promoted is not null) lines.Add(promoted);
        else if (!headerless) lines.Add(Header(cause, who));
        foreach (var g in groups) lines.Add(Sub + Body(g.Pid, g.Parts));
        return lines;
    }

    private List<string> SubLines(List<Part> parts)
    {
        var lines = new List<string>();
        foreach (var g in GroupParts(parts)) lines.Add(Sub + Body(g.Pid, g.Parts));
        return lines;
    }

    private static List<(long Pid, List<Part> Parts)> GroupParts(List<Part> parts)
    {
        var groups = new List<(long Pid, List<Part> Parts)>();
        foreach (Part p in parts)
        {
            int at = p.Pid == 0 ? -1 : groups.FindIndex(g => g.Pid == p.Pid);
            if (at < 0) groups.Add((p.Pid, new List<Part> { p }));
            else groups[at].Parts.Add(p);
        }
        return groups;
    }

    private string Body(long pid, List<Part> parts) =>
        pid == 0 ? string.Join(" · ", parts.Select(p => p.Full))
                 : $"{_roster.Name(pid)} {Join(MergeStatBuff(parts))}";

    private static string Join(List<Part> parts) => string.Join(" · ", parts.Select(p => p.Full));

    // 값이 그대로인 버프 갱신은 같은 사람의 능력치 변화 원인이다: ATK 4 ("마지막 카운트다운").
    private static List<Part> MergeStatBuff(List<Part> parts)
    {
        int bare = -1, bareCount = 0, stat = -1;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Kind == PartKind.BuffBare) { bare = i; bareCount++; }
            else if (parts[i].Kind == PartKind.Stat) stat = i;
        }
        if (stat < 0 || bareCount != 1) return parts;
        string name = WithoutBuffWord(parts[bare].Text);
        if (Palette.Words(name).Trim().Length == 0) return parts;

        var merged = new List<Part>(parts);
        merged[stat] = new Part(parts[stat].Pid, $"{parts[stat].Text} ({name})", PartKind.Stat);
        merged.RemoveAt(bare);
        return merged;
    }

    private string Single(string cause, long who, long pid, List<Part> parts)
    {
        parts = MergeStatBuff(parts);
        string name = _roster.Name(pid);
        bool other = who != 0 && who != pid;

        // 원인이 "버프"뿐이거나 스킬 발동이 다른 결과와 함께 오면, 그 이름을 원인 자리로 올린다.
        Part? lifted = null;
        var skills = parts.FindAll(p => p.Kind == PartKind.Skill);
        var gains = parts.FindAll(p => p.Kind == PartKind.Buff && p.Text.StartsWith("+", StringComparison.Ordinal));
        if (parts.Count > 1 && skills.Count == 1) lifted = skills[0];
        else if (parts.Count > 1 && cause == BuffCauseLabel && gains.Count == 1) lifted = gains[0];
        if (lifted is not null)
        {
            string rest = Join(parts.FindAll(p => !ReferenceEquals(p, lifted)));
            return other ? $"{_roster.Name(who)} {lifted.Full} → {name} {rest}" : $"{name} {lifted.Full} → {rest}";
        }

        string body = Join(parts);
        // 원인 버프와 같은 버프가 결과에 나오면 원인을 다시 적지 않는다.
        string plainCause = Palette.Strip(cause);
        if (plainCause.StartsWith(BuffCauseLabel + " \"", StringComparison.Ordinal)
            && Palette.Strip(body).Contains(plainCause.Substring(BuffCauseLabel.Length + 1)))
            cause = "";
        if (cause.Length == 0) return other ? $"{_roster.Name(who)} → {name} {body}" : $"{name} {body}";
        if (other) return $"{_roster.Name(who)} {cause} → {name} {body}";

        // 피해 종류 꼬리표는 원인과 한 괄호로 묶는다: HP 8/10 -1 (버프, 이벤트)
        Part last = parts[^1];
        if (last.Tag is { } tag)
        {
            string head = parts.Count > 1 ? Join(parts.GetRange(0, parts.Count - 1)) + " · " : "";
            return $"{name} {head}{last.Text}{last.Tail} ({cause}, {tag})";
        }
        // 손패처럼 괄호로 끝나는 결과 뒤에 괄호를 또 달지 않는다.
        if (Palette.Strip(body).EndsWith(")", StringComparison.Ordinal)) return $"{name} {cause} → {body}";
        return $"{name} {body} ({cause})";
    }

    private void EmitIn(string line, long group)
    {
        FlushGold();
        EmitLine(line, _kind, group, _units);
    }

    // 네 조건 중 하나라도 빼면 무관한 두 사람의 수입/지출로 없는 송금을 만들어낸다.
    private bool TryMergeGold((long Pid, long Change, long Ori, long Curr) g,
                              long causeSource, long causeId, List<Part> extra)
    {
        if (_goldHold is not { } held) return false;
        if (held.CauseSource != causeSource || held.CauseId != causeId) return false;
        if (held.Pid == g.Pid || g.Change == 0 || held.Change != -g.Change) return false;
        if (DateTime.UtcNow - held.At > GoldPairWindow) return false;

        _goldHold = null;

        bool heldPays = held.Change < 0;
        long fromPid = heldPays ? held.Pid : g.Pid;
        long toPid = heldPays ? g.Pid : held.Pid;
        string fromBal = heldPays ? $"{held.Ori}→{held.Curr}" : $"{g.Ori}→{g.Curr}";
        string toBal = heldPays ? $"{g.Ori}→{g.Curr}" : $"{held.Ori}→{held.Curr}";

        var sb = new StringBuilder($"{RoundTag} {_roster.Name(fromPid)} → {_roster.Name(toPid)} ");
        sb.Append($"{Palette.Icon("coin", "골드 ")}{Palette.Gold($"{Math.Abs(g.Change)}")}");
        // 사용자 요청(2026-12-11): 두 사람 사이 골드 이동은 "송금"으로 적는다. 상점 구매가 아닌 원인만 덧붙인다.
        sb.Append(held.CauseSource == ShopBuyCause || held.CauseText.Length == 0
            ? " (송금)" : $" (송금, {held.CauseText})");
        sb.Append($" [{fromBal}, {toBal}]");
        Emit(sb.ToString());
        foreach (string line in SubLines(held.Hands.Concat(extra).ToList())) Emit(line);
        Said(causeSource, causeId, fromPid);
        return true;
    }

    private void FlushGold()
    {
        if (_goldHold is not { } held) return;
        _goldHold = null;
        for (int i = 0; i < held.Lines.Count; i++)
        {
            EmitLine(held.Lines[i], held.Kind, held.Group);
            if (i == 0) Said(held.CauseSource, held.CauseId, held.Actor);
        }
    }

    private void DecodeSkillMoveEffect(byte[] body)
    {
        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field != 2 || wire != ProtoReader.WireLength) { if (!r.Skip(wire)) return; continue; }
            if (!r.TryReadMessage(out var entry)) return;   // 맵 항목 {1:key, 2:value}

            while (entry.NextField(out int ef, out int ew))
            {
                if (ef != 2 || ew != ProtoReader.WireLength) { if (!entry.Skip(ew)) return; continue; }
                if (!entry.TryReadMessage(out var effect)) return;

                while (effect.NextField(out int xf, out int xw))
                {
                    if (xf == 1 && xw == ProtoReader.WireLength)
                    {
                        if (!effect.TryReadMessage(out var update)) return;
                        DecodeUpdateHeroAttr(update);
                    }
                    else if (!effect.Skip(xw)) return;
                }
            }
        }
    }

    private void DecodeLandBuffs(byte[] body)
    {
        bool added = false;
        long sourceKind = 0, sourceId = 0;

        var r = new ProtoReader(body, 0, body.Length);
        while (r.NextField(out int field, out int wire))
        {
            if (field == 1 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var wrap)) break;
                if (DecodeLandBuffWrap(wrap, ref sourceKind, ref sourceId)) added = true;
            }
            else if (!r.Skip(wire))
            {
                break;
            }
        }

        if (!added) return;
        if (sourceKind == CardOrigin || sourceKind == EventOrigin) return;

        long who = _turnOwner;
        if (who == 0) return;
        // 땅 버프를 놓은 출처로 행동 이름을 정한다. 예전에는 칩·소환 출처도 모두 "스킬 사용"으로 적었다.
        if (sourceKind is 0 or SkillOrigin)
        {
            if (who == _saidSkillUse) return;
            _saidSkillUse = who;
            string skill = _names.Lookup("skill", sourceId) is { } name ? $" \"{name}\"" : "";
            Emit($"{RoundTag} {_roster.Name(who)} 스킬 사용{skill}");
            return;
        }
        string text = sourceKind == RelicOrigin && RelicText(sourceId) is { Length: > 0 } relic
            ? $"칩 효과 {relic}"
            : $"{BuffOrigin.Describe(sourceKind).Label} 효과";
        Emit($"{RoundTag} {_roster.Name(who)} {text}");
    }

    private bool DecodeLandBuffWrap(ProtoReader wrap, ref long sourceKind, ref long sourceId)
    {
        long node = 0;
        bool haveArray = false;
        var seen = new List<BuffInfo>();

        while (wrap.NextField(out int field, out int wire))
        {
            if (field == 1 && IsNumber(wire))
            {
                if (!wrap.TryReadNumber(wire, out node)) return false;
            }
            else if (field == 2 && wire == ProtoReader.WireLength)
            {
                if (!wrap.TryReadMessage(out var array)) return false;
                haveArray = true;
                while (array.NextField(out int af, out int aw))
                {
                    if (af != 1 || aw != ProtoReader.WireLength) { if (!array.Skip(aw)) return false; continue; }
                    if (!array.TryReadMessage(out var entry)) return false;
                    while (entry.NextField(out int ef, out int ew))
                    {
                        if (ef == 2 && ew == ProtoReader.WireLength)
                        {
                            if (!entry.TryReadMessage(out var buff)) return false;
                            seen.Add(ReadBuff(buff));
                        }
                        else if (!entry.Skip(ew))
                        {
                            return false;
                        }
                    }
                }
            }
            else if (!wrap.Skip(wire))
            {
                return false;
            }
        }

        // 필드 2가 없는 wrap은 빈 목록이 아니다. 빈 목록으로 보면 멀쩡한 소환물을 지운다.
        // 칸 번호 0은 proto3가 생략해 보내므로 필드가 없으면 0번 칸이다.
        if (!haveArray) return false;

        var now = new HashSet<long>();
        foreach (var b in seen) if (b.Uid != 0) now.Add(b.Uid);

        var gone = new List<long>();
        foreach (var known in _landSummons)
            if (known.Value.Node == node && !now.Contains(known.Key)) gone.Add(known.Key);
        foreach (long uid in gone) _landSummons.Remove(uid);

        bool added = false;
        foreach (var b in seen)
        {
            if (b.Uid == 0 || !_landSummons.TryAdd(b.Uid, (node, b.Id))) continue;
            added = true;
            if (sourceKind == 0) { sourceKind = b.SourceKind; sourceId = b.SourceId; }
        }
        return added;
    }

    private const long SkillCause = 1;
    private const long CardCause = 2;
    private const long HeroBuffCause = 7;
    private const long EventCause = 3;
    private const long ShopBuyCause = 14;
    private const string BuffCauseLabel = "버프";
    private const long RelicCause = 17;
    private const long LandBuffCause = 8;
    private const long LandCause = 9;
    private const long BattleCause = 12;

    private (string Text, long Source, long Id) DecodeCause(ProtoReader r)
    {
        long s = 0, id = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) s = v;
            else if (field == 3) id = v;
        }
        (string label, string? table) = CauseSource.Describe(s);
        if (label.Length == 0) return ("", s, id);

        // 버프 원인의 id는 설정 id가 아니라 그 버프의 고유 번호다(게임 RegisterBoardManager도 GetBuffById로 찾는다).
        if (s == HeroBuffCause)
            return (_buffs.TryGetValue(id, out var owned) ? BuffLabel(owned.Info) : label, s, id);

        // land의 id는 LandType이 아니라 맵 칸 번호다.
        if (table == "land") return ($"{label} {LandText(id)}", s, id);
        if (table is null) return (label, s, id);
        if (_names.Lookup(table, id) is { } name)
        {
            string text = table switch
            {
                "card" => CardText(id, name),
                "event" => Palette.Event($"\"{name}\""),
                "relic" => RelicText(id),
                _ => $"\"{name}\"",
            };
            return ($"{label} {text}", s, id);
        }
        // 이름표에 없는 설정 id는 숫자를 남긴다 — names.tsv를 갱신해야 한다는 신호다.
        return (id != 0 ? $"{label} #{id}" : label, s, id);
    }

    private string RelicText(long id) =>
        _names.Lookup("relic", id) is { } name
            ? Palette.Relic($"\"{name}\"", _names.Lookup("relicgrade", id))
            : "";

    private string LandText(long node) =>
        _lands.TypeOf(node) is { } landType && _names.Lookup("land", landType) is { } name
            ? $"\"{name}\""
            : $"{node}번 칸";

    private void DecodeEffect(ProtoReader r, List<Part> parts, long causeSource, long causeId)
    {
        long target = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (field == 1 && IsNumber(wire))
            {
                if (!r.TryReadNumber(wire, out target)) return;
                if (target != 0) _msgTargets.Add(target);
            }
            else if (wire == ProtoReader.WireLength && (field is 2 or 3 or 4 or 5 or 6 or HandField or 11 or LandChangeField || Stacks.ContainsKey(field)))
            {
                if (!r.TryReadMessage(out var sub)) return;
                switch (field)
                {
                    case 2: Add(parts, DecodeGold(sub, target)); break;
                    case 3: Add(parts, DecodeHp(sub, target, causeSource)); break;
                    case 4: Add(parts, DecodeStat(sub, target, 5, attack: true)); break;
                    case 5: Add(parts, DecodeStat(sub, target, 5, attack: false)); break;
                    case 6: DecodeBuff(sub, target, causeSource, causeId, parts); break;
                    case HandField: Add(parts, DecodeHand(sub, target)); break;
                    case 11: Add(parts, DecodeLevel(sub, target)); break;
                    case LandChangeField: Add(parts, DecodeLandChange(sub)); break;
                    default:
                        var (buffId, fallback) = Stacks[field];
                        Add(parts, DecodeNum(sub, target, _names.Lookup("buff", buffId) ?? fallback));
                        break;
                }
            }
            else if (!r.Skip(wire))
            {
                return;
            }
        }
    }

    // HeroAttrEffect 필드 9 — 손패 변경. 무엇을 읽는지는 Hands가 정한다(남의 손패는 장수만).
    private const int HandField = 9;

    private Part? DecodeHand(ProtoReader r, long target)
    {
        if (!_logCards || _hands.Apply(target, r, UpcomingHandLists()) is not { } c) return null;

        string card = Palette.Icon("card", "카드 ");
        string total = $"(손패 {c.Count})";
        if (c.Gained is { } gained && c.Lost is { } lost && gained.Count + lost.Count > 0)
        {
            var changes = new List<string>();
            if (gained.Count > 0) changes.Add($"+{gained.Count} {CardNames(gained)}");
            if (lost.Count > 0) changes.Add($"-{lost.Count} {CardNames(lost)}");
            return new Part(c.Pid, $"{card}{string.Join(" · ", changes)} {total}", PartKind.Hand);
        }
        if (c.Before is not { } before) return new Part(c.Pid, $"손패 {c.Count}", PartKind.Hand);
        int delta = c.Count - before;
        return delta > 0 ? new Part(c.Pid, $"{card}+{delta} {total}", PartKind.Hand)
             : delta < 0 ? new Part(c.Pid, $"{card}{delta} {total}", PartKind.Hand)
             : null;
    }

    // HeroAttrEffect 필드 33 — 카드가 칸의 종류를 바꿨다. {1: 칸 번호, 2: 이전 종류, 3: 새 종류}.
    // 이 메시지가 아니면 칸 종류는 판 시작 때 받은 표에서 바뀌지 않는다.
    private const int LandChangeField = 33;

    private Part? DecodeLandChange(ProtoReader r)
    {
        long node = 0, from = 0, to = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: node = v; break;
                case 2: from = v; break;
                case 3: to = v; break;
            }
        }
        if (to == 0) return null;

        _lands.Set(node, to);
        string Name(long type) => _names.Lookup("land", type) is { } n ? $"\"{n}\"" : $"땅 {type}";
        return new Part(0, $"발판 변경 {node}번 칸 {Name(from)} → {Name(to)}");
    }

    private Part? DecodeGold(ProtoReader r, long fallbackTarget)
    {
        long pid = fallbackTarget, change = 0, ori = 0, curr = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: change = v; break;
                case 3: ori = v; break;
                case 4: curr = v; break;
            }
        }
        if (change == 0 && ori == curr) return null;

        if (_goldSeen is null && !_goldSeenMany) _goldSeen = (pid, change, ori, curr);
        else { _goldSeen = null; _goldSeenMany = true; }

        return new Part(pid, $"{Palette.Icon("coin", "골드 ")}{Palette.Gold($"{curr}")} "
                             + Palette.Delta($"{change:+0;-0}", change < 0), PartKind.Gold);
    }

    // 증감은 게임이 화면에 띄우는 RealChangeHp를 쓴다 (BattleProperty.OnLifeChanged).
    private Part? DecodeHp(ProtoReader r, long fallbackTarget, long causeSource)
    {
        long pid = fallbackTarget, change = 0, ori = 0, curr = 0, max = 0, kind = 0, killer = 0;
        long real = 0, realHp = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: change = v; break;
                case 3: ori = v; break;
                case 4: curr = v; break;
                case 5: real = v; break;
                case 6: realHp = v; break;
                case 7: max = v; break;
                case 8: kind = v; break;
                case 9: killer = v; break;
            }
        }

        // 최대 체력에서 회복을 받아도 real이 0이 아니다(실측 10건 전부 +2/+3). 넘친 회복만 버리고
        // 전후가 같은 그 밖의 경우는 정체를 몰라 남긴다.
        string filtered = ori != curr ? ""
            : real == 0 ? "no-change"
            : real > 0 && max > 0 && curr >= max ? "max-heal"
            : "";

        // 걸러낸 메시지야말로 원본 값을 봐야 하므로 진단은 필터보다 먼저 남긴다.
        if (_traceUnknown && (filtered.Length > 0 || ori == curr || change != real
                              || (realHp != 0 && realHp != curr)))
            Diag($"hp filtered={(filtered.Length > 0 ? filtered : "no")} pid={Who(pid)} "
                 + $"ori={ori} curr={curr} change={change} real={real} realHp={realHp} "
                 + $"max={max} dmg={kind} killer={Who(killer)}");

        if (filtered.Length > 0) return null;

        if (curr <= 0 && ori > 0) _downAt[pid] = DateTime.UtcNow;
        else if (curr > 0) _downAt.Remove(pid);

        // RealChangeHp 없이 HP만 움직였다면 전후 차이가 유일한 사실이다.
        long delta = real != 0 ? real : curr - ori;

        var sb = new StringBuilder($"{Palette.Icon("hp", "HP ")}{curr}");
        if (max > 0) sb.Append($"/{max}");
        sb.Append($" {Palette.Delta($"{delta:+0;-0}", delta < 0)}");
        var part = new Part(pid, sb.ToString(), PartKind.Hp);
        bool sameAsCause = kind == 0 || Array.IndexOf(DamageKind.EquivalentCause(kind), causeSource) >= 0;
        if (!sameAsCause) part.Tag = DamageKind.Name(kind);
        if (killer != 0 && killer != pid && killer != _saidActor)
            part.Tail = $" ← {_roster.Name(killer)}";
        return part;
    }

    private Part DecodeStat(ProtoReader r, long fallbackTarget, int valueField, bool attack)
    {
        long pid = fallbackTarget, curr = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == valueField) curr = v;
        }
        string tinted = attack
            ? Palette.Icon("atk", "ATK ") + Palette.Attack($"{curr}")
            : Palette.Icon("def", "DEF ") + Palette.Defense($"{curr}");
        return new Part(pid, tinted, PartKind.Stat);
    }

    private void DecodeBuff(ProtoReader r, long fallbackTarget, long causeSource, long causeId,
                            List<Part> parts)
    {
        long pid = fallbackTarget, op = 0;
        BuffInfo? single = null;
        var list = new List<BuffInfo>();
        bool haveList = false;

        while (r.NextField(out int field, out int wire))
        {
            if (field == 2 && wire == ProtoReader.WireLength)
            {
                if (!r.TryReadMessage(out var buff)) break;
                single = ReadBuff(buff);
            }
            else if (field == 4 && wire == ProtoReader.WireLength)
            {
                // map 항목 {1:key, 2:value}라 한 겹 벗겨야 한다. 바로 읽으면 BuffId가 0이 된다.
                if (!r.TryReadMessage(out var entry)) break;
                haveList = true;
                long key = 0;
                while (entry.NextField(out int ef, out int ew))
                {
                    if (ef == 2 && ew == ProtoReader.WireLength)
                    {
                        if (!entry.TryReadMessage(out var buff)) break;
                        var info = ReadBuff(buff);
                        list.Add(info.Uid != 0 ? info : info.WithUid(key));
                    }
                    else if (IsNumber(ew))
                    {
                        if (!entry.TryReadNumber(ew, out key)) break;
                    }
                    else if (!entry.Skip(ew)) break;
                }
            }
            else if (IsNumber(wire))
            {
                if (!r.TryReadNumber(wire, out long v)) break;
                if (field == 1) pid = v;
                else if (field == 3) op = v;
            }
            else if (!r.Skip(wire)) break;
        }

        // 줄은 버리되 기억은 한다. 안 그러면 다음 전체 목록 갱신에서 `버프 부여`로 다시 나온다.
        if (causeSource == RelicCause && _causeNamesRelic)
        {
            Remember(pid, single);
            foreach (var b0 in list) Remember(pid, b0);
            return;
        }

        // Oper { 0:Noop, 1:Insert, 2:Delete, 3:Update } — Noop은 필드 4로 온 전체 목록이다.
        if (op == 0 && haveList) { RefreshBuffs(pid, list, causeSource, causeId, parts); return; }

        if (single is not { } b) return;

        // Delete는 uid만 온다.
        if (op == 2)
        {
            if (b.Id == 0 && _buffs.TryGetValue(b.Uid, out var known)) b = known.Info;
            _buffs.Remove(b.Uid);
            AddLose(parts, pid, b, causeSource, causeId);
            return;
        }

        BuffInfo? prev = b.Uid != 0 && _buffs.TryGetValue(b.Uid, out var old) ? old.Info : null;
        // 갱신이 종류 없이 오면 앞서 받은 것으로 채운다. 안 그러면 이름 없는 "버프"로 나온다.
        if (b.Id == 0 && prev is { } p0) b = b.WithOrigin(p0);
        bool isNew = prev is null;
        Remember(pid, b);
        // op 0이 목록 없이 오기도 한다. 그땐 처음 보는 것이면 획득으로 친다.
        Add(parts, BuffPart(pid, b, op == 3 ? BuffEvent.Update
                                  : op == 1 || isNew ? BuffEvent.Gain
                                  : BuffEvent.Update, prev, causeSource, causeId));
    }

    private enum BuffEvent { Gain, Update, Lose }

    private void AddLose(List<Part> parts, long pid, BuffInfo b, long causeSource, long causeId)
    {
        if (BuffPart(pid, b, BuffEvent.Lose, null, causeSource, causeId) is not { } part) return;
        bool down = _downAt.TryGetValue(pid, out var at) && DateTime.UtcNow - at < DownWindow;
        if (!down || b.SourceKind == RelicOrigin)
        {
            parts.Add(part);
            return;
        }

        if (!_downFold.TryGetValue(pid, out var fold))
        {
            parts.Add(part);
            _downFold[pid] = (parts.Count - 1, 1);
            return;
        }
        _downFold[pid] = (fold.Index, fold.Count + 1);
        parts[fold.Index] = new Part(pid, $"-{BuffWord} {fold.Count + 1}개 (쓰러짐)", PartKind.Buff);
    }

    private void Remember(long pid, BuffInfo? info)
    {
        if (info is { } b && b.Uid != 0 && b.Id != 0) _buffs[b.Uid] = (pid, b);
    }

    // _saidSource로 대신하면 안 된다. 승격된 `스킬 발동` 머리줄도 Said(SkillCause)를 불러
    // 바로 다음 발동이 스스로에게 억제된다.
    private long _activeSkillId;
    private long _activeSkillCaster;
    private DateTime _activeSkillAt;

    private long _msgActor;

    // 실측 메아리는 전부 1ms 안(11건). SaidWindow(2초)를 쓰면 다음 턴 남의 발동까지 삼킨다.
    private static readonly TimeSpan SkillEchoWindow = TimeSpan.FromMilliseconds(250);

    private bool AlreadySaidSkill(long skillId) =>
        _activeSkillId == skillId && skillId != 0
        && (_msgActor == 0 || _msgActor == _activeSkillCaster)
        && DateTime.UtcNow - _activeSkillAt < SkillEchoWindow;

    private bool AlreadySaidRelic(long relicId, long pid) =>
        _saidSource == RelicCause && _saidId == relicId && _saidActor == pid
        && DateTime.UtcNow - _saidAt < SaidWindow;

    private const string BuffWord = "버프";

    private Part? BuffPart(long pid, BuffInfo b, BuffEvent kind, BuffInfo? prev, long causeSource, long causeId)
    {
        if (b.SourceKind == RelicOrigin)
        {
            string chip = _names.Lookup("relic", b.SourceId) is { } relic
                ? " " + Palette.Relic($"\"{relic}\"", _names.Lookup("relicgrade", b.SourceId))
                : "";
            // 칩 버프의 갱신은 쌓인 수가 바뀔 때만 적는다. 그 밖의 갱신은 화면에 바뀌는 것이 없다.
            if (kind == BuffEvent.Update)
                return prev is { } before && before.Progress != b.Progress
                    ? new Part(pid, $"칩{chip} 스택 {before.Progress}→{b.Progress}", PartKind.Buff)
                    : null;
            if (kind == BuffEvent.Gain && AlreadySaidRelic(b.SourceId, pid)) return null;
            return new Part(pid, (kind == BuffEvent.Gain ? "칩 획득" : "칩 잃음") + chip);
        }

        // 서버가 패시브 발동을 따로 알리지 않으므로 새로 걸린 스킬 출처 버프가 유일한 신호다.
        // 이름은 시전자가 아니라 버프 대상이라 주어 자리에 두지 않는다.
        if (b.SourceKind == SkillOrigin && kind == BuffEvent.Gain
            && _names.Lookup("skill", b.SourceId) is { } skill)
        {
            if (AlreadySaidSkill(b.SourceId)) return null;
            if (!_skillFired.Add((b.SourceId, pid))) return null;

            string counters = Counters(null, b);
            var part = new Part(pid, $"스킬 \"{skill}\"{counters}", PartKind.Skill);
            if (causeSource == SkillCause && causeId == b.SourceId && _causeSkillLine is null)
            {
                _causeSkillLine = $"스킬 발동 \"{skill}\" → {_roster.Name(pid)}{counters}";
                _causeSkillPart = part;
            }
            return part;
        }

        string label = BuffLabel(b);
        if (kind == BuffEvent.Gain) return new Part(pid, $"+{label}{Counters(null, b)}", PartKind.Buff);
        if (kind == BuffEvent.Lose) return new Part(pid, $"-{label}", PartKind.Buff);
        string changed = Counters(prev, b);
        return new Part(pid, $"{label}{changed}", changed.Length > 0 ? PartKind.Buff : PartKind.BuffBare);
    }

    // 창에서는 게임 버프 아이콘 하나가 `버프 "이름"`을 대신한다. 파일에는 글자가 그대로 남는다.
    private string BuffLabel(BuffInfo b)
    {
        string text = BuffWord + DescribeBuff(b);
        return _names.Lookup("bufficon", b.Id) is { } icon ? Palette.TextureIcon(icon, text) : text;
    }

    // `버프 "이름"`에서 앞 단어를 뗀다. 아이콘 자리표면 그림은 두고 글자에서만 뗀다.
    private static string WithoutBuffWord(string label)
    {
        Match m = Palette.NextIcon(label, 0);
        if (m.Success && m.Index == 0)
            return Palette.Icon(m.Groups[1].Value, m.Groups[2].Value.Substring(BuffWord.Length).Trim())
                   + label.Substring(m.Length);
        return label.Substring(BuffWord.Length).Trim();
    }

    // 게임 버프 아이콘의 두 숫자다(UIButton_Buff): 쌓인 수 Progress와 남은 턴 KeepRound. 0이면 게임도 숨긴다.
    // 직전 값을 알면 바뀐 것을 화살표로 적는다.
    private static string Counters(BuffInfo? prev, BuffInfo b)
    {
        var sb = new StringBuilder();
        if (prev is { } p && p.Progress != b.Progress) sb.Append($" 스택 {p.Progress}→{b.Progress}");
        else if (b.Progress > 0) sb.Append($" 스택 {b.Progress}");
        if (prev is { } q && q.KeepRound != b.KeepRound && (q.KeepRound > 0 || b.KeepRound > 0))
            sb.Append($" {q.KeepRound}→{b.KeepRound}턴");
        else if (b.KeepRound > 0) sb.Append($" {b.KeepRound}턴");
        return sb.ToString();
    }

    // buff_source.source 값. CauseOrigin.source와 다른 열거형이다 (relic이 여기선 6, 저기선 17).
    private const long SkillOrigin = 1;
    private const long CardOrigin = 2;
    private const long EventOrigin = 3;
    private const long RelicOrigin = 6;

    private void RefreshBuffs(long pid, List<BuffInfo> now, long causeSource, long causeId,
                              List<Part> parts)
    {
        var present = new HashSet<long>();
        foreach (var b in now) if (b.Uid != 0) present.Add(b.Uid);

        var gone = new List<BuffInfo>();
        foreach (var known in _buffs)
            if (known.Value.Pid == pid && !present.Contains(known.Key)) gone.Add(known.Value.Info);
        foreach (var b in gone)
        {
            _buffs.Remove(b.Uid);
            AddLose(parts, pid, b, causeSource, causeId);
        }

        foreach (var b in now)
        {
            if (b.Uid == 0 || b.Id == 0) continue;
            bool known = _buffs.TryGetValue(b.Uid, out var old);
            _buffs[b.Uid] = (pid, b);
            if (!known)
            {
                Add(parts, BuffPart(pid, b, BuffEvent.Gain, null, causeSource, causeId));
                continue;
            }
            // 전체 목록에서는 남은 턴만 준 것까지 적으면 라운드마다 모든 버프가 줄을 차지한다. 쌓인 수가 바뀐 것만 적는다.
            if (old.Info.Progress != b.Progress)
                Add(parts, BuffPart(pid, b, BuffEvent.Update, old.Info, causeSource, causeId));
        }
    }

    private readonly struct BuffInfo
    {
        public readonly long Uid, Id, KeepRound, SourceKind, SourceId, Progress;

        public BuffInfo(long uid, long id, long keepRound, long srcKind, long srcId, long progress)
        {
            Uid = uid; Id = id; KeepRound = keepRound; SourceKind = srcKind; SourceId = srcId; Progress = progress;
        }

        public BuffInfo WithUid(long uid) => new(uid, Id, KeepRound, SourceKind, SourceId, Progress);

        public BuffInfo WithOrigin(BuffInfo known) =>
            new(Uid, known.Id, KeepRound, SourceKind != 0 ? SourceKind : known.SourceKind,
                SourceId != 0 ? SourceId : known.SourceId, Progress);
    }

    private static BuffInfo ReadBuff(ProtoReader buff)
    {
        long uid = 0, id = 0, keep = 0, srcKind = 0, srcId = 0, progress = 0;
        while (buff.NextField(out int bf, out int bw))
        {
            if (bf == 50 && bw == ProtoReader.WireLength)
            {
                if (!buff.TryReadMessage(out var src)) break;
                while (src.NextField(out int sf, out int sw))
                {
                    if (!IsNumber(sw)) { if (!src.Skip(sw)) break; continue; }
                    if (!src.TryReadNumber(sw, out long sv)) break;
                    if (sf == 1) srcKind = sv;
                    else if (sf == 2) srcId = sv;
                }
                continue;
            }
            if (!IsNumber(bw)) { if (!buff.Skip(bw)) break; continue; }
            if (!buff.TryReadNumber(bw, out long bv)) break;
            switch (bf)
            {
                case 1: uid = bv; break;
                case 2: id = bv; break;
                case 5: keep = bv; break;
                case 11: progress = bv; break;
            }
        }
        return new BuffInfo(uid, id, keep, srcKind, srcId, progress);
    }

    private Part DecodeNum(ProtoReader r, long fallbackTarget, string label)
    {
        long pid = fallbackTarget, change = 0, ori = 0, curr = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            switch (field)
            {
                case 1: pid = v; break;
                case 2: change = v; break;
                case 3: ori = v; break;
                case 4: curr = v; break;
            }
        }
        return new Part(pid, change != 0 ? $"{label} {curr} {change:+0;-0}" : $"{label} {curr}", PartKind.Buff);
    }

    private Part DecodeLevel(ProtoReader r, long fallbackTarget)
    {
        long pid = fallbackTarget, lv = 0;
        while (r.NextField(out int field, out int wire))
        {
            if (!IsNumber(wire)) { if (!r.Skip(wire)) break; continue; }
            if (!r.TryReadNumber(wire, out long v)) break;
            if (field == 1) pid = v;
            else if (field == 2) lv = v;
        }
        return new Part(pid, $"레벨 업 Lv{lv}");
    }

    private static long ReadNumberField(byte[] body, int wanted) =>
        ReadNumberField(new ProtoReader(body, 0, body.Length), wanted);

    private static long ReadNumberField(ProtoReader r, int wanted)
    {
        while (r.NextField(out int field, out int wire))
        {
            if (field == wanted && IsNumber(wire))
                return r.TryReadNumber(wire, out long v) ? v : 0;
            if (!r.Skip(wire)) break;
        }
        return 0;
    }

    private string DescribeBuff(BuffInfo b)
    {
        if (_names.Lookup("buff", b.Id) is { } name) return $" \"{name}\"";

        (_, string? table) = BuffOrigin.Describe(b.SourceKind);
        if (table is not null && _names.Lookup(table, b.SourceId) is { } from) return $" [{from}]";

        // 이름표에 없는 버프 id는 `출처id * 100 + 일련번호` 꼴이다.
        long guess = b.Id / 100;
        foreach (string t in BuffSourceTables)
            if (_names.Lookup(t, guess) is { } origin) return $" [{origin}]";
        return "";
    }

    private static readonly string[] BuffSourceTables = { "skill", "card", "relic", "event" };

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
        _landSummons.Clear();
        _buffs.Clear();
        _goldHold = null;   // 지난 판 줄이다. 파일을 비운 뒤에 나오면 안 된다
        _goldSeen = null;
        _goldSeenMany = false;
        _round = 0;
        _turnOwner = 0;
        _walk = null;
        _saidSkillUse = 0;
        _cardSubmits.Clear();
        _triggered = default;
        _skillFired.Clear();
        _causeSkillLine = null;
        _causeSkillPart = null;
        _causeNamesRelic = false;
        _downAt.Clear();
        _downFold.Clear();
        _finishGroup = -1;
        _msgTargets.Clear();
        _saidCardName = null;
        _hands.Clear();
        if (_deferred.Count > 0)
        {
            Diag($"[game] dropped {_deferred.Count} deferred UpdateHeroAttr on reset");
            _deferred.Clear();
        }
        _saidSource = -1;
        _saidId = 0;
        _saidActor = 0;
        _saidAt = default;
        _activeSkillId = 0;
        _activeSkillCaster = 0;
        _activeSkillAt = default;
        _msgActor = 0;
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
