using System;
using System.Collections.Generic;
using System.Linq;
using AstralPartyBattleLog.Log;

// 게임 설정 에셋에서 이름표를 만드는 규칙(NC1~NC14).
partial class Program
{
    static int RunNameConfig()
    {
        int fails = 0;
        Console.WriteLine();
        Console.WriteLine("=== 설정 에셋 이름표 ===");
        byte[] Utf8(int f, string s) => Frame.Msg(f, System.Text.Encoding.UTF8.GetBytes(s));
        byte[] Table(params byte[][] items) => Frame.Cat(items.Select(i => Frame.Msg(1, i)).ToArray());
        // 카드 Params는 sint32 zigzag packed: [0, 30001] → 0, 60002
        byte[] packed = Frame.Varint(1, 60002).Skip(1).Prepend((byte)0).ToArray();
        var assets = new Dictionary<string, byte[]>
        {
            ["Build"] = Table(Frame.Cat(Frame.Fix32(1, 30000), Frame.Fix32(2, 900)),
                              Frame.Cat(Frame.Fix32(1, 30001), Frame.Fix32(2, 901))),
            ["STRBuild"] = Table(Frame.Cat(Frame.Fix32(1, 900), Utf8(3, "Sword in the Stone"))),
            ["Card"] = Table(Frame.Cat(Frame.Fix32(1, 21026), Frame.Fix32(2, 700), Frame.Fix32(9, 9), Frame.Msg(20, packed)),
                             Frame.Cat(Frame.Fix32(1, 21000), Frame.Fix32(2, 701), Frame.Fix32(9, 3))),
            ["STRCard"] = Table(Frame.Cat(Frame.Fix32(1, 700), Utf8(3, "Swiftshroom")),
                                Frame.Cat(Frame.Fix32(1, 701), Utf8(3, "Bomb"))),
        };
        var rows = NameConfig.Build(assets).ToDictionary(r => $"{r.Kind} {r.Id}", r => r.Text);
        string Row(string key) => rows.TryGetValue(key, out string? v) ? v : "(없음)";
        var nc = new (string Label, bool Ok, string Got)[]
        {
            ("NC1 놓는 카드가 없는 건물은 STRBuild 이름", Row("building 30000") == "Sword in the Stone", Row("building 30000")),
            ("NC2 STRBuild에 이름이 없으면 놓는 카드 이름", Row("building 30001") == "Swiftshroom", Row("building 30001")),
            ("NC3 건물 카드 종류는 Build, 효과 카드는 Other", Row("cardtype 21026") == "Build" && Row("cardtype 21000") == "Other",
                $"{Row("cardtype 21026")}/{Row("cardtype 21000")}"),
            ("NC4 STRBuild는 읽되 필수 목록에는 없음", NameConfig.Wanted().Contains("STRBuild") && !NameConfig.Required().Contains("STRBuild"), ""),
        };
        byte[] Ints(int f, params int[] v) => Frame.Msg(f, v.SelectMany(BitConverter.GetBytes).ToArray());
        byte[] TargetConfig(int key, params int[] v) => Frame.Msg(7, Frame.Cat(Frame.Fix32(1, key), Frame.Msg(2, Ints(1, v))));
        // 제목 id(6) 앞의 네 필드를 실제 표처럼 채운다. 번호가 다시 밀리면 4(발동 조건, varint)나 5(발동 인자)를
        // 제목 id·목표 설정으로 읽게 되어 아래 시험이 실패한다.
        byte[] Mission(int id, int desc, params byte[][] rest) => Frame.Cat(
            new[] { Frame.Fix32(1, id), Frame.Fix32(2, 1), Frame.Varint(3, 1), Frame.Varint(4, 1), Ints(5, 1), Frame.Fix32(6, desc) }
                .Concat(rest).ToArray());
        var pve = new Dictionary<string, byte[]>
        {
            ["Monster"] = Table(Frame.Cat(Frame.Fix32(1, 1073), Frame.Fix32(3, 800)),
                                Frame.Cat(Frame.Fix32(1, 1037), Frame.Fix32(3, 801)),
                                Frame.Cat(Frame.Fix32(1, 1027), Frame.Fix32(3, 802))),
            ["STRMonster"] = Table(Frame.Cat(Frame.Fix32(1, 800), Utf8(3, "Sinful Teapot")),
                                   Frame.Cat(Frame.Fix32(1, 801), Utf8(3, "Cataclysm")),
                                   Frame.Cat(Frame.Fix32(1, 802), Utf8(3, "Souri"))),
            ["PVEMission"] = Table(
                Mission(321220, 900, TargetConfig(1, 3, 1073)),
                Mission(321250, 903, TargetConfig(8, 8)),
                Mission(320560, 901, Ints(9, 2300), Ints(10, 4)),
                Mission(320620, 902, Ints(9, 1037), Ints(10, 1)),
                Mission(320880, 904, Ints(9, 1037, 1073), Ints(10, 1)),
                Mission(321040, 905, Ints(9, 1027), Ints(10, 1, 189)),
                Mission(321430, 906, TargetConfig(2, 1027, 1, 141), TargetConfig(15, 1, 7)),
                Mission(360120, 907, TargetConfig(12, 3, 305))),
            ["STRPVEMission"] = Table(Frame.Cat(Frame.Fix32(1, 900), Utf8(3, "KO {0}")),
                                      Frame.Cat(Frame.Fix32(1, 901), Utf8(3, "Collect {0} gourds")),
                                      Frame.Cat(Frame.Fix32(1, 902), Utf8(3, "Knock out")),
                                      Frame.Cat(Frame.Fix32(1, 903), Utf8(3, "Build {0} buildings")),
                                      Frame.Cat(Frame.Fix32(1, 904), Utf8(3, "Defeat Fen")),
                                      Frame.Cat(Frame.Fix32(1, 905), Utf8(3, "{0}'s HP is below 189")),
                                      Frame.Cat(Frame.Fix32(1, 906), Utf8(3, "Before Round 8, {0}'s HP is below 141")),
                                      Frame.Cat(Frame.Fix32(1, 907), Utf8(3, "Pass through allies {0} times."))),
            ["MapEvent"] = Frame.Cat(Frame.Msg(1, Frame.Cat(Frame.Fix32(1, 31001), Frame.Fix32(2, 950))),
                                     Frame.Msg(3, Frame.Cat(Frame.Fix32(1, 32133), Frame.Fix32(2, 951)))),
            ["STRMapEvent"] = Table(Frame.Cat(Frame.Fix32(1, 950), Utf8(3, "Monster Attack")),
                                    Frame.Cat(Frame.Fix32(1, 951), Utf8(3, "Lurking"))),
        };
        var pveRows = NameConfig.Build(pve).ToDictionary(r => $"{r.Kind} {r.Id}", r => r.Text);
        string Pve(string key) => pveRows.TryGetValue(key, out string? v) ? v : "(없음)";
        nc = nc.Concat(new (string Label, bool Ok, string Got)[]
        {
            ("NC5 처치 목표 임무는 몬스터 이름을 채운다", Pve("mission 321220") == "KO Sinful Teapot", Pve("mission 321220")),
            ("NC6 누적 목표 임무는 첫 값을 채운다", Pve("mission 321250") == "Build 8 buildings", Pve("mission 321250")),
            ("NC7 이름 없는 대상의 옛 임무는 MissionParam", Pve("mission 320560") == "Collect 4 gourds", Pve("mission 320560")),
            ("NC8 칸 없는 옛 처치 임무는 대상 이름을 붙인다", Pve("mission 320620") == "Knock out Cataclysm", Pve("mission 320620")),
            ("NC9 대상이 여럿이고 칸이 없으면 문구만", Pve("mission 320880") == "Defeat Fen", Pve("mission 320880")),
            ("NC10 옛 임무의 이름 있는 대상은 이름으로", Pve("mission 321040") == "Souri's HP is below 189", Pve("mission 321040")),
            ("NC11 이벤트 카드는 MapEventCards에서만", Pve("eventcard 32133") == "Lurking" && Pve("eventcard 31001") == "(없음)",
                $"{Pve("eventcard 32133")}/{Pve("eventcard 31001")}"),
            ("NC12 PvE 표는 읽되 필수 목록에는 없음",
                new[] { "MapEvent", "STRMapEvent", "PVEMission", "STRPVEMission" }.All(t => NameConfig.Wanted().Contains(t) && !NameConfig.Required().Contains(t)), ""),
            ("NC13 체력 조건 임무는 대상 이름만 채우고 라운드 범위는 건너뛴다",
                Pve("mission 321430") == "Before Round 8, Souri's HP is below 141", Pve("mission 321430")),
            ("NC14 시련 임무는 첫 값을 횟수로 채운다", Pve("mission 360120") == "Pass through allies 3 times.", Pve("mission 360120")),
        }).ToArray();
        foreach (var c in nc)
        {
            Console.WriteLine($"  {(c.Ok ? "OK  " : "FAIL")} {c.Label}: {c.Got}");
            if (!c.Ok) fails++;
        }
        return fails;
    }
}
