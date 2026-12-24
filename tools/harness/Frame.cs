using System;
using System.Collections.Generic;

// 합성 프레임으로 디코더 경로를 확인한다. 게임 없이 도는 검증용이다.
static class Frame
{
    public static byte[] Tag(int field, int wire)
    {
        var o = new List<byte>();
        ulong t = ((ulong)field << 3) | (uint)wire;
        while (true) { byte b = (byte)(t & 0x7F); t >>= 7; if (t != 0) b |= 0x80; o.Add(b); if (t == 0) break; }
        return o.ToArray();
    }
    public static byte[] Fix32(int f, int v) => Cat(Tag(f, 5), BitConverter.GetBytes(v));
    public static byte[] Fix64(int f, long v) => Cat(Tag(f, 1), BitConverter.GetBytes(v));
    public static byte[] Varint(int f, ulong v)
    {
        var o = new List<byte>(Tag(f, 0));
        while (true) { byte b = (byte)(v & 0x7F); v >>= 7; if (v != 0) b |= 0x80; o.Add(b); if (v == 0) break; }
        return o.ToArray();
    }
    public static byte[] Msg(int f, byte[] body)
    {
        var o = new List<byte>(Tag(f, 2));
        ulong n = (ulong)body.Length;
        while (true) { byte b = (byte)(n & 0x7F); n >>= 7; if (n != 0) b |= 0x80; o.Add(b); if (n == 0) break; }
        o.AddRange(body); return o.ToArray();
    }
    public static byte[] Cat(params byte[][] parts)
    {
        var o = new List<byte>(); foreach (var p in parts) o.AddRange(p); return o.ToArray();
    }
}
