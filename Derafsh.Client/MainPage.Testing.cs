using System.Diagnostics;
using System.Net.Sockets;
using Derafsh.Client.Models;
using Derafsh.Client.Services;

namespace Derafsh.Client
{
    // تست سرورها: پینگ واقعی و جمینی از داخل هر کانفیگ (با یه xray موقت)، و تست خودکار لیست آنلاین روی همین اینترنت
    public partial class MainPage
    {
        // ---------- xray موقت برای تست یه کانفیگ ----------
        private async Task<(XrayProc proc, int port, string configPath)> StartTestXray(string link)
        {
            int port = XrayProc.ReservePort();
            string configPath = Path.Combine(XrayProc.WorkDir, $"test_{port}.json");
            try
            {
                await File.WriteAllTextAsync(configPath, await BuildXrayConfigAsync(link, port));
                var proc = XrayProc.Start(configPath, isTest: true);
                // اگه xray پورت رو باز نکرد، کانفیگ خرابه یا موتور بالا نیومد؛ درخواست به پورت بسته معنی نداره
                if (!await XrayProc.WaitForPortAsync(port, 6000)) { proc.Dispose(); throw new Exception("Xray didn't start with this config."); }
                return (proc, port, configPath);
            }
            catch
            {
                StopTestXray(null, port, configPath);
                throw;
            }
        }

        private static Task<string> BuildXrayConfigAsync(string link, int port) => SessionConfig.BuildAsync(link, port);

        // حتماً بعد از هر تست صدا زده بشه، وگرنه xray توی پس‌زمینه باز می‌مونه
        private static void StopTestXray(XrayProc? proc, int port, string? configPath)
        {
            proc?.Dispose();
            XrayProc.ReleasePort(port);
            if (configPath == null) return;
            try { File.Delete(configPath); } catch { }
            try { File.Delete(Path.ChangeExtension(configPath, ".log")); } catch { }
        }

        // نتیجه‌ی تست به همه‌ی ردیف‌هایی که الان همین کانفیگ رو نشون می‌دن می‌رسه (اگه وسط تست لیست دوباره لود بشه،
        // ردیف‌ها شیءهای تازه‌ان)
        private IEnumerable<Server> RowsOf(string config) => AllServers.Where(x => x.Config == config);

        // ---------- جمینی ----------
        private async Task TestGemini(string config)
        {
            if (_geminiCache.TryGetValue(config, out var now) && now == "testing") return;
            SetGemini(config, "testing");
            string result;
            XrayProc? proc = null; int port = 0; string? configPath = null;
            try
            {
                (proc, port, configPath) = await StartTestXray(config);
                using var client = XrayProc.SocksClient(port);
                // مثل یه مرورگر واقعی، تا گوگل همون صفحه‌ای رو بده که کاربر می‌بینه
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
                client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                using var res = await client.GetAsync("https://gemini.google.com/", HttpCompletionOption.ResponseHeadersRead, cts.Token);
                // کد کشوری که گوگل می‌بینه وسط صفحه‌ست (حدود ۸۰۰ کیلوبایت)؛ کل صفحه خونده می‌شه
                string body = await ReadStartAsync(res.Content, 3 * 1024 * 1024, cts.Token);
                result = ClassifyGemini(res.StatusCode, body);
            }
            catch (OperationCanceledException) { result = "timeout"; }
            catch { result = "failed"; }
            finally { StopTestXray(proc, port, configPath); }
            SetGemini(config, result);
        }

        private void SetGemini(string config, string status)
        {
            _geminiCache[config] = status;
            foreach (var x in RowsOf(config)) x.GeminiStatus = status;
        }

        private static async Task<string> ReadStartAsync(HttpContent content, int maxBytes, CancellationToken ct)
        {
            await using var stream = await content.ReadAsStreamAsync(ct);
            var buffer = new byte[maxBytes];
            int total = 0, read;
            while (total < maxBytes && (read = await stream.ReadAsync(buffer.AsMemory(total, maxBytes - total), ct)) > 0) total += read;
            return System.Text.Encoding.UTF8.GetString(buffer, 0, total);
        }

        // جمینی توی این کشورها باز نمی‌شه (گوگل خودش می‌بندد)
        private static readonly HashSet<string> GeminiBlockedRegions = new() { "IRN", "CHN", "HKG", "MAC", "RUS", "BLR", "PRK", "CUB", "SYR" };

        // گوگل کشوری رو که کاربر رو توش می‌بینه توی صفحه می‌نویسه: ,2,1,200,"SGP"
        // این دقیق‌تر از IP سروره: بعضی سرورهای رایگان با IP خارجی، ترافیک گوگل رو از داخل ایران رد می‌کنن
        // (در تست، سرورهایی با IP ایتالیا و آمریکا که گوگل اون‌ها رو «IRN» دید) و جمینی باهاشون باز نمی‌شه.
        private static string ClassifyGemini(System.Net.HttpStatusCode code, string body)
        {
            var m = System.Text.RegularExpressions.Regex.Match(body, ",2,1,200,\"([A-Z]{3})\"");
            if (m.Success)
            {
                string region = m.Groups[1].Value;
                return GeminiBlockedRegions.Contains(region) ? $"region:{region}" : $"ok:{region}";
            }
            if (body.Contains("not available in your country", StringComparison.OrdinalIgnoreCase)) return "region";
            if (code == System.Net.HttpStatusCode.Forbidden) return "blocked";
            if (code == System.Net.HttpStatusCode.OK) return "unknown";   // صفحه اومد ولی معلوم نیست جمینی باز می‌شه
            return $"http:{(int)code}";
        }

        public static bool IsGeminiOk(string? status) => status != null && (status == "ok" || status.StartsWith("ok:"));

        // اولین سرور (به ترتیب سرعت) که جمینی رو باز می‌کنه؛ سه‌تا سه‌تا تست می‌شن و نتیجه‌ی قبلی هر سرور دوباره استفاده می‌شه
        private async Task<Server?> FirstWithGeminiAsync(List<Server> working)
        {
            foreach (var batch in working.Take(12).Chunk(3))
            {
                if (_cancelFind) return null;
                var untested = batch.Where(s => !_geminiCache.ContainsKey(s.Config) || _geminiCache[s.Config] == "testing").ToList();
                if (untested.Any())
                {
                    StatusLabel.Text = $"بررسی Gemini روی {Fa(untested.Count)} سرور…";
                    await Task.WhenAll(untested.Select(s => TestGemini(s.Config)));
                }
                var ok = batch.FirstOrDefault(s => _geminiCache.TryGetValue(s.Config, out var g) && IsGeminiOk(g));
                if (ok != null) { StatusLabel.Text = ""; return ok; }
            }
            StatusLabel.Text = "";
            return null;
        }

        // ---------- پینگ ----------
        private const int NoReply = 9999;
        // HTTPS، مثل باز کردن یه سایت واقعی؛ فقط جواب 204 قبوله (صفحه‌ی مسدودی یا captive با 200 «سالم» حساب نمی‌شه)
        private const string PingUrl = "https://www.gstatic.com/generate_204";
        private readonly HashSet<string> _pinging = new();

        // quick: تست سریع خودکار (یه بار امتحان با صبر کوتاه)؛ وگرنه کامل (دو بار امتحان)
        private async Task PingSingle(string config, bool quick = false)
        {
            if (!_pinging.Add(config)) return;   // همین کانفیگ همین الان در حال تسته
            foreach (var x in RowsOf(config)) x.IsPinging = true;
            int ping = NoReply, speed = -1;
            try { (ping, speed) = await MeasureAsync(config, quick); }
            catch { }
            finally
            {
                _pinging.Remove(config);
                _pingCache[config] = ping;
                if (speed >= 0) _speedCache[config] = speed; else _speedCache.Remove(config);
                foreach (var x in RowsOf(config)) { x.Ping = ping; x.Speed = speed; x.IsPinging = false; }
                NetworkHistory.Record(config, ping is > 0 and < NoReply, Math.Max(0, speed));
            }
        }

        // تست واقعی از داخل کانفیگ:
        //   ۱. درخواست اول تونل رو باز می‌کنه (اتصال و TLS تا سرور، و TLS تا سایت).
        //   ۲. سه درخواست روی همون اتصال؛ دست‌کم دوتاشون باید جواب بدن (پایداری). پینگ = میانه.
        //   ۳. سرعت دانلود: تا ۶ ثانیه یا ۳۰۰ کیلوبایت. ویدیو (اینستاگرام، یوتیوب) با سرعت کم وسطش می‌ایسته، حتی وقتی
        //      پینگ خوبه؛ در تست، سرورهای «سالم» بین ۷ تا ۱۲۰ کیلوبایت بر ثانیه بودن و پینگ ربطی به سرعت نداشت.
        // quick: یه بار امتحان با صبر ۶ ثانیه (سرور مرده زود کنار می‌ره)؛ کامل: دو بار با صبر بیشتر.
        private async Task<(int ping, int speed)> MeasureAsync(string config, bool quick)
        {
            if (!await ServerReachableAsync(config, quick ? 3 : 4)) return (NoReply, -1);

            XrayProc? proc = null; int port = 0; string? configPath = null;
            try
            {
                (proc, port, configPath) = await StartTestXray(config);
                int attempts = quick ? 1 : 2;
                for (int attempt = 0; attempt < attempts; attempt++)
                {
                    using var client = XrayProc.SocksClient(port, TimeSpan.FromSeconds(quick ? 6 : attempt == 0 ? 10 : 12));
                    try { using var warm = await client.GetAsync(PingUrl); if (warm.StatusCode != System.Net.HttpStatusCode.NoContent) continue; }
                    catch { continue; }

                    var samples = new List<int>();
                    for (int i = 0; i < 3; i++)
                    {
                        try
                        {
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            var sw = Stopwatch.StartNew();
                            using var res = await client.GetAsync(PingUrl, cts.Token);
                            if (res.StatusCode == System.Net.HttpStatusCode.NoContent) samples.Add((int)sw.ElapsedMilliseconds);
                        }
                        catch { }
                    }
                    if (samples.Count < 2) return (NoReply, -1);   // یه در میون جواب می‌ده: برای اتصال قابل اعتماد نیست
                    samples.Sort();
                    int ping = Math.Max(1, samples.Count == 3 ? samples[1] : (samples[0] + samples[1]) / 2);
                    int speed = await MeasureSpeedAsync(port);
                    // درخواست کوچک جواب می‌ده ولی (تقریباً) دانلود نمی‌کنه: ویدیو و سایت‌ها باهاش باز نمی‌شن، پس سالم حساب نمی‌شه
                    // (در تست، نصف سرورهایی که پینگ داشتن توی ۳۰ ثانیه هیچی دانلود نکردن)
                    if (speed < MinUsefulSpeed) return (NoReply, -1);
                    return (ping, speed);
                }
                return (NoReply, -1);
            }
            catch { return (NoReply, -1); }
            finally { StopTestXray(proc, port, configPath); }
        }

        private static Task<int> MeasureSpeedAsync(int socksPort) => ConnectionGuard.MeasureSpeedAsync(socksPort);

        // سرعت لازم برای ویدیو؛ کمتر از این، ویدیو وسطش می‌ایسته
        public const int VideoSpeed = 150, OkSpeed = 60;
        // کمتر از این یعنی «کار نمی‌کند»، نه «سالم ولی کند»: سرورهایی که به درخواست کوچک جواب می‌دن ولی دانلود رو بعد از اولین
        // تیکه متوقف می‌کنن توی تست ۱ تا ۱۰ کیلوبایت بر ثانیه نشون می‌دادن و «سالم» حساب می‌شدن (گزارش کاربر، ۲۲ نوامبر ۲۰۲۶)؛
        // کندترین سرورهای واقعاً سالم توی تست‌های گوشی ۸۰ به بالا بودن
        public const int MinUsefulSpeed = 15;

        // تست سریع TCP تا سرور، تا برای سرورهای خاموش یا فیلترشده xray بالا نیاد.
        // vmess (لینک base64) و hysteria2 (UDP) و لینک‌هایی که آدرسشون خونده نمی‌شه مستقیم با xray تست می‌شن.
        private static async Task<bool> ServerReachableAsync(string config, int timeoutSeconds = 4)
        {
            if (config.StartsWith("vmess://") || config.StartsWith("hysteria2://") || config.StartsWith("hy2://")) return true;
            if (config.StartsWith("ss://") && !config.Split('#')[0].Contains('@')) return true;   // ss قدیمی: آدرس داخل base64
            if (!Uri.TryCreate(config, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return true;
            // حالت تونل ویندوز: DNS ویندوز از داخل VPN می‌ره؛ اگه اتصال افتاده باشه، اسم هیچ سروری پیدا نمی‌شد و سرور تازه‌ای
            // پیدا نمی‌شد. سرورهای اسم‌دار مستقیم با xray تست می‌شن (که DNS خود دستگاه رو مستقیم می‌پرسه)
            if (Services.ConfigService.OwnDnsServers != null && uri.HostNameType == UriHostNameType.Dns) return true;
            try
            {
                using var tcp = new TcpClient();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
                await tcp.ConnectAsync(uri.Host, uri.Port > 0 ? uri.Port : 443, cts.Token);
                return true;
            }
            catch { return false; }
        }

        // ---------- «تست دوباره» ----------
        // آنلاین: از نو روی همین اینترنت گشته می‌شه (فقط سالم‌ها نمایش داده می‌شن)؛ شخصی و ذخیره‌شده‌ها: همه‌ی ردیف‌ها تست می‌شن
        private async void OnTestAgainClicked(object sender, EventArgs e)
        {
            if (_isTestingAll) return;
            _isTestingAll = true;
            TestAllButton.IsEnabled = false;
            try
            {
                if (_isUpdating)
                {
                    StatusLabel.Text = "اول دانلود لیست تمام شود…";
                    for (int i = 0; _isUpdating && i < 150; i++) await Task.Delay(200);
                }
                if (_currentList == ListOnline)
                {
                    await DiscoverAsync(fresh: true);
                    ResortList();
                    UpdateOnlineHeader();
                    ShowTestSummary();
                }
                else await TestRowsAsync(onlyUntested: false);
            }
            finally
            {
                _isTestingAll = false;
                TestAllButton.IsEnabled = true;
            }
        }

        // تست ردیف‌های لیست شخصی یا ذخیره‌شده (با باز شدن لیست فقط اون‌هایی که تو این اجرا تست نشدن)
        private async Task TestRowsAsync(bool onlyUntested)
        {
            string list = _currentList;
            var targets = AllServers.Select(s => s.Config).Distinct().Where(c => !onlyUntested || !_pingCache.ContainsKey(c)).ToList();
            if (!targets.Any()) return;
            int done = 0;
            using var sem = new SemaphoreSlim(5);
            await Task.WhenAll(targets.Select(async config =>
            {
                await sem.WaitAsync();
                try { await PingSingle(config); }
                finally { sem.Release(); done++; if (_currentList == list && !_connecting) StatusLabel.Text = $"تست {Fa(done)} از {Fa(targets.Count)}…"; }
            }));
            if (_currentList != list) return;   // کاربر وسط تست لیست دیگه‌ای رو باز کرده
            // ردیف‌ها فقط یه بار، آخر تست، مرتب می‌شن (وسط تست جابه‌جا نمی‌شن)
            ResortList();
            if (!_connecting) ShowTestSummary();
            UpdateHome();
        }

        // ---------- تست خودکار لیست آنلاین ----------
        // به ترتیب لیست (بهترین‌ها اول؛ ستاره‌دارها و سالم‌های قبلی همین اینترنت جلوتر)، دسته‌ای: هر DiscoverBatch سرور با یه xray
        // (ServerProbe). تا وقتی TargetWorking سرور سالم و TargetFast سرور سریع برای ویدیو پیدا نشده، تا ته لیست ادامه پیدا می‌کنه.
        // روی همراه اول (تست ۱۳ نوامبر ۲۰۲۶ از خود گوشی) فقط ۲۵ تا از ۵۰۰ جواب دادن، پراکنده توی لیست، و فقط چندتاشون سریع
        // بودن؛ قبلاً فقط ۱۲۰ تای اول تست می‌شد و برنامه می‌گفت سروری پیدا نشد. اگه مکانی انتخاب شده، فقط سرورهای همون‌جا.
        // تا TargetWorking سالم و TargetFast سریع، به ترتیب بهترین‌ها؛ «اتصال» منتظرش نمی‌مونه (نتیجه‌ها یکی‌یکی می‌رسن) و بعد از وصل
        // شدن آروم (یه دسته در هر لحظه) ادامه پیدا می‌کنه. ۱.۱۴.۰ تا ۸ سالم می‌رفت: نگهبان زاپاس کمتری داشت و وقتی همون چندتا روی
        // همراه اول می‌مردن، «سرور مناسبی پیدا نشد» می‌اومد (گزارش مهران، ۷ دسامبر ۲۰۲۶). مثل ۱.۱۳، ۲۰ و ۵.
        private const int TargetWorking = 20, TargetFast = 5, DiscoverBatch = 24;
        private const string BackgroundTestText = "سرورهای دیگر در پس‌زمینه تست می‌شوند";
        // وصلیم: همین‌قدر سالم (سرور فعلی و ۵ زاپاس، یکی سریع) برای نگهبان بسه؛ بین دسته‌ها ۲۰ ثانیه مکث؛ و با صفحه‌ی خاموش هیچ.
        // نگهبان خودش هر وقت لازم شد از بقیه‌ی لیست سرور سالم پیدا می‌کنه. روی همراه اول (۳٪ سالم) هر هدف بزرگ‌تری یعنی تست تقریباً
        // کل لیست بعد از هر اتصال: تست کامل ۷ دسامبر ۲۰۲۶ با هدف ۱۰ سالم، تست پس‌زمینه تمام ۱۰ دقیقه ادامه داشت، حتی بیکار
        private const int SparesWhenConnected = 6, FastSparesWhenConnected = 1;
        private static readonly TimeSpan PauseWhenConnected = TimeSpan.FromSeconds(20);

        // صفحه‌ی گوشی روشنه؟ با صفحه‌ی خاموش (گوشی توی جیب) تست سرورهای دیگه بعد از اتصال فقط باتری می‌خوره
        private static bool ScreenOn()
        {
#if ANDROID
            return Android.App.Application.Context.GetSystemService(Android.Content.Context.PowerService) is not Android.OS.PowerManager pm || pm.IsInteractive;
#else
            return true;
#endif
        }
#if ANDROID
        private const int DiscoverBatches = 2;   // چندتا xray با هم
#else
        private const int DiscoverBatches = 3;
#endif
        // سرورهایی که روی همین اینترنت سالم بودن ولی یوتیوب رو باز نکردن: آخر صف انتخاب خودکار و زاپاس‌ها
        private readonly HashSet<string> NoYouTube = new();
        private int _fullScanGen = -1;   // تست همه‌ی لیست (allLocations) که الان در جریانه؛ با قطع اتصال می‌ایسته
        private bool _discovering, _discoveryDone;   // _discoveryDone: یه بار تست تا آخر رفته (قبلش «هیچی جواب نداد» نشون داده نمی‌شه)
        private int _discoverGen;
        private ServerGroup? _onlineGroup;
        private Dictionary<string, string> _cloudSources = new();

        // fresh: نتیجه‌های قبلی کانفیگ‌های آنلاین پاک می‌شن و همه از نو تست می‌شن («تست دوباره»)
        // allLocations: کل لیست، همه‌ی مکان‌ها و تا ته (صفحه‌ی «مکان سرور» تا فقط مکان‌های سالم رو نشون بده)
        private async Task DiscoverAsync(bool fresh, bool allLocations = false)
        {
            int gen = ++_discoverGen;   // اجرای قبلی (اگه هنوز در جریانه) دیگه ردیف اضافه نمی‌کنه
            if (allLocations) _fullScanGen = gen;
            var cloud = _configService.ParseFile(CloudPath, false).Select(s => s.Config).Distinct().Where(c => allLocations || Locations.Matches(c)).ToList();
            if (cloud.Count == 0)
            {
                // توی مکان انتخابی سروری نیست (یا هنوز لیستی نیست): تست تموم‌شده حساب می‌شه تا «اتصال» منتظر نمونه
                _discovering = false;
                _discoveryDone = File.Exists(CloudPath);
                UpdateOnlineHeader();
                UpdateEmptyState();
                UpdateHome();
                return;
            }
            if (fresh)
            {
                foreach (var c in cloud) _pingCache.Remove(c);
                LoadConfigs();
            }

            // از همین الان «در حال تست»؛ وگرنه «اتصال» که منتظر تسته، تا جواب پیدا کردن اینترنت (پایین) یه تست دیگه راه می‌انداخت
            _discovering = true;
            // کدوم اینترنت؟ تا سرورهایی که روی همین اینترنت خوب بودن اول تست بشن
            await NetworkHistory.DetectAsync();
            if (gen != _discoverGen) return;   // یه تست تازه‌تر (مثلاً با مکان دیگه) جاش رو گرفت
            var favs = ReadFavorites();
            // ستاره‌دارها، بعد اون‌هایی که روی همین اینترنت قبلاً کار کردن، بعد بقیه (لیست از جدید به قدیمه)؛
            // اون‌هایی که اخیراً روی همین اینترنت جواب ندادن آخر صف
            var queue = cloud.Where(c => !_pingCache.ContainsKey(c))
                             .OrderByDescending(c => favs.Contains(FavKey(c)))
                             .ThenByDescending(c => Math.Round(NetworkHistory.Score(c) + CommunityReports.Score(c)))
                             .ToList();
            int found = cloud.Count(c => _pingCache.TryGetValue(c, out var p) && p is > 0 and < NoReply);
            int fast = cloud.Count(c => _pingCache.TryGetValue(c, out var p) && p is > 0 and < NoReply && _speedCache.GetValueOrDefault(c, -1) >= VideoSpeed);
            int planned = queue.Count, done = 0;
            bool stoppedEarly = false;   // با پیدا شدن سالم‌های کافی ایستاد، نه چون لیست تموم شد

            _discovering = true;
            UpdateOnlineHeader();
            UpdateEmptyState();
            UpdateHome();
            // وصلیم (مثلاً اینترنت وسط کار عوض شد): متن تست پس‌زمینه، نه «در حال پیدا کردن…» که تا آخر روی صفحه می‌موند
            if (!isConnected) StatusLabel.Text = $"در حال پیدا کردن سرورهای سالم روی این اینترنت · {Fa(found)} پیدا شد";
            else if (!_connecting && (StatusLabel.Text.Length == 0 || StatusLabel.Text.StartsWith(BackgroundTestText)))
                StatusLabel.Text = $"{BackgroundTestText} · {Fa(found)} سالم";
            try
            {
                using var sem = new SemaphoreSlim(DiscoverBatches);
                var running = new List<Task>();
                // وصل به سرور انتخابی خود کاربر: زاپاس لازم نیست (نگهبان عوضش نمی‌کنه؛ «تعویض سرور» خودش موقع لزوم تست می‌کنه)،
                // و روی اینترنت ضعیف (مثل وای‌فای هتل) تست بقیه فقط پهنای باند رو می‌گیره
                bool Enough() => !allLocations && (isConnected
                    ? !_autoServer || !ScreenOn() || (found >= SparesWhenConnected && fast >= FastSparesWhenConnected)
                    : found >= TargetWorking && fast >= TargetFast);
                foreach (var chunk in queue.Chunk(DiscoverBatch))
                {
                    if (gen != _discoverGen || Enough()) { stoppedEarly = true; break; }
                    await sem.WaitAsync();
                    // وصلیم (از اول، یا وسط همین تست وصل شدیم): یه دسته در هر لحظه و بینشون مکث، تا پهنای باند کاربر رو نگیره
                    while (isConnected && running.Any(t => !t.IsCompleted)) await Task.WhenAny(running.Where(t => !t.IsCompleted));
                    if (isConnected && running.Count > 0) await Task.Delay(PauseWhenConnected);
                    if (gen != _discoverGen || Enough()) { sem.Release(); stoppedEarly = true; break; }
                    running.Add(TestBatch(chunk));
                }
                await Task.WhenAll(running);

                async Task TestBatch(string[] chunk)
                {
                    // هر سرور همون لحظه که تستش تموم شد (MeasureManyAsync، onResult)؛ آخر دسته اون‌هایی که جوابی نرسید (xray روشن نشد)
                    var handled = new HashSet<string>();
                    void Handle(string config, (int ping, int speed, bool youtube) r)
                    {
                        if (!handled.Add(config)) return;
                        var (ping, speed, youtube) = r;
                        bool ok = ping > 0;
                        if (ok && !youtube) NoYouTube.Add(config); else NoYouTube.Remove(config);
                        _pingCache[config] = ok ? ping : NoReply;
                        if (ok) _speedCache[config] = speed; else _speedCache.Remove(config);
                        foreach (var x in RowsOf(config)) { x.Ping = _pingCache[config]; x.Speed = ok ? speed : -1; }
                        NetworkHistory.Record(config, ok, Math.Max(0, speed));
                        CommunityReports.Add(config, ok, Math.Max(0, speed));   // فقط لیست آنلاین؛ صف تست از همونه
                        done++;
                        if (gen != _discoverGen) return;
                        if (ok)
                        {
                            found++;
                            if (speed >= VideoSpeed) fast++;
                            if (Locations.Matches(config)) AddOnlineRow(config);   // پیدا شده‌ها پایین لیست؛ مرتب‌سازی فقط یه بار، آخر کار
                            if (!_connecting && !isConnected) UpdateHome();
                        }
                        if (_connecting) return;
                        if (!isConnected)
                            StatusLabel.Text = $"در حال پیدا کردن سرورهای سالم روی این اینترنت · {Fa(found)} پیدا شد، {Fa(fast)} تا سریع · {Fa(done)} از {Fa(planned)} تست شد";
                        // وصلیم: پیشرفت تست پس‌زمینه پیغام‌های مهم‌تر (مثلاً «… قطع شد؛ خودکار به … رفت») رو پاک نکنه
                        else if (StatusLabel.Text.Length == 0 || StatusLabel.Text.StartsWith(BackgroundTestText))
                            StatusLabel.Text = $"{BackgroundTestText} · {Fa(found)} سالم · {Fa(done)} از {Fa(planned)}";
                    }
                    Dictionary<string, (int ping, int speed, bool youtube)> results;
                    try { results = await ServerProbe.MeasureManyAsync(chunk, CancellationToken.None, (c, r) => MainThread.BeginInvokeOnMainThread(() => Handle(c, r))); }
                    catch { results = new(); }
                    finally { sem.Release(); }
                    foreach (var config in chunk) Handle(config, results.GetValueOrDefault(config));
                    if (gen != _discoverGen) return;
                    if (ServersView.IsVisible) RefreshLocationChips(onlyIfNewPlaces: true);
                    if (isConnected) UpdatePool();   // زاپاس‌های نگهبان از سالم‌های تازه
                }
            }
            finally
            {
                if (gen == _discoverGen)
                {
                    _discovering = false;
                    // «تا ته لیست رفته» فقط وقتی واقعاً همه تست شدن؛ وگرنه اگه این سالم‌ها بعداً بمیرن، «اتصال» بقیه‌ی لیست رو تست
                    // می‌کنه، نه اینکه فوراً بگه «سرور مناسبی پیدا نشد» (۱.۱۴.۰)
                    _discoveryDone = !stoppedEarly;
                    NetworkHistory.Save();
                    CommunityReports.Save();
                    if (isConnected) _ = CommunityReports.SendAsync();
                    ResortList();
                    UpdateOnlineHeader();
                    UpdateEmptyState();
                    UpdateHome();
                    if (ServersView.IsVisible) RefreshLocationChips();
                    if (found > 0) _retryRound = 0;
                    if (isConnected) UpdatePool();
                    // بقیه‌ی لیست (همه‌ی مکان‌ها) فقط بعد از وصل شدن، آروم در پس‌زمینه
                    // (بدون شرط _connecting: اگه همین تست درست موقع وصل شدن تموم می‌شد، تست بقیه دیگه هیچ‌وقت راه نمی‌افتاد)
                    if (_scanAllWhenDone && !allLocations && isConnected)
                    {
                        _scanAllWhenDone = false;
                        _ = DiscoverAsync(fresh: false, allLocations: true);
                    }
                    if (!_isTestingAll && !_connecting && !isConnected) ShowTestSummary();
                    else if (isConnected && !_connecting && StatusLabel.Text.StartsWith(BackgroundTestText)) StatusLabel.Text = "";
                    // هیچ سروری جواب نداد (مثلاً گزارش فیبر مخابرات، ۲۰ نوامبر ۲۰۲۶): چند دقیقه بعد با لیست تازه دوباره، خودکار
                    if (found == 0 && !allLocations && !isConnected && !_connecting) ScheduleRetry();
                }
            }
        }

        // ---------- وقتی هیچ سروری جواب نداد ----------
        // قبلاً فقط پیغام می‌داد و می‌ایستاد؛ کاربر باید خودش «دریافت لیست تازه» و «تست دوباره» رو پیدا می‌کرد. حالا ۳، ۵ و ۱۰ دقیقه
        // بعد لیست تازه گرفته می‌شه و همه از نو تست می‌شن (کانفیگ‌های رایگان و فیلتر هر دو زود عوض می‌شن).
        private static readonly int[] RetryMinutes = { 3, 5, 10 };
        private int _retryRound;
        private CancellationTokenSource? _retryCts;

        private void ScheduleRetry()
        {
            _retryCts?.Cancel();
            if (_retryRound >= RetryMinutes.Length) return;
            int minutes = RetryMinutes[_retryRound++];
            var cts = _retryCts = new CancellationTokenSource();
            StatusLabel.Text = $"فعلاً هیچ سروری روی این اینترنت جواب نداد{ListAgeSuffix()}. {Fa(minutes)} دقیقه‌ی دیگر با لیست تازه خودکار دوباره امتحان می‌شود.";
            _ = Task.Delay(TimeSpan.FromMinutes(minutes), cts.Token).ContinueWith(t =>
            {
                if (t.IsCanceled) return;
                MainThread.BeginInvokeOnMainThread(async () =>
                {
                    if (cts.IsCancellationRequested || isConnected || _connecting || _discovering || _isUpdating || _isTestingAll) return;
                    StatusLabel.Text = "در حال گرفتن لیست تازه و تست دوباره…";
                    await DownloadFreshListAsync();
                    await DiscoverAsync(fresh: true);
                });
            });
        }

        // « (لیست ۳ ساعت پیش تازه شده)» از خط اول فایل لیست («# Derafsh 2026-11-21T06:09:47Z»)
        private string ListAgeSuffix()
        {
            try
            {
                string first = File.ReadLines(CloudPath).FirstOrDefault() ?? "";
                if (!first.StartsWith("# Derafsh ") || !DateTime.TryParse(first["# Derafsh ".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var made)) return "";
                var age = DateTime.UtcNow - made;
                string text = age.TotalMinutes < 60 ? $"{Fa(Math.Max(1, (int)age.TotalMinutes))} دقیقه" : age.TotalHours < 48 ? $"{Fa((int)age.TotalHours)} ساعت" : $"{Fa((int)age.TotalDays)} روز";
                return $" (لیست {text} پیش تازه شده)";
            }
            catch { return ""; }
        }

        private void AddOnlineRow(string config)
        {
            if (_onlineGroup == null || !ServerGroups.Contains(_onlineGroup) || _onlineGroup.Any(x => x.Config == config)) return;
            var s = NewServer(config);
            if (s == null) return;
            _onlineGroup.Add(s);
            UpdateOnlineHeader();
            UpdateEmptyState();
        }

        private void UpdateOnlineHeader()
        {
            if (_onlineGroup == null) return;
            int n = _onlineGroup.Count(x => x.Ping is > 0 and < NoReply);
            string where = Locations.Selected.Length > 0 ? $"  ·  {Locations.Describe(Locations.Selected)}" : "";
            string age = ListAgeSuffix();   // « (لیست ۳ ساعت پیش تازه شده)» → «  ·  لیست ۳ ساعت پیش تازه شده»
            _onlineGroup.Name = $"آنلاین{where}  ·  {Fa(n)} سرور سالم روی این اینترنت"
                                + (_discovering ? "  ·  در حال تست…" : age.Length > 0 ? "  ·  " + age.Trim().Trim('(', ')') : "");
        }

        private void ShowTestSummary()
        {
            var working = AllServers.Where(s => s.Ping is > 0 and < NoReply).ToList();
            if (!working.Any())
            {
                StatusLabel.Text = _currentList == ListOnline
                    ? $"فعلاً هیچ سروری روی این اینترنت جواب نداد{ListAgeSuffix()}."
                    : "هیچ سروری از این لیست روی این اینترنت جواب نداد.";
                return;
            }
            var best = Ordered(working).First();
            int video = working.Count(s => s.Speed >= VideoSpeed);
            StatusLabel.Text = $"{Fa(working.Count)} سرور جواب می‌دهند · {Fa(video)} تا برای ویدیو سریع‌اند · بهترین: {Q(best.City)}"
                               + (best.Speed > 0 ? $" · {Kbs(best.Speed)}" : "");
        }

        // ترتیب ثابت لیست، همه‌جا یکی: ستاره‌دارها اول؛ بعد سرورهای سالم، به ترتیب «سرعت کافی برای ویدیو، سرعت متوسط،
        // کند» و توی هر دسته پینگ کمتر اول؛ بعد تست‌نشده‌ها؛ آخر سر بی‌جواب‌ها. هم‌رتبه‌ها ترتیب خود لیست رو نگه می‌دارن.
        private static List<Server> Ordered(IEnumerable<Server> list) => list
            .OrderByDescending(x => x.IsFavorite)
            .ThenBy(x => x.Ping is > 0 and < NoReply ? 0 : x.Ping < 0 ? 1 : 2)
            .ThenBy(x => x.Ping is > 0 and < NoReply ? SpeedBucket(x.Speed) : 0)
            .ThenBy(x => x.Ping is > 0 and < NoReply ? x.Ping : 0)
            .ToList();

        // ۰: برای ویدیو کافی، ۱: متوسط (یا هنوز اندازه نگرفته)، ۲: کند
        public static int SpeedBucket(int speed) => speed >= VideoSpeed ? 0 : speed >= OkSpeed || speed < 0 ? 1 : 2;

        public static string Kbs(int speed) => speed >= 1024 ? $"\u200E{speed / 1024.0:0.0}\u00A0MB/s\u200E" : $"\u200E{speed}\u00A0KB/s\u200E";

        private void ResortList()
        {
            var groups = ServerGroups.Select(g =>
            {
                var sorted = new ServerGroup(g.Name, Ordered(g)) { SavedListName = g.SavedListName };
                if (g == _onlineGroup) _onlineGroup = sorted;
                return sorted;
            }).ToList();
            ServerGroups.Clear();
            foreach (var g in groups) ServerGroups.Add(g);
            ServerListView.ItemsSource = null; ServerListView.ItemsSource = ServerGroups;
        }
    }
}
