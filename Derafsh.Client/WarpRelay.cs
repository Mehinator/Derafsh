using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Derafsh.Client
{
    // مبدل بین خروجی WireGuard موتور (روی 127.0.0.1) و سرورهای WARP کلودفلر.
    // همراه اول WireGuard معمولی را بعد از اولین درخواست می‌بندد (تست روی گوشی، ۳۰ دسامبر ۲۰۲۶: دانلود صفر). سرورهای WARP شکل دومی
    // از همین بسته‌ها را هم قبول می‌کنند: بایت اول با 0xC0، بایت‌های ۱ تا ۴ شماره‌ای که سرور در جواب دست‌دادن می‌دهد، و بایت ۷ جای
    // بایت ۴. قبلش دو بستهٔ شروع تماس تصویری (STUN) می‌رود. با این، همان شب: ۴ تا ۸ مگابایت بر ثانیه و ۳۶ اتصال از ۳۶.
    // شمارهٔ فرستنده در این شکل فقط ۲۴ بیت جا دارد، پس عوض می‌شود و mac1 (که فقط کلید عمومی می‌خواهد) از نو حساب می‌شود. کلید خصوصی
    // اینجا لازم نیست و محتوای بسته‌ها خوانده نمی‌شود.
    public sealed class WarpRelay : IDisposable
    {
        private const int HelloLength = 148, AnswerLength = 92;
        internal int NextServerMs = 350, SilentMs = 1500;   // تست‌ها کوتاهش می‌کنند

        // یک راه تا یک سرور. اپراتور گاهی همین یک جریان را وسط کار می‌بندد؛ نشست WireGuard با عوض شدن آدرس ما ادامه پیدا می‌کند، پس
        // وقتی جواب نمی‌آید فقط پورت خودمان عوض می‌شود (Move)
        private sealed class Flow
        {
            public required IPEndPoint Server;
            public required volatile Socket Socket;
            public EndPoint? Client;
            public int Unanswered, MovesInRow;
            public long WaitingSince;
            public volatile bool Closed;

            // عوض کردن سوکت و بستن راه هم‌زمان نباشند؛ وگرنه سوکت تازه روی راه بسته باز می‌ماند
            public bool Replace(Socket fresh)
            {
                lock (this)
                {
                    if (Closed) { fresh.Dispose(); return false; }
                    var old = Socket;
                    Socket = fresh;
                    old.Dispose();
                    return true;
                }
            }

            public void Close() { lock (this) { Closed = true; Socket.Dispose(); } }
        }

        private sealed class Hello
        {
            public required byte[] Packet;
            public required uint ClientIndex;
            public required EndPoint Client;
            public List<Flow> Tried = new();
            public bool Answered;
            public int Order;
        }

        private readonly Socket _local;
        private readonly byte[] _macServer, _macClient;
        private readonly Func<IReadOnlyList<IPEndPoint>> _servers;
        private readonly Action<IPEndPoint>? _worked;
        private readonly object _lock = new();
        private readonly Dictionary<uint, Hello> _hellos = new();                         // شمارهٔ ۲۴ بیتی ما
        private readonly Dictionary<uint, (uint tag, Flow flow)> _sessions = new();       // شمارهٔ سرور
        private readonly Queue<uint> _oldHellos = new(), _oldSessions = new();
        private (EndPoint client, int unanswered, Flow flow)? _running;                   // راهی که الان کار می‌کند
        private volatile bool _closed;
        private int _moves, _order, _accepted;

        public int Port { get; }
        public int Moves => _moves;

        public WarpRelay(byte[] serverPublic, byte[] clientPublic, Func<IReadOnlyList<IPEndPoint>> servers, Action<IPEndPoint>? worked = null, int port = 0)
        {
            _macServer = Blake2s.Hash([.. "mac1----"u8, .. serverPublic], default, 32);
            _macClient = Blake2s.Hash([.. "mac1----"u8, .. clientPublic], default, 32);
            (_servers, _worked) = (servers, worked);
            _local = NewSocket(AddressFamily.InterNetwork);
            try { _local.Bind(new IPEndPoint(IPAddress.Loopback, port)); }
            catch (SocketException) when (port != 0) { _local.Bind(new IPEndPoint(IPAddress.Loopback, 0)); }
            Port = ((IPEndPoint)_local.LocalEndPoint!).Port;
            new Thread(FromEngine) { IsBackground = true, Name = "warp-local" }.Start();
        }

        private static Socket NewSocket(AddressFamily family) =>
            new(family, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 21, SendBufferSize = 1 << 21 };

        private Flow Open(IPEndPoint server, EndPoint client)
        {
            var flow = new Flow { Server = server, Socket = Connect(server), Client = client };
            Listen(flow, flow.Socket);
            return flow;
        }

        private static Socket Connect(IPEndPoint server)
        {
            var s = NewSocket(server.AddressFamily);
            try
            {
                s.Connect(server);
                for (int i = 0; i < 2; i++) s.Send(StunCheck());
                return s;
            }
            catch { s.Dispose(); throw; }
        }

        private void Listen(Flow flow, Socket socket) => new Thread(() => FromServer(flow, socket)) { IsBackground = true, Name = "warp-server" }.Start();

        private static void Close(Flow flow) => flow.Close();

        // ---------- موتور ← سرور ----------
        private void FromEngine()
        {
            var b = new byte[2048];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            while (!_closed)
            {
                try
                {
                    int n = _local.ReceiveFrom(b, ref from);
                    if (n == HelloLength && b[0] == 1) StartHello(b.AsSpan(0, n).ToArray(), from);
                    else if (n >= 32 && b[0] == 4) Forward(b, n);
                }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { }   // ویندوز: «پورت بسته» از موتوری که همین الان بسته شد
            }
        }

        private void StartHello(byte[] packet, EndPoint from)
        {
            var hello = new Hello { Packet = packet, ClientIndex = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4)), Client = from };
            Flow? keep = null;
            lock (_lock)
            {
                uint id;
                do id = (uint)RandomNumberGenerator.GetInt32(1, 1 << 24); while (!_hellos.TryAdd(id, hello));
                hello.Order = ++_order;
                _oldHellos.Enqueue(id);
                if (_oldHellos.Count > 32) _hellos.Remove(_oldHellos.Dequeue());
                BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), id);
                Blake2s.Hash(packet.AsSpan(0, 116), _macServer, 16).CopyTo(packet, 116);
                // تازه کردن کلید (هر دو دقیقه): از همان راه؛ اگر بار اول جواب نیامد، از نو بین سرورها
                if (_running is { } r && r.client.Equals(from) && r.unanswered == 0)
                {
                    keep = r.flow;
                    _running = (r.client, 1, r.flow);
                    hello.Tried.Add(keep);
                }
            }
            if (keep != null && Send(keep, Wrap(hello.Packet))) return;
            _ = RaceAsync(hello);
        }

        // سرورها یکی‌یکی با کمی فاصله، تا اولین جواب؛ خیلی از آدرس‌های WARP روی هر اپراتور جواب نمی‌دهند
        private async Task RaceAsync(Hello hello)
        {
            foreach (var server in _servers())
            {
                lock (_lock) if (hello.Answered || _closed) return;
                Flow flow;
                try { flow = Open(server, hello.Client); } catch (SocketException) { await Task.Delay(100); continue; }
                lock (_lock)
                {
                    if (hello.Answered || _closed) { Close(flow); return; }
                    hello.Tried.Add(flow);
                }
                Send(flow, Wrap(hello.Packet));
                await Task.Delay(NextServerMs);
            }
            await Task.Delay(4000);
            lock (_lock) if (!hello.Answered) foreach (var f in hello.Tried) if (_running?.flow != f) Close(f);
        }

        private static byte[] Wrap(byte[] hello)
        {
            var b = new byte[HelloLength + RandomNumberGenerator.GetInt32(22, 142)];
            RandomNumberGenerator.Fill(b);
            hello.AsSpan(0, 132).CopyTo(b);
            Seal(b, 0);
            return b;
        }

        private static void Seal(byte[] b, uint tag)
        {
            b[0] |= 0xC0;
            b[7] = b[4];
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(1), tag);
        }

        private static bool Send(Flow flow, byte[] packet)
        {
            try { flow.Socket.Send(packet); return true; }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { return false; }
        }

        private void Forward(byte[] b, int n)
        {
            uint tag; Flow? flow;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4)), out var s)) return;
                (tag, flow) = s;
            }
            if (flow.Closed) return;
            Seal(b, tag);
            long now = Environment.TickCount64;
            if (n == 32) { }   // فقط «زنده‌ام» (بی‌داده) است و جواب ندارد
            else if (flow.Unanswered++ == 0) flow.WaitingSince = now;
            // چند بسته رفته و هیچی برنگشته: پورت تازه. اگر سه بار پشت سر هم هم فایده نداشت، هر چند ثانیه یک بار
            else if (flow.Unanswered >= 4 && now - flow.WaitingSince >= (flow.MovesInRow < 3 ? SilentMs : 10_000)) Move(flow);
            try { flow.Socket.Send(b, n, SocketFlags.None); }
            catch (SocketException)
            {
                // اینترنت عوض شده (وای‌فای به موبایل): آدرس قبلی دیگر نیست
                if (now - flow.WaitingSince >= 300 || flow.Unanswered == 1) { Move(flow); try { flow.Socket.Send(b, n, SocketFlags.None); } catch (SocketException) { } }
            }
            catch (ObjectDisposedException) { }
        }

        private void Move(Flow flow)
        {
            flow.Unanswered = 0;
            flow.MovesInRow++;
            Socket fresh;
            try { fresh = Connect(flow.Server); } catch (SocketException) { return; }
            if (!flow.Replace(fresh)) return;
            Interlocked.Increment(ref _moves);
            Listen(flow, fresh);
        }

        // ---------- سرور ← موتور ----------
        private void FromServer(Flow flow, Socket socket)
        {
            var b = new byte[2048];
            while (!_closed && !flow.Closed && flow.Socket == socket)
            {
                int n;
                try { n = socket.Receive(b); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (flow.Closed || flow.Socket != socket) return; Thread.Sleep(50); continue; }
                int type = b[0] ^ 0xC0;
                if (n < 32 || type is not (2 or 4)) continue;   // جواب STUN هم همین‌جا دور ریخته می‌شود
                uint tag = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(1));
                b[0] = (byte)type;
                b[4] = b[7];
                b[1] = b[2] = b[3] = b[7] = 0;
                int at = type == 2 ? 8 : 4;
                Hello? hello;
                lock (_lock) if (!_hellos.TryGetValue(BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at)), out hello)) continue;
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), hello.ClientIndex);
                if (type == 2)
                {
                    if (n < AnswerLength || !Accept(hello, flow, BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4)), tag)) continue;
                    n = AnswerLength;
                    Blake2s.Hash(b.AsSpan(0, 60), _macClient, 16).CopyTo(b, 60);
                    b.AsSpan(76, 16).Clear();
                }
                flow.Unanswered = flow.MovesInRow = 0;
                try { _local.SendTo(b, n, SocketFlags.None, hello.Client); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { }
            }
        }

        // فقط اولین جواب هر دست‌دادن؛ بقیهٔ راه‌ها بسته می‌شوند
        private bool Accept(Hello hello, Flow flow, uint serverIndex, uint tag)
        {
            lock (_lock)
            {
                // جواب دیررس یک دست‌دادن قدیمی، بعد از جواب تازه‌تر، راه فعال را عوض نکند
                if (_closed || flow.Closed || hello.Answered || hello.Order < _accepted) return false;
                hello.Answered = true;
                _accepted = hello.Order;
                foreach (var f in hello.Tried) if (f != flow) Close(f);
                if (_running is { } r && r.flow != flow) Close(r.flow);
                _running = (hello.Client, 0, flow);
                _sessions[serverIndex] = (tag, flow);
                _oldSessions.Enqueue(serverIndex);
                // نشست قبلی تا چند ثانیه بعد از تازه شدن کلید هنوز بسته دارد
                if (_oldSessions.Count > 8 && _oldSessions.Dequeue() is var old && old != serverIndex) _sessions.Remove(old);
            }
            _worked?.Invoke(flow.Server);
            return true;
        }

        // شروع تماس تصویری (ICE connectivity check، RFC 8445)
        internal static byte[] StunCheck()
        {
            var m = new MemoryStream();
            void U16(int v) { m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); }
            void Attribute(int type, byte[] v) { U16(type); U16(v.Length); m.Write(v); m.Write(new byte[-v.Length & 3]); }
            byte[] WithLength(int extra) { var a = m.ToArray(); BinaryPrimitives.WriteUInt16BigEndian(a.AsSpan(2), (ushort)(a.Length - 20 + extra)); return a; }
            U16(1); U16(0);
            m.Write([0x21, 0x12, 0xA4, 0x42]);
            m.Write(RandomNumberGenerator.GetBytes(12));
            Attribute(0x0006, Encoding.ASCII.GetBytes(RandomNumberGenerator.GetHexString(4) + ":" + RandomNumberGenerator.GetHexString(4)));
            Attribute(0x0024, [0x6E, 0x7F, 0x1E, 0xFF]);
            Attribute(0x802A, RandomNumberGenerator.GetBytes(8));
            Attribute(0x0008, HMACSHA1.HashData(RandomNumberGenerator.GetBytes(24), WithLength(24)));
            uint crc = ~0u;
            foreach (byte x in WithLength(8)) { crc ^= x; for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xEDB88320 & (uint)-(int)(crc & 1)); }
            var f = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(f, ~crc ^ 0x5354554E);
            Attribute(0x8028, f);
            return WithLength(0);
        }

        public void Dispose()
        {
            _closed = true;
            lock (_lock)
            {
                foreach (var h in _hellos.Values) foreach (var f in h.Tried) Close(f);
                if (_running is { } r) Close(r.flow);
            }
            _local.Dispose();
        }
    }

    // BLAKE2s (RFC 7693)؛ در خود ‎.NET نیست
    internal static class Blake2s
    {
        private static readonly uint[] IV = { 0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19 };
        private static readonly byte[] Sigma = 
        {
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
            14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
            11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4,
            7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
            9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13,
            2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
            12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11,
            13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
            6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5,
            10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0,
        };
        private static readonly byte[] Columns = { 0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15, 0, 5, 10, 15, 1, 6, 11, 12, 2, 7, 8, 13, 3, 4, 9, 14 };

        public static byte[] Hash(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key, int size)
        {
            var h = (uint[])IV.Clone();
            h[0] ^= 0x01010000u ^ (uint)(key.Length << 8) ^ (uint)size;
            var all = new byte[(key.Length > 0 ? 64 : 0) + data.Length];
            key.CopyTo(all);
            data.CopyTo(all.AsSpan(all.Length - data.Length));
            int blocks = Math.Max(1, (all.Length + 63) / 64);
            var block = new byte[64];
            uint[] m = new uint[16], v = new uint[16];
            for (int k = 0; k < blocks; k++)
            {
                Array.Clear(block);
                int length = Math.Min(64, all.Length - k * 64);
                all.AsSpan(k * 64, length).CopyTo(block);
                for (int i = 0; i < 16; i++) m[i] = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(i * 4));
                h.CopyTo(v, 0);
                IV.CopyTo(v, 8);
                v[12] ^= (uint)(k * 64 + length);
                if (k == blocks - 1) v[14] = ~v[14];
                for (int r = 0; r < 10; r++)
                    for (int g = 0; g < 8; g++)
                    {
                        int a = Columns[g * 4], b = Columns[g * 4 + 1], c = Columns[g * 4 + 2], d = Columns[g * 4 + 3];
                        v[a] += v[b] + m[Sigma[r * 16 + g * 2]]; v[d] = uint.RotateRight(v[d] ^ v[a], 16);
                        v[c] += v[d]; v[b] = uint.RotateRight(v[b] ^ v[c], 12);
                        v[a] += v[b] + m[Sigma[r * 16 + g * 2 + 1]]; v[d] = uint.RotateRight(v[d] ^ v[a], 8);
                        v[c] += v[d]; v[b] = uint.RotateRight(v[b] ^ v[c], 7);
                    }
                for (int i = 0; i < 8; i++) h[i] ^= v[i] ^ v[i + 8];
            }
            var o = new byte[32];
            for (int i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(i * 4), h[i]);
            return o[..size];
        }
    }

    // کلید عمومی X25519 (RFC 7748)؛ فقط یک بار، وقتی کلید WARP همین دستگاه ساخته می‌شود
    internal static class X25519
    {
        private static readonly System.Numerics.BigInteger P = System.Numerics.BigInteger.Pow(2, 255) - 19;

        public static byte[] PublicKey(byte[] secret)
        {
            var k = (byte[])secret.Clone();
            k[0] &= 248; k[31] &= 127; k[31] |= 64;
            System.Numerics.BigInteger x1 = 9, x2 = 1, z2 = 0, x3 = 9, z3 = 1;
            for (int t = 254; t >= 0; t--)
            {
                bool bit = (k[t / 8] >> (t % 8) & 1) == 1;
                if (bit) (x2, x3, z2, z3) = (x3, x2, z3, z2);
                var a = (x2 + z2) % P; var b = (x2 - z2 + P) % P; var c = (x3 + z3) % P; var d = (x3 - z3 + P) % P;
                var aa = a * a % P; var bb = b * b % P; var e = (aa - bb + P) % P; var da = d * a % P; var cb = c * b % P;
                x3 = (da + cb) % P; x3 = x3 * x3 % P;
                z3 = (da - cb + P) % P; z3 = z3 * z3 % P * x1 % P;
                x2 = aa * bb % P;
                z2 = e * ((aa + 121665 * e) % P) % P;
                if (bit) (x2, x3, z2, z3) = (x3, x2, z3, z2);
            }
            var u = x2 * System.Numerics.BigInteger.ModPow(z2, P - 2, P) % P;
            var o = new byte[32];
            u.ToByteArray(isUnsigned: true).CopyTo(o, 0);
            return o;
        }
    }
}
