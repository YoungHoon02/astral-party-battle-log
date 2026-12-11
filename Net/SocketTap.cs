using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppSocket = Il2CppSystem.Net.Sockets.Socket;

namespace AstralPartyBattleLog.Net;

// USocket.asycRead가 항상 true라 수신 경로는 BeginReceive → EndReceive뿐이다.
internal static class SocketTap
{
    private readonly struct Pending
    {
        public readonly Il2CppStructArray<byte> Buffer;
        public readonly int Offset;
        public Pending(Il2CppStructArray<byte> buffer, int offset)
        {
            Buffer = buffer;
            Offset = offset;
        }
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<IntPtr, Pending> Outstanding = new();
    private static readonly Dictionary<IntPtr, FrameReassembler> Streams = new();

    public static Action<FrameHeader, byte[]>? OnFrame;

    internal static MethodBase FindBeginReceive() =>
        typeof(Il2CppSocket)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(m => m.Name == "BeginReceive"
                         && m.GetParameters().Length == 6
                         && m.GetParameters()[0].ParameterType == typeof(Il2CppStructArray<byte>));

    internal static MethodBase FindEndReceive() =>
        typeof(Il2CppSocket)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(m => m.Name == "EndReceive" && m.GetParameters().Length == 1);

    internal static void NoteBeginReceive(IntPtr socket, Il2CppStructArray<byte> buffer, int offset)
    {
        lock (Gate) Outstanding[socket] = new Pending(buffer, offset);
    }

    // IL2CPP가 dispose된 소켓 주소를 재사용하므로, 남겨두면 재접속이 반쪽 프레임을 물려받는다.
    internal static void DropSocket(IntPtr socket)
    {
        bool game;
        lock (Gate)
        {
            Outstanding.Remove(socket);
            game = RemoveStream(socket);
        }
        if (game) QueueTracker.SocketDropped();
    }

    // 게임 프레임을 낸 소켓이 끊기면 게임은 재연결 동기화 전까지 화면 없이 메시지를 흘려보낸다(docs/QUEUE-SYNC.md "추적 상태").
    private static bool RemoveStream(IntPtr socket) =>
        Streams.Remove(socket, out FrameReassembler? gone) && gone.Produced;

    internal static void NoteEndReceive(IntPtr socket, int received)
    {
        Pending pending;
        FrameReassembler? stream = null;
        bool game = false;

        lock (Gate)
        {
            if (!Outstanding.TryGetValue(socket, out pending)) return;
            Outstanding.Remove(socket);

            // 0바이트(FIN)는 예외가 없어 Finalizer를 타지 않으므로 여기서 버린다.
            if (received <= 0) game = RemoveStream(socket);
            else if (!Streams.TryGetValue(socket, out stream))
            {
                stream = new FrameReassembler();
                Streams[socket] = stream;
            }
        }

        if (stream is null)
        {
            if (game) QueueTracker.SocketDropped();
            return;
        }

        if (stream.Rejected) return;

        var buffer = pending.Buffer;
        if (buffer is null) return;

        var managed = new byte[received];
        int max = buffer.Length - pending.Offset;
        if (received > max) return;
        for (int i = 0; i < received; i++) managed[i] = buffer[pending.Offset + i];

        string? rejected = null;
        lock (Gate)
        {
            stream.Append(managed, 0, received);
            // 게임은 이 Postfix가 돌아온 뒤에야 바이트를 받으므로, 도착은 읽은 프레임을 모두 처리한 시점에 확정한다.
            QueueTracker.BeginRead();
            try
            {
                // 한 번에 읽힌 프레임을 먼저 다 꺼내 둔다. 처리 순서는 그대로이고, 뒤에 올 프레임만 미리 보여 준다.
                var frames = new List<(FrameHeader Header, byte[] Body)>();
                while (stream.TryDequeue(out FrameHeader header, out byte[] body)) frames.Add((header, body));
                var ahead = frames.ConvertAll(f => (f.Header.CmdId, f.Body));
                for (int i = 0; i < frames.Count; i++)
                {
                    try
                    {
                        OnLookahead?.Invoke(ahead, i + 1);
                        OnFrame?.Invoke(frames[i].Header, frames[i].Body);
                    }
                    catch { }
                }
            }
            finally { QueueTracker.EndRead(); }
            if (stream.Rejected) rejected = $"{stream.RejectReason} (frames before: {(stream.Produced ? "yes" : "no")})";
        }
        if (rejected is not null) OnDiag?.Invoke($"[socket] stream dropped: {rejected}");
    }

    public static Action<string>? OnDiag;

    // 같은 읽기에서 이 프레임 뒤에 오는 프레임들(목록과 시작 위치). 손패 1040 뒤에 실제 목록 1109가 따라오기 때문이다.
    public static Action<IReadOnlyList<(int CmdId, byte[] Body)>, int>? OnLookahead;
}

[HarmonyPatch]
internal static class BeginReceivePatch
{
    private static MethodBase TargetMethod() => SocketTap.FindBeginReceive();

    private static void Postfix(Il2CppSocket __instance, Il2CppStructArray<byte> __0, int __1)
    {
        try { SocketTap.NoteBeginReceive(__instance.Pointer, __0, __1); }
        catch { }
    }
}

[HarmonyPatch]
internal static class EndReceivePatch
{
    private static MethodBase TargetMethod() => SocketTap.FindEndReceive();

    private static void Postfix(Il2CppSocket __instance, int __result)
    {
        try { SocketTap.NoteEndReceive(__instance.Pointer, __result); }
        catch { }
    }

    // 닫힌 소켓은 EndReceive가 던져 Postfix가 불리지 않는다. 예외는 삼키지 않는다.
    private static void Finalizer(Il2CppSocket __instance, Exception? __exception)
    {
        if (__exception is null) return;
        try { SocketTap.DropSocket(__instance.Pointer); }
        catch { }
    }
}
