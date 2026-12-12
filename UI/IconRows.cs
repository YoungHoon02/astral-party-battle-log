using System.Collections.Generic;
using AstralPartyBattleLog.Log;
using UnityEngine;
using UnityEngine.UI;

namespace AstralPartyBattleLog.UI;

// 아이콘이 든 줄을 글자 조각 + 그림으로 가로로 놓는다. uGUI Text는 글자 사이에 그림을 넣지 못해서다.
// 새 컴포넌트 형식을 등록하지 않고 Text·RawImage만 쓴다(IL2CPP 형식 등록은 이 게임에서 크래시).
internal static class IconRows
{
    private sealed class Row
    {
        public GameObject Go = null!;
        public readonly List<Text> Texts = new();
        public readonly List<RawImage> Images = new();
    }

    private const float WideAspect = 1.6f;
    private const float WideHeight = 0.8f;

    private static readonly List<Row> Rows = new();
    private static Text? _template;

    public static bool HasIcons(List<string> lines) => lines.Exists(l => l.IndexOf(Palette.IconOpen) >= 0);

    // template은 창의 줄 글자(위치·글꼴·색 기준). firstLine은 한 줄 높이, pitch는 줄 간격이다.
    public static void Draw(Text template, List<string> lines, float firstLine, float pitch)
    {
        if (!ReferenceEquals(template, _template))
        {
            Rows.Clear();   // 창을 새로 만들면 옛 줄 객체는 함께 사라진다.
            _template = template;
        }
        while (Rows.Count < lines.Count) Rows.Add(NewRow(template, Rows.Count));

        for (int i = 0; i < Rows.Count; i++)
        {
            Row row = Rows[i];
            if (i >= lines.Count)
            {
                row.Go.SetActive(false);
                continue;
            }
            row.Go.SetActive(true);
            var rect = row.Go.transform.TryCast<RectTransform>()!;
            rect.anchoredPosition = new Vector2(0f, -i * pitch);
            Layout(row, template, lines[i], firstLine);
        }
    }

    public static void Hide()
    {
        foreach (Row row in Rows) row.Go.SetActive(false);
    }

    private static Row NewRow(Text template, int index)
    {
        var go = new GameObject($"Row{index}");
        go.transform.SetParent(template.transform, false);
        var rect = go.AddComponent<RectTransform>();
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.sizeDelta = Vector2.zero;
        return new Row { Go = go };
    }

    private static void Layout(Row row, Text template, string line, float firstLine)
    {
        float size = template.fontSize * 1.25f;
        float x = 0f;
        int texts = 0, images = 0;
        foreach (var (isIcon, value, word) in OverlayLines.SplitIcons(line))
        {
            if (isIcon && IconAtlas.TryGet(value, out Texture texture, out Rect uv, out float aspect))
            {
                RawImage image = images < row.Images.Count ? row.Images[images] : AddImage(row);
                images++;
                // 가로로 긴 글씨 그림(FIGHT!)은 정사각형 칸에 넣으면 알아볼 수 없을 만큼 작아져 높이를 맞추고 폭을 늘린다.
                bool wide = aspect > WideAspect;
                float w = wide ? size * WideHeight * aspect : aspect >= 1f ? size : size * aspect;
                float h = wide ? size * WideHeight : aspect >= 1f ? size / aspect : size;
                float box = wide ? w : size;
                image.texture = texture;
                image.uvRect = uv;
                var rect = image.transform.TryCast<RectTransform>()!;
                rect.sizeDelta = new Vector2(w, h);
                rect.anchoredPosition = new Vector2(x + (box - w) / 2f, -(firstLine - h) / 2f);
                image.gameObject.SetActive(true);
                x += box + 1f;
                continue;
            }
            string text = isIcon ? word : value;
            if (text.Length == 0) continue;
            Text label = texts < row.Texts.Count ? row.Texts[texts] : AddText(row, template);
            texts++;
            label.font = template.font;
            label.fontSize = template.fontSize;
            label.color = template.color;
            label.text = text;
            var lr = label.transform.TryCast<RectTransform>()!;
            lr.anchoredPosition = new Vector2(x, 0f);
            label.gameObject.SetActive(true);
            x += label.preferredWidth;
        }
        for (int i = texts; i < row.Texts.Count; i++) row.Texts[i].gameObject.SetActive(false);
        for (int i = images; i < row.Images.Count; i++) row.Images[i].gameObject.SetActive(false);
    }

    private static Text AddText(Row row, Text template)
    {
        var go = new GameObject("Seg");
        go.transform.SetParent(row.Go.transform, false);
        Text text = go.AddComponent<Text>();
        text.alignment = TextAnchor.UpperLeft;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.supportRichText = true;
        text.raycastTarget = false;
        var rect = go.transform.TryCast<RectTransform>()!;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.sizeDelta = new Vector2(10f, template.fontSize * 2f);
        row.Texts.Add(text);
        return text;
    }

    private static RawImage AddImage(Row row)
    {
        var go = new GameObject("Icon");
        go.transform.SetParent(row.Go.transform, false);
        RawImage image = go.AddComponent<RawImage>();
        image.raycastTarget = false;
        var rect = go.transform.TryCast<RectTransform>()!;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        row.Images.Add(image);
        return image;
    }
}
