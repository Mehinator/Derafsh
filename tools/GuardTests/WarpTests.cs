using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Derafsh.Client;

// WarpRelay against a stand-in WARP server on this computer (no internet).
static class WarpTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
        check(Hex(Blake2s.Hash("abc"u8, default, 32)) == "508c5e8c327c14e2e1a72ba34eeb452f37458b209ed63a294d999b4c86675982", "BLAKE2s, RFC 7693 example");
        check(Hex(Blake2s.Hash(Enumerable.Range(0, 116).Select(i => (byte)i).ToArray(), Enumerable.Range(0, 32).Select(i => (byte)i).ToArray(), 16)) == "072e94ffbfc684bd8ab2a1b9dade2fd5", "BLAKE2s with a key, two blocks");
        check(Hex(X25519.PublicKey(Convert.FromHexString("77076d0a7318a57d3c16c17251b26645df4c2f92b13b1f2b6b4e0c0a0f0e0d0c"))) == "addaae86901dc6e6e8549faa0b44f813c96851cc0347763eeeb3bcdf4a49d458", "X25519 as OpenSSL");

        byte[] serverKey = Enumerable.Repeat((byte)7, 32).ToArray(), clientKey = Enumerable.Repeat((byte)9, 32).ToArray();
        byte[] macServer = Blake2s.Hash([.. "mac1----"u8, .. serverKey], default, 32), macClient = Blake2s.Hash([.. "mac1----"u8, .. clientKey], default, 32);
        using var silent = Udp(); using var server = Udp(); using var engine = Udp();
        IPEndPoint silentAt = At(silent), serverAt = At(server);
        IPEndPoint? worked = null;
        using var relay = new WarpRelay(serverKey, clientKey, () => new[] { silentAt, serverAt }, s => worked = s) { NextServerMs = 100, SilentMs = 300 };
        var relayAt = new IPEndPoint(IPAddress.Loopback, relay.Port);

        // handshake: the first address does not answer, the second does
        var hello = new byte[148];
        hello[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(hello.AsSpan(4), 0xA1B2C3D4);
        for (int i = 8; i < 132; i++) hello[i] = (byte)i;
        engine.SendTo(hello, relayAt);
        var stun = Receive(server, out _); Receive(server, out _);
        check(stun[0] == 0 && stun[1] == 1 && stun[4] == 0x21 && BinaryPrimitives.ReadUInt16BigEndian(stun.AsSpan(2)) == stun.Length - 20, "starts like a call");
        var got = Receive(server, out var from);
        check(got[0] == 0xC1 && got.Length is > 148 and < 300 && got[1] == 0 && got[4] == 0, "hello in the second form, padded");
        byte[] plain = got[..148]; plain[0] = 1; plain[4] = plain[7]; plain[1] = plain[2] = plain[3] = plain[7] = 0;
        uint index = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(4));
        check(index is > 0 and < 1 << 24 && plain.AsSpan(116, 16).SequenceEqual(Blake2s.Hash(plain.AsSpan(0, 116), macServer, 16)), "24-bit index and a valid mac1");
        check(plain.AsSpan(8, 108).SequenceEqual(hello.AsSpan(8, 108)), "the rest of the hello is untouched");

        byte[] Seal(byte[] p, uint tag) { p[0] |= 0xC0; p[7] = p[4]; BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(1), tag); return p; }
        var answer = new byte[100];
        answer[0] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(answer.AsSpan(4), 0x00334455);
        BinaryPrimitives.WriteUInt32LittleEndian(answer.AsSpan(8), index);
        answer[20] = 77;
        server.SendTo(Seal(answer, 0xCAFEBABE), from);
        var back = Receive(engine, out _);
        check(back.Length == 92 && back[0] == 2 && back[1] == 0 && back[20] == 77 && BinaryPrimitives.ReadUInt32LittleEndian(back.AsSpan(8)) == 0xA1B2C3D4
              && BinaryPrimitives.ReadUInt32LittleEndian(back.AsSpan(4)) == 0x00334455, "answer reaches the engine with its own index");
        check(back.AsSpan(60, 16).SequenceEqual(Blake2s.Hash(back.AsSpan(0, 60), macClient, 16)) && worked?.Equals(serverAt) == true, "valid mac1, server remembered");

        // data both ways
        byte[] Data(uint to, byte mark) { var d = new byte[64]; d[0] = 4; BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), to); d[40] = mark; return d; }
        engine.SendTo(Data(0x00334455, 1), relayAt);
        got = Receive(server, out _);
        check(got[0] == 0xC4 && BinaryPrimitives.ReadUInt32BigEndian(got.AsSpan(1)) == 0xCAFEBABE && got[7] == 0x55 && got[40] == 1, "data out carries the server's tag");
        server.SendTo(Seal(Data(index, 2), 5), from);
        back = Receive(engine, out _);
        check(back[0] == 4 && back[40] == 2 && BinaryPrimitives.ReadUInt32LittleEndian(back.AsSpan(4)) == 0xA1B2C3D4, "data in");

        // the operator drops this flow: same session from a new port, without a new handshake
        EndPoint moved = from;
        for (int i = 0; i < 8 && moved.Equals(from); i++)
        {
            engine.SendTo(Data(0x00334455, 3), relayAt);
            await Task.Delay(100);
            while (server.Available > 0) { got = Receive(server, out var at); if (got[0] == 0xC4) moved = at; }
        }
        check(!moved.Equals(from) && relay.Moves == 1, "silent flow: moved to a new port");
        server.SendTo(Seal(Data(index, 4), 5), moved);
        check(Receive(engine, out _)[40] == 4, "session goes on after the move");
        for (int i = 0; i < 12; i++) { engine.SendTo(Data(0x00334455, 5), relayAt); Receive(server, out _); server.SendTo(Seal(Data(index, 6), 5), moved); Receive(engine, out _); await Task.Delay(40); }
        check(relay.Moves == 1, "answered flow stays");
        server.SendTo(new byte[] { 1, 2, 3 }, moved); server.SendTo(Seal(Data(index + 1, 9), 5), moved);
        await Task.Delay(50);
        check(engine.Available == 0, "strange packets are dropped");
        // 25% loss both ways, 3 packets every 10 ms: no needless move
        var luck = new Random(5);
        int before = relay.Moves, back25 = 0;
        for (int i = 0; i < 150; i++)
        {
            for (int k = 0; k < 3; k++) engine.SendTo(Data(0x00334455, 8), relayAt);
            await Task.Delay(10);
            while (server.Available > 0) { Receive(server, out _); if (luck.NextDouble() > 0.44) server.SendTo(Seal(Data(index, 8), 5), moved); }
            while (engine.Available > 0) { Receive(engine, out _); back25++; }
        }
        check(relay.Moves == before && back25 > 150, $"heavy loss: {relay.Moves - before} moves, {back25} answers");
        // one second of nothing: at most three quick moves, then it goes on
        await Task.Delay(50);
        while (engine.Available > 0) Receive(engine, out _);
        long until = Environment.TickCount64 + 1300;
        while (Environment.TickCount64 < until) { engine.SendTo(Data(0x00334455, 8), relayAt); await Task.Delay(20); }
        int during = relay.Moves - before;
        while (server.Available > 0) { got = Receive(server, out var at); if (got[0] == 0xC4) moved = at; }
        server.SendTo(Seal(Data(index, 11), 5), moved);
        check(during is >= 1 and <= 3 && Receive(engine, out _)[40] == 11, $"outage: {during} moves, then the session goes on");

        // a second handshake while the first one is still open: the late answer to the older one changes nothing
        EndPoint at1 = moved, at2 = moved;
        uint Index(byte[] p) => BinaryPrimitives.ReadUInt32LittleEndian([p[7], p[5], p[6], 0]);
        byte[] Hello() { while (true) { var p = Receive(server, out at2); if (p[0] == 0xC1) return p; } }
        engine.SendTo(hello, relayAt); uint older = Index(Hello()); at1 = at2;
        engine.SendTo(hello, relayAt); uint newer = Index(Hello());
        byte[] Answer(uint to, uint mine) { var a = new byte[100]; a[0] = 2; BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), mine); BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(8), to); return Seal(a, 1); }
        server.SendTo(Answer(newer, 0x00111111), at2);
        check(Receive(engine, out _)[4] == 0x11, "newer handshake accepted");
        server.SendTo(Answer(older, 0x00222222), at1);
        await Task.Delay(80);
        check(engine.Available == 0, "late answer to the older handshake is ignored");
        while (server.Available > 0) Receive(server, out _);
        engine.SendTo(Data(0x00999999, 7), relayAt);
        await Task.Delay(50);
        check(server.Available == 0, "unknown session is not sent");
    }

    private static Socket Udp() { var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveTimeout = 3000 }; if (OperatingSystem.IsWindows()) s.IOControl(unchecked((int)0x9800000C), new byte[4], null); s.Bind(new IPEndPoint(IPAddress.Loopback, 0)); return s; }
    private static IPEndPoint At(Socket s) => (IPEndPoint)s.LocalEndPoint!;
    private static byte[] Receive(Socket s, out EndPoint from) { var b = new byte[2048]; from = new IPEndPoint(IPAddress.Any, 0); int n = s.ReceiveFrom(b, ref from); return b[..n]; }
}
