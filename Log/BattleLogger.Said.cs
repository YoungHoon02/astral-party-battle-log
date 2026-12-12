using System;

namespace AstralPartyBattleLog.Log;

// 이미 말한 원인 추적 — 같은 사건을 머리줄로 두 번 쓰지 않는다 (docs/ARCHITECTURE.md "중복을 줄인 규칙").
internal sealed partial class BattleLogger
{
    private long _saidSource = -1;
    private long _saidId;
    private long _saidActor;
    private DateTime _saidAt;

    // 한 행동의 메시지는 수 ms 안에 몰려 온다. 창이 없으면 한참 뒤의 무관한 줄이 머리줄 없이 붙는다.
    private static readonly TimeSpan SaidWindow = TimeSpan.FromSeconds(2);
    private void Said(long source, long id, long actor)
    {
        _saidSource = source;
        _saidId = id;
        _saidActor = actor;
        _saidAt = DateTime.UtcNow;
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


    private void ResetSaid()
    {
        _saidSource = -1;
        _saidId = 0;
        _saidActor = 0;
        _saidAt = default;
        _activeSkillId = 0;
        _activeSkillCaster = 0;
        _activeSkillAt = default;
        _msgActor = 0;
    }
}
