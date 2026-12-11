using System;
using System.Collections.Generic;
using System.Text;

namespace AstralPartyBattleLog.UI;

// FairyGUI 패키지 설명 파일(<패키지>_fui)에서 그림 이름 → 아틀라스 안 위치를 읽는다.
// 게임의 FairyGUI.UIPackage.LoadPackage와 같은 순서·같은 바이트 순서(빅엔디안)로 읽는다. 게임 코드는 부르지 않는다.
internal static class FguiPackage
{
    public readonly struct Sprite
    {
        public readonly string AtlasFile;
        public readonly int X, Y, W, H;
        public readonly bool Rotated;

        public Sprite(string atlasFile, int x, int y, int w, int h, bool rotated)
        {
            AtlasFile = atlasFile; X = x; Y = y; W = w; H = h; Rotated = rotated;
        }
    }

    private const byte ImageType = 0;

    // 이름이 같은 그림이 여럿이면 파일에서 먼저 나온 것을 쓴다.
    public static Dictionary<string, Sprite> Read(byte[] data, ICollection<string> names)
    {
        var r = new Reader(data);
        if (r.U32() != 0x46475549) throw new FormatException("not a FairyGUI package");
        r.I32();                       // version
        r.U8();                        // compressed
        r.Str();                       // id
        r.Str();                       // name
        r.Pos += 20;
        int table = r.Pos;

        if (!r.Seek(table, 4)) throw new FormatException("no string table");
        int count = r.I32();
        var strings = new string[count];
        for (int i = 0; i < count; i++) strings[i] = r.Str();
        if (r.Seek(table, 5))
        {
            int custom = r.I32();
            for (int i = 0; i < custom; i++)
            {
                int index = r.U16();
                int len = r.I32();
                strings[index] = r.Str(len);
            }
        }
        r.Strings = strings;

        var images = new Dictionary<string, string>();      // 그림 id → 이름
        var atlasFiles = new Dictionary<string, string>();  // 아틀라스 id → 파일
        if (!r.Seek(table, 1)) throw new FormatException("no item table");
        int items = r.I16();
        for (int i = 0; i < items; i++)
        {
            int next = r.I32();
            next += r.Pos;
            byte type = r.U8();
            string? id = r.S();
            string? name = r.S();
            r.S();                     // path
            string? file = r.S();
            if (id is not null && file is not null) atlasFiles[id] = file;
            if (type == ImageType && id is not null && name is not null && names.Contains(name)) images[id] = name;
            r.Pos = next;
        }

        var found = new Dictionary<string, Sprite>();
        if (!r.Seek(table, 2)) return found;
        int sprites = r.I16();
        for (int i = 0; i < sprites; i++)
        {
            int next = r.I16();
            next += r.Pos;
            string? key = r.S();
            string? atlas = r.S();
            int x = r.I32(), y = r.I32(), w = r.I32(), h = r.I32();
            bool rotated = r.U8() != 0;
            r.Pos = next;
            if (key is null || atlas is null || !images.TryGetValue(key, out string? name)) continue;
            if (found.ContainsKey(name) || !atlasFiles.TryGetValue(atlas, out string? atlasFile)) continue;
            found[name] = new Sprite(atlasFile, x, y, w, h, rotated);
        }
        return found;
    }

    private sealed class Reader
    {
        private readonly byte[] _d;
        public int Pos;
        public string[] Strings = Array.Empty<string>();

        public Reader(byte[] d) => _d = d;

        public byte U8() => _d[Pos++];

        public int I16()
        {
            int v = (short)((_d[Pos] << 8) | _d[Pos + 1]);
            Pos += 2;
            return v;
        }

        public int U16()
        {
            int v = (_d[Pos] << 8) | _d[Pos + 1];
            Pos += 2;
            return v;
        }

        public int I32()
        {
            int v = (_d[Pos] << 24) | (_d[Pos + 1] << 16) | (_d[Pos + 2] << 8) | _d[Pos + 3];
            Pos += 4;
            return v;
        }

        public uint U32() => (uint)I32();

        public string Str() => Str(U16());

        public string Str(int len)
        {
            string s = Encoding.UTF8.GetString(_d, Pos, len);
            Pos += len;
            return s;
        }

        // 65534 = null, 65533 = 빈 문자열
        public string? S()
        {
            int i = U16();
            return i == 65534 ? null : i == 65533 ? "" : Strings[i];
        }

        public bool Seek(int table, int block)
        {
            int saved = Pos;
            Pos = table;
            int segments = _d[Pos++];
            if (block >= segments)
            {
                Pos = saved;
                return false;
            }
            bool useShort = _d[Pos++] == 1;
            int offset;
            if (useShort)
            {
                Pos += 2 * block;
                offset = I16();
            }
            else
            {
                Pos += 4 * block;
                offset = I32();
            }
            if (offset > 0)
            {
                Pos = table + offset;
                return true;
            }
            Pos = saved;
            return false;
        }
    }
}
