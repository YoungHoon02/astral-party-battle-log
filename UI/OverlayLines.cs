using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using AstralPartyBattleLog.Log;

namespace AstralPartyBattleLog.UI;

// 창에 넣을 때만 하는 정리. 파일에는 로거가 만든 줄이 그대로 남는다.
// 로거에서 합치지 않는 이유: 차례 줄은 예약 큐가 차례 배너에 맞춰 내보내는 기준이라 따로 나가야 한다(docs/ARCHITECTURE.md "줄 형식").
internal static class OverlayLines
{
    private static readonly Regex RoundTag = new(@"^\[R[^\]]*\] ", RegexOptions.Compiled);
    private static readonly Regex Names = new(
        @"^((?:<color=#[0-9A-Fa-f]{6}>[^<]*</color>)(?:·<color=#[0-9A-Fa-f]{6}>[^<]*</color>)*) (.+)$",
        RegexOptions.Compiled);
    private static readonly Regex HandTail = new(@"^(\S.*?) 카드 -\d+ (\(손패 \d+\))$", RegexOptions.Compiled);
    private static readonly Regex OwnAction = new(@"^(?:▶ )?(\S.*?) (?:효과카드|건물카드|스킬 사용|카드 제출)(?: .*)?$",
                                                  RegexOptions.Compiled);

    public static void Append(List<string> lines, string line)
    {
        line = RoundTag.Replace(line, "");
        if (lines.Count > 0 && Merge(lines[^1], line) is { } merged)
        {
            lines[^1] = merged;
            return;
        }
        lines.Add(line);
    }

    public static string? Merge(string last, string line)
    {
        string lastPlain = Palette.Strip(last);
        string plain = Palette.Strip(line);
        bool sub = line.StartsWith(" ", System.StringComparison.Ordinal);

        // 차례 표시만 있는 줄 뒤에 그 사람의 일이 오면 한 줄로: ▶ 미미 주사위 10
        if (!sub && lastPlain.StartsWith("▶ ", System.StringComparison.Ordinal))
        {
            string who = lastPlain.Substring(2);
            // 기절·회복 같은 꼬리표가 붙은 차례는 그 자체가 사건이라 합치지 않는다.
            if (who.Length > 0 && !who.EndsWith("]", System.StringComparison.Ordinal)
                && plain.StartsWith(who + " ", System.StringComparison.Ordinal))
                return "▶ " + line;
        }

        // 카드를 낸 사람 자신의 손패 줄은 낸 줄 끝에: 코마치 카드 제출 (손패 2)
        if (HandTail.Match(plain.TrimStart()) is { Success: true } hand
            && OwnAction.Match(lastPlain) is { Success: true } act
            && act.Groups[1].Value == hand.Groups[1].Value
            && !lastPlain.EndsWith(")", System.StringComparison.Ordinal))
            return $"{last} {hand.Groups[2].Value}";

        // 같은 버프를 잇달아 받거나 잃은 사람은 한 줄로: 파파라·판다맨 +버프 "치명적 바이러스" 2턴
        if (!sub && Names.Match(last) is { Success: true } a && Names.Match(line) is { Success: true } b
            && a.Groups[2].Value == b.Groups[2].Value
            && (plain.Substring(Palette.Strip(b.Groups[1].Value).Length + 1).StartsWith("+버프", System.StringComparison.Ordinal)
                || plain.Substring(Palette.Strip(b.Groups[1].Value).Length + 1).StartsWith("-버프", System.StringComparison.Ordinal))
            && !a.Groups[1].Value.Contains(b.Groups[1].Value))
            return $"{a.Groups[1].Value}·{b.Groups[1].Value} {a.Groups[2].Value}";

        return null;
    }

    private static readonly Regex ColorTag = new("<color=[^>]*>|</color>", RegexOptions.Compiled);

    // 아이콘 자리표에서 줄을 자른다. 색 태그가 걸쳐 있으면 조각 끝에서 닫고 다음 조각 앞에서 다시 연다.
    public static List<(bool IsIcon, string Value, string Word)> SplitIcons(string line)
    {
        var parts = new List<(bool, string, string)>();
        var open = new List<string>();
        int pos = 0;
        while (true)
        {
            Match icon = Palette.NextIcon(line, pos);
            int end = icon.Success ? icon.Index : line.Length;
            if (end > pos) parts.Add((false, Balance(line.Substring(pos, end - pos), open), ""));
            if (!icon.Success) break;
            parts.Add((true, icon.Groups[1].Value, icon.Groups[2].Value));
            pos = icon.Index + icon.Length;
        }
        return parts;
    }

    private static string Balance(string segment, List<string> open)
    {
        var sb = new StringBuilder();
        foreach (string tag in open) sb.Append(tag);
        sb.Append(segment);
        foreach (Match m in ColorTag.Matches(segment))
        {
            if (m.Value.StartsWith("</", System.StringComparison.Ordinal))
            {
                if (open.Count > 0) open.RemoveAt(open.Count - 1);
            }
            else open.Add(m.Value);
        }
        for (int i = 0; i < open.Count; i++) sb.Append("</color>");
        return sb.ToString();
    }
}
