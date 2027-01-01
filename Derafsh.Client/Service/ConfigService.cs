using Derafsh.Client.Models;
using System.Text.RegularExpressions;
using System.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System;
using System.Linq;

namespace Derafsh.Client.Services
{
    public class ConfigService
    {
        // --- متد پارس کردن فایل (عمومی) ---
        public List<Server> ParseFile(string path, bool isUser)
        {
            var list = new List<Server>();
            if (!File.Exists(path)) return list;
            try
            {
                var text = File.ReadAllText(path);
                var matches = LinkText.Links.Matches(text);

                foreach (Match match in matches)
                {
                    string link = LinkText.Trim(match.Value);
                    var s = CreateServerObj(link, isUser);
                    if (s != null) list.Add(s);
                }
            }
            catch { }
            return list;
        }

        // --- متد ساخت آبجکت سرور (عمومی) ---
        public Server? CreateServerObj(string link, bool isUser)
        {
            try
            {
                string name = "Server", address = "";
                try
                {
                    if (!link.StartsWith("vmess"))
                    {
                        var uri = new Uri(link);
                        name = HttpUtility.UrlDecode(uri.Fragment.TrimStart('#'));
                        // ss قدیمی کل «روش:رمز@آدرس:پورت» رو base64 می‌کنه؛ اونجا Host آدرس واقعی نیست
                        if (!link.StartsWith("ss://") || link.Split('#')[0].Contains('@')) address = uri.Host;
                        // اسم خالی یا فقط کاراکترهای نامرئی (مثلاً لینکی که با # تموم شده) → host:port
                        if (!HasVisibleText(name)) name = $"{uri.Host}:{uri.Port}";
                    }
                    else
                    {
                        // اسم vmess داخل خود لینک (فیلد ps) هست
                        var v = DecodeVmess(link);
                        name = HasVisibleText(v.ps) ? v.ps! : $"{v.add}:{ToInt(v.port, 443)}";
                        address = v.add ?? "";
                    }
                }
                catch { }

                // استخراج پرچم
                string flag = ExtractFlag(name) ?? "🏳️";
#if WINDOWS
                // ویندوز پرچم ایموجی رو نشون نمی‌ده (دو حرف توی مربع)؛ کد دوحرفی جاش: «🇩🇪 Berlin» → «DE Berlin»
                name = Regex.Replace(name, @"\uD83C[\uDDE6-\uDDFF]\uD83C[\uDDE6-\uDDFF]",
                                     m => new string(new[] { (char)('A' + m.Value[1] - 0xDDE6), (char)('A' + m.Value[3] - 0xDDE6) }));
#endif

                return new Server { Config = link, City = name, Country = flag, Address = address.Trim('[', ']'), IsRemovable = isUser };
            }
            catch { return null; }
        }

        private static bool HasVisibleText(string? s) =>
            s != null && s.Any(c => !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format);

        private string? ExtractFlag(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var match = Regex.Match(text, @"[\uD83C][\uDDE6-\uDDFF][\uD83C][\uDDE6-\uDDFF]");
            return match.Success ? match.Value : null;
        }

        // --- متد تولید کانفیگ Xray (عمومی - حیاتی!) ---
        // کانفیگ با JsonNode ساخته می‌شه، نه با چسباندن رشته: هیچ مقداری از لینک (مسیر، رمز، ...)
        // نمی‌تونه ساختار کانفیگ رو عوض کنه (مثلاً یه inbound اضافه باز کنه)
        // IPهای ایران (از geoip.dat خود xray، فقط IPv4؛ Resources/Raw/iran_ip.txt). صفحه‌ی اصلی یه بار پرش می‌کنه.
        public static IReadOnlyList<string> IranIpRanges { get; set; } = Array.Empty<string>();

        // ---------- آی‌پی تمیز کلودفلر ----------
        // کانفیگ‌هایی که از کلودفلر رد می‌شن (ws، httpupgrade، xhttp، grpc؛ نه Reality) و ورودی‌شون کلودفلره، به‌جای آدرس خودشون
        // به این IP وصل می‌شن. اسم سایت (SNI و Host) همون می‌مونه و کلودفلر از روی همون به سرور اصلی می‌رسونه؛ پس IP خروجی
        // (اونی که سایت‌ها می‌بینن) عوض نمی‌شه، فقط راه رسیدن به کلودفلر. گزارش‌های ۱.۱۲ (۲۹ نوامبر تا ۳ دسامبر ۲۰۲۶):
        // کانفیگ‌های پشت کلودفلر روی ایرانسل ۵٫۵٪ جواب دادن در برابر ۱۲٪ بقیه، احتمالاً چون IPهای معمول کلودفلر بسته‌ان؛ با IPی
        // که کاربر می‌دونه روی اینترنتش بازه (پیشنهاد یه کاربر شاتل، ۲ دسامبر) دوباره کار می‌کنن. SessionConfig تنظیمش می‌کنه.
        public static string? CleanIp { get; set; }
        // دامنه‌هایی که جمع‌آوری (روی گیت‌هاب، با DNS درست) دیده پشت کلودفلرن؛ derafsh_networks.json، کلید «cdn»
        public static IReadOnlySet<string> CdnDomains { get; set; } = new HashSet<string>();

        // https://www.cloudflare.com/ips/
        private static readonly string[] CloudflareRanges =
        {
            "173.245.48.0/20", "103.21.244.0/22", "103.22.200.0/22", "103.31.4.0/22", "141.101.64.0/18", "108.162.192.0/18",
            "190.93.240.0/20", "188.114.96.0/20", "197.234.240.0/22", "198.41.128.0/17", "162.158.0.0/15", "104.16.0.0/13",
            "104.24.0.0/14", "172.64.0.0/13", "131.0.72.0/22",
            "2400:cb00::/32", "2606:4700::/32", "2803:f800::/32", "2405:b500::/32", "2405:8100::/32", "2a06:98c0::/29", "2c0f:f248::/32",
        };

        public static bool IsCloudflareIp(System.Net.IPAddress ip) => CloudflareRanges.Any(r => InRange(ip, r));

        private static bool InRange(System.Net.IPAddress ip, string cidr)
        {
            var parts = cidr.Split('/');
            var net = System.Net.IPAddress.Parse(parts[0]);
            if (net.AddressFamily != ip.AddressFamily) return false;
            byte[] a = ip.GetAddressBytes(), b = net.GetAddressBytes();
            int bits = int.Parse(parts[1]);
            for (int i = 0; i < a.Length && bits > 0; i++, bits -= 8)
            {
                int mask = bits >= 8 ? 0xFF : (0xFF << (8 - bits)) & 0xFF;
                if ((a[i] & mask) != (b[i] & mask)) return false;
            }
            return true;
        }

        // کانفیگی که از کلودفلر رد می‌شه (آی‌پی تمیز روش اعمال می‌شه)
        public static bool GoesThroughCloudflare(string link)
        {
            try { return CloudflareTarget(Outbound(link.Split('#')[0].Trim())) != null; }
            catch { return false; }
        }

        // اسم سرور کانفیگ پشت کلودفلر (مثلاً سرور شخصی، workers.dev)، اگر آدرسش اسم است نه IP؛ وگرنه null
        public static string? CloudflareName(string link)
        {
            try
            {
                string? address = (string?)CloudflareTarget(Outbound(link.Split('#')[0].Trim()))?["address"];
                return address == null || System.Net.IPAddress.TryParse(address.Trim('[', ']'), out _) ? null : address;
            }
            catch { return null; }
        }

        // سرور مقصد (خود settings، که address داره) اگه این کانفیگ از کلودفلر رد می‌شه؛ وگرنه null
        private static JsonObject? CloudflareTarget(JsonObject outbound)
        {
            var stream = outbound["streamSettings"] as JsonObject;
            if ((string?)stream?["network"] is not ("ws" or "httpupgrade" or "xhttp" or "grpc") || (string?)stream?["security"] == "reality")
                return null;
            var target = outbound["settings"] as JsonObject;   // شکل تخت: address خود settings
            string address = ((string?)target?["address"] ?? "").Trim('[', ']').ToLowerInvariant();
            if (address.Length == 0) return null;
            bool cloudflare = System.Net.IPAddress.TryParse(address, out var ip) ? IsCloudflareIp(ip) : CdnDomains.Contains(address);
            // ورکر و پیجز همیشه روی کلودفلرن، حتی وقتی آدرس لینک IP یه واسطه‌ست (پنل زئوس چندتا از این‌ها می‌ده)
            cloudflare |= IsWorker(address) || IsWorker((string?)stream?["tlsSettings"]?["serverName"]);
            return cloudflare ? target : null;
        }

        private static bool IsWorker(string? host) =>
            host != null && (host.EndsWith(".workers.dev", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".pages.dev", StringComparison.OrdinalIgnoreCase));

        // خروجی WARP (WarpRoute) که کلید و پورت مبدلش بیرون از لینک است؛ SessionConfig.BuildAsync تنظیمش می‌کند
        [ThreadStatic] public static Func<JsonObject>? Warp;

        private static JsonObject Outbound(string link)
        {
            string protocol = link.Contains("://") ? link[..link.IndexOf("://")] : "";
            return protocol switch
            {
                "vless" => Vless(link),
                "vmess" => Vmess(link),
                "ss" => Shadowsocks(link),
                "trojan" => Trojan(link),
                "hysteria2" => Hysteria2(link),
                "warp" when Warp != null => Warp(),
                _ => throw new FormatException($"Unsupported protocol: {protocol}"),
            };
        }
        private static readonly string[] PrivateRanges = { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "127.0.0.0/8", "169.254.0.0/16", "fc00::/7", "fe80::/10" };

        // iranDirect: سایت‌های ایرانی (دامنه‌ی .ir و IPهای ایران) بدون VPN، با اینترنت خود دستگاه. بانک‌ها و درگاه پرداخت
        // (شاپرک) فقط IP ایران رو قبول می‌کنن و این سایت‌ها فیلتر هم نیستن. شبکه‌ی محلی (مودم، چاپگر) همیشه مستقیمه.
        // fragment: تکه‌تکه کردن TLS تا سرور (FragmentOutbound پایین)
        // cleanIp: برای همین یه کانفیگ به‌جای CleanIp؛ "" یعنی بدون آی‌پی تمیز (اسکنر آی‌پی تمیز، که با هر IP جدا تست می‌کنه)
        // sites: لیست سایت‌های خود کاربر (تنظیمات، SiteRouting)؛ فقط اتصال اصلی، نه تست‌ها
        // openIp و decoy: راه باز کلودفلر روی همراه اول (OpenRoute)؛ آی‌پی تمیز خود کاربر جلوتر از openIp است
        // nameIp: IP واقعی سروری که اسمش پشت کلودفلر است (OpenRoute.NameIpAsync)
        public string GenerateXrayConfig(string link, int localPort = 10809, bool iranDirect = false, bool fragment = false, string? cleanIp = null,
                                         SiteRules? sites = null, string? openIp = null, string? decoy = null, string? nameIp = null)
        {
            if (string.IsNullOrEmpty(link)) throw new FormatException("Link empty");
            link = link.Trim();
            if (link.Contains('#')) link = link[..link.IndexOf('#')];
            JsonObject outbound = Outbound(link);
            string? clean = cleanIp ?? CleanIp;
            var behindCloudflare = CloudflareTarget(outbound);
            if (!string.IsNullOrEmpty(clean) && behindCloudflare != null) behindCloudflare["address"] = clean;
            else if (!string.IsNullOrEmpty(nameIp) && behindCloudflare != null) behindCloudflare["address"] = nameIp;
            if (!fragment) DropLinkFragment(outbound);
            // راه باز همراه اول (decoy پایین) جلوتر است: تکه‌تکه کردن آنجا اصلاً وصل نمی‌شد (تست روی گوشی، ۱ ژانویه ۲۰۲۷: ۰ از ۴)
            bool useFragment = fragment && FragmentFits(outbound) && (decoy == null || behindCloudflare == null);
            if (useFragment)
            {
                // اتصال تا سرور از راه خروجی «fragment» زده می‌شه؛ keep-alive هم همون‌جا (سوکت مال اونه)
                var stream = outbound["streamSettings"]!.AsObject();
                var sockopt = stream["sockopt"] as JsonObject ?? new JsonObject();
                sockopt.Remove("tcpKeepAliveIdle");
                sockopt.Remove("tcpKeepAliveInterval");
                sockopt["dialerProxy"] = "fragment";
                stream["sockopt"] = sockopt;
            }
            // راه باز کلودفلر (OpenRoute): IP باز و دست‌دادن طعمه، فقط TLS روی TCP. با تکه‌تکه کردن جمع نمی‌شه
            else if (decoy != null && behindCloudflare != null && FragmentFits(outbound) && outbound["streamSettings"]?["sockopt"] is JsonObject dial)
            {
                if (string.IsNullOrEmpty(clean) && !string.IsNullOrEmpty(openIp)) behindCloudflare["address"] = openIp;
                dial["dialMode"] = "Decoy222.auto." + decoy;
            }

#if ANDROID
            const bool routeEngineDns = true;
#else
            bool routeEngineDns = (string?)outbound["protocol"] == "wireguard";
#endif
            var config = new JsonObject
            {
                ["log"] = new JsonObject { ["loglevel"] = "warning" },
                ["inbounds"] = new JsonArray(new JsonObject
                {
                    ["port"] = localPort,
                    ["listen"] = "127.0.0.1",
                    ["protocol"] = "socks",
                    ["settings"] = new JsonObject { ["auth"] = "noauth", ["udp"] = true },
                    ["sniffing"] = Sniffing(),
                }),
                ["dns"] = Dns(routeEngineDns),
                ["outbounds"] = new JsonArray(outbound,
                    DirectOutbound(),
                    new JsonObject { ["protocol"] = "blackhole", ["tag"] = "block" },
                    new JsonObject { ["protocol"] = "dns", ["tag"] = "dns-out" }),
                // روتینگ آزاد (RoutingStrategy پایین)، با یه استثنا: QUIC (UDP پورت 443) بسته می‌شه.
                // اینستاگرام و یوتیوب اول QUIC امتحان می‌کنن؛ خیلی از کانفیگ‌های رایگان UDP رو بد رد می‌کنن و ویدیو وسطش
                // می‌ایسته تا برنامه دیر به TCP برگرده. با بستنش، برنامه‌ها همون اول از TCP می‌رن (کاری که v2rayNG هم می‌کنه).
                ["routing"] = new JsonObject
                {
                    ["domainStrategy"] = RoutingStrategy,
                    ["rules"] = Rules(iranDirect, sites),
                },
            };
            // Route the engine's own DNS before intercepting application UDP/53.
            if (routeEngineDns)
                config["routing"]!["rules"]!.AsArray().Insert(0, new JsonObject { ["type"] = "field", ["inboundTag"] = Strings(new[] { EngineDnsTag }), ["outboundTag"] = "proxy" });
            if (useFragment) config["outbounds"]!.AsArray().Add(FragmentOutbound());
            if (OwnDnsServers is { Length: > 0 } own)
            {
                // حالت تونل ویندوز: اسم سرور و سایت‌های مستقیم با DNS خود xray (مستقیم، نه از VPN) پیدا می‌شن
                // WireGuard اسم سایت‌ها را خودش با همین DNS پیدا می‌کند؛ DNS اپراتور جواب فیلتر می‌دهد، پس از داخل اتصال می‌ماند
                if ((string?)outbound["protocol"] != "wireguard")
                {
                    config["dns"] = new JsonObject { ["tag"] = "dns-own", ["servers"] = Strings(own), ["queryStrategy"] = "UseIPv4" };
                    config["routing"]!["rules"]!.AsArray().Insert(0, new JsonObject { ["type"] = "field", ["inboundTag"] = Strings(new[] { "dns-own" }), ["outboundTag"] = "direct" });
                }
                foreach (var o in config["outbounds"]!.AsArray().OfType<JsonObject>())
                {
                    string protocol = (string?)o["protocol"] ?? "";
                    if (protocol == "freedom")
                    {
                        var settings = o["settings"] as JsonObject ?? new JsonObject();
                        settings["domainStrategy"] = "UseIPv4";
                        o["settings"] = settings;
                    }
                    else if (protocol is not ("blackhole" or "dns" or "wireguard"))
                    {
                        var stream = o["streamSettings"] as JsonObject ?? new JsonObject();
                        var sockopt = stream["sockopt"] as JsonObject ?? new JsonObject();
                        sockopt["domainStrategy"] = "UseIPv4";
                        stream["sockopt"] = sockopt;
                        o["streamSettings"] = stream;
                    }
                }
            }
            if (sites is { Sites.Count: > 0 })
            {
                config["inbounds"]!.AsArray().Add(new JsonObject
                {
                    ["tag"] = "app",
                    ["port"] = AppPort,
                    ["listen"] = "127.0.0.1",
                    ["protocol"] = "socks",
                    ["settings"] = new JsonObject { ["auth"] = "noauth", ["udp"] = false },
                });
                config["routing"]!["rules"]!.AsArray().Insert(0, new JsonObject { ["type"] = "field", ["inboundTag"] = Strings(new[] { "app" }), ["outboundTag"] = "proxy" });
            }
            return config.ToJsonString();
        }

        // تکه‌تکه کردن TLS (مثل MEH و MahsaNG): اولین بسته‌ی دست‌دادن TLS تا سرور (ClientHello، که اسم سایت توشه) به تیکه‌های
        // ۱۴ تا ۳۲ بایتی با ۲ تا ۵ میلی‌ثانیه فاصله فرستاده می‌شه. فیلتر اسم سایت رو نمی‌خونه، اتصال رو تشخیص نمی‌ده و کند یا قطع
        // نمی‌کنه؛ برای هر اتصال تازه حدود ۵۰ میلی‌ثانیه بیشتر. سرور تیکه‌ها رو مثل همیشه سر هم می‌کنه.
        public static string FragmentPackets = "tlshello", FragmentLength = "14-32", FragmentInterval = "2-5";
        public static JsonObject FragmentOutbound() => new()
        {
            ["tag"] = "fragment",
            ["protocol"] = "freedom",
            ["settings"] = new JsonObject { ["fragment"] = new JsonObject { ["packets"] = FragmentPackets, ["length"] = FragmentLength, ["interval"] = FragmentInterval } },
            ["streamSettings"] = new JsonObject { ["sockopt"] = new JsonObject { ["tcpNoDelay"] = true, ["tcpKeepAliveIdle"] = 15, ["tcpKeepAliveInterval"] = 5 } },
        };

        // تکه‌تکه کردنی که خود لینک خواسته (fm) روی TLS هم تابع همون تنظیم «تکه‌تکه کردن TLS» کاربره. همراه اول 4G
        // (۲۴ دسامبر ۲۰۲۶، کانفیگ‌های زئوس روی کلادفلر): با اون ۰ از ۲۴ وصل شد، بدونش ۲۴ از ۲۴؛ مرحله‌ی «1-1» به تنهایی هم
        // ۰ از ۱۸ (روی 3G کار می‌کرد). بدون TLS دست نمی‌خوره: همون سرورها روی پورت ۸۰ با fm وصل شدن و بدونش هیچ‌کدوم
        private static void DropLinkFragment(JsonObject outbound)
        {
            if (outbound["streamSettings"] is not JsonObject stream || (string?)stream["security"] is not ("tls" or "reality")) return;
            if (stream["finalmask"] is not JsonObject mask || mask["tcp"] is not JsonArray list) return;
            foreach (var item in list.Where(m => (string?)m?["type"] == "fragment").ToList())
                list.Remove(item);
            if (list.Count == 0) mask.Remove("tcp");
            if (mask.Count == 0) stream.Remove("finalmask");
        }

        // فقط وقتی TLS یا Reality روی TCP هست (نه hysteria2 و نه h3 که UDP‌ان، نه کانفیگ بدون TLS که ClientHello نداره)
        private static bool FragmentFits(JsonObject outbound)
        {
            if (outbound["streamSettings"] is not JsonObject stream) return false;
            if (stream["finalmask"]?["tcp"] != null) return false;   // لینک تنظیم خودش رو داره (fm)؛ دو بار تکه‌تکه نشه
            string security = (string?)stream["security"] ?? "", network = (string?)stream["network"] ?? "tcp";
            if (security is not ("tls" or "reality") || network is "hysteria" or "kcp" or "quic") return false;
            return stream["tlsSettings"]?["alpn"] is not JsonArray alpn || alpn.All(a => (string?)a != "h3");
        }

        // سایت‌های ایرانی پرکاربرد که دامنه‌شون .ir نیست (ویندوز اسم سایت رو می‌ده نه IP، پس قانون IP بهشون نمی‌رسه)
        private static readonly string[] IranDomains = { "domain:ir", "domain:digikala.com", "domain:aparat.com", "domain:torob.com", "domain:filimo.com",
                                                         "domain:basalam.com", "domain:sheypoor.com", "domain:digistyle.com", "domain:snapp.taxi" };

        // اسم سایت (از TLS یا HTTP) جای IP مقصد می‌شینه و خود سرور اسم رو پیدا می‌کنه.
        // اندروید تا ۱.۱۶ فقط برای انتخاب مسیر می‌خوندش (routeOnly) و به همون IPای وصل می‌شد که برنامه گرفته بود. گزارش کاربرها
        // (همراه اول، ۱۹ دسامبر ۲۰۲۶): «زود وصل می‌شه ولی اینستا و یوتیوب با هیچ سروری باز نمی‌شن». DNS همراه اول برای این دو
        // 10.10.34.36 (صفحه‌ی فیلتر) می‌ده. برنامه‌ای که قبل از اتصال این جواب رو گرفته و نگه داشته (یا DNS خصوصی ایرانی داره)،
        // با VPN هم سراغ همون IP می‌رفت: شبکه‌ی داخلی حساب می‌شد و مستقیم می‌رفت. تست روی گوشی با DNS همراه اول، با همون Xray:
        // قبلاً اینستا، یوتیوب و googlevideo هر سه ✗؛ حالا هر سه ✓، و دیجی‌کالا و دیوار مثل قبل مستقیم.
        private static JsonObject Sniffing() => new() { ["enabled"] = true, ["destOverride"] = new JsonArray("http", "tls") };

#if ANDROID
        // اندروید: مقصد حالا اسم سایته، پس برای قانون IPهای ایران و شبکه‌ی داخلی همون‌جا به IP تبدیل می‌شه، با DNS خود xray
        // (همونی که برنامه‌ها هم ازش می‌پرسن، پس معمولاً از حافظه‌ش). سایت مستقیم هم با همون DNS پیدا می‌شه: xray نسخه‌ی
        // لینوکسی روی گوشی‌های ۳۲ بیتی DNS خود گوشی رو پیدا نمی‌کنه.
        private const string RoutingStrategy = "IPOnDemand";
        private static JsonObject DirectOutbound() => new()
        {
            ["protocol"] = "freedom", ["tag"] = "direct", ["settings"] = new JsonObject { ["domainStrategy"] = "UseIPv4" },
        };
#else
        // ویندوز: برنامه‌ها از پروکسی اسم سایت رو می‌دن؛ قانون IP فقط به مقصدهای IP می‌رسه (برای همین IranDomains هست)
        private const string RoutingStrategy = "AsIs";
        private static JsonObject DirectOutbound() => new() { ["protocol"] = "freedom", ["tag"] = "direct" };
#endif

        // DNS گوشی (اندروید): هر درخواست DNS که از تونل می‌اومد، یه اتصال تازه به سرور باز می‌کرد (TCP + TLS + ...)، یعنی
        // برای هر اسم سایت تازه نیم تا چند ثانیه معطلی، و روی سرورهایی که UDP رو رد نمی‌کنن اصلاً جواب نمی‌اومد.
        // حالا xray خودش جواب می‌ده، از داخل سرور، با حافظه؛ فقط IPv4 چون تونل IPv4 است.
        // تا ۱.۱۷ با DoH بود: اتصال ثابتش بعد از حدود ۳۵ ثانیه می‌مرد، xray نمی‌فهمید و هر سایت تازه ۴ تا ۸ ثانیه منتظر همون اتصال مرده
        // می‌موند (تست روی گوشی، همراه اول، ۲۲ دسامبر ۲۰۲۶، روی همه‌ی سرورها؛ xray 26.12.8 هم همین‌طور). حالا هر پرسش اتصال خودش
        // رو داره و UDP و TCP با هم می‌رن، هرکدوم زودتر رسید: سرورهایی که UDP رو رد نمی‌کنن هم معطل نمی‌شن.
        private const string EngineDnsTag = "engine-dns";
        private static JsonObject Dns(bool routeEngineDns)
        {
            if (!routeEngineDns) return new JsonObject { ["servers"] = new JsonArray("8.8.8.8", "1.1.1.1") };
            return new JsonObject
            {
                ["tag"] = EngineDnsTag, ["servers"] = new JsonArray("1.1.1.1", "tcp://8.8.8.8"),
                ["queryStrategy"] = "UseIPv4", ["enableParallelQuery"] = true,
            };
        }

        // سایت‌های خود کاربر: OnlyListed = «فقط این‌ها با VPN، بقیه مستقیم»؛ وگرنه «همه با VPN جز این‌ها». هر سایت اسم دامنه
        // (زیردامنه‌هاش هم حساب می‌شن) یا IP / رنج IP است. اسم سایت از خود اتصال خونده می‌شه (sniffing)، پس IP پیدا کردن لازم نیست.
        public sealed record SiteRules(bool OnlyListed, IReadOnlyList<string> Sites);

        // با لیست سایت: درخواست‌های خود برنامه (نگهبان اتصال و …) از این پورت، همیشه از VPN (XrayProc.OwnPort)
        public const int AppPort = 10819;

        // حالت تونل ویندوز (WinUI.Tunnel): DNS اینترنت خود دستگاه. وقتی تونل روشنه، DNS ویندوز توی تونل می‌ره؛ xray‌ها
        // (اتصال اصلی و تست‌ها) اگه اسم سرور رو از ویندوز می‌پرسیدن، جواب باید از داخل همون اتصالی می‌اومد که هنوز وصل نشده.
        // null: مثل همیشه، DNS ویندوز
        public static string[]? OwnDnsServers;

        public static bool IsIpOrRange(string site)
        {
            int slash = site.IndexOf('/');
            return System.Net.IPAddress.TryParse(slash < 0 ? site : site[..slash], out _);
        }

        private static JsonArray Strings(IEnumerable<string> items) => new(items.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());

        private static JsonArray Rules(bool iranDirect, SiteRules? sites = null)
        {
            var rules = new JsonArray();
            rules.Add(new JsonObject { ["type"] = "field", ["network"] = "udp", ["port"] = "53", ["outboundTag"] = "dns-out" });
            bool only = sites is { OnlyListed: true, Sites.Count: > 0 };
            if (sites is { Sites.Count: > 0 })
            {
                string tag = sites.OnlyListed ? "proxy" : "direct";
                var domains = sites.Sites.Where(s => !IsIpOrRange(s)).Select(s => "domain:" + s).ToList();
                var ips = sites.Sites.Where(IsIpOrRange).ToList();
                if (domains.Count > 0) rules.Add(new JsonObject { ["type"] = "field", ["domain"] = Strings(domains), ["outboundTag"] = tag });
                if (ips.Count > 0) rules.Add(new JsonObject { ["type"] = "field", ["ip"] = Strings(ips), ["outboundTag"] = tag });
                // «فقط این‌ها»: DNS خود xray (DoH روی ۱.۱.۱.۱ و ۸.۸.۸.۸) از داخل اتصال بمونه؛ مستقیم از ایران معمولاً بسته‌ست
                if (only) rules.Add(new JsonObject { ["type"] = "field", ["ip"] = Strings(new[] { "1.1.1.1", "8.8.8.8" }), ["outboundTag"] = "proxy" });
            }
            // «فقط این‌ها»: بقیه همه مستقیم‌ان، قانون ایرانی‌ها لازم نیست
            if (iranDirect && !only)
                rules.Add(new JsonObject { ["type"] = "field", ["domain"] = Strings(IranDomains), ["outboundTag"] = "direct" });
            var directIps = iranDirect && !only ? PrivateRanges.Concat(IranIpRanges) : PrivateRanges;
            rules.Add(new JsonObject { ["type"] = "field", ["ip"] = Strings(directIps), ["outboundTag"] = "direct" });
            rules.Add(new JsonObject { ["type"] = "field", ["network"] = "udp", ["port"] = "443", ["outboundTag"] = "block" });
            rules.Add(new JsonObject { ["type"] = "field", ["outboundTag"] = only ? "direct" : "proxy", ["port"] = "0-65535" });
            return rules;
        }

        // اندروید: روی گوشی‌های ۳۲ بیتی xray نسخه‌ی لینوکسیه و DNS گوشی رو پیدا نمی‌کنه، پس آدرس سرور اینجا با DNS
        // خود اندروید به IP تبدیل می‌شه (روی همه‌ی گوشی‌ها، تا رفتار یکی باشه). اسم TLS (serverName) و Host موقع
        // ساختن کانفیگ از روی دامنه پر شدن و عوض نمی‌شن. همه‌ی outboundها (از جمله خروجِ زنجیره‌ی ایتر) حل می‌شن.
        public static async Task<string> ResolveServerAddressAsync(string configJson)
        {
            var root = JsonNode.Parse(configJson)!;
            foreach (var outboundNode in root["outbounds"]!.AsArray())
            {
                var outbound = outboundNode!.AsObject();
                if ((string?)outbound["protocol"] is "freedom" or "wireguard") continue;   // wireguard: مبدل روی خود گوشی
                var settings = outbound["settings"]?.AsObject();
                if (settings == null) continue;
                // شکل تخت (همه‌ی پروتکل‌ها): address خود settings
                JsonNode? target = settings.ContainsKey("address") ? settings : null;
                string? address = (string?)target?["address"];
                if (string.IsNullOrEmpty(address) || System.Net.IPAddress.TryParse(address, out _)) continue;

                var ips = await System.Net.Dns.GetHostAddressesAsync(address);
                var ip = ips.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ?? ips.FirstOrDefault()
                         ?? throw new Exception($"Couldn't find the address of {address}.");
                target!["address"] = ip.ToString();
            }
            return root.ToJsonString();
        }

        private static JsonObject Vless(string link)
        {
            var uri = new Uri(link);
            var q = HttpUtility.ParseQueryString(uri.Query);
            // شکل تخت تنظیمات (address، port و کاربر مستقیم توی settings): Xray از ۲۶٫۱۱ به بعد شکل تودرتوی قدیمی
            // (vnext/servers) رو اصلاً نمی‌خونه (XTLS/Xray-core#7505)؛ نسخه‌های قبلی هم این شکل رو می‌فهمن
            var settings = new JsonObject
            {
                ["address"] = uri.Host, ["port"] = PortOf(uri), ["id"] = Uri.UnescapeDataString(uri.UserInfo),
                ["encryption"] = q["encryption"] ?? "none", ["level"] = 0,
            };
            if (!string.IsNullOrEmpty(q["flow"])) settings["flow"] = q["flow"];
            return new JsonObject
            {
                ["tag"] = "proxy",
                ["protocol"] = "vless",
                ["settings"] = settings,
                ["streamSettings"] = Stream(q, uri.Host, defaultSecurity: "none", network: q["type"]),
            };
        }

        private static JsonObject Vmess(string link)
        {
            var v = DecodeVmess(link);
            string address = v.add ?? throw new FormatException("vmess link without address");
            string host = string.IsNullOrEmpty(v.host) ? address : v.host;
            string net = string.IsNullOrEmpty(v.net) ? "tcp" : v.net;
            string path = string.IsNullOrEmpty(v.path) ? "/" : v.path;

            // در vmess فیلد type همون headerType هست، و برای grpc مسیر = serviceName
            var stream = Transport(net, host, path, v.type, serviceName: v.path, mode: null);
            Secure(stream, v.tls == "tls" ? "tls" : "none", string.IsNullOrEmpty(v.sni) ? host : v.sni, v.fp, null, null, null,
                cs: v.cs, alpn: v.alpn, network: net);
            return new JsonObject
            {
                ["tag"] = "proxy",
                ["protocol"] = "vmess",
                ["settings"] = new JsonObject
                {
                    ["address"] = address,
                    ["port"] = ToInt(v.port, 443),
                    ["id"] = v.id ?? "",
                    ["security"] = string.IsNullOrEmpty(v.scy) ? "auto" : v.scy,
                },
                ["streamSettings"] = stream,
            };
        }

        private static JsonObject Shadowsocks(string link)
        {
            var uri = new Uri(link);
            string userInfo = Uri.UnescapeDataString(uri.UserInfo);
            string method, password;
            // SIP002: base64(method:password)؛ بعضی لینک‌ها method:password رو بدون base64 دارن
            try { (method, password) = SplitOnce(System.Text.Encoding.UTF8.GetString(FromBase64Loose(userInfo))); }
            catch (FormatException) { (method, password) = SplitOnce(userInfo); }
            return new JsonObject
            {
                ["tag"] = "proxy",
                ["protocol"] = "shadowsocks",
                ["settings"] = new JsonObject { ["address"] = uri.Host, ["port"] = PortOf(uri), ["method"] = method, ["password"] = password },
            };
        }

        private static JsonObject Trojan(string link)
        {
            var uri = new Uri(link);
            var q = HttpUtility.ParseQueryString(uri.Query);
            return new JsonObject
            {
                ["tag"] = "proxy",
                ["protocol"] = "trojan",
                ["settings"] = new JsonObject { ["address"] = uri.Host, ["port"] = PortOf(uri), ["password"] = Uri.UnescapeDataString(uri.UserInfo) },
                ["streamSettings"] = Stream(q, uri.Host, defaultSecurity: "tls", network: q["type"]),
            };
        }

        // Hysteria2 از Xray 26 به بعد: پروتکل و انتقال "hysteria" با version 2؛ obfs (salamander) در finalmask
        private static JsonObject Hysteria2(string link)
        {
            var uri = new Uri(link);
            var q = HttpUtility.ParseQueryString(uri.Query);
            var tls = new JsonObject { ["serverName"] = q["sni"] ?? uri.Host, ["alpn"] = new JsonArray("h3") };
            string? pin = q["pcs"] ?? q["pinSHA256"];
            if (!string.IsNullOrEmpty(pin)) tls["pinnedPeerCertSha256"] = pin;
            var stream = new JsonObject
            {
                ["network"] = "hysteria",
                ["hysteriaSettings"] = new JsonObject { ["version"] = 2, ["auth"] = Uri.UnescapeDataString(uri.UserInfo) },
                ["security"] = "tls",
                ["tlsSettings"] = tls,
            };
            if (q["obfs"] == "salamander")
                stream["finalmask"] = new JsonObject
                {
                    ["udp"] = new JsonArray(new JsonObject { ["type"] = "salamander", ["settings"] = new JsonObject { ["password"] = q["obfs-password"] ?? "" } }),
                };
            return new JsonObject
            {
                ["tag"] = "proxy",
                ["protocol"] = "hysteria",
                ["settings"] = new JsonObject { ["version"] = 2, ["address"] = uri.Host, ["port"] = PortOf(uri) },
                ["streamSettings"] = stream,
            };
        }

        // انتقال (tcp, ws, grpc, xhttp, ...) و امنیت (tls / reality) از پارامترهای لینک
        // مثل پترن: cs (cipherSuites) و alpn هم خونده می‌شن — بدون اون‌ها DPI ایران ClientHello رو می‌بنده
        // و کانفیگ سالم «مرده» نشون داده می‌شه.
        private static JsonObject Stream(NameValueCollection q, string address, string defaultSecurity, string? network = null)
        {
            string host = q["host"] ?? q["sni"] ?? address;
            var stream = Transport(q["type"] ?? "tcp", host, q["path"] ?? "/", q["headerType"], q["serviceName"], q["mode"]);
            Secure(stream, q["security"] ?? defaultSecurity, q["sni"] ?? host, q["fp"], q["pbk"], q["sid"], q["spx"], q["pcs"], q["vcn"],
                cs: q["cs"], alpn: q["alpn"], network: network);
            // extra: تنظیمات اضافه‌ی xhttp (padding، xmux، …)
            if (stream["xhttpSettings"] is JsonObject xhttp && JsonOption(q["extra"]) is { } extra) xhttp["extra"] = extra;
            // fm: تکه‌تکه کردن و نقاب‌های خود لینک (finalmask). پنل زئوس (۲۴ دسامبر ۲۰۲۶) تنظیم ضدفیلترش رو همین‌طور می‌ده و
            // پترن می‌خونه؛ درفش نمی‌خوند و کانفیگ بدون اون روی همراه اول امتحان می‌شد
            if (JsonOption(q["fm"]) is { } fm)
            {
                var mask = new JsonObject();
                foreach (string kind in new[] { "tcp", "udp" })
                    if (fm[kind] is JsonArray { Count: > 0 } list) mask[kind] = list.DeepClone();
                if (mask.Count > 0) stream["finalmask"] = mask;
            }
            return stream;
        }

        // مقدار JSON یک پارامتر لینک؛ خراب یا شکل دیگه (مثلاً «tlshello-0-len») یعنی انگار نبوده
        private static JsonObject? JsonOption(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !value.TrimStart().StartsWith('{')) return null;
            try { return JsonNode.Parse(value) as JsonObject; } catch (JsonException) { return null; }
        }

        private static JsonObject Transport(string network, string host, string path, string? headerType, string? serviceName, string? mode)
        {
            if (network == "splithttp") network = "xhttp";   // اسم قدیمی xhttp
            var s = new JsonObject { ["network"] = network };
            switch (network)
            {
                case "ws":
                    s["wsSettings"] = new JsonObject { ["path"] = path, ["host"] = host };
                    break;
                case "grpc":
                    s["grpcSettings"] = new JsonObject { ["serviceName"] = serviceName ?? "", ["multiMode"] = mode == "multi" };
                    break;
                case "xhttp":
                    s["xhttpSettings"] = new JsonObject { ["path"] = path, ["host"] = host, ["mode"] = string.IsNullOrEmpty(mode) ? "auto" : mode };
                    break;
                case "httpupgrade":
                    s["httpupgradeSettings"] = new JsonObject { ["path"] = path, ["host"] = host };
                    break;
                case "http":
                case "h2":
                    s["network"] = "http";
                    s["httpSettings"] = new JsonObject { ["path"] = path, ["host"] = new JsonArray(host), ["method"] = "GET" };
                    break;
                case "tcp":
                case "raw":
                    if (headerType == "http")
                    {
                        var request = new JsonObject
                        {
                            ["version"] = "1.1",
                            ["method"] = "GET",
                            ["path"] = new JsonArray(path),
                            ["headers"] = new JsonObject { ["Host"] = new JsonArray(host), ["User-Agent"] = new JsonArray("Mozilla/5.0") },
                        };
                        s["tcpSettings"] = new JsonObject { ["header"] = new JsonObject { ["type"] = "http", ["request"] = request } };
                    }
                    else if (!string.IsNullOrEmpty(headerType) && headerType != "none")
                        s["tcpSettings"] = new JsonObject { ["header"] = new JsonObject { ["type"] = headerType } };
                    break;
            }
            // keep-alive: اتصالی که وسط راه بی‌صدا مرده (مثلاً ویدیو وسط پخش ایستاده) زودتر بسته می‌شه تا برنامه دوباره وصل
            // بشه؛ پیش‌فرض Go تا حدود دو و نیم دقیقه صبر می‌کرد (۱۵ ثانیه + ۹ × ۱۵ ثانیه)
            // TCP Fast Open خاموش (مثل بقیه‌ی برنامه‌ها): سرورهای رایگان پشتیبانی‌اش نمی‌کنن و بسته‌ی SYN با داده رو بعضی
            // فیلترها دور می‌ریزن؛ اون‌وقت هر اتصال تازه یه ثانیه منتظر تکرار SYN می‌مونه
            s["sockopt"] = new JsonObject { ["tcpKeepAliveIdle"] = 15, ["tcpKeepAliveInterval"] = 5 };
            return s;
        }

        // Xray 26 دیگه allowInsecure نداره: گواهی سرور همیشه بررسی می‌شه، مگه اینکه لینک اثرانگشت گواهی (pcs) یا اسم مجاز (vcn) داده باشه
        //
        // cs (cipherSuites) و alpn (مثل پترن):
        //   • cs فقط با fp=unsafe اعمال می‌شه (فورک پترن با ClientHello سازنده‌ی uTLS لیست سیفر رو نمی‌فرسته؛
        //     اونجا cs عملاً بی‌اثره) — ما هر دو مقدار رو عیناً پاس می‌دیم، انتخاب با لینک سازنده‌ست.
        //   • ws/httpupgrade بعد از دست‌دادن فقط HTTP/1.1 حرف می‌زنن؛ اگه لینک alpn دیگه‌ای بده (مثلاً h2,http/1.1)
        //     کلادفلر h2 رو برمی‌داره و اتصال می‌شکنه → مثل FixImportedAlpn پترن، به http/1.1 اصلاح می‌شه.
        private static void Secure(JsonObject s, string security, string serverName, string? fp, string? pbk, string? sid, string? spx, string? pcs = null, string? vcn = null,
            string? cs = null, string? alpn = null, string? network = null)
        {
            s["security"] = security;
            string fingerprint = string.IsNullOrEmpty(fp) ? "chrome" : fp;
            bool isUpgrade = network is "ws" or "httpupgrade";
            if (security == "tls")
            {
                var tls = new JsonObject { ["serverName"] = serverName, ["fingerprint"] = fingerprint };
                if (!string.IsNullOrEmpty(cs)) tls["cipherSuites"] = cs;
                if (FixedAlpn(alpn, isUpgrade) is string a) tls["alpn"] = new JsonArray(a.Split(',').Where(x => x.Length > 0).Select(x => JsonValue.Create(x)!).ToArray());
                if (!string.IsNullOrEmpty(pcs)) tls["pinnedPeerCertSha256"] = pcs;
                if (!string.IsNullOrEmpty(vcn)) tls["verifyPeerCertByName"] = vcn;
                s["tlsSettings"] = tls;
            }
            else if (security == "reality")
                s["realitySettings"] = new JsonObject { ["show"] = false, ["fingerprint"] = fingerprint, ["serverName"] = serverName, ["publicKey"] = pbk ?? "", ["shortId"] = sid ?? "", ["spiderX"] = spx ?? "" };
        }

        // alpn لینک، با اصلاح ws/httpupgrade مثل پترن: هر چیز دیگه‌ای جز http/1.1 → http/1.1
        private static string? FixedAlpn(string? alpn, bool isUpgrade)
        {
            if (string.IsNullOrWhiteSpace(alpn)) return null;
            var names = alpn.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (isUpgrade && (names.Count != 1 || names[0] != "http/1.1")) return "http/1.1";
            return names.Count > 0 ? string.Join(",", names) : null;
        }

        private static ConfigDto DecodeVmess(string link)
        {
            string body = link["vmess://".Length..];
            if (body.Contains('#')) body = body[..body.IndexOf('#')];
            string json = System.Text.Encoding.UTF8.GetString(FromBase64Loose(body)).TrimStart('﻿');
            return JsonSerializer.Deserialize<ConfigDto>(json) ?? throw new FormatException("Invalid vmess link");
        }

        // متن یه لینک اشتراک: یا خود لینک‌ها (هر کدوم یه خط)، یا همون‌ها base64 شده (رایج‌ترین شکل، مثل لیست خود درفش)
        public static string ExpandSubscription(string text)
        {
            if (text.Contains("://")) return text;
            try { return System.Text.Encoding.UTF8.GetString(FromBase64Loose(new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray()))); }
            catch (FormatException) { return text; }
        }

        // base64 معمولی یا URL-safe، با یا بدون = آخرش
        private static byte[] FromBase64Loose(string s)
        {
            s = s.Trim().Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
        }

        private static (string, string) SplitOnce(string s)
        {
            int i = s.IndexOf(':');
            return i < 0 ? (s, "") : (s[..i], s[(i + 1)..]);
        }

        private static int PortOf(Uri uri) => uri.Port == -1 ? 443 : uri.Port;
        private static int ToInt(object? value, int fallback) => int.TryParse(value?.ToString(), out var n) ? n : fallback;
    }
}
