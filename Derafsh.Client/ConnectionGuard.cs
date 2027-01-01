using System.Text.Json;
using Derafsh.Client.Services;

namespace Derafsh.Client
{
    // نگهبان اتصال: کانفیگ‌های رایگان زود قطع یا کند می‌شن. تا وقتی وصلیم:
    //   • قطعی: وقتی برنامه‌ها چیزی می‌فرستن ولی هیچی برنمی‌گرده، یا دانلودی که داشت رد می‌شد یهو قطع شد (مثلاً ویدیو
    //     ایستاد)، همون لحظه یه درخواست خیلی کوچک از داخل اتصال؛ وگرنه هر ۱۰ ثانیه (گوشی بیکار: ۳۰ ثانیه). دو درخواست
    //     بی‌جواب پشت سر هم، به دو سایت مختلف = قطع. تا وقتی دانلود خود کاربر داره رد می‌شه، درخواستی لازم نیست.
    //   • زاپاس: خود نگهبان (نه صفحه، پس با بسته بودن برنامه هم) هر دو دقیقه چندتا از سرورهای سالم این اینترنت رو با یه
    //     xray با هم امتحان می‌کنه و آماده نگه می‌داره. قبلاً صفحه دوتا زاپاس نگه می‌داشت و موقع پخش ویدیو تستشون نمی‌کرد؛
    //     سرور که می‌مرد، زاپاس‌ها هم اغلب مرده بودن و اتصال مدت‌ها همون‌طور می‌موند.
    //   • عوض کردن: ۸ سرور با هم تست می‌شن (زاپاس‌های آماده اول) و اولین سالم جایگزین می‌شه؛ اگه هیچ‌کدوم، ۸ تای بعدی،
    //     تا ته سالم‌های این اینترنت و بعد بقیه‌ی لیست آنلاین (همون مکان انتخابی). کانفیگ‌های همون سرورِ مرده (همون آدرس)
    //     امتحان نمی‌شن. اگه باز هم چیزی پیدا نشد، هر ۲۰ ثانیه دوباره.
    //   • کندی: دانلود کاربر قطره‌قطره می‌آد (۵ تا ۶۰ کیلوبایت بر ثانیه)؛ تست سرعت، و دو بار کندتر از ویدیو با یه زاپاس
    //     سریع‌تر آماده → زاپاس.
    //   • دکمه‌ی «تعویض سرور» همین مسیر رو دستی صدا می‌زنه.
    //   • سروری که کاربر خودش انتخاب کرده (Pinned): نگهبان هیچ‌وقت خودش عوضش نمی‌کنه، نه برای کندی، نه ویدیو، نه قطعی؛
    //     زاپاس هم تست نمی‌کنه (پهنای باند اینترنت ضعیف). فقط اگه سرور جواب نده خبر می‌ده (Lost با ReasonPinned، و وقتی
    //     دوباره جواب داد ReasonPinnedBack). گزارش ۲ دسامبر ۲۰۲۶: روی اینترنت ضعیف هتل فقط یه کانفیگ کار می‌کرد و کاربر
    //     انتخابش کرده بود، ولی نگهبان هر چند دقیقه می‌بردش روی سرور دیگه.
    //   اندروید: داخل سرویس VPN؛ فقط موتور xray عوض می‌شه، VPN روشن می‌مونه. ویندوز: داخل صفحه؛ پروکسی سیستم دست نمی‌خوره.
    public sealed class ConnectionGuard : IDisposable
    {
        // سرور تازه: کانفیگ xray ساخته شده (ConfigPath)
        public sealed record Spare(string Name, string Link, string ConfigPath, int Speed = 0);
        // یه سرور توی صف زاپاس‌ها. صفحه سالم‌های این اینترنت رو (بهترین اول) توی pool.json می‌نویسه؛ Speed: سرعتی که
        // روی همین اینترنت اندازه گرفته شده (۰: نه)
        public sealed record Candidate(string Name, string Link, int Speed = 0);

        // دلیل رفتن به سرور دیگه (برای پیغام به کاربر)
        // offline: اینترنت خود دستگاه قطعه (هیچ سروری و هیچ سایتی جواب نداد)؛ نگهبان منتظر می‌مونه و دوباره امتحان می‌کنه
        // video: درخواست کوچک جواب می‌گیرد ولی دو بار دانلود واقعی شکست خورده.
        public const string ReasonDown = "down", ReasonSlow = "slow", ReasonManual = "manual", ReasonOffline = "offline", ReasonVideo = "video", ReasonBack = "back";
        // اینترنت عوض شد و سرورهای مناسب همین اینترنت از قبل معلوم‌اند
        public const string ReasonNetwork = "network";
        // سرور انتخابی کاربر جواب نمی‌ده (عوض نمی‌شه، فقط خبر) / دوباره جواب داد
        public const string ReasonPinned = "pinned", ReasonPinnedBack = "pinned-back";
        public const int FlowingSpeed = 40;   // کیلوبایت بر ثانیه: ترافیک خود کاربر داره رد می‌شه، پس سرور زنده‌ست

        // کاربر خودش سرور رو انتخاب کرده: نگهبان عوضش نمی‌کنه. صفحه موقع وصل شدن و با «خودکار» تنظیمش می‌کنه؛ ذخیره می‌شه چون
        // روی اندروید سرویس VPN بعد از بسته شدن صفحه هم روشنه
        private static bool? s_pinned;
        public static bool Pinned
        {
            get => s_pinned ??= Preferences.Default.Get("guard_pinned", false);
            set { s_pinned = value; Preferences.Default.Set("guard_pinned", value); }
        }

        private readonly Func<Spare, Task<bool>> _switchTo;
        private readonly Func<string?> _currentLink;
        private readonly Func<(long down, long up)>? _tunnelBytes;   // اندروید: بایت‌های رد شده از تونل
        private readonly CancellationTokenSource _cts = new();
        private readonly SemaphoreSlim _switchLock = new(1, 1);
        private readonly ConfigService _configs = new();
        private readonly Dictionary<string, string> _hosts = new();
        private readonly Dictionary<string, DateTime> _deadUntil = new();   // اخیراً جواب ندادن؛ تا این زمان امتحان نمی‌شن
        private readonly object _readyLock = new();
        private List<Candidate> _ready = new();                             // همین چند دقیقه پیش جواب دادن
        private Task _upkeep = Task.CompletedTask;
        private int _fileGen;
        private int _networkGeneration;
        private volatile bool _betterKnown;
        // هر کاری که روی اینترنت قبلی در جریان است (تست سرعت، دانلود، جست‌وجو) با عوض شدن اینترنت همان لحظه لغو می‌شود. تست روی گوشی
        // (۲۲ دسامبر ۲۰۲۶، وای‌فای به همراه اول): نگهبان ۲۳ ثانیه منتظر تست سرعتی ماند که روی وای‌فای شروع شده بود.
        private readonly object _networkLock = new();
        private CancellationTokenSource _networkCts = new();
        private (int generation, CancellationTokenSource work) CurrentNetwork()
        {
            lock (_networkLock) return (_networkGeneration, CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, _networkCts.Token));
        }
        private volatile bool _startupVerified;
        public void ConfirmStartupDownload() => _startupVerified = true;
        private long _busyUntil;
        public bool Busy => Environment.TickCount64 < Interlocked.Read(ref _busyUntil);

        // betterKnown: صف (pool.json) سرورهایی دارد که قبلاً روی همین اینترنت خوب بودند و سرور فعلی جزوشان نیست. اتصال‌های باز برنامه‌ها
        // با عوض شدن اینترنت به هر حال قطع شده‌اند، پس رفتن به سرور مناسب این اینترنت چیزی را خراب نمی‌کند.
        public void NetworkChanged(bool betterKnown = false)
        {
            long start = Environment.TickCount64;
            lock (_readyLock) _ready.Clear();
            lock (_deadUntil) _deadUntil.Clear();
            CancellationTokenSource old;
            lock (_networkLock)
            {
                old = _networkCts;
                _networkCts = new CancellationTokenSource();
                Interlocked.Increment(ref _networkGeneration);
                _betterKnown = betterKnown;
            }
            old.Cancel();
            Timing("network_reset", start);
            Log("تغییر شبکه، بررسی دوبارهٔ دانلود");
        }

        // زمان مرحله‌ها در لاگ خود گوشی؛ بدون نشانی، نام سرور یا مشخصات کاربر.
        internal static void Timing(string phase, long start)
        {
#if ANDROID
            Android.Util.Log.Info("DerafshPerf", $"{phase} ms={Environment.TickCount64 - start}");
#endif
            // نمونه‌های دوره‌ای نه، فقط چیزهایی که موقع عوض شدن سرور یا اینترنت پیش می‌آید
            if (phase is "search" or "dead" or "switch_total" or "network_lookup" or "faster") Write($"{TimingMark}{phase} {Environment.TickCount64 - start}ms");
        }

        // آخرین رویدادهای نگهبان (ساعت، دلیل، سرور تازه)، برای «گزارش مشکل»: قطع شدن‌های گاه‌به‌گاه بدون این قابل بررسی نبود
        // (گزارش ۱۳ دسامبر ۲۰۲۶: «گاهی بعد از یه مدتی قطع می‌شه»). روی اندروید نگهبان توی سرویس VPN همین پروسه‌ست.
        // در فایل داخلی برنامه هم می‌ماند (فقط روی همین دستگاه): بعد از کرش یا بسته شدن برنامه، حافظه خالی بود و لاگ خود گوشی هم
        // حدود یک ساعت بیشتر نمی‌ماند.
        private const int MaxEvents = 400;
        private const string TimingMark = "· ";
        private static readonly object s_eventsLock = new();
        private static List<string>? s_events;
        private static string EventsPath => Path.Combine(FileSystem.AppDataDirectory, "guard_events.txt");
        private static List<string> Events
        {
            get
            {
                if (s_events != null) return s_events;
                try { if (File.Exists(EventsPath)) s_events = File.ReadAllLines(EventsPath).TakeLast(MaxEvents).ToList(); } catch { }
                return s_events ??= new();
            }
        }
        public static IReadOnlyList<string> AllEvents { get { lock (s_eventsLock) return Events.ToList(); } }
        public static IReadOnlyList<string> RecentEvents { get { lock (s_eventsLock) return Events.Where(e => !e.Contains(TimingMark)).TakeLast(20).ToList(); } }
        internal static void Log(string text) => Write(text);
        private static void Write(string text)
        {
            lock (s_eventsLock)
            {
                string line = $"{DateTime.Now:MM-dd HH:mm:ss} {text}";
                Events.Add(line);
                try
                {
                    if (Events.Count < MaxEvents * 2) { File.AppendAllText(EventsPath, line + "\n"); return; }
                    Events.RemoveRange(0, Events.Count - MaxEvents);
                    File.WriteAllLines(EventsPath, Events);
                }
                catch { }
            }
        }

        public event Action<Spare, string>? Switched;   // به این سرور رفت و جواب داد (دلیل)
        public event Action<string>? Lost;              // باید عوض می‌شد ولی سروری جواب نداد (نگهبان به کارش ادامه می‌ده)

        private readonly Func<bool>? _deviceOnline;   // اندروید: وای‌فای یا اینترنت موبایل وصل است (جدا از خود VPN)
        public ConnectionGuard(Func<Spare, Task<bool>> switchTo, Func<string?> currentLink, Func<(long down, long up)>? tunnelBytes = null, Func<bool>? deviceOnline = null)
        {
            _deviceOnline = deviceOnline;
            _switchTo = switchTo;
            _currentLink = currentLink;
            _tunnelBytes = tunnelBytes;
            _ = Task.Run(LoopAsync);
        }

        // جست‌وجوی «سرور بهتر برای ویدیو» که پشت سر هم نتیجه نمی‌دهد: دفعهٔ دوم ۵ دقیقه، بعد هر بار ۱۰ دقیقه آرام. لاگ گوشی (۲۴ دسامبر
        // ۲۰۲۶، همراه اول): همهٔ سرورها کند بودند و نگهبان هر دو دقیقه حدود یک دقیقه می‌گشت؛ فقط باتری و حجم مصرف می‌شد.
        // قطع کامل سرور (ReasonDown) و عوض شدن اینترنت منتظر این نمی‌مانند.
        internal static int QuietMinutes(int fruitless) => fruitless < 2 ? 0 : fruitless == 2 ? 5 : 10;
        internal static int VideoSearchRetrySeconds = 30;
        private volatile bool _switchedToWeak;   // آخرین تعویض به سروری بود که دانلود را رد نکرده بود

        private async Task LoopAsync()
        {
            var token = _cts.Token;
            var history = new List<(DateTime at, long down, long up)>();
            var now = DateTime.UtcNow;
            DateTime lastProbe = now, lastSpeed = now, lastUpkeep = now.AddSeconds(-105), lostAt = DateTime.MinValue;
            DateTime nextVideo = now.AddSeconds(15);
            DateTime lastVideoEnd = now, waitingSince = DateTime.MaxValue;
            DateTime lastActive = now;                   // آخرین باری که برنامه‌های کاربر از اتصال استفاده کردن
            bool firstVideo = true, failedTransfer = false;
            int slow = 0, videoFails = 0;
            var slowVideo = SlowVideo.None;
            DateTime nextFaster = now, quietUntil = DateTime.MinValue;
            int fruitless = 0;                           // جست‌وجوهای ویدیو که پشت سر هم چیزی پیدا نکردند
            void SearchFailed()
            {
                int minutes = QuietMinutes(++fruitless);
                if (minutes == 0) return;
                quietUntil = DateTime.UtcNow.AddMinutes(minutes);
                Log($"سرور بهتری نیست؛ جست‌وجوی بعدی {minutes} دقیقهٔ دیگر");
            }
            void SearchAgain() { fruitless = 0; quietUntil = DateTime.MinValue; }
            bool lost = false, networkChanged = false, offline = false;
            int routeTries = 0;
            DateTime nextRoute = DateTime.MinValue;
            var (network, work) = CurrentNetwork();
            string? link = _currentLink();
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return; }
                now = DateTime.UtcNow;
                if (network != Volatile.Read(ref _networkGeneration) || link != _currentLink())
                {
                    networkChanged = network != Volatile.Read(ref _networkGeneration);
                    if (networkChanged)
                    {
                        work.Dispose();
                        (network, work) = CurrentNetwork();
                    }
                    link = _currentLink();
                    history.Clear();
                    nextVideo = now.AddSeconds(networkChanged ? 1 : 3);
                    lastVideoEnd = now;
                    waitingSince = DateTime.MaxValue;
                    lastProbe = lastSpeed = now;
                    slow = videoFails = 0;
                    slowVideo = SlowVideo.None;
                    if (networkChanged) { nextFaster = now; routeTries = 4; nextRoute = now; }
                    // اینترنت تازه، یا سرور تازه‌ای که دانلودش تأیید شده
                    if (networkChanged || !_switchedToWeak) SearchAgain();
                    firstVideo = true;
                    lostAt = DateTime.MinValue;   // lost می‌ماند تا اولین جواب، و همان وقت پیغام قطعی برداشته می‌شود
                }

                // وای‌فای و اینترنت موبایل هر دو قطع‌اند: نه تست، نه جست‌وجو؛ فقط صبر. وقتی برگشت، سرور فعلی همان لحظه بررسی می‌شود
                if (_deviceOnline != null && !_deviceOnline())
                {
                    if (!offline)
                    {
                        offline = true;
                        Log("اینترنت دستگاه قطع شد");
                        Lost?.Invoke(ReasonOffline);
                    }
                    continue;
                }
                if (offline)
                {
                    offline = false;
                    Log("اینترنت دستگاه برگشت");
                    NetworkChanged(_betterKnown);
                    Lost?.Invoke(ReasonBack);
                    continue;
                }

                if (routeTries > 0 && now >= nextRoute)
                {
                    routeTries = await RefreshRouteAsync(link, network) ? 0 : routeTries - 1;
                    nextRoute = DateTime.UtcNow.AddSeconds(8);
                }

                // ترافیک خود کاربر (فقط اندروید معلومه): ۳ ثانیه‌ی اخیر، ۱۰ تا ۴ ثانیه پیش، و یه دقیقه‌ی اخیر
                bool stats = _tunnelBytes != null, flowing = false, active = true, waiting = false, dropped = false, starved = false;
                double trickle = 0;
                if (stats)
                {
                    var (d, u) = _tunnelBytes!();
                    history.Add((now, d, u));
                    history.RemoveAll(x => now - x.at > TimeSpan.FromSeconds(61));
                    double Rate(int fromAgo, int toAgo, bool down)
                    {
                        var a = At(history, now, fromAgo);
                        var b = At(history, now, toAgo);
                        double secs = (b.at - a.at).TotalSeconds;
                        return secs < 0.5 ? 0 : ((down ? b.down - a.down : b.up - a.up) / 1024.0 / secs);
                    }
                    double down3 = Rate(3, 0, true), up3 = Rate(3, 0, false);
                    flowing = down3 >= FlowingSpeed;
                    if (flowing) Interlocked.Exchange(ref _busyUntil, Environment.TickCount64 + 6000);
                    active = d - history[0].down >= 100 * 1024;
                    // برنامه‌ها می‌فرستن (درخواست، اتصال تازه) ولی چیزی برنمی‌گرده
                    waiting = history.Count >= 4 && up3 >= 0.3 && down3 < 1;
                    starved = history.Count >= 10 && up3 >= 0.3 && Starved(d - history[0].down, u - history[0].up, Rate(10, 0, true), Rate(10, 0, false));
                    // داشت تند می‌اومد و یهو هیچی (ویدیو ایستاد؛ یا بافرش پر شد، که یه درخواست کوچک ضرری نداره)
                    dropped = history.Count >= 10 && Rate(10, 4, true) >= FlowingSpeed && down3 < 1;
                    trickle = Rate(20, 0, true);
                }

                bool pinned = Pinned;
                if (_betterKnown && network == Volatile.Read(ref _networkGeneration))
                {
                    _betterKnown = false;
                    if (!pinned)
                    {
                        // سرور فعلی هم‌زمان با جست‌وجو امتحان می‌شود. تست روی گوشی (۲۲ دسامبر ۲۰۲۶، همراه اول): جست‌وجوی اول بعد از ۸٫۸
                        // ثانیه چیزی پیدا نکرد و ۵ ثانیهٔ دیگر هم فقط صرف انتظار برای جواب سرور قبلی شد.
                        long? sent = stats ? history[^1].down : null;
                        var currentAnswers = AnswersAsync(4, work.Token);
                        if (await SwitchToNextAsync(ReasonNetwork)) continue;
                        bool answers = await currentAnswers;
                        if (network != Volatile.Read(ref _networkGeneration)) continue;
                        if (!answers)
                        {
                            networkChanged = false;
                            nextVideo = DateTime.UtcNow.AddSeconds(await SwitchToNextAsync(ReasonVideo, before: sent) ? 120 : 30);
                            lastVideoEnd = DateTime.UtcNow;
                            continue;
                        }
                    }
                    // سرور فعلی جواب می‌دهد: بررسی معمول دانلودش (پایین) ادامه می‌دهد
                    if (network != Volatile.Read(ref _networkGeneration)) continue;
                }
                if (pinned) videoFails = 0;
                if (_startupVerified)
                {
                    _startupVerified = false;
                    if (firstVideo && network == 0 && videoFails == 0)
                    {
                        firstVideo = false;
                        lastVideoEnd = now;
                        nextVideo = now.AddSeconds(120);
                    }
                }
                long? before = stats ? history[^1].down : null;
                long trafficStart = Environment.TickCount64;
                bool Recovered() => network != Volatile.Read(ref _networkGeneration) || link != _currentLink()
                    || token.IsCancellationRequested || TrafficResumed(before);
                // بیکار (هیچ برنامه‌ای اتصال رو لازم نداره، مثلاً گوشی توی جیب): بعد از ۳ دقیقه فقط هر ۵ دقیقه یه درخواست. هر درخواست رادیوی
                // موبایل رو چند ثانیه بیدار نگه می‌داره؛ قبلاً هر ۳۰ ثانیه، که روی اینترنت موبایل باتری رو می‌خورد. وقتی برنامه‌ای چیزی
                // بخواد و جواب نیاد (waiting)، مثل قبل همون لحظه درخواست می‌ره.
                if (active) lastActive = now;
                double probeEvery = active ? 10 : (now - lastActive).TotalMinutes < 3 ? 30 : 300;
                if (flowing)
                {
                    lastProbe = now;
                    if (videoFails > 0)
                    {
                        videoFails = 0;
                        nextVideo = now.AddSeconds(120);
                    }
                    if (lost) Lost?.Invoke(pinned ? ReasonPinnedBack : ReasonBack);
                    lost = false;
                    SearchAgain();   // سرعت برگشت
                }
                bool quiet = now < quietUntil;
                if (!waiting && !starved) waitingSince = DateTime.MaxValue;
                else if (waitingSince == DateTime.MaxValue) waitingSince = now;
                // بعد از یک دانلود فعال، چند ثانیه درخواست بی‌پاسخ ارزش بررسی زودتر را دارد.
                bool videoDue = !pinned && !flowing && !quiet && _switchLock.CurrentCount > 0 &&
                    ShouldCheckVideo(now, nextVideo, lastVideoEnd, waitingSince, active, firstVideo, videoFails);
                if (videoFails > 0 && !videoDue) continue;
                bool due = (now - lastProbe).TotalSeconds >= probeEvery;
                bool urgent = (waiting || dropped) && (now - lastProbe).TotalSeconds >= 4;
                if (!flowing && (due || urgent) && videoFails == 0)
                {
                    lastProbe = now;
                    bool answers = await ProbeAsync(5, token: work.Token) || await ProbeAsync(4, alternate: true, token: work.Token);
                    if (Recovered()) continue;
                    if (pinned)
                    {
                        // سرور انتخابی کاربر: فقط خبر، یه بار وقتی جواب نمی‌ده و یه بار وقتی دوباره جواب داد
                        if (answers == lost)
                        {
                            Log(answers ? "سرور انتخابی دوباره جواب داد" : "سرور انتخابی جواب نداد");
                            Lost?.Invoke(answers ? ReasonPinnedBack : ReasonPinned);
                        }
                        lost = !answers;
                        continue;
                    }
                    if (!answers)
                    {
                        // سرور جواب نمی‌ده؛ اگه دفعه‌ی قبل هیچ سروری پیدا نشد، هر ۲۰ ثانیه دوباره
                        if (!lost || (now - lostAt).TotalSeconds >= 20)
                        {
                            lost = !await SwitchToNextAsync(ReasonDown, before: before);
                            lostAt = DateTime.UtcNow;
                            slow = 0;
                        }
                        continue;
                    }
                    if (lost) Lost?.Invoke(ReasonBack);
                    lost = false;
                }
                // سرور انتخابی کاربر: نه تست ویدیو و سرعت (که فقط برای عوض کردن بودن)، نه زاپاس
                if (pinned) continue;

                // مکث بین قطعه‌های ویدیو عادی است. پس از تغییر شبکه یا توقف همراه با درخواست، خود دانلود را بررسی کن.
                if (videoDue)
                {
                    nextVideo = now.AddSeconds(120);
                    firstVideo = false;
                    bool afterChange = networkChanged;
                    networkChanged = false;   // فقط برای اولین بررسی بعد از عوض شدن اینترنت
                    // در بررسی دوم ظرفیت، فایل کوچک اشتراک را دوباره ملاک قرار نده.
                    if (slowVideo == SlowVideo.Small && (now - lastVideoEnd).TotalSeconds > 30) slowVideo = SlowVideo.None;
                    bool independent = UseIndependentVideoSample(slowVideo, videoFails, failedTransfer);
                    var (download, youtube, speed, fullSample) = afterChange && !await AnswersAsync(4, work.Token)
                        ? (false, false, 0, false)
                        : await CheckVideoAsync(videoFails > 0, work.Token, independent);
                    // اگر خود نمونهٔ مستقل در دسترس نبود، تأیید قطعی را با مسیر معمول انجام بده.
                    failedTransfer = !download && !independent;
                    bool ok = download && youtube;
                    bool recovered = Recovered();
                    if (!ok || recovered) slowVideo = SlowVideo.None;
                    if (videoFails == 0 && independent && !download && !recovered)
                        nextFaster = DateTime.UtcNow.AddMinutes(3);
                    lastVideoEnd = DateTime.UtcNow;
                    waitingSince = DateTime.MaxValue;
                    if (ok || recovered)
                    {
                        videoFails = 0;
                        lastProbe = DateTime.UtcNow;
                        if (ok && lost) Lost?.Invoke(ReasonBack);
                        if (ok) { lost = false; SearchAgain(); }
                        // سالم ولی کند. تست روی گوشی (۲۲ دسامبر ۲۰۲۶، وای‌فای): سروری با ۵۰ تا ۱۲۰ کیلوبایت بر ثانیه همیشه این بررسی را رد
                        // می‌کرد و ویدیوهای اینستاگرام پشت سر هم می‌ایستادند. دو نمونهٔ کند موقع تماشا: دنبال سرور واقعاً سریع‌تر بگرد.
                        if (ok && stats && !recovered && DateTime.UtcNow >= nextFaster)
                        {
                            // دانلود خود کاربر در همین مدت هم جزو ظرفیت سرور است
                            double seconds = Math.Max(0.1, (Environment.TickCount64 - trafficStart) / 1000.0);
                            int capacity = speed + (int)((_tunnelBytes!().down - before!.Value) / 1024.0 / seconds);
                            bool watching = LooksLikeVideo(history[^1].down - history[0].down, history[^1].up - history[0].up);
                            slowVideo = RecordVideoSpeed(slowVideo, watching, capacity, fullSample);
                            if (slowVideo != SlowVideo.None)
                            {
                                if (slowVideo != SlowVideo.Confirmed) nextVideo = DateTime.UtcNow.AddSeconds(10);
                                else
                                {
                                    slowVideo = SlowVideo.None;
                                    // هیچ‌کدام سریع‌تر نبود: شاید خود اینترنت کند است؛ پهنای باند کاربر را با تست پشت سر هم نگیر
                                    nextFaster = DateTime.UtcNow.AddMinutes(await SwitchToFasterAsync(capacity) ? 3 : 8);
                                }
                            }
                        }
                    }
                    // درست بعد از عوض شدن اینترنت، یک دانلود گیرکرده کافی است: سرور قبلی برای اینترنت قبلی انتخاب شده بود، و جایگزین
                    // تا دانلودش تأیید نشود موتور عوض نمی‌شود. بررسی دوم (تا ۸ ثانیه) فقط ویدیو را بیشتر معطل می‌کرد.
                    else if (++videoFails >= 2 || (afterChange && !download))
                    {
                        videoFails = 0;
                        if (!await SwitchToNextAsync(ReasonVideo, before: before))
                        {
                            SearchFailed();
                            if (active && !download)
                            {
                                firstVideo = true;
                                nextVideo = DateTime.UtcNow.AddSeconds(VideoSearchRetrySeconds);
                            }
                        }
                    }
                    // در فاصلهٔ دو نمونه، تست سرعت یا جست‌وجوی زاپاس شروع نکن.
                    else nextVideo = lastVideoEnd.AddSeconds(VideoRetrySeconds);
                    continue;
                }

                // زاپاس‌ها: هر ۲ دقیقه، و تا وقتی کمتر از دوتا آماده‌ست هر ۴۵ ثانیه؛ گوشی بیکار نه
                if (active && !Busy && _upkeep.IsCompleted && (now - lastUpkeep).TotalSeconds >= (ReadyCount >= 2 || quiet ? 120 : 45))
                {
                    lastUpkeep = now;
                    _upkeep = Task.Run(() => RefreshReadyAsync(token));   // کنار، تا تشخیص قطعی معطل نشه
                }

                // کندی: اندروید وقتی دانلود کاربر قطره‌قطره می‌آد؛ ویندوز (آمار نداره) هر ۲ دقیقه
                bool checkSpeed = stats ? trickle is >= 5 and < 60 && (now - lastSpeed).TotalSeconds >= 30
                                        : (now - lastSpeed).TotalSeconds >= 120;
                if (!checkSpeed || Busy || quiet) continue;
                lastSpeed = now;
                int kbps = await MeasureSpeedAsync(XrayProc.OwnPort, maxSeconds: 5, maxBytes: 200_000, token: work.Token);
                if (kbps >= MainPage.OkSpeed || Recovered()) { slow = 0; continue; }
                if (++slow < 2) continue;
                slow = 0;
                // دو بار پشت سر هم کندتر از چیزی که ویدیو لازم داره: فقط اگه زاپاسی آماده‌ست که روی این اینترنت سریع‌تر بوده
                int need = Math.Max(kbps * 2, MainPage.VideoSpeed);
                if (Ready().Any(x => x.Speed >= need))
                    await SwitchToNextAsync(ReasonSlow, accept: x => x.Speed >= need, before: before);
                // تقریباً ایستاده و زاپاس سریعی هم آماده نیست: قبلاً همین‌جا می‌موند. جایگزین باید اول دانلود ویدیو رو رد کنه
                else if (kbps < CrawlSpeed && !await SwitchToNextAsync(ReasonVideo, before: before))
                    SearchFailed();
            }
        }

        // دو مقصد با هم؛ هر کدام جواب داد کافی است
        private static async Task<bool> AnswersAsync(int seconds, CancellationToken token)
        {
            long start = Environment.TickCount64;
            using var probes = CancellationTokenSource.CreateLinkedTokenSource(token);
            var first = ProbeAsync(seconds, token: probes.Token);
            var second = ProbeAsync(seconds, alternate: true, token: probes.Token);
            bool ok = await await Task.WhenAny(first, second) || (await first || await second);
            probes.Cancel();
            Timing(ok ? "alive" : "dead", start);
            return ok;
        }

        private const int VideoMinimum = 400_000;   // بایت: این‌قدر در ۸ ثانیه یعنی سرور ویدیو را رد می‌کند (ولی شاید کند)
        private const int CrawlSpeed = 30;   // KB/s: نصف کمترین سرعت قابل قبول
        internal const int VideoRetrySeconds = 2;
        internal static int SampleKiBps(long bytes, long elapsedMs) =>
            (int)(bytes * 1000.0 / 1024 / Math.Max(1, elapsedMs));

        internal enum SlowVideo { None, Small, Full, Confirmed }

        internal static bool UseIndependentVideoSample(SlowVideo previous, int failures, bool failedTransfer) =>
            failures > 0 ? failedTransfer : previous == SlowVideo.Small;

        // نمونهٔ کوچک برای بررسی زنده بودن کافی است. فقط قطعهٔ کامل می‌تواند کندی را تأیید کند.
        internal static SlowVideo RecordVideoSpeed(SlowVideo previous, bool watching, int capacity, bool fullSample)
        {
            if (!watching || capacity >= MainPage.VideoSpeed) return SlowVideo.None;
            if (!fullSample) return SlowVideo.Small;
            return previous == SlowVideo.None ? SlowVideo.Full : SlowVideo.Confirmed;
        }

        // دانلود واقعی، و همزمان googlevideo: سروری که فقط یوتیوب را بسته دانلود را رد می‌کند ولی ویدیوی یوتیوب پخش نمی‌شود.
        internal static async Task<(bool download, bool youtube, int speed, bool fullSample)> CheckVideoAsync(bool confirm, CancellationToken token, bool independent = false)
        {
            long start = Environment.TickCount64;
            using var check = CancellationTokenSource.CreateLinkedTokenSource(token);
            var youtube = YouTubeOkAsync(check.Token);
            // پس از شکست دانلود روی مسیر فعلی، همان مقصد را برای بار دوم تکرار نکن.
            // تأیید خرابی مهلت کامل دارد: روی گوشی (۲۹ دسامبر ۲۰۲۶، همراه اول) ۴ قطعه از ۱۹ تا بعد از ۶ تا ۸ ثانیه سالم رسیدند.
            long bytes = independent
                ? await RetryBurstAsync(XrayProc.OwnPort, VideoMinimum, start, confirm ? 8 : 5, token)
                : await VerifiedBytesAsync(XrayProc.OwnPort, true, token, watchStall: !confirm);
            bool download = bytes > 0;
            if (!download) check.Cancel();
            // حجم واقعی نمونه با احتساب تأخیر شروع و انتظار برای مقصد اول
            int speed = SampleKiBps(bytes, Environment.TickCount64 - start);
            Timing(confirm ? "confirm" : "sample", start);
            return (download, download && await youtube, speed, bytes >= VideoMinimum);
        }

        internal static async Task<bool> YouTubeOkAsync(CancellationToken token)
        {
            try
            {
                using var client = XrayProc.SocksClient(XrayProc.OwnPort, TimeSpan.FromSeconds(8));
                using var res = await client.GetAsync(ServerProbe.VideoUrl, token);
                return res.StatusCode == System.Net.HttpStatusCode.NoContent;
            }
            catch { return false; }
        }

        internal static bool ShouldCheckVideo(DateTime now, DateTime next, DateTime lastEnd, DateTime waitingSince,
                                               bool active, bool first, int failures)
        {
            if (first || failures > 0) return now >= next;
            if (waitingSince > now) return false;
            return now >= next || (active && (now - waitingSince).TotalSeconds >= 4 &&
                                  (now - lastEnd).TotalSeconds >= 30);
        }

        private static (DateTime at, long down, long up) At(List<(DateTime at, long down, long up)> h, DateTime now, int secondsAgo)
        {
            for (int i = h.Count - 1; i >= 0; i--) if ((now - h[i].at).TotalSeconds >= secondsAgo - 0.2) return h[i];
            return h[0];
        }

        // کانفیگ سروری که الان وصله؛ بعد از هر تعویض موفق، کانفیگ سرور تازه اینجا کپی می‌شه
        public static string CurrentConfigPath => Path.Combine(XrayProc.WorkDir, "config.json");

        // چند پاسخ ناقص ۴۸ کیلوبایتی در طول یک جست‌وجوی طولانی به معنی برگشت سرعت نیست.
        private bool TrafficResumed(long? before) =>
            before.HasValue && _tunnelBytes != null && _tunnelBytes().down - before.Value >= 128 * 1024;

        // تماشای ویدیو در یک دقیقهٔ اخیر: دانلود زیاد و خیلی بیشتر از آپلود. تماس صوتی و تصویری نه، چون تعویض سرور قطعش می‌کند
        internal static bool LooksLikeVideo(long down, long up) => down >= 1_000_000 && down > up * 3;

        // ویدیو می‌آمد و حالا ده ثانیه است فقط چند کیلوبایت می‌رسد، با اینکه برنامه‌ها هنوز می‌خواهند. قبلاً دیده نمی‌شد: نه «هیچ» بود
        // (waiting) و نه آن‌قدر که کندی حساب شود. فقط باعث یک نمونهٔ دانلود می‌شود؛ تعویض مثل قبل دو نمونهٔ ناموفق می‌خواهد
        internal static bool Starved(long down, long up, double down10, double up10) => LooksLikeVideo(down, up) && down10 < 5 && up10 >= 0.3;

        // سرور فعلی سالم ولی برای ویدیو کند است: چند سرور که قبلاً سریع بودند یکی‌یکی اندازه گرفته می‌شوند و فقط اگر یکی همین حالا
        // دست‌کم یک و نیم برابر سریع‌تر بود، عوض می‌شود.
        internal async Task<bool> SwitchToFasterAsync(int current)
        {
            var (network, work) = CurrentNetwork();
            using var _ = work;
            int need = Math.Max(MainPage.VideoSpeed, current * 3 / 2);
            var fast = Candidates(8, new HashSet<string>(), includeReady: true).Where(c => c.Speed >= need)
                       .OrderByDescending(c => c.Speed).Take(3).ToList();
            if (fast.Count == 0) return false;
            long start = Environment.TickCount64;
            var measured = await ServerProbe.MeasureManyAsync(fast.Select(c => c.Link).ToList(), work.Token, concurrentDownloads: 1);
            Timing("faster", start);
            if (work.IsCancellationRequested || network != Volatile.Read(ref _networkGeneration)) return false;
            var best = measured.Where(m => m.Value.youtube && m.Value.speed >= need).OrderByDescending(m => m.Value.speed).Select(m => m.Key).FirstOrDefault();
            return best != null && await SwitchToNextAsync(ReasonSlow, accept: c => c.Link == best);
        }

        // کانفیگ سرور فعلی برای اینترنت قبلی ساخته شده: راه باز کلودفلر (OpenRoute) فقط مال همراه اول است. ۲۴ دسامبر ۲۰۲۶: سرور
        // شخصی که روی همراه اول وصل شده بود، با رفتن به وای‌فای دیگر جواب نداد. همان سرور با مسیر این اینترنت دوباره راه می‌افتد.
        // false یعنی مسیر لازم هنوز پیدا نشد (اینترنت تازه جا نیفتاده)؛ چند ثانیه بعد دوباره
        internal async Task<bool> RefreshRouteAsync(string? link, int network)
        {
            const string mark = "\"dialMode\"";
            if (string.IsNullOrEmpty(link) || WarpRoute.IsWarp(link) || !File.Exists(CurrentConfigPath)) return true;
            if (!await _switchLock.WaitAsync(0)) return false;
            try
            {
                string fresh = await SessionConfig.BuildAsync(link, XrayProc.SessionPort);
                bool has = fresh.Contains(mark), had = (await File.ReadAllTextAsync(CurrentConfigPath)).Contains(mark);
                if (network != Volatile.Read(ref _networkGeneration) || link != _currentLink() || _cts.IsCancellationRequested) return true;
                if (has == had) return has || !OpenRoute.Needed;
                string path = Path.Combine(XrayProc.WorkDir, $"spare_{++_fileGen % 3}.json");
                await File.WriteAllTextAsync(path, fresh);
                // کاربر در این فاصله سرور دیگری انتخاب کرده یا قطع کرده: موتور و کانفیگ مال انتخاب تازه‌اند، دست نخورند
                bool Changed() => link != _currentLink() || _cts.IsCancellationRequested;
                if (Changed()) return true;
                bool switched = await _switchTo(new Spare("", link, path));
                if (Changed()) return true;
                if (!switched)
                {
                    await _switchTo(new Spare("", link, CurrentConfigPath));
                    return false;
                }
                File.Copy(path, CurrentConfigPath, overwrite: true);
                Log("مسیر سرور فعلی برای این اینترنت عوض شد");
                return true;
            }
            catch { return false; }
            finally { _switchLock.Release(); }
        }

        // تا قبل از اولین تعویض، ترافیک تونل همچنان متعلق به سرور قبلی است.
        public async Task<bool> SwitchToNextAsync(string reason, Func<Candidate, bool>? accept = null, long? before = null)
        {
            if (!await _switchLock.WaitAsync(0)) return false;   // همین الان داره عوض می‌کنه
            try
            {
                var tried = new HashSet<string>();
                bool engineChanged = false;
                var (network, work) = CurrentNetwork();
                using var _ = work;
                bool NetworkGone() => network != Volatile.Read(ref _networkGeneration);
                long started = Environment.TickCount64;
                bool KeepCurrent()
                {
                    if (engineChanged) return false;
                    if (NetworkGone()) return true;
                    if (reason == ReasonManual) return false;
                    if (Pinned) return true;
                    if (!before.HasValue || _tunnelBytes == null) return false;
                    long elapsed = Environment.TickCount64 - started;
                    return _tunnelBytes().down - before.Value >= Math.Max(128 * 1024, elapsed * FlowingSpeed * 1024 / 1000);
                }
                var answered = new Dictionary<string, int>();   // جواب دادند ولی دانلود را رد نکردند (پینگ)
                Candidate? weak = null;   // جواب داد ولی دانلود رو رد نکرد؛ اگه هیچ سرور بهتری نبود، همین (بهتر از بی‌سرور)
                int rounds = reason == ReasonDown ? 6 : reason is ReasonManual or ReasonVideo ? 3 : 1;
                bool video = reason is ReasonVideo or ReasonNetwork;
                for (int round = 0; round < rounds && !_cts.IsCancellationRequested; round++)
                {
                    // دو دور گشت و فقط سرور کند پیدا شد: بیشتر معطل نمان. تست روی گوشی (۲۳ دسامبر ۲۰۲۶، همراه اول): همهٔ سرورهای زنده ۴ تا
                    // ۱۰ کیلوبایت بر ثانیه بودند، هیچ‌کدام پذیرفته نشد و اتصال بیش از ۸ دقیقه روی سرور مرده ماند.
                    if (round >= 2 && weak != null) break;
                    var batch = Candidates(8, tried, includeReady: true);
                    if (accept != null) batch = batch.Where(accept).ToList();
                    if (batch.Count == 0) break;
                    // دستی هم مثل قطعی: با اولین سرور سالم برو. ۲۵ دسامبر ۲۰۲۶ روی همراه اول «تعویض سرور» ۲۱ ثانیه طول کشید،
                    // ۱۶ ثانیه‌اش انتظار برای تست کامل هر ۸ سرور بود
                    bool urgent = video || reason is ReasonDown or ReasonManual;
                    if (round == 0 && urgent)
                    {
                        var fast = batch.Where(c => c.Speed >= MainPage.OkSpeed)
                                        .OrderByDescending(c => c.Speed).Take(4).ToList();
                        if (fast.Count > 0) batch = fast;
                    }
                    foreach (var c in batch) tried.Add(c.Link);
                    long search = Environment.TickCount64;
                    var alive = await ServerProbe.TestManyAsync(batch.Select(c => c.Link).ToList(), 6, work.Token,
                                                                verifyDownload: true, videoDownload: video, firstVerified: urgent,
                                                                fullSample: reason == ReasonVideo && round == 0,
                                                                onWeak: (link, ping) => { lock (answered) answered[link] = ping; });
                    Timing("search", search);
                    if (_cts.IsCancellationRequested) return false;
                    if (KeepCurrent()) return true;
                    if (NetworkGone()) break;   // موتور قبلاً عوض شده: به کانفیگ قبلی برگرد؛ حلقهٔ نگهبان روی اینترنت تازه از نو می‌گردد
                    if (reason == ReasonDown && weak == null)
                        lock (answered) weak = batch.Where(c => answered.ContainsKey(c.Link)).OrderBy(c => answered[c.Link]).FirstOrDefault();
                    // هیچ‌کدوم جواب نداد: شاید اینترنت خود دستگاه قطعه، نه سرورها؛ اون‌وقت مرده حساب نمی‌شن
                    if (alive.Count == 0 && weak == null && batch.Count >= 3 && !await InternetUpAsync())
                    {
                        if (_cts.IsCancellationRequested) return false;
                        if (engineChanged && File.Exists(CurrentConfigPath)) try { await _switchTo(new Spare("", "", CurrentConfigPath)); } catch { }
                        Log($"{reason}: اینترنت خود دستگاه قطع بود");
                        Lost?.Invoke(ReasonOffline);
                        return false;
                    }
                    // اگر با اولین موفقیت برگشتیم، بقیه شاید هنوز در صف بوده‌اند.
                    if (urgent && alive.Count > 0)
                    {
                        foreach (var c in batch) if (!alive.ContainsKey(c.Link)) tried.Remove(c.Link);
                    }
                    else lock (answered) MarkDead(batch.Where(c => !alive.ContainsKey(c.Link) && !answered.ContainsKey(c.Link)));
                    // نتیجهٔ دانلود روی پورت آزمایشی، پیش از بستن موتور فعلی.
                    var order = batch.Where(c => alive.ContainsKey(c.Link))
                                     .OrderByDescending(c => alive[c.Link].video)
                                     .ThenBy(c => MainPage.SpeedBucket(c.Speed)).ToList();
                    foreach (var c in order)
                    {
                        if (_cts.IsCancellationRequested) return false;
                        if (WarpRoute.IsWarp(c.Link) && WarpRoute.Link == null) continue;   // وسط جست‌وجو خاموش شد
                        string path = Path.Combine(XrayProc.WorkDir, $"spare_{++_fileGen % 3}.json");
                        try
                        {
                            await File.WriteAllTextAsync(path, await SessionConfig.BuildAsync(c.Link, XrayProc.SessionPort));
                            var spare = new Spare(c.Name, c.Link, path, c.Speed);
                            if (_cts.IsCancellationRequested) return false;
                            if (KeepCurrent()) return true;
                            engineChanged = true;
                            long engineStart = Environment.TickCount64;
                            bool running = await _switchTo(spare);
                            Timing("engine", engineStart);
                            if (running && !work.IsCancellationRequested)
                            {
                                long verifyStart = Environment.TickCount64;
                                var (aliveNow, downloaded) = await VerifySwitchAsync(work.Token);
                                Timing("verify", verifyStart);
                                if (NetworkGone() || _cts.IsCancellationRequested) break;
                                if (aliveNow && downloaded)
                                {
                                    Commit(spare, path, c, slow: false);
                                    return true;
                                }
                                if (aliveNow)
                                {
                                    if (reason == ReasonDown) weak ??= c;
                                    continue;
                                }
                            }
                        }
                        catch { }
                        if (NetworkGone()) break;
                        MarkDead(new[] { c });
                    }
                }
                // هیچ‌کدوم دانلود رو رد نکرد (شاید فیلتر همه‌ی دانلودهای طولانی رو می‌بنده): اولین سروری که دست‌کم جواب داد
                if (weak != null && !_cts.IsCancellationRequested && KeepCurrent()) return true;   // در این فاصله ترافیک کاربر برگشت
                if (_cts.IsCancellationRequested) return false;
                if (weak != null && !NetworkGone())
                {
                    try
                    {
                        string path = Path.Combine(XrayProc.WorkDir, $"spare_{++_fileGen % 3}.json");
                        await File.WriteAllTextAsync(path, await SessionConfig.BuildAsync(weak.Link, XrayProc.SessionPort));
                        var spare = new Spare(weak.Name, weak.Link, path, weak.Speed);
                        if (await _switchTo(spare) && (await ProbeAsync(6) || await ProbeAsync(6, alternate: true)) && !_cts.IsCancellationRequested)
                        {
                            Commit(spare, path, weak, slow: true);
                            return true;
                        }
                    }
                    catch { }
                }
                if (engineChanged && !_cts.IsCancellationRequested && File.Exists(CurrentConfigPath))
                    try { await _switchTo(new Spare("", "", CurrentConfigPath)); } catch { }
                if (NetworkGone() || reason == ReasonNetwork) return false;
                Log($"{reason}: سرور سالم دیگری پیدا نشد ({tried.Count} تست شد)");
                Lost?.Invoke(reason);
                return false;

                void Commit(Spare spare, string path, Candidate c, bool slow)
                {
                    _switchedToWeak = slow;
                    Timing("switch_total", started);
                    try { File.Copy(path, CurrentConfigPath, overwrite: true); } catch { }
                    lock (_readyLock) _ready = _ready.Where(x => x.Link != c.Link).ToList();
                    Log($"{reason}: رفت به {spare.Name}");
                    Switched?.Invoke(spare, reason);
                }
            }
            finally { _switchLock.Release(); }
        }

        // زمان تقریبی دریافت یک قطعهٔ ۲۵۶ کیلوبایتی با احتساب تأخیر اتصال.
        // در گروه سرعت یکسان، پینگ خوب به‌تنهایی نباید بر دانلود چند برابر سریع‌تر غلبه کند.
        internal static int SegmentCostMs(int ping, int speed) =>
            ping + (speed > 0 ? 256_000 / speed : 256_000 / MainPage.OkSpeed);

        // بعد از تعویض هر دو شرط لازم‌اند. منتظر پایان درخواست کوچک برای شروع دانلود نمان.
        internal static async Task<(bool alive, bool downloaded)> VerifySwitchAsync(CancellationToken token)
        {
            using var work = CancellationTokenSource.CreateLinkedTokenSource(token);
            var alive = AnswersAsync(6, work.Token);
            var download = DownloadOkAsync(XrayProc.OwnPort, false, work.Token, watchStall: true);
            bool ok = await alive;
            if (!ok) work.Cancel();
            bool downloaded = await download;
            return (ok && !token.IsCancellationRequested, downloaded && !token.IsCancellationRequested);
        }

        private const string FallbackUrl = "https://cdn.jsdelivr.net/gh/Mehinator/Derafsh@main/derafsh_sub.txt";
        // نمونهٔ مستقل برای تأیید دانلود، با همان حداقل حجم آزمون اصلی.
        private const string SampleUrl = "https://raw.githubusercontent.com/Mehinator/Derafsh/ea9914dc70c13b43d674e892f6e4307578165600/Derafsh.Client/Resources/Images/opening_relief.png";
        private static bool ShortBurst(long bytes) => bytes is >= 16_000 and < 96_000;

        private static async Task<long> RetryBurstAsync(int port, int target, long start, int seconds, CancellationToken token)
        {
            long remaining = seconds * 1000L - (Environment.TickCount64 - start);
            if (remaining < 1000 || token.IsCancellationRequested || target > 680_564) return 0;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter((int)remaining);
            long retry = Environment.TickCount64;
            long got = await DownloadBytesAsync(port, SampleUrl, seconds, limit.Token, target, watchStall: true);
            bool ok = got >= target && !limit.IsCancellationRequested;
            Timing(ok ? "alternate_ok" : "alternate_failed", retry);
            return ok ? got : 0;
        }

        internal static async Task<bool> DownloadOkAsync(int port, bool video, CancellationToken token, bool watchStall = false)
            => await VerifiedBytesAsync(port, video, token, watchStall) > 0;

        internal static async Task<long> VerifiedBytesAsync(int port, bool video, CancellationToken token, bool watchStall = false, bool fullSample = false)
        {
            int seconds = fullSample ? 5 : video ? 8 : 6, size = video ? 600_000 : 200_000;
            int minimum = video ? VideoMinimum : 150_000;
            long start = Environment.TickCount64;
            long got = await DownloadBytesAsync(port, "https://speed.cloudflare.com/__down?bytes=" + size, seconds, token, minimum, watchStall: watchStall, stallMs: fullSample ? 1600 : 3000);
            if (got >= minimum) return token.IsCancellationRequested ? 0 : got;
            // فایل اشتراک به تنهایی برای انتخاب سرور تازه برای پخش کافی نیست.
            if (fullSample) return await RetryBurstAsync(port, minimum, start, seconds, token);
            if (ShortBurst(got)) return await RetryBurstAsync(port, minimum, start, seconds, token);
            // فایل اشتراک حدود ۱۴۵ کیلوبایت است. فقط دریافت کامل آن را جایگزین تست ناموفق کلادفلر کن.
            if (token.IsCancellationRequested || got > 0) return 0;
            long remaining = seconds * 1000L - (Environment.TickCount64 - start);
            if (remaining < 1000) return 0;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter((int)remaining);
            long fallback = await DownloadBytesAsync(port, FallbackUrl, seconds, budget.Token, requireComplete: true);
            return fallback >= 96_000 && !budget.IsCancellationRequested ? fallback : 0;
        }

        // زاپاس‌های آماده: ۶ تای بعدی صف با هم تست می‌شن؛ سالم‌ها (حداکثر سه‌تا) آماده می‌مونن، مرده‌ها ۱۰ دقیقه کنار می‌رن
        private async Task RefreshReadyAsync(CancellationToken token)
        {
            if (_switchLock.CurrentCount == 0) return;
            try
            {
                var (network, work) = CurrentNetwork();
                using var _ = work;
                var batch = Candidates(6, new HashSet<string>(), includeReady: false);
                var alive = batch.Count == 0 ? new() : await ServerProbe.TestManyAsync(batch.Select(c => c.Link).ToList(), 6, work.Token);
                if (network != Volatile.Read(ref _networkGeneration) || token.IsCancellationRequested) return;
                if (alive.Count > 0) MarkDead(batch.Where(c => !alive.ContainsKey(c.Link)));   // هیچ‌کدوم: شاید اینترنت قطعه
                lock (_readyLock) _ready = batch.Where(c => alive.ContainsKey(c.Link)).OrderByDescending(c => alive[c.Link].video).Take(3).ToList();
            }
            catch { }
        }

        private List<Candidate> Ready() { lock (_readyLock) return _ready.ToList(); }
        private int ReadyCount { get { lock (_readyLock) return _ready.Count; } }

        // اینترنت خود دستگاه (بدون VPN و پروکسی) وصله؟ یه سایت ایرانی یا کلادفلر جواب بده، با هر کدی
        internal static async Task<bool> InternetUpAsync()
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(6) };
            var tries = new[] { "https://www.digikala.com/", "https://www.aparat.com/", "http://cp.cloudflare.com/generate_204" }.Select(async url =>
            {
                try { using var res = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead); return true; }
                catch { return false; }
            }).ToList();
            while (tries.Count > 0)
            {
                var done = await Task.WhenAny(tries);
                if (await done) return true;
                tries.Remove(done);
            }
            return false;
        }

        // صف: زاپاس‌های آماده، سالم‌های این اینترنت (pool.json، به ترتیب صفحه)، بعد بقیه‌ی لیست آنلاین با همون مکان انتخابی.
        // سرور فعلی، سرورهای اخیراً مرده و کانفیگ‌های همون آدرسِ سرور فعلی کنار می‌رن؛ توی هر دسته از هر آدرس یکی.
        private List<Candidate> Candidates(int take, HashSet<string> tried, bool includeReady)
        {
            string? current = _currentLink();
            string? currentHost = current == null ? null : IdentityOf(current);
            var hosts = new HashSet<string>();
            var list = new List<Candidate>();
            bool ownList = AutoList.On;   // فقط از یک لیست خود کاربر
            bool warpAllowed = !ownList && Locations.Selected.Length == 0 && !Preferences.Default.Get("require_gemini", false) && WarpRoute.Link != null;
            var source = (includeReady ? Ready() : new List<Candidate>()).Concat(ReadPool())
                         .Concat(warpAllowed && WarpRoute.Link is { } warp ? new[] { new Candidate("WARP", warp) } : Array.Empty<Candidate>())
                         .Concat(CloudTail());
            foreach (var c in source)
            {
                if (list.Count >= take) break;
                if (c.Link == current || tried.Contains(c.Link) || IsDead(c.Link)) continue;
                if (ownList && !AutoList.Allows(c.Link)) continue;   // مانده از صف قبلی
                if (!warpAllowed && WarpRoute.IsWarp(c.Link)) continue;   // خاموش شده، ولی هنوز در صف قبلی است
                // لیست خود کاربر: چند کانفیگ روی یک سرور (پورت‌های مختلف) هم زاپاس هم‌اند
                string host = ownList ? "" : IdentityOf(c.Link);
                if ((host.Length > 0 && host == currentHost) || !hosts.Add(host.Length > 0 ? host : c.Link)) continue;
                list.Add(c);
            }
            return list;
        }

        // «کدوم سرور»: آدرس، به‌علاوه‌ی اسم سایت پشتش (sni/host)؛ چندتا سرور مختلف پشت یه IP کلادفلر یکی حساب نمی‌شن
        private string IdentityOf(string link)
        {
            lock (_hosts)
            {
                if (_hosts.TryGetValue(link, out var id)) return id;
                string address = (_configs.CreateServerObj(link, false)?.Address ?? "").ToLowerInvariant(), front = "";
                try
                {
                    if (!link.StartsWith("vmess://"))
                    {
                        var q = System.Web.HttpUtility.ParseQueryString(new Uri(link.Split('#')[0]).Query);
                        front = (q["sni"] ?? q["host"] ?? q["peer"] ?? "").ToLowerInvariant();
                    }
                }
                catch { }
                return _hosts[link] = address.Length == 0 ? "" : address + "|" + front;
            }
        }

        private void MarkDead(IEnumerable<Candidate> dead)
        {
            lock (_deadUntil) foreach (var c in dead) _deadUntil[c.Link] = DateTime.UtcNow.AddMinutes(AutoList.On ? 1 : 10);   // لیست خود کاربر کوتاه است، زود دوباره
            lock (_readyLock) _ready = _ready.Where(x => !IsDead(x.Link)).ToList();
        }

        private bool IsDead(string link) { lock (_deadUntil) return _deadUntil.TryGetValue(link, out var t) && t > DateTime.UtcNow; }

        // ---------- صف زاپاس‌ها روی دیسک (صفحه می‌نویسه، سرویس VPN می‌خونه، حتی وقتی صفحه بسته‌ست) ----------
        public static string PoolPath => Path.Combine(XrayProc.WorkDir, "pool.json");

        public static void WritePool(IEnumerable<Candidate> pool)
        {
            try { File.WriteAllText(PoolPath, JsonSerializer.Serialize(pool.ToList())); } catch { }
        }

        private static List<Candidate> ReadPool()
        {
            try { if (File.Exists(PoolPath)) return JsonSerializer.Deserialize<List<Candidate>>(File.ReadAllText(PoolPath)) ?? new(); } catch { }
            return new();
        }

        // بقیه‌ی لیست آنلاین، به ترتیب خود لیست (بهترین‌ها اول، از گیت‌هاب)، فقط مکان انتخابی؛ وقتی سالم‌های این اینترنت تموم شدن
        private static string CloudPath => Path.Combine(FileSystem.AppDataDirectory, "cloud_configs.txt");
        private List<string>? _cloud;
        private DateTime _cloudTime;

        private IEnumerable<Candidate> CloudTail()
        {
            if (AutoList.On) return AutoList.Links.Select(c => new Candidate(_configs.CreateServerObj(c, false)?.City ?? "", c));
            try
            {
                var time = File.Exists(CloudPath) ? File.GetLastWriteTimeUtc(CloudPath) : DateTime.MinValue;
                if (_cloud == null || time != _cloudTime)
                {
                    _cloud = _configs.ParseFile(CloudPath, false).Select(s => s.Config).Distinct().ToList();
                    _cloudTime = time;
                }
            }
            catch { _cloud = new(); }
            string selected = Locations.Selected;
            return _cloud.Where(c => Locations.Matches(c, selected))
                         .Select(c => new Candidate(_configs.CreateServerObj(c, false)?.City ?? "", c));
        }

        // فایل‌های زاپاس و تست که از اتصال قبلی مونده‌ن
        public static void CleanupFiles()
        {
            try
            {
                foreach (var pattern in new[] { "spare_*.json", "spare_*.log", "probe_*.json", "probe_*.log", "spares.json", "pool.json" })
                    foreach (var f in Directory.GetFiles(XrayProc.WorkDir, pattern)) try { File.Delete(f); } catch { }
            }
            catch { }
        }

        // ---------- اندازه‌گیری ----------

        // سرعت دانلود از راه یه پورت SOCKS (تست سرور یا خود اتصال)، به کیلوبایت بر ثانیه. زمان از اولین بایت حساب می‌شه، تا
        // معطلی شروع اتصال سرعت رو کم نشون نده. ۰ یعنی هیچی نیومد.
        // اگه از کلادفلر چیزی نیومد، یه بار از jsDelivr (لیست اشتراک خود درفش): بعضی سرورهای رایگان (مثلاً روی Workers
        // کلادفلر) به سایت‌های کلادفلر وصل نمی‌شن ولی بقیه‌ی اینترنت رو خوب رد می‌کنن.
        public static async Task<int> MeasureSpeedAsync(int socksPort, int maxSeconds = 6, int maxBytes = 300_000, CancellationToken token = default)
            => (await MeasureDownloadAsync(socksPort, maxSeconds, maxBytes, token)).speed;

        internal static async Task<(int speed, long received)> MeasureDownloadAsync(int socksPort, int maxSeconds, int maxBytes, CancellationToken token = default)
        {
            var primary = await DownloadSpeedAsync(socksPort, "https://speed.cloudflare.com/__down?bytes=" + maxBytes, maxSeconds, maxBytes, token);
            // فقط وقتی هیچ داده‌ای نرسید سراغ مقصد دوم برو. دریافت ناقص ۴۸ کیلوبایتی
            // نباید با موفقیت فایل کوچک‌تر تبدیل به امتیاز سرعت بالا شود.
            if (primary.received > 0 || token.IsCancellationRequested) return primary;
            return await DownloadSpeedAsync(socksPort, FallbackUrl, maxSeconds, maxBytes, token);
        }

        private static async Task<(int speed, long received)> DownloadSpeedAsync(int socksPort, string url, int maxSeconds, int maxBytes, CancellationToken token)
        {
            long total = 0, first = 0;
            System.Diagnostics.Stopwatch? sw = null;
            try
            {
                using var client = XrayProc.SocksClient(socksPort, TimeSpan.FromSeconds(maxSeconds + 8));
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(maxSeconds + 6));
                using var res = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if (!res.IsSuccessStatusCode) return (0, 0);
                await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
                var buf = new byte[16384];
                while (total < maxBytes)
                {
                    int n = await stream.ReadAsync(buf, cts.Token);
                    if (n <= 0) break;
                    if (sw == null)
                    {
                        sw = System.Diagnostics.Stopwatch.StartNew();
                        first = n;
                        cts.CancelAfter(TimeSpan.FromSeconds(maxSeconds));
                    }
                    total += n;
                    if (sw.Elapsed.TotalSeconds >= maxSeconds) break;
                    int remainingMs = (int)Math.Max(1, maxSeconds * 1000L - sw.ElapsedMilliseconds);
                    cts.CancelAfter(ShortBurst(total) ? Math.Min(3000, remainingMs) : remainingMs);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch { return (0, total); }
            if (sw == null || token.IsCancellationRequested || total < Math.Min(96_000, maxBytes)) return (0, total);
            return ((int)((total - first) / 1024.0 / Math.Max(0.05, sw.Elapsed.TotalSeconds)), total);
        }

        private static async Task<long> DownloadBytesAsync(int socksPort, string url, int seconds, CancellationToken token,
                                                          int target = 600_000, bool requireComplete = false, bool watchStall = false, int stallMs = 3000)
        {
            long total = 0;
            try
            {
                using var client = XrayProc.SocksClient(socksPort, TimeSpan.FromSeconds(seconds + 2));
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(seconds));
                long deadline = Environment.TickCount64 + seconds * 1000;
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (url == SampleUrl) request.Headers.Range = new(0, target - 1);
                using var res = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if (!res.IsSuccessStatusCode) return 0;
                if (url == SampleUrl && (res.Content.Headers.ContentType?.MediaType != "image/png" ||
                    (res.StatusCode == System.Net.HttpStatusCode.PartialContent && res.Content.Headers.ContentRange?.From != 0))) return 0;
                await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
                var buf = new byte[16384];
                int n;
                while (total < target && (n = await stream.ReadAsync(buf, cts.Token)) > 0)
                {
                    total += n;
                    // مهلت مکث از اولین بایت شروع می‌شود و از مهلت کل فراتر نمی‌رود.
                    if (!watchStall || total >= target) continue;
                    long remaining = deadline - Environment.TickCount64;
                    if (remaining <= 0) break;
                    cts.CancelAfter((int)Math.Min(remaining, stallMs));
                }
                if (requireComplete && res.Content.Headers.ContentLength is long length && length != total) return 0;
            }
            catch { if (requireComplete) return 0; }
            return total;
        }

        // یه درخواست کوچک از داخل اتصال؛ فقط جواب 204 قبوله. alternate: یه سایت دیگه (کلادفلر)، تا قطعی یه سایت قطعی
        // سرور حساب نشه
        public static async Task<bool> ProbeAsync(int timeoutSeconds = 6, bool alternate = false, CancellationToken token = default)
        {
            try
            {
                using var client = XrayProc.SocksClient(XrayProc.OwnPort, TimeSpan.FromSeconds(timeoutSeconds));
                using var res = await client.GetAsync(alternate ? "http://cp.cloudflare.com/generate_204" : "http://www.gstatic.com/generate_204", token);
                return res.StatusCode == System.Net.HttpStatusCode.NoContent;
            }
            catch { return false; }
        }

        // IP و «شهر، کشور» سرور از راه خود اتصال: اول کلادفلر (شهرش در تست دقیق‌تر بود)، بعد ipwho.is، بعد api.country.is
        public static async Task<(string? ip, string? location)> ExitLocationAsync()
        {
            using var client = XrayProc.SocksClient(XrayProc.OwnPort, TimeSpan.FromSeconds(8));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://speed.cloudflare.com/meta");
                request.Headers.Referrer = new Uri("https://speed.cloudflare.com/");   // بدونش جواب خالیه
                using var res = await client.SendAsync(request);
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                var r = doc.RootElement;
                string? cc = Str(r, "country"), ip = Str(r, "clientIp"), city = Str(r, "city");
                if (!string.IsNullOrEmpty(cc) && !string.IsNullOrEmpty(ip)) return (ip, string.IsNullOrEmpty(city) ? cc : $"{city}, {cc}");
            }
            catch { }
            try
            {
                using var doc = JsonDocument.Parse(await client.GetStringAsync("https://ipwho.is/"));
                var r = doc.RootElement;
                if (r.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)
                {
                    string? city = Str(r, "city"), cc = Str(r, "country_code");
                    return (Str(r, "ip"), string.IsNullOrEmpty(city) ? cc : $"{city}, {cc}");
                }
            }
            catch { }
            try
            {
                using var doc = JsonDocument.Parse(await client.GetStringAsync("https://api.country.is"));
                return (Str(doc.RootElement, "ip"), Str(doc.RootElement, "country"));
            }
            catch { return (null, null); }
        }

        private static string? Str(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        public void Dispose() => _cts.Cancel();
    }
}
