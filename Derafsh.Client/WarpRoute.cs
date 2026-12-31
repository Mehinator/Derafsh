using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Derafsh.Client
{
    // WARP کلودفلر، مثل یک سرور اضافه کنار لیست آنلاین (لینک داخلی Address). موتور خودش WireGuard دارد؛ WarpRelay شکل بسته‌ها را عوض
    // می‌کند تا اپراتور نبندد. هر دستگاه کلید خودش را از کلودفلر می‌گیرد و کلید فقط روی همین دستگاه می‌ماند؛ فقط بعد از رضایت کاربر. سایت‌ها کشور را ایران می‌بینند.
    public static class WarpRoute
    {
        private const string Address = "warp://cloudflare#WARP";
        private const string RegisterUrl = "https://api.cloudflareclient.com/v0a4471/reg";
        private const int LocalPort = 10829;

        internal sealed record Identity(string Secret, string Public, string Server, string V4);

        private static readonly object s_lock = new();
        private static readonly SemaphoreSlim s_registering = new(1, 1);
        private static Identity? s_identity;
        private static bool s_read;
        // تست‌ها مبدل جدا دارند: وقتی اتصال اصلی از WARP شروع می‌شود، تستی که هنوز بسته نشده با همان کلید قطعش نکند
        private static WarpRelay? s_relay, s_testRelay;
        private static DateTime s_nextDirect, s_nextTunnel;

        public static bool Enabled
        {
            get => Preferences.Default.Get("warp", false);
            set { Preferences.Default.Set("warp", value); Asked = true; }
        }

        // یک بار بعد از اولین اتصال پرسیده می‌شود؛ تا جواب «بله» نیاید هیچ درخواستی به کلودفلر نمی‌رود
        public static bool Asked
        {
            get => Preferences.Default.Get("warp_asked", false);
            set => Preferences.Default.Set("warp_asked", value);
        }

        private static string KeyPath => Path.Combine(FileSystem.AppDataDirectory, "warp.json");

        public static bool IsWarp(string? link) => link != null && link.StartsWith("warp://", StringComparison.Ordinal);

        // لینک برای لیست سرورها؛ null وقتی خاموش است یا هنوز کلید نداریم
        public static string? Link => Enabled && Current() != null ? Address : null;

        // اتصال اصلی همین الان از WARP است. یک کلید هم‌زمان فقط یک اتصال دارد؛ تست‌ها در این حالت از داخل همان اتصال می‌روند
        // فقط همان موتوری که آن را گرفته آزادش می‌کند (Prepare و Release)
        public static bool InUse { get { lock (s_lock) return s_owner != 0; } }
        private static int s_owner, s_owners;
        public static void Release(int owner)
        {
            lock (s_lock)
            {
                if (owner == 0 || s_owner != owner) return;
                s_owner = 0;
                var relay = s_relay;
                s_relay = null;
                try { relay?.Dispose(); } catch { }   // Engine cleanup must still run.
            }
        }

        // برای «گزارش مشکل»
        public static string Describe() => !Enabled ? "خاموش" : Current() == null ? "کلید ندارد" : s_relay is { } r ? $"آماده · {Saved()} · تعویض پورت {r.Moves}" : "آماده";

        private static Identity? Current()
        {
            lock (s_lock)
            {
                if (s_read) return s_identity;
                s_read = true;
                try { if (File.Exists(KeyPath)) s_identity = JsonSerializer.Deserialize<Identity>(File.ReadAllText(KeyPath)); } catch { }
                return s_identity;
            }
        }

        // خروجی موتور. test: نه اتصال اصلی
        public static JsonObject Outbound(bool test)
        {
            var me = Current() ?? throw new InvalidOperationException("WARP has no key yet.");
            int port;
            lock (s_lock)
            {
                if (test && s_owner != 0)
                    return new JsonObject
                    {
                        ["tag"] = "proxy", ["protocol"] = "socks",
                        ["settings"] = new JsonObject { ["address"] = "127.0.0.1", ["port"] = XrayProc.OwnPort },
                    };
                port = (test ? s_testRelay ??= New(me, 0) : s_relay ??= New(me, LocalPort)).Port;
            }
            return new JsonObject
            {
                ["tag"] = "proxy",
                ["protocol"] = "wireguard",
                ["settings"] = new JsonObject
                {
                    ["secretKey"] = me.Secret,
                    ["address"] = new JsonArray(me.V4 + "/32"),
                    ["mtu"] = 1280,
                    ["noKernelTun"] = true,
                    ["peers"] = new JsonArray(new JsonObject
                    {
                        ["publicKey"] = me.Server, ["endpoint"] = $"127.0.0.1:{port}", ["keepAlive"] = test ? 0 : 25,
                        ["allowedIPs"] = new JsonArray("0.0.0.0/0"),
                    }),
                    ["domainStrategy"] = "ForceIPv4",
                },
            };
        }

        // قبل از روشن شدن موتور اتصال اصلی. کانفیگ شاید مال اجرای قبلی برنامه باشد (اندروید سرویس را دوباره بالا می‌آورد)؛ مبدل باید
        // روی همان پورتی باشد که در آن نوشته شده
        // جواب: شمارهٔ صاحب اتصال برای Release؛ صفر یعنی این اتصال WARP نیست
        public static int Prepare(string configPath)
        {
            try
            {
                string config = File.ReadAllText(configPath);
                if (!config.Contains("\"wireguard\"") || Current() is not { } me) return 0;
                int port = int.TryParse(System.Text.RegularExpressions.Regex.Match(config, "\"endpoint\":\"127\\.0\\.0\\.1:(\\d+)\"").Groups[1].Value, out int p) ? p : LocalPort;
                lock (s_lock)
                {
                    s_testRelay?.Dispose();
                    s_testRelay = null;
                    if (s_relay != null && s_relay.Port != port) { s_relay.Dispose(); s_relay = null; }
                    s_relay ??= New(me, port);
                    // آن پورت را برنامهٔ دیگری گرفته و مبدل روی پورت دیگری نشسته: کانفیگ هم همان را بگیرد
                    if (s_relay.Port != port) File.WriteAllText(configPath, config.Replace($"\"endpoint\":\"127.0.0.1:{port}\"", $"\"endpoint\":\"127.0.0.1:{s_relay.Port}\""));
                    return s_owner = ++s_owners;
                }
            }
            catch { return 0; }
        }

        private static WarpRelay New(Identity me, int port) =>
            new(Convert.FromBase64String(me.Server), Convert.FromBase64String(me.Public), Servers, Remember, port);

        // ---------- آدرس‌ها ----------
        // آنچه ۳۰ دسامبر ۲۰۲۶ روی همراه اول، ایرانسل و مخابرات جواب داد. 162.159.192.x:2408 (آدرس رسمی) روی هیچ‌کدام
        private static readonly (string net, int port)[] Ranges =
        {
            ("188.114.98", 1701), ("188.114.96", 500), ("162.159.195", 500), ("188.114.99", 1701), ("188.114.97", 7559), ("188.114.98", 500),
            ("162.159.195", 4500), ("188.114.96", 1701), ("188.114.97", 500), ("188.114.99", 7559), ("188.114.97", 2408), ("162.159.192", 1701),
        };

        private static string SavedKey => "warp_server_" + NetworkHistory.NetworkKey;
        private static string Saved() => Preferences.Default.Get(SavedKey, "");
        private static void Remember(IPEndPoint server) { try { if (Saved() != server.ToString()) Preferences.Default.Set(SavedKey, server.ToString()); } catch { } }

        // اول آدرسی که آخرین بار روی همین اینترنت جواب داد
        internal static IReadOnlyList<IPEndPoint> Servers()
        {
            var list = Ranges.Select(r => new IPEndPoint(IPAddress.Parse($"{r.net}.{RandomNumberGenerator.GetInt32(1, 255)}"), r.port)).ToList();
            if (IPEndPoint.TryParse(Saved(), out var saved) && saved.Port != 0) list.Insert(0, saved);
            return list;
        }

        // ---------- کلید ----------
        // از داخل اتصال فعلی (روی خیلی از اینترنت‌ها کلودفلر مستقیم جواب نمی‌دهد). true: کلید تازه گرفته شد
        public static bool HasKey => Current() != null;
        public static bool NeedsKey(bool direct) => Enabled && Current() == null && DateTime.UtcNow >= (direct ? s_nextDirect : s_nextTunnel);

        public static async Task<bool> RegisterAsync(HttpClient client, bool direct)
        {
            if (!NeedsKey(direct) || !await s_registering.WaitAsync(0)) return false;
            try
            {
                if (direct) s_nextDirect = DateTime.UtcNow.AddMinutes(10); else s_nextTunnel = DateTime.UtcNow.AddMinutes(2);
                byte[] secret = RandomNumberGenerator.GetBytes(32);
                secret[0] &= 248; secret[31] &= 127; secret[31] |= 64;
                string mine = Convert.ToBase64String(X25519.PublicKey(secret));
                using var request = new HttpRequestMessage(HttpMethod.Post, RegisterUrl)
                {
                    Content = new StringContent(new JsonObject
                    {
                        ["key"] = mine, ["install_id"] = "", ["fcm_token"] = "", ["tos"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture),
                        ["model"] = "PC", ["serial_number"] = "", ["locale"] = "en_US",
                    }.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                request.Headers.TryAddWithoutValidation("CF-Client-Version", "a-6.35-4471");
                request.Headers.TryAddWithoutValidation("User-Agent", "okhttp/3.12.1");
                using var response = await client.SendAsync(request);
                if (!response.IsSuccessStatusCode) return false;
                if (Parse(await response.Content.ReadAsStringAsync(), Convert.ToBase64String(secret), mine) is not { } identity || !Enabled) return false;   // در این فاصله خاموش شد: نه ذخیره، نه تست
                await File.WriteAllTextAsync(KeyPath, JsonSerializer.Serialize(identity));
                lock (s_lock) (s_identity, s_read) = (identity, true);
                return true;
            }
            catch { return false; }
            finally { s_registering.Release(); }
        }

        internal static Identity? Parse(string json, string secret, string mine)
        {
            try
            {
                var root = JsonNode.Parse(json)!;
                var config = (root["result"] ?? root)["config"]!;
                string v4 = (string)config["interface"]!["addresses"]!["v4"]!, server = (string)config["peers"]![0]!["public_key"]!;
                return IPAddress.TryParse(v4, out _) && Convert.FromBase64String(server).Length == 32 ? new Identity(secret, mine, server, v4) : null;
            }
            catch { return null; }
        }
    }
}
