using System.Diagnostics;
using System.Text.Json.Nodes;
using Derafsh.Client.Services;

namespace Derafsh.Client
{
    // کانفیگ xray اتصال اصلی؛ صفحه و سرویس VPN (نگهبان اتصال) هر دو از همین می‌سازن
    public static class SessionConfig
    {
        private static readonly ConfigService s_service = new();

        // تکه‌تکه کردن TLS (تنظیمات). تست‌ها هم با همین، تا نتیجه‌شون همون اتصال واقعی باشه. پیش‌فرض خاموش: روی همراه اول
        // (تست ۱۳ نوامبر ۲۰۲۶ از خود گوشی) با هر تنظیمی کانفیگ‌های TLS و Reality رو خراب می‌کرد (۱۴ سالم بدون، ۶ تا ۱۰ با)
        public static bool FragmentTls
        {
            get => Preferences.Default.Get("tls_fragment", false);
            set => Preferences.Default.Set("tls_fragment", value);
        }

        // آی‌پی تمیز کلودفلر (تنظیمات؛ ConfigService.CleanIp). خالی: هر کانفیگ از آدرس خودش
        public static string CleanIp
        {
            get => Preferences.Default.Get("clean_ip", "");
            set => Preferences.Default.Set("clean_ip", value.Trim());
        }

        // دامنه‌های پشت کلودفلر از derafsh_networks.json (کلید «cdn»)؛ دوباره خونده می‌شه فقط وقتی فایل عوض شده
        private static DateTime s_cdnStamp;
        public static void LoadCdnDomains()
        {
            string path = CommunityReports.HintsPath;
            DateTime stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
            if (stamp == s_cdnStamp) return;
            s_cdnStamp = stamp;
            var set = new HashSet<string>();
            try
            {
                if (stamp != default)
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("cdn", out var cdn)
                        && cdn.ValueKind == System.Text.Json.JsonValueKind.Array)
                        foreach (var d in cdn.EnumerateArray())
                            if (d.GetString() is { Length: > 0 } domain) set.Add(domain.ToLowerInvariant());
                }
            }
            catch { }
            ConfigService.CdnDomains = set;
        }

        // اتصال اصلی (پورت SessionPort) سایت‌های ایرانی رو مستقیم می‌فرسته، اگه گزینه‌اش روشنه؛ تست‌ها نه
        // cleanIp: فقط برای این کانفیگ (اسکنر آی‌پی تمیز)؛ null یعنی تنظیم کاربر
        public static async Task<string> BuildAsync(string link, int port, string? cleanIp = null)
        {
            bool session = port == XrayProc.SessionPort;
            bool iranDirect = session && AppBypass.IranDirect;
            if (iranDirect) await LoadIranRangesAsync();
            string clean = CleanIp;
            ConfigService.CleanIp = clean.Length > 0 ? clean : null;
            // همراه اول: راه باز کلودفلر (OpenRoute)؛ cleanIp خالی («») یعنی اسکنر می‌خواد بدون هیچ کمکی مقایسه کنه
            bool open = OpenRoute.Needed && cleanIp != "";
            string? openIp = open && clean.Length == 0 && cleanIp == null ? await OpenRoute.IpAsync() : null;
            if (clean.Length > 0 || cleanIp != null || open) LoadCdnDomains();
            // به DNS اینترنت برای اسم‌های پشت کلودفلر (سرور شخصی) اعتماد نکن
            string? nameIp = clean.Length > 0 || !string.IsNullOrEmpty(cleanIp) ? null
                : ConfigService.CloudflareName(link) is { } name ? openIp ?? await OpenRoute.NameIpAsync(name) : null;
            // لیست سایت‌های خود کاربر فقط برای اتصال اصلی؛ با لیست، درخواست‌های خود برنامه از پورت جدا (XrayProc.OwnPort)
            var sites = session ? SiteRouting.Rules : null;
            if (session) XrayProc.OwnPortOpen = sites != null;
            ConfigService.Warp = () => WarpRoute.Outbound(test: !session);
            string json;
            try
            {
                json = s_service.GenerateXrayConfig(link, port, iranDirect, FragmentTls, cleanIp, sites, openIp,
                                                    open && (openIp ?? cleanIp ?? clean).Length > 0 ? OpenRoute.DecoyName : null, nameIp);
            }
            finally { ConfigService.Warp = null; }
#if ANDROID
            json = await ConfigService.ResolveServerAddressAsync(json);
#endif
            return json;
        }

        // IPهای ایران (Resources/Raw/iran_ip.txt، از geoip.dat خود xray)
        private static async Task LoadIranRangesAsync()
        {
            if (ConfigService.IranIpRanges.Count > 0) return;
            try
            {
                using var stream = await FileSystem.OpenAppPackageFileAsync("iran_ip.txt");
                using var reader = new StreamReader(stream);
                ConfigService.IranIpRanges = (await reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            }
            catch { }
        }
    }

    // تست همزمان چند سرور با یه xray: برای هر سرور یه پورت SOCKS که فقط به همون سرور می‌ره (مثل تست لیست روی گیت‌هاب).
    // نگهبان اتصال با این، زاپاس‌ها رو تازه نگه می‌داره و موقع قطعی چندتا سرور رو با هم امتحان می‌کنه، نه یکی یکی
    // (قبلاً هر زاپاس مرده تا ۲۰ ثانیه معطلی داشت).
    public static class ServerProbe
    {
        // خود سرور ویدیوی یوتیوب (ویدیو از googlevideo می‌آد، نه youtube.com). تست روی گوشی، ۱۳ نوامبر ۲۰۲۶: سرورهایی که درفش
        // انتخاب کرده بود youtube.com رو باز می‌کردن ولی googlevideo و ytimg رو بسته بودن، و ویدیو پخش نمی‌شد.
        public const string VideoUrl = "https://rr1---sn-4g5ednsz.googlevideo.com/generate_204";

        // DNS خود سرور سالم است؟ بعضی سرورهای رایگان اسم سایت را از داخل اتصال می‌خوانند و با DNS خرابشان دوباره پیدایش می‌کنند؛ حتی
        // وقتی آدرس آماده بگیرند. تست روی گوشی (۲۹ دسامبر ۲۰۲۶، همراه اول): روی این سرورها حدود یک‌چهارم اتصال‌های تازه دقیقاً ۵ ثانیه
        // معطل می‌ماند (مکث ریلز و یوتیوب) و این اسم هیچ‌وقت باز نمی‌شد؛ روی سرورهای دیگر باز می‌شد و از ۲۱۳ اتصال یکی هم معطل نماند.
        private const string NameUrl = "https://one.one.one.one/cdn-cgi/trace";
        private static async Task<bool> NamesOkAsync(int port, CancellationToken token)
        {
            for (int i = 0; i < 2 && !token.IsCancellationRequested; i++)   // یک بار گم شدن بسته، سرور سالم را ته صف نبرد
            {
                try
                {
                    using var client = XrayProc.SocksClient(port, TimeSpan.FromSeconds(4));
                    using var res = await client.GetAsync(NameUrl, HttpCompletionOption.ResponseHeadersRead, token);
                    return true;
                }
                catch { }
            }
            return false;
        }

        // موقع تعویض، دانلود را روی پورت آزمایشی بررسی کن تا اتصال کاربر برای امتحان هر زاپاس قطع نشود.
        public static async Task<Dictionary<string, (int ping, bool video)>> TestManyAsync(IReadOnlyList<string> links, int timeoutSeconds,
                                                                                    CancellationToken token, bool verifyDownload = false, bool videoDownload = false,
                                                                                    bool firstVerified = false, Action<string, int>? onWeak = null, bool fullSample = false)
        {
            var result = new Dictionary<string, (int ping, int speed, bool youtube)>();
            using var slots = new SemaphoreSlim(firstVerified ? 4 : 2);
            using var batch = CancellationTokenSource.CreateLinkedTokenSource(token);
            var ct = batch.Token;
            await RunAsync(await BuildAsync(links), async (port, link) =>
            {
                var (ping, video) = await ProbeAsync(port, timeoutSeconds, ct, firstVerified && !videoDownload, firstVerified && videoDownload);
                if (ping > 0 && verifyDownload)
                {
                    // لغو یک درخواستِ منتظر نباید نتیجهٔ موفق را در WhenAll از بین ببرد.
                    try { await slots.WaitAsync(ct); }
                    catch (OperationCanceledException) { return (0, 0, false); }
                    try
                    {
                        if (ct.IsCancellationRequested) return (0, 0, false);
                        var names = NamesOkAsync(port, ct);
                        bool downloads = await ConnectionGuard.VerifiedBytesAsync(port, videoDownload || fullSample, ct, watchStall: firstVerified, fullSample: fullSample) > 0;
                        if (ct.IsCancellationRequested) return (0, 0, false);
                        if (!downloads) { onWeak?.Invoke(link, ping); return (0, 0, false); }   // جواب می‌دهد، ولی دانلودش کند است یا می‌ایستد
                        // دنبال سرور ویدیو: سروری که یوتیوب را بسته فقط ذخیره است؛ منتظر بقیه بمان. سروری که DNS خراب دارد همیشه
                        bool resolves = await names;
                        if (ct.IsCancellationRequested) return (0, 0, false);
                        if (!resolves) video = false;
                        if (firstVerified && resolves && (video || !videoDownload)) batch.Cancel();
                    }
                    finally { slots.Release(); }
                }
                return (ping, 0, video);
            }, result, ct);
            return result.Where(x => x.Value.ping > 0).ToDictionary(x => x.Key, x => (x.Value.ping, x.Value.youtube));
        }

        // تست کامل چند سرور با هم (برای پیدا کردن سرورهای سالم روی همین اینترنت): پینگ و سرعت دانلود هر کدوم.
        // روی همراه اول فقط حدود ۵٪ سرورهای لیست جواب دادن و بیشترشون حدود ۵ کیلوبایت بر ثانیه بودن؛ باید کل لیست
        // تست بشه تا چندتای سریع پیدا بشن. قبلاً هر سرور xray خودش رو داشت و فقط ۱۲۰ تای اول تست می‌شد.
        // youtube: یوتیوب از داخلش باز شد (خیلی از سرورهای رایگان یوتیوب رو بستن و ویدیو باهاشون پخش نمی‌شه)
        // onResult: نتیجه‌ی هر سرور همون لحظه که تموم شد (از یه thread دیگه)، نه آخر دسته. قبلاً «اتصال» تا تموم شدن کندترین
        // سرورِ دسته (تا حدود ۳۰ ثانیه) منتظر می‌موند، حتی وقتی یه سرور سالم چند ثانیه‌ی اول جواب داده بود.
        public static async Task<Dictionary<string, (int ping, int speed, bool youtube)>> MeasureManyAsync(IReadOnlyList<string> links, CancellationToken token,
                                                                                                     Action<string, (int ping, int speed, bool youtube)>? onResult = null,
                                                                                                     string? cleanIp = null, int concurrentDownloads = 3,
                                                                                                     Action<string, int, long>? onSlow = null)
        {
            var result = new Dictionary<string, (int ping, int speed, bool youtube)>();
            using var speedSlots = new SemaphoreSlim(concurrentDownloads);
            await RunAsync(await BuildAsync(links, cleanIp), async (port, link) =>
            {
                var r = await MeasureAsync(port, speedSlots, token, onSlow == null ? null : (ping, bytes) => onSlow(link, ping, bytes));
                try { onResult?.Invoke(link, r); } catch { }
                return r;
            }, result, token);
            return result;
        }

        private static async Task<List<(string link, JsonObject outbound)>> BuildAsync(IReadOnlyList<string> links, string? cleanIp = null)
        {
            // با هم، چون روی اندروید آدرس هر سرور اینجا با DNS پیدا می‌شه
            var built = await Task.WhenAll(links.Select(async link =>
            {
                try
                {
                    var config = JsonNode.Parse(await SessionConfig.BuildAsync(link, 1080, cleanIp))!;
                    var proxy = config["outbounds"]!.AsArray().First(o => (string?)o!["tag"] == "proxy")!.AsObject();
                    return (link, outbound: (JsonObject?)proxy.DeepClone());
                }
                catch { return (link, outbound: (JsonObject?)null); }   // ساخته نشد (یا آدرس سرور پیدا نشد): جواب نداده حساب می‌شه
            }));
            return built.Where(x => x.outbound != null).Select(x => (x.link, x.outbound!)).ToList();
        }

        // test(پورت، لینک): نتیجه‌ی یه سرور؛ ping صفر یعنی جواب نداد
        private static async Task RunAsync(List<(string link, JsonObject outbound)> batch, Func<int, string, Task<(int ping, int speed, bool youtube)>> test,
                                           Dictionary<string, (int ping, int speed, bool youtube)> result, CancellationToken token)
        {
            if (batch.Count == 0 || token.IsCancellationRequested) return;
            // WARP موتور جدا دارد: اسم سایت‌ها را با DNS خود موتور پیدا می‌کند، که باید از داخل WARP برود
            bool IsWarp((string link, JsonObject outbound) x) => (string?)x.outbound["protocol"] == "wireguard";
            // یک کلید هم‌زمان فقط یک اتصال دارد، پس فقط یکی
            if (batch.Count > 1 && batch.Any(IsWarp))
            {
                await Task.WhenAll(RunAsync(batch.Where(IsWarp).Take(1).ToList(), test, result, token), RunAsync(batch.Where(x => !IsWarp(x)).ToList(), test, result, token));
                return;
            }
            var ports = new List<int>();
            XrayProc? proc = null;
            string path = Path.Combine(XrayProc.WorkDir, $"probe_{Guid.NewGuid():N}.json");
            bool started = false;
            try
            {
                for (int i = 0; i < batch.Count; i++) ports.Add(XrayProc.ReservePort());
                var inbounds = new JsonArray();
                var outs = new JsonArray();
                var rules = new JsonArray();
                for (int i = 0; i < batch.Count; i++)
                {
                    inbounds.Add(new JsonObject
                    {
                        ["tag"] = $"i{i}", ["port"] = ports[i], ["listen"] = "127.0.0.1", ["protocol"] = "socks",
                        ["settings"] = new JsonObject { ["auth"] = "noauth", ["udp"] = false },
                    });
                    var outbound = (JsonObject)batch[i].outbound.DeepClone();
                    outbound["tag"] = $"o{i}";
                    outs.Add(outbound);
                    rules.Add(new JsonObject { ["type"] = "field", ["inboundTag"] = new JsonArray($"i{i}"), ["outboundTag"] = $"o{i}" });
                }
                // کانفیگ‌هایی که با تکه‌تکه کردن TLS ساخته شدن، خروجی «fragment» رو لازم دارن (یکی برای همه بسه)
                if (outs.Any(o => (string?)o!["streamSettings"]?["sockopt"]?["dialerProxy"] == "fragment"))
                    outs.Add(ConfigService.FragmentOutbound());
                var config = new JsonObject
                {
                    ["log"] = new JsonObject { ["loglevel"] = "none" },
                    ["inbounds"] = inbounds,
                    ["outbounds"] = outs,
                    ["routing"] = new JsonObject { ["rules"] = rules },
                };
                if (IsWarp(batch[0])) config["dns"] = new JsonObject { ["servers"] = new JsonArray("1.1.1.1", "tcp://8.8.8.8"), ["queryStrategy"] = "UseIPv4" };
                await File.WriteAllTextAsync(path, config.ToJsonString(), token);
                proc = XrayProc.Start(path, isTest: true);
                started = await XrayProc.WaitForPortAsync(ports[^1], 6000) && await XrayProc.WaitForPortAsync(ports[0], 1000);
                if (started)
                {
                    XrayProc.EngineProblem = null;
                    var answers = await Task.WhenAll(batch.Select((x, i) => test(ports[i], x.link)));
                    lock (result) for (int i = 0; i < batch.Count; i++) result[batch[i].link] = answers[i];
                }
            }
            catch { }
            finally
            {
                proc?.Dispose();
                foreach (var p in ports) XrayProc.ReleasePort(p);
                try { File.Delete(path); } catch { }
                try { File.Delete(Path.ChangeExtension(path, ".log")); } catch { }
            }
            // xray با این دسته روشن نشد: یکی از کانفیگ‌ها خرابه؛ نصف نصف، تا خرابه تنها بمونه
            // (مگر اینکه خود xray اصلاً اجرا نشود؛ آن وقت نصف کردن بی‌فایده است و دلیل به کاربر گفته می‌شود)
            if (!started && !token.IsCancellationRequested && await XrayProc.EngineRunsAsync() && batch.Count > 1)
            {
                int half = batch.Count / 2;
                await RunAsync(batch.Take(half).ToList(), test, result, token);
                await RunAsync(batch.Skip(half).ToList(), test, result, token);
            }
        }

        // مثل تست تکی صفحه: درخواست اول تونل رو باز می‌کنه، دوتا درخواست بعدی پینگ رو می‌دن، بعد سرعت دانلود.
        // سروری که جواب کوچک می‌ده ولی دانلود نمی‌کنه، سالم حساب نمی‌شه.
        private static async Task<(int ping, int speed, bool youtube)> MeasureAsync(int port, SemaphoreSlim speedSlots, CancellationToken token,
                                                                                             Action<int, long>? onSlow = null)
        {
            const string url = "https://www.gstatic.com/generate_204";
            try
            {
                using var client = XrayProc.SocksClient(port, TimeSpan.FromSeconds(8));
                using (var warm = await client.GetAsync(url, token))
                    if (warm.StatusCode != System.Net.HttpStatusCode.NoContent) return (0, 0, false);
                // یوتیوب همزمان با پینگ و سرعت (قبلاً بعدشون، تا ۸ ثانیه‌ی دیگه برای هر سرور سالم)
                var youtubeTask = YouTubeAsync();
                var namesTask = NamesOkAsync(port, token);
                async Task<bool> YouTubeAsync()
                {
                    try
                    {
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                        cts.CancelAfter(TimeSpan.FromSeconds(8));
                        using var yt = await client.GetAsync(VideoUrl, cts.Token);
                        return yt.StatusCode == System.Net.HttpStatusCode.NoContent;
                    }
                    catch { return false; }
                }
                int ping = int.MaxValue;
                for (int i = 0; i < 2; i++)
                {
                    try
                    {
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                        cts.CancelAfter(TimeSpan.FromSeconds(5));
                        var sw = Stopwatch.StartNew();
                        using var res = await client.GetAsync(url, cts.Token);
                        if (res.StatusCode == System.Net.HttpStatusCode.NoContent) ping = Math.Min(ping, Math.Max(1, (int)sw.ElapsedMilliseconds));
                    }
                    catch { }
                }
                if (ping == int.MaxValue) return (0, 0, false);
                await speedSlots.WaitAsync(token);
                int speed;
                long received;
                try { (speed, received) = await ConnectionGuard.MeasureDownloadAsync(port, maxSeconds: 5, maxBytes: 200_000, token: token); }
                finally { speedSlots.Release(); }
                if (speed < MainPage.MinUsefulSpeed && received >= MainPage.SlowBytes && !token.IsCancellationRequested)
                    try { onSlow?.Invoke(ping, received); } catch { }
                if (speed < MainPage.MinUsefulSpeed) return (0, 0, false);   // جواب می‌ده ولی (تقریباً) دانلود نمی‌کنه: کار نمی‌کنه
                return (ping, speed, await youtubeTask && await namesTask);
            }
            catch { return (0, 0, false); }
        }

        // درخواست اول کل مسیر رو باز می‌کنه (اتصال و رمزنگاری تا سرور)؛ زمانش «پینگ» این تست حساب می‌شه. همزمان googlevideo:
        // سروری که فقط اون رو باز نمی‌کنه هنوز زنده‌ست، ولی ویدیو باهاش پخش نمی‌شه
        private static async Task<(int ping, bool video)> ProbeAsync(int port, int timeoutSeconds, CancellationToken token, bool firstSuccess, bool preferVideo)
        {
            using var probes = CancellationTokenSource.CreateLinkedTokenSource(token);
            async Task<int> Get204(string url, int seconds)
            {
                try
                {
                    using var client = XrayProc.SocksClient(port, TimeSpan.FromSeconds(seconds));
                    var sw = Stopwatch.StartNew();
                    using var res = await client.GetAsync(url, probes.Token);
                    return res.StatusCode == System.Net.HttpStatusCode.NoContent ? Math.Max(1, (int)sw.ElapsedMilliseconds) : 0;
                }
                catch { return 0; }
            }
            var plain = Get204("http://www.gstatic.com/generate_204", timeoutSeconds);
            var video = Get204(VideoUrl, firstSuccess || preferVideo ? timeoutSeconds : timeoutSeconds + 2);
            if (firstSuccess || preferVideo)
            {
                var first = await Task.WhenAny(plain, video);
                // پاسخ مثبت ویدیو برای شروع دانلود کافی است. پاسخ عادی جای تست ویدیو را نمی‌گیرد.
                if ((firstSuccess || first == video) && await first > 0) probes.Cancel();
            }
            int ms = await plain, videoMs = await video;
            if (ms == 0) ms = videoMs;
            if (ms == 0) return (0, false);
            return (ms, videoMs > 0);
        }
    }
}
