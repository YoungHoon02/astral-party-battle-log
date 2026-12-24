namespace AstralParty.Updater;

// 모드마다 다른 값은 이 파일에만 둔다. 같은 폴더의 나머지 .cs는 세 모드 저장소에서 똑같이 유지한다.
internal static class Product
{
    public const string Title = "Astral Party Battle Log";
    public const string PluginDll = "AstralPartyBattleLog.dll";
    public const string UpdaterName = "AstralPartyBattleLogUpdater";
    public const string Repository = "YoungHoon02/astral-party-battle-log";
    public const string ZipPrefix = "AstralPartyBattleLog";
    // const로 두면 쓰지 않는 쪽 분기가 도달할 수 없는 코드로 경고된다.
    public static readonly bool ShowIcon = false;
}
