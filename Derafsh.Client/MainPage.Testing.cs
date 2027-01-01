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
        // اجرای دستی و انتخاب خودکار هر دو منتظر همان نتیجه بمانند.
        private readonly Dictionary<string, Task> _geminiTests = new();

        private async Task TestGemini(string config)
        {
            if (_geminiTests.TryGetValue(config, out var running)) { await running; return; }
            var test = RunGeminiAsync(config);
            _geminiTests[config] = test;
            try { await test; }
            finally { _geminiTests.Remove(config); }
        }

        private async Task RunGeminiAsync(string config)
        {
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
                var claude = ClaudeRefusesAsync(client, cts.Token);
                _ = claude.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                using var res = await client.GetAsync("https://gemini.google.com/", HttpCompletionOption.ResponseHeadersRead, cts.Token);
                // کد کشوری که گوگل می‌بینه وسط صفحه‌ست (حدود ۸۰۰ کیلوبایت)؛ کل صفحه خونده می‌شه
                string body = await ReadStartAsync(res.Content, 3 * 1024 * 1024, cts.Token);
                result = ClassifyGemini(res.StatusCode, body);
                if (IsGeminiOk(result) && await claude) result = "claude";
            }
            catch (OperationCanceledException) { result = "timeout"; }
            catch { result = "failed"; }
            finally { StopTestXray(proc, port, configPath); }
            SetGemini(config, result);
        }

        // Claude از بعضی سرورها جواب ۴۰۳ می‌دهد (کشور پشتیبانی‌نشده)، حتی وقتی بقیه‌ی سایت‌ها باز می‌شوند (۱ ژانویه ۲۰۲۷، ویندوز).
        // این آدرس بدون کلید: ۴۰۱ یعنی باز است، ۴۰۳ یعنی رد شده (از اینترنت مستقیم ایران هم همین ۴۰۳)
        private static async Task<bool> ClaudeRefusesAsync(HttpClient client, CancellationToken token)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var res = await client.GetAsync("https://api.anthropic.com/v1/models", HttpCompletionOption.ResponseHeadersRead, token);
                    return res.StatusCode == System.Net.HttpStatusCode.Forbidden;
                }
                catch (HttpRequestException) when (attempt == 1) { }
            }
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
            int generation = _discoverGen;
            string scope = AutoScope;
            bool Stale() => _cancelFind || generation != _discoverGen || scope != AutoScope || !RequireGemini;
            bool KnownGood(Server s) => _geminiCache.TryGetValue(s.Config, out var g) && IsGeminiOk(g);
            foreach (var batch in working.Take(12).Chunk(3))
            {
                if (Stale()) return null;
                var untested = batch.Where(s => !_geminiCache.TryGetValue(s.Config, out var state) || state == "testing").ToList();
                if (untested.Count > 0)
                {
                    string progress = $"بررسی Gemini و Claude روی {Fa(untested.Count)} سرور…";
                    StatusLabel.Text = progress;
                    try { await Task.WhenAll(untested.Select(s => TestGemini(s.Config))); }
                    finally { if (StatusLabel.Text == progress) StatusLabel.Text = ""; }
                    if (Stale()) return null;
                }
                var ok = batch.FirstOrDefault(KnownGood);
                if (ok != null) return ok;
            }
            // سقف آزمایش همان ۱۲ است، نتیجهٔ موفق موجود را از دست نده.
            return working.Skip(12).FirstOrDefault(KnownGood);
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
            string network = NetworkHistory.NetworkKey;
            try { (ping, speed) = await MeasureAsync(config, quick); }
            catch { }
            finally
            {
                _pinging.Remove(config);
                foreach (var x in RowsOf(config)) x.IsPinging = false;
                if (network == NetworkHistory.NetworkKey)   // وسط تست اینترنت عوض شد: نتیجه مال این یکی نیست
                {
                    _pingCache[config] = ping;
                    if (speed >= 0) _speedCache[config] = speed; else _speedCache.Remove(config);
                    foreach (var x in RowsOf(config)) { x.Ping = ping; x.Speed = speed; }
                    NetworkHistory.Record(config, ping is > 0 and < NoReply, Math.Max(0, speed));
                }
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
        // کندتر از آن، ولی واقعاً داده رد می‌کنند (نه فقط جواب کوچک): «سالم» حساب نمی‌شوند، فقط وقتی هیچ سرور سالمی پیدا نشد
        // «اتصال» سراغ بهترینشان می‌رود. تست روی گوشی (۲۳ دسامبر ۲۰۲۶، همراه اول): همهٔ سرورهای زنده ۴ تا ۲۱ کیلوبایت بر ثانیه بودند
        // و «اتصال» بعد از ۳ دقیقه هم وصل نشد.
        public const int SlowBytes = 16_000;
        private readonly Dictionary<string, (int ping, long received)> _slowCache = new();
        private static int SlowSpeed(long received) => (int)Math.Max(1, received / 1024 / 5);   // تست دانلود ۵ ثانیه است

        // تست سریع TCP تا سرور، تا برای سرورهای خاموش یا فیلترشده xray بالا نیاد.
        // vmess (لینک base64) و hysteria2 (UDP) و لینک‌هایی که آدرسشون خونده نمی‌شه مستقیم با xray تست می‌شن.
        private static async Task<bool> ServerReachableAsync(string config, int timeoutSeconds = 4)
        {
            if (config.StartsWith("vmess://") || config.StartsWith("hysteria2://") || config.StartsWith("hy2://") || WarpRoute.IsWarp(config)) return true;
            if (config.StartsWith("ss://") && !config.Split('#')[0].Contains('@')) return true;   // ss قدیمی: آدرس داخل base64
            if (Services.ConfigService.CloudflareName(config) != null) return true;   // اسم پشت کلودفلر: DNS ایران آدرس تقلبی می‌دهد (OpenRoute.NameIpAsync)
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

        // ---------- «تازه کردن» ----------
        // یک دکمه به‌جای «دریافت لیست تازه» و «تست دوباره»، که فرقشان معلوم نبود. آنلاین: لیست تازه (اگر بیش از یک ربع از قبلی گذشته)
        // و گشتن از نو روی همین اینترنت؛ اشتراک: اول خود لینک؛ شخصی و ذخیره‌شده: فقط تست همه‌ی ردیف‌ها
        private async void OnTestAgainClicked(object sender, EventArgs e)
        {
            if (_isTestingAll) return;
            _isTestingAll = true;
            TestAllButton.IsEnabled = false;
            TestIcon.Animate("spin", v => TestIcon.Rotation = v, 0, 360, 16, 1100, Easing.Linear, repeat: () => _isTestingAll);
            try
            {
                for (int i = 0; _isUpdating && i < 150; i++) await Task.Delay(200);
                if (_currentList == ListOnline)
                {
                    if (!File.Exists(CloudPath) || DateTime.Now - File.GetLastWriteTime(CloudPath) > TimeSpan.FromMinutes(15)) _listDownloadFailed = !await DownloadFreshListAsync();
                    await DiscoverAsync(fresh: true, online: true);
                    if (_listDownloadFailed) await FetchListThroughServerAsync();
                    ResortList();
                    UpdateOnlineHeader();
                    ShowTestSummary();
                }
                else
                {
                    if (_currentList.StartsWith(SubPrefix)) await RefreshCurrentSubscriptionAsync();
                    await TestRowsAsync(onlyUntested: false);
                }
            }
            finally
            {
                _isTestingAll = false;
                TestAllButton.IsEnabled = true;
                TestIcon.AbortAnimation("spin");
                TestIcon.Rotation = 0;
            }
        }

        // کند ولی زنده (زیر MinUsefulSpeed): در لیست‌های خود کاربر با سرعتش دیده می‌شه، نه «کار نمی‌کند»
        private void ShowSlowRows(IEnumerable<Server> rows)
        {
            foreach (var x in rows)
                if (x.Ping >= NoReply && _slowCache.TryGetValue(x.Config, out var slow)) { x.Ping = slow.ping; x.Speed = SlowSpeed(slow.received); }
        }

        private CancellationTokenSource? _rowTest;

        // تست ردیف‌های لیست شخصی، اشتراک یا ذخیره‌شده (با باز شدن لیست فقط اون‌هایی که تو این اجرا تست نشدن)، دسته‌ای با یه xray
        // (ServerProbe، مثل لیست آنلاین). قبلاً هر کانفیگ xray خودش رو داشت، پنج‌تا با هم؛ برای یه اشتراک ۳۸۶تایی خیلی طول می‌کشید.
        // false یعنی نیمه‌کاره موند: لیست یا اینترنت عوض شد، یا تست تازه‌ای جاش رو گرفت.
        private async Task<bool> TestRowsAsync(bool onlyUntested, List<string>? only = null)
        {
            string list = _currentList, network = NetworkHistory.NetworkKey;
            var targets = only ?? AllServers.Select(s => s.Config).Distinct().Where(c => !onlyUntested || !_pingCache.ContainsKey(c)).ToList();
            if (targets.Count == 0) return true;
            _rowTest?.Cancel();
            var test = _rowTest = new CancellationTokenSource();
            bool Stopped() => test.IsCancellationRequested || _currentList != list || (network != "unknown" && NetworkHistory.NetworkKey != network);
            int done = 0;
            using var sem = new SemaphoreSlim(DiscoverBatches);
            await Task.WhenAll(targets.Chunk(DiscoverBatch).Select(async chunk =>
            {
                await sem.WaitAsync();
                var handled = new HashSet<string>();
                void Handle(string config, (int ping, int speed, bool youtube) r)
                {
                    if (Stopped() || !handled.Add(config)) return;
                    bool ok = r.ping > 0;
                    if (ok && !r.youtube) NoYouTube.Add(config); else NoYouTube.Remove(config);
                    _pingCache[config] = ok ? r.ping : NoReply;
                    if (ok) { _speedCache[config] = r.speed; _slowCache.Remove(config); } else _speedCache.Remove(config);
                    var rows = RowsOf(config).ToList();
                    foreach (var x in rows) { x.Ping = _pingCache[config]; x.Speed = ok ? r.speed : -1; x.IsPinging = false; }
                    ShowSlowRows(rows);
                    NetworkHistory.Record(config, ok, Math.Max(0, r.speed));
                    done++;
                }
                try
                {
                    if (Stopped()) return;
                    foreach (var config in chunk) { _slowCache.Remove(config); foreach (var x in RowsOf(config)) x.IsPinging = true; }
                    Dictionary<string, (int ping, int speed, bool youtube)> results;
                    try
                    {
                        results = await ServerProbe.MeasureManyAsync(chunk, test.Token, (c, r) => MainThread.BeginInvokeOnMainThread(() => Handle(c, r)),
                                                                     concurrentDownloads: isConnected ? 1 : 3,
                                                                     onSlow: (c, ping, bytes) => MainThread.BeginInvokeOnMainThread(() => { if (!Stopped()) _slowCache[c] = (ping, bytes); }));
                    }
                    catch { results = new(); }
                    foreach (var config in chunk) Handle(config, results.GetValueOrDefault(config));
                }
                finally
                {
                    foreach (var config in chunk) foreach (var x in RowsOf(config)) x.IsPinging = false;
                    sem.Release();
                }
            }));
            if (Stopped()) return false;
            NetworkHistory.Save();
            // ردیف‌ها فقط یه بار، آخر تست، مرتب می‌شن (وسط تست جابه‌جا نمی‌شن)
            ResortList();
            if (!_connecting) ShowTestSummary();
            UpdateHome();
            return true;
        }

        // ---------- تست خودکار لیست آنلاین ----------
        // به ترتیب لیست (بهترین‌ها اول؛ ستاره‌دارها و سالم‌های قبلی همین اینترنت جلوتر)، دسته‌ای: هر DiscoverBatch سرور با یه xray
        // (ServerProbe). تا وقتی TargetWorking سرور سالم و TargetFast سرور سریع برای ویدیو پیدا نشده، تا ته لیست ادامه پیدا می‌کنه.
        // روی همراه اول (تست ۱۳ نوامبر ۲۰۲۶ از خود گوشی) فقط ۲۵ تا از ۵۰۰ جواب دادن، پراکنده توی لیست، و فقط چندتاشون سریع
        // بودن؛ قبلاً فقط ۱۲۰ تای اول تست می‌شد و برنامه می‌گفت سروری پیدا نشد. اگه مکانی انتخاب شده، فقط سرورهای همون‌جا.
        // تا TargetWorking سالم و TargetFast سریع، به ترتیب بهترین‌ها؛ «اتصال» منتظرش نمی‌مونه (نتیجه‌ها یکی‌یکی می‌رسن) و بعد از وصل
        // شدن آروم (یه دسته در هر لحظه) ادامه پیدا می‌کنه. ۱.۱۴.۰ تا ۸ سالم می‌رفت: نگهبان زاپاس کمتری داشت و وقتی همون چندتا روی
        // همراه اول می‌مردن، «سرور مناسبی پیدا نشد» می‌اومد (گزارش ۷ دسامبر ۲۰۲۶). مثل ۱.۱۳، ۲۰ و ۵.
        private const int TargetWorking = 20, TargetFast = 5, DiscoverBatch = 24;
        // تست مرحله‌ای: اول ۲۰ تای بهترِ همین اینترنت (تنها، پس زودتر تمام می‌شود)، بعد تا ۱۰۰، بعد بقیه. «اتصال» بعد از مرحلهٔ اول
        // بهترین پیدا شده را برمی‌دارد، حتی کند، و بقیه بعد از وصل شدن در پس‌زمینه تست می‌شوند (۲۳ دسامبر ۲۰۲۶)
        private const int FirstStage = 20, SecondStage = 100;
        private bool _firstStageDone;

        private static IEnumerable<string[]> Stages(List<string> queue) =>
            queue.Take(FirstStage).Chunk(FirstStage)
                 .Concat(queue.Skip(FirstStage).Take(SecondStage - FirstStage).Chunk(DiscoverBatch))
                 .Concat(queue.Skip(SecondStage).Chunk(DiscoverBatch));
        private string? _noServerNotice;   // «هیچ سروری جواب نداد»؛ با شروع جست‌وجوی بعدی پاک می‌شود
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
        private CancellationTokenSource? _discoveryCts;
        private ServerGroup? _onlineGroup;
        private Dictionary<string, string> _cloudSources = new();

        // صف زاپاس‌ها از سرورهایی که دفعه‌های قبل روی همین اینترنت سالم و سریع بودن (نگهبان قبل از رفتن دوباره تستشون می‌کنه)
        private int WriteKnownPool(IEnumerable<string>? cloud = null)
        {
            var known = new List<ConnectionGuard.Candidate>();
            if (_autoServer && !RequireGemini)
            {
                string? current = CurrentLink();
                if (AutoList.On) cloud = AutoList.Links;
                else
                {
                    cloud ??= _configService.ParseFile(CloudPath, false).Select(s => s.Config).Distinct().Where(Locations.Matches);
                    if (Locations.Selected.Length == 0 && WarpRoute.Link is { } warp) cloud = cloud.Prepend(warp);
                    if (OwnServerLink() is { } own) cloud = cloud.Prepend(own).Distinct();
                }
                known = cloud.Where(c => c != current && NetworkHistory.Score(c) > 0 && NetworkHistory.LastSpeed(c) >= OkSpeed)
                             .OrderByDescending(NetworkHistory.Score).Take(8)
                             .Select(c => new ConnectionGuard.Candidate(_configService.CreateServerObj(c, false)?.City ?? "", c, NetworkHistory.LastSpeed(c)))
                             .ToList();
            }
            ConnectionGuard.WritePool(known);
            return known.Count;
        }

        // ---------- سرورهای هر اینترنت، جدا ----------
        // نتیجه‌ی تست‌های هر اینترنت تا یک ساعت نگه داشته می‌شه؛ وقتی کاربر بین وای‌فای و موبایل جابه‌جا می‌شه، لیست سالم‌های همون
        // اینترنت همون لحظه برمی‌گرده، نه بعد از یه تست تازه. قبل از رفتن به هر سرور باز هم دانلودش تست می‌شه.
        private sealed record NetworkResults(DateTime At, Dictionary<string, int> Pings, Dictionary<string, int> Speeds, List<string> NoYouTube);
        private readonly Dictionary<string, NetworkResults> _networkResults = new();

        // از اینترنت oldKey به NetworkHistory.NetworkKey: نتیجه‌ها، لیست صفحه و صف نگهبان. notifyGuard: نگهبان هم همین حالا خبر بشه
        private void ShowNetworkServers(string oldKey, bool notifyGuard)
        {
            _discoverGen++;   // تست در جریان مال اینترنت قبلیه؛ به اسم این یکی ثبت نشه
            _discoveryCts?.Cancel();
            _discovering = _discoveryDone = _firstStageDone = false;
            _retryRound = 0;
            if (oldKey != "unknown" && _pingCache.Values.Any(p => p is > 0 and < NoReply))
                _networkResults[oldKey] = new(DateTime.UtcNow, new(_pingCache), new(_speedCache), NoYouTube.ToList());
            _pingCache.Clear();
            _speedCache.Clear();
            _slowCache.Clear();
            NoYouTube.Clear();
            if (_networkResults.TryGetValue(NetworkHistory.NetworkKey, out var saved) && DateTime.UtcNow - saved.At < TimeSpan.FromHours(1))
            {
                foreach (var (c, p) in saved.Pings) if (p is > 0 and < NoReply) _pingCache[c] = p;
                foreach (var (c, s) in saved.Speeds) _speedCache[c] = s;
                foreach (var c in saved.NoYouTube) NoYouTube.Add(c);
            }
            if (isConnected)
            {
                string? current = CurrentLink();
                int ready = WorkingServers().Count(s => s.Config != current);
                if (ready > 0) UpdatePool(); else ready = WriteKnownPool();
                bool currentFits = current != null && (_speedCache.GetValueOrDefault(current, 0) >= OkSpeed
                    || (NetworkHistory.Score(current) > 0 && NetworkHistory.LastSpeed(current) >= OkSpeed));
                if (notifyGuard) NotifyGuardNetworkChanged(betterKnown: _autoServer && ready > 0 && !currentFits);
            }
            LoadConfigs();
            UpdateOnlineHeader();
            UpdateEmptyState();
            UpdateHome();
        }

        // fresh: نتیجه‌های قبلی کانفیگ‌های آنلاین پاک می‌شن و همه از نو تست می‌شن («تست دوباره»)
        // allLocations: کل لیست، همه‌ی مکان‌ها و تا ته (صفحه‌ی «مکان سرور» تا فقط مکان‌های سالم رو نشون بده)
        // online: لیست آنلاین، حتی وقتی «خودکار از همین لیست» روشن است (صفحه‌ی لیست آنلاین باز است)
        private async Task DiscoverAsync(bool fresh, bool allLocations = false, bool online = false)
        {
            SyncAutoList();
            bool ownList = _scanOfOwnList = AutoList.On && !allLocations && !online;
            _discoveryCts?.Cancel();
            _discoveryCts?.Dispose();
            var discovery = _discoveryCts = new CancellationTokenSource();
            var token = discovery.Token;
            _firstStageDone = false;
            int gen = ++_discoverGen;   // اجرای قبلی (اگه هنوز در جریانه) دیگه ردیف اضافه نمی‌کنه
            if (allLocations) _fullScanGen = gen;
            var cloud = _configService.ParseFile(CloudPath, false).Select(s => s.Config).Distinct().Where(c => allLocations || Locations.Matches(c)).ToList();
            if (ownList) cloud = AutoList.Links.Distinct().ToList();
            string? own = ownList ? null : OwnServerLink();
            if (own != null) { cloud.Remove(own); cloud.Insert(0, own); }
            string? warp = !ownList && WarpRoute.Link is { } w && (allLocations || Locations.Matches(w)) ? w : null;
            if (warp != null) cloud.Insert(own != null ? 1 : 0, warp);
            // یک بار جواب ندادن WARP معمولاً گذراست؛ با هر تست تازه دوباره امتحان شود (نه وسط وصل شدن، که همین الان نشده)
            if (warp != null && !_connecting && _pingCache.GetValueOrDefault(warp) == NoReply) _pingCache.Remove(warp);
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
                foreach (var c in cloud) { _pingCache.Remove(c); _slowCache.Remove(c); }
                LoadConfigs();
            }

            if (!isConnected) _ = SetUpWarpAsync();
            // از همین الان «در حال تست»؛ وگرنه «اتصال» که منتظر تسته، تا جواب پیدا کردن اینترنت (پایین) یه تست دیگه راه می‌انداخت
            _discovering = true;
            // کدوم اینترنت؟ تا سرورهایی که روی همین اینترنت خوب بودن اول تست بشن
            await NetworkHistory.DetectAsync(token: token);
            if (gen != _discoverGen) return;   // یه تست تازه‌تر (مثلاً با مکان دیگه) جاش رو گرفت
            var favs = ReadFavorites();
            // ستاره‌دارها، بعد اون‌هایی که روی همین اینترنت قبلاً کار کردن، بعد بقیه (لیست از جدید به قدیمه)؛
            // اون‌هایی که اخیراً روی همین اینترنت جواب ندادن آخر صف
            // همراه اول: پشت‌کلودفلرها جلوتر، چون با راه باز (OpenRoute) تنها سرورهای سریع لیست‌ان. نتیجه‌های قدیمی‌شون (قبل از این
            // راه) بد بود و آخر صف می‌موندن؛ وصل شدن اول روی یه سرور کند می‌رفت (۲۴ دسامبر ۲۰۲۶: حدود یه دقیقه)
            bool open = OpenRoute.Needed;
            if (open) SessionConfig.LoadCdnDomains();
            var queue = cloud.Where(c => !_pingCache.ContainsKey(c))
                             .OrderByDescending(c => c == own)
                             .ThenByDescending(c => c == warp)
                             .ThenByDescending(c => favs.Contains(FavKey(c)))
                             .ThenByDescending(c => open && ConfigService.GoesThroughCloudflare(c))
                             .ThenByDescending(c => Math.Round(NetworkHistory.Score(c) + CommunityReports.Score(c)))
                             .ToList();
            // بعد از تغییر شبکه، تا پایان اولین دسته منتظر نمان. نتایج قبلی همین اینترنت
            // فقط برای اولویت تست مجدد هستند و هر جایگزین باید دانلود را دوباره پاس کند.
            if (isConnected && !allLocations && _pingCache.Count == 0) WriteKnownPool(queue);
            int found = cloud.Count(c => _pingCache.TryGetValue(c, out var p) && p is > 0 and < NoReply);
            int fast = cloud.Count(c => _pingCache.TryGetValue(c, out var p) && p is > 0 and < NoReply && _speedCache.GetValueOrDefault(c, -1) >= VideoSpeed);
            int planned = queue.Count, done = 0;
            bool stoppedEarly = false;   // با پیدا شدن سالم‌های کافی ایستاد، نه چون لیست تموم شد

            _discovering = true;
            UpdateOnlineHeader();
            UpdateEmptyState();
            UpdateHome();
            // پیشرفت تست (چندتا پیدا شد، چندتا سریع، چندتا مانده) نشان داده نمی‌شود: کاربر فقط می‌خواهد وصل شود. پیغام قبلی «سروری نبود» می‌رود
            if (StatusLabel.Text == _noServerNotice) StatusLabel.Text = "";
            try
            {
                using var sem = new SemaphoreSlim(DiscoverBatches);
                var running = new List<Task>();
                // وصل به سرور انتخابی خود کاربر: زاپاس لازم نیست (نگهبان عوضش نمی‌کنه؛ «تعویض سرور» خودش موقع لزوم تست می‌کنه)،
                // و روی اینترنت ضعیف (مثل وای‌فای هتل) تست بقیه فقط پهنای باند رو می‌گیره
                bool Enough() => !allLocations && (isConnected
                    ? !_autoServer || !ScreenOn() || (found >= SparesWhenConnected && fast >= FastSparesWhenConnected)
                    : found >= TargetWorking && fast >= TargetFast);
                foreach (var chunk in Stages(queue))
                {
#if ANDROID
                    // برنامه بسته و وصل هم نیستیم: ۲۴ دسامبر ۲۰۲۶ اندروید درفش را به خاطر همین تست در پس‌زمینه (مصرف زیاد CPU) بست
                    if (_pagePaused && !isConnected && !_connecting) { stoppedEarly = _discoveryPaused = true; break; }
#endif
                    if (gen != _discoverGen || Enough()) { stoppedEarly = true; break; }
                    await sem.WaitAsync();
                    // وصلیم (از اول، یا وسط همین تست وصل شدیم): یه دسته در هر لحظه و بینشون مکث، تا پهنای باند کاربر رو نگیره
                    while (isConnected && running.Any(t => !t.IsCompleted)) await Task.WhenAny(running.Where(t => !t.IsCompleted));
                    try
                    {
                        if (isConnected && running.Count > 0) await Task.Delay(PauseWhenConnected, token);
#if ANDROID
                        while (gen == _discoverGen && isConnected && !allLocations && !Enough() && DerafshVpnService.DownloadBusy)
                            await Task.Delay(2000, token);
#endif
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        sem.Release();
                        break;
                    }
                    if (gen != _discoverGen || Enough()) { sem.Release(); stoppedEarly = true; break; }
                    running.Add(TestBatch(chunk));
                    if (running.Count == 1)
                    {
                        await running[0];
                        if (gen == _discoverGen) _firstStageDone = true;
                    }
                }
                await Task.WhenAll(running);

                async Task TestBatch(string[] chunk)
                {
                    // هر سرور همون لحظه که تستش تموم شد (MeasureManyAsync، onResult)؛ آخر دسته اون‌هایی که جوابی نرسید (xray روشن نشد)
                    var handled = new HashSet<string>();
                    void Handle(string config, (int ping, int speed, bool youtube) r)
                    {
                        if (gen != _discoverGen || token.IsCancellationRequested || !handled.Add(config)) return;
                        var (ping, speed, youtube) = r;
                        bool ok = ping > 0;
                        if (ok && !youtube) NoYouTube.Add(config); else NoYouTube.Remove(config);
                        _pingCache[config] = ok ? ping : NoReply;
                        if (ok) _slowCache.Remove(config);
                        if (ok) _speedCache[config] = speed; else _speedCache.Remove(config);
                        foreach (var x in RowsOf(config)) { x.Ping = _pingCache[config]; x.Speed = ok ? speed : -1; }
                        // کند هم «جواب داد» ثبت می‌شود تا دفعهٔ بعد جزو ۲۰ تای اول باشد، نه ته صف
                        if (!ok && _slowCache.TryGetValue(config, out var slow)) NetworkHistory.Record(config, true, Math.Min(MinUsefulSpeed - 1, SlowSpeed(slow.received)));
                        else NetworkHistory.Record(config, ok, Math.Max(0, speed));
                        if (!ownList && config != own && config != warp) CommunityReports.Add(config, ok, Math.Max(0, speed));   // فقط لیست آنلاین؛ آدرس سرور شخصی هیچ‌وقت
                        done++;
                        if (ok)
                        {
                            found++;
                            if (speed >= VideoSpeed) fast++;
                            if (isConnected && _autoServer && speed >= OkSpeed && found <= SparesWhenConnected)
                                UpdatePool();
                            if (!ownList && config != own && Locations.Matches(config)) AddOnlineRow(config);   // سر جای خودش؛ ردیف‌های قبلی آخر کار یک بار دیگر مرتب می‌شوند
                            if (!_connecting && !isConnected) UpdateHome();
                        }
                        // پس از تأمین زاپاس‌ها دانلودهای باقیمانده را هم متوقف کن.
                        // Handle نتایج لغوشده را خرابی سرور ثبت نمی‌کند.
                        if (isConnected && Enough())
                        {
                            stoppedEarly = true;
                            discovery.Cancel();
                        }
                    }
                    Dictionary<string, (int ping, int speed, bool youtube)> results;
                    try { results = await ServerProbe.MeasureManyAsync(chunk, token, (c, r) => MainThread.BeginInvokeOnMainThread(() => Handle(c, r)),
                                                                     concurrentDownloads: isConnected ? 1 : 3,
                                                                     onSlow: (c, ping, bytes) => MainThread.BeginInvokeOnMainThread(() =>
                                                                     {
                                                                         if (gen == _discoverGen && !token.IsCancellationRequested) _slowCache[c] = (ping, bytes);
                                                                     })); }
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
                    if (found == 0 && _slowCache.Count > 0 && _currentList == ListOnline) LoadConfigs();   // ردیف سرورهای کند
                    if (ownList && _currentList != ListOnline) ShowSlowRows(AllServers);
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
                    // هیچ سروری جواب نداد (مثلاً گزارش فیبر مخابرات، ۲۰ نوامبر ۲۰۲۶): چند دقیقه بعد با لیست تازه دوباره، خودکار
                    if (found == 0 && !ownList && !allLocations && !isConnected && !_connecting) ScheduleRetry();
                }
            }
        }

        // ---------- WARP (WarpRoute) ----------
        private bool _warpAccepted;
        private async Task<bool> AskWarpAsync()
        {
            _warpAccepted = await DisplayAlertAsync("سرور WARP را هم می‌خواهید؟",
                    "رایگان و سریع روی همراه اول. سایت‌های تحریمی مثل Gemini را باز نمی‌کند.\n\nبا «تأیید» شرایط کلودفلر را می‌پذیرید. بعداً از تنظیمات هم عوض می‌شود.",
                    "تأیید", "رد");
            return _warpAccepted;
        }

        // بار اول: کلید این دستگاه گرفته می‌شود (از داخل اتصال، یا مستقیم وقتی هنوز وصل نیستیم) و WARP همان لحظه تست می‌شود
        private async Task SetUpWarpAsync()
        {
            bool direct = !isConnected;
            if (!direct && !WarpRoute.Asked && Locations.Selected.Length == 0 && PageInFront)
            {
                WarpRoute.Asked = true;
                if (!await AskWarpAsync()) return;
                WarpCheck.IsToggled = true;   // OnWarpChanged بقیه‌ی کار را می‌کند
                return;
            }
            if (!WarpRoute.NeedsKey(direct)) return;
            using (var client = direct ? new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) }
                                       : XrayProc.SocksClient(XrayProc.OwnPort, TimeSpan.FromSeconds(20)))
                if (!await WarpRoute.RegisterAsync(client, direct)) return;
            await TestWarpAsync();
        }

        private bool PageInFront =>
#if ANDROID
            !_pagePaused && Navigation.ModalStack.Count == 0;
#else
            Navigation.ModalStack.Count == 0;
#endif

        private async Task TestWarpAsync()
        {
            if (WarpRoute.Link is not { } warp || _pingCache.ContainsKey(warp)) return;
            string network = NetworkHistory.NetworkKey;
            var results = await ServerProbe.MeasureManyAsync(new[] { warp }, CancellationToken.None, concurrentDownloads: 1);
            if (network != NetworkHistory.NetworkKey || WarpRoute.Link == null) return;
            var (ping, speed, youtube) = results.GetValueOrDefault(warp);
            _pingCache[warp] = ping > 0 ? ping : NoReply;
            NetworkHistory.Record(warp, ping > 0, Math.Max(0, speed));
            foreach (var x in RowsOf(warp)) { x.Ping = _pingCache[warp]; x.Speed = ping > 0 ? speed : -1; }
            if (ping <= 0)
            {
                if (_currentList == ListOnline && !RowsOf(warp).Any()) LoadConfigs();   // تازه روشن شده: ردیفش بیاید، با «کار نمی‌کند»
                return;
            }
            _speedCache[warp] = speed;
            if (youtube) NoYouTube.Remove(warp); else NoYouTube.Add(warp);
            if (Locations.Matches(warp)) AddOnlineRow(warp);
            UpdatePool();
            UpdateHome();
        }

        private void ForgetWarpResults(string warp)
        {
            _pingCache.Remove(warp); _speedCache.Remove(warp); _slowCache.Remove(warp); _geminiCache.Remove(warp);
            if (_currentList == ListOnline) LoadConfigs();
            UpdatePool();
        }

        // ---------- وقتی هیچ سروری جواب نداد ----------
        // ویندوز: یک VPN دیگر که کل اینترنت را می‌برد، دلیل محتمل‌تری از سرورهاست؛ جای متن معمولی همین گفته می‌شود
        private static string NoServerText(string usual)
        {
#if WINDOWS
            if (XrayProc.EngineProblem == "missing") return "فایل موتور درفش (xray.exe) در پوشه‌ی Core نیست؛ معمولاً آنتی‌ویروس پاکش می‌کند. درفش را در آنتی‌ویروس مجاز کنید و برنامه را دوباره از فایل دانلودی باز کنید.";
            if (XrayProc.EngineProblem is { } problem) return $"موتور درفش (xray.exe) اجرا نشد ({problem})، برای همین هیچ سروری تست نشد. برنامه را دوباره از فایل دانلودی باز کنید؛ اگر درست نشد، از تنظیمات «گزارش مشکل» را بفرستید.";
            if (WinUI.Tunnel.OtherVpn() is { } vpn) return $"یک VPN دیگر روی ویندوز روشن است («{vpn}») و جلوی اتصال درفش را می‌گیرد. آن را خاموش کنید و دوباره امتحان کنید.";
#endif
            return usual;
        }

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
            StatusLabel.Text = _noServerNotice = NoServerText((_slowCache.Count > 0 ? "الان فقط سرورهای کند جواب می‌دهند." : "الان سروری روی این اینترنت جواب نداد.") + $" {Fa(minutes)} دقیقه‌ی دیگر خودکار دوباره امتحان می‌شود.");
            _ = Task.Delay(TimeSpan.FromMinutes(minutes), cts.Token).ContinueWith(t =>
            {
                if (t.IsCanceled) return;
                MainThread.BeginInvokeOnMainThread(async () =>
                {
                    if (cts.IsCancellationRequested || isConnected || _connecting || _discovering || _isUpdating || _isTestingAll) return;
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
            if (_onlineGroup == null || !ServerGroups.Contains(_onlineGroup)) return;
            var s = _onlineGroup.FirstOrDefault(x => x.Config == config);
            if (s != null && !WarpRoute.IsWarp(config)) return;
            if (s != null) _onlineGroup.Remove(s);   // ردیف WARP همیشه هست؛ حالا که جواب داد، از ته لیست بیاید سر جایش
            else s = NewServer(config);
            if (s == null) return;
            // همان اول سر جای خودش: تا آخر تست (چند دقیقه) لیست به ترتیب پیدا شدن می‌ماند و بی‌ترتیب دیده می‌شد
            int at = 0;
            while (at < _onlineGroup.Count && Ordered(new[] { _onlineGroup[at], s })[0] != s) at++;
            _onlineGroup.Insert(at, s);
            UpdateOnlineHeader();
            UpdateEmptyState();
        }

        private void UpdateOnlineHeader()
        {
            if (_onlineGroup == null) return;
            int n = _onlineGroup.Count(x => x.Ping is > 0 and < NoReply);
            string where = Locations.Selected.Length > 0 ? $"{Locations.Describe(Locations.Selected)}  ·  " : "";
            _onlineGroup.Name = $"{where}{Fa(n)} سرور سالم{(_discovering && !_scanOfOwnList ? "  ·  در حال تست…" : "")}";
        }

        // نتیجه‌ی تست در خود لیست دیده می‌شود؛ فقط وقتی هیچ‌کدام جواب ندادند خبر می‌دهد
        private void ShowTestSummary()
        {
            if (AllServers.Any(s => s.Ping is > 0 and < NoReply)) return;
            StatusLabel.Text = _noServerNotice = NoServerText(_currentList == ListOnline ? "الان سروری روی این اینترنت جواب نداد." : "هیچ سروری از این لیست جواب نداد.");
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
