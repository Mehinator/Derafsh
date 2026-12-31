using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net;
using Android.OS;
using Android.Runtime;
using AndroidX.Core.App;

namespace Derafsh.Client
{
    // سرویس VPN اندروید:
    //   همه‌ی ترافیک گوشی → رابط TUN → تونل hev-socks5-tunnel (داخل همین برنامه) → SOCKS محلی xray (127.0.0.1:10809) → سرور کانفیگ
    // خود برنامه از VPN مستثناست، تا ترافیک xray دوباره وارد تونل نشه؛ برنامه‌های «بدون VPN» هم (AppBypass).
    // تا وقتی وصله، یه اعلان ثابت داره (سرور، شهر، سرعت، دکمه‌ی «قطع اتصال») و سرویس پیش‌زمینه است تا اندروید نبندتش.
    // نگهبان اتصال (ConnectionGuard) هم همین‌جاست: اگه سرور قطع بشه، موتور xray به سرور زاپاس عوض می‌شه و VPN روشن می‌مونه،
    // حتی وقتی برنامه بسته‌ست.
    // تعریفش توی AndroidManifest.xml است (نوع پیش‌زمینه‌ی specialUse/vpn با property، که با attribute نمی‌شه نوشت).
    [Register("com.derafsh.client.DerafshVpnService")]
    public class DerafshVpnService : VpnService
    {
        public const string ActionStart = "com.derafsh.client.START";
        public const string ActionStop = "com.derafsh.client.STOP";
        public const string ActionSwitch = "com.derafsh.client.SWITCH";   // دکمه‌ی «تعویض سرور»: همین الان برو روی زاپاس
        public const int SocksPort = 10809;
        // ۱۵۰۰، مثل قبل از ۱.۹.۲. بسته‌ی بزرگ‌تر یعنی حافظه‌ی پیوسته‌ی بیشتر توی کرنل برای هر بسته (پایین‌تر، offload رو ببینید)
        private const int TunMtu = 1500;

        public static bool IsRunning { get; private set; }
        public static string? LastError { get; private set; }
        public static event Action? StateChanged;
        public static event Action<int>? StartFinished;   // فقط نتیجه‌ی روشن شدن؛ خبر «قطع شد» تلاش قبلی گاهی دیر می‌رسید و سرور بعدی «روشن نشد» حساب می‌شد
        public static bool Denied { get; internal set; }   // اندروید یا کاربر اجازه‌ی VPN نداد؛ ایراد از سرور نیست

        // لینک کانفیگی که الان وصله (بعد از رفتن به زاپاس عوض می‌شه)
        public static string? CurrentLink { get; private set; }
        public static event Action<ConnectionGuard.Spare, string>? ServerSwitched;   // (زاپاس، دلیل)
        public static event Action<string>? ConnectionLost;                          // باید عوض می‌شد ولی زاپاسی جواب نداد

        private ParcelFileDescriptor? _tun;
        private XrayProc? _xray;
        private ConnectionGuard? _guard;
        internal static Task<(string? ip, string? location)>? ExitLookup { get; private set; }
        public static bool DownloadBusy => s_current?._guard?.Busy == true;
        public static void NetworkChanged(bool betterKnown) => s_current?._guard?.NetworkChanged(betterKnown);
        public static void ConfirmStartupDownload(string link)
        {
            if (CurrentLink == link) s_current?._guard?.ConfirmStartupDownload();
        }
        private readonly SemaphoreSlim _engineLock = new(1, 1);

        public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
        {
            if (intent?.Action == ActionStop)
            {
                Interlocked.Increment(ref s_start);
                StopVpn();
                StopSelf();
                return StartCommandResult.NotSticky;
            }
            if (intent?.Action == ActionSwitch)
            {
                // دکمه‌ی «تعویض سرور» توی برنامه یا توی همین اعلان
                if (_guard != null)
                {
                    s_location = "در حال رفتن به یک سرور سالم دیگر…";
                    UpdateNotification();
                    _ = _guard.SwitchToNextAsync(ConnectionGuard.ReasonManual);
                }
                else ConnectionLost?.Invoke(ConnectionGuard.ReasonManual);
                return StartCommandResult.NotSticky;
            }
            string? config = intent?.GetStringExtra("config");
            if (config == null) return StartCommandResult.NotSticky;
            s_server = intent?.GetStringExtra("name");
            CurrentLink = intent?.GetStringExtra("link");
            s_location = s_trouble = null;
            int start = _start = Interlocked.Increment(ref s_start);
            int request = intent?.GetIntExtra("request", 0) ?? 0;
            Task.Run(() => StartVpn(config, start, request));
            return StartCommandResult.NotSticky;
        }

        // روشن شدن‌ها یکی‌یکی: شروعی که دیر کرده (گوشی کند) و دیگر آخری نیست، نه وصل می‌ماند، نه موتور شروع بعدی را می‌بندد
        private static readonly SemaphoreSlim s_startLock = new(1, 1);
        private static int s_start;
        private int _start;   // آخرین شروع همین نمونه‌ی سرویس
        // قطع از تنظیمات اندروید یا بسته شدن سرویس وسط روشن شدن: همان شروع کهنه شود؛ شروع نمونه‌ی تازه‌ی سرویس نه
        private void ForgetStart() => Interlocked.CompareExchange(ref s_start, _start + 1, _start);

        private async Task StartVpn(string configPath, int start, int request)
        {
            await s_startLock.WaitAsync();
            try { if (start == Volatile.Read(ref s_start)) await StartVpnCore(configPath, start); }
            finally { s_startLock.Release(); }
            StateChanged?.Invoke();
            StartFinished?.Invoke(request);
        }

        private async Task StartVpnCore(string configPath, int start)
        {
            void ThrowIfOld() { if (start != Volatile.Read(ref s_start)) throw new System.OperationCanceledException(); }
            try
            {
                // switching servers: stop the old tunnel quietly, the controller is waiting for the new result
                StopVpn(notify: false);
                _xray = XrayProc.Start(configPath);
                if (!await XrayProc.WaitForPortAsync(SocksPort, 6000))
                    throw new Exception("موتور Xray با این کانفیگ روشن نشد.");
                ThrowIfOld();

                // فقط IPv4: بدون آدرس IPv6، اندروید IPv6 برنامه‌ها رو همون لحظه رد می‌کنه و برنامه‌ها بی‌معطلی از IPv4 می‌رن.
                // (خیلی از سرورهای رایگان IPv6 ندارن؛ و xray با IP اصلی مسیر رو انتخاب می‌کنه، مثلاً IPهای ایران مستقیم)
                var builder = new Builder(this)
                    .SetSession("Derafsh")!
                    .SetMtu(TunMtu)!
                    .AddAddress("172.19.0.1", 30)!
                    .AddRoute("0.0.0.0", 0)!
                    .AddDnsServer("1.1.1.1")!
                    .AddDnsServer("8.8.8.8")!;
                // حالت «فقط این برنامه‌ها با VPN»: فقط همون‌ها (خود درفش هم بیرون می‌مونه چون توی لیست نیست)
                int allowed = 0;
                if (AppBypass.OnlySelected)
                    foreach (var package in AppBypass.Selected.Where(p => p != PackageName))
                        try { builder.AddAllowedApplication(package); allowed++; } catch { }   // برنامه‌ای که پاک شده
                if (allowed == 0)
                {
                    // همه با VPN، جز خود درفش و برنامه‌هایی که کاربر (یا تشخیص برنامه‌های ایرانی) گفته بدون VPN باشن، مثلاً بانک‌ها
                    builder.AddDisallowedApplication(PackageName!);
                    foreach (var package in InstalledApps.ToBypass(this))
                        try { builder.AddDisallowedApplication(package); } catch { }
                }
                _tun = builder.Establish();
                Denied = _tun == null;
                if (_tun == null) throw new Exception("اندروید اجازه‌ی VPN نداد. درفش را باز کنید و به درخواست VPN «OK» بگویید.");

                // offload خاموش: hev از ۲.۱۹ پیش‌فرض «jumbo» داره، یعنی بسته‌های TCP تا ۶۴ کیلوبایت رو یکجا (بزرگ‌تر از MTU) توی
                // تونل می‌نویسه. کرنل اندروید (تست روی ۴.۱۹، گلکسی S20 FE) برای هر کدوم ۱۲۸ کیلوبایت حافظه‌ی پیوسته می‌خواد و وقتی
                // پیدا نمی‌کنه بسته رو دور می‌ریزه (rx drop روی tun0: ۸۵۰۰ از ۲۳۰۰۰ بسته)؛ hev همون بسته‌ی بزرگ رو دوباره می‌فرسته و باز
                // دور ریخته می‌شه، تا ۵ دقیقه بعد که اتصال رو می‌بنده. این همون ایستادن ویدیو وسط پخش بود. بسته‌های اندازه‌ی MTU این مشکل رو ندارن.
                string hevConfig = Path.Combine(CacheDir!.AbsolutePath, "hev.yml");
                File.WriteAllText(hevConfig,
                    $"tunnel:\n  mtu: {TunMtu}\n  ipv4: 172.19.0.1\n  offload:\n    tso: false\n    uso: false\n    jumbo: false\n" +
                    $"socks5:\n  port: {SocksPort}\n  address: 127.0.0.1\n  udp: 'udp'\n");
                Hev.Start(this, hevConfig, _tun.Fd);

                IsRunning = true;
                ThrowIfOld();
                ConnectionGuard.Log($"وصل شد: {s_server}");
                LastError = null;
                ShowForeground();
                StartGuard();
            }
            catch (System.OperationCanceledException) { StopVpn(notify: false); }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Android.Util.Log.Error("Derafsh", "VPN start failed: " + ex);
                StopVpn(notify: false);
            }
        }

        private void StopVpn(bool notify = true)
        {
            _guard?.Dispose();
            _guard = null;
            ExitLookup = null;
            if (s_current == this) s_current = null;
            _statsTimer?.Dispose();
            _statsTimer = null;
            Hev.Stop();
            _xray?.Dispose();
            _xray = null;
            try { _tun?.Close(); } catch { }
            _tun = null;
            bool was = IsRunning;
            IsRunning = false;
            if (was) ConnectionGuard.Log("اتصال بسته شد");
            try { if (OperatingSystem.IsAndroidVersionAtLeast(24)) StopForeground(StopForegroundFlags.Remove); else StopForeground(true); } catch { }   // اندروید ۶: شکل قدیمی
            if (was && notify) StateChanged?.Invoke();
        }

        // ---------- نگهبان اتصال ----------
        private void StartGuard()
        {
            // آمار تونل: نگهبان از روی ترافیک خود برنامه‌ها می‌فهمه ویدیو ایستاده یا چیزی برنمی‌گرده
            _guard = new ConnectionGuard(SwitchEngineAsync, () => CurrentLink, Hev.Stats, DeviceOnline);
            _guard.Switched += (spare, reason) =>
            {
                CurrentLink = spare.Link;
                s_server = spare.Name;
                s_location = s_trouble = null;
                UpdateNotification();
                // صفحه و اعلان از پاسخ یک درخواست مشترک استفاده می‌کنند.
                _ = LookupExitAsync();
                ServerSwitched?.Invoke(spare, reason);
            };
            _guard.Lost += reason =>
            {
                // سرور انتخابی خود کاربر: عوض نمی‌شه، فقط توی اعلان
                if (reason == ConnectionGuard.ReasonPinned) { s_location = "سرور انتخابی شما جواب نمی‌دهد"; UpdateNotification(); }
                if (reason is ConnectionGuard.ReasonPinnedBack or ConnectionGuard.ReasonBack) { s_location = s_realLocation; s_trouble = null; UpdateNotification(); }
                if (reason is ConnectionGuard.ReasonDown or ConnectionGuard.ReasonOffline or ConnectionGuard.ReasonManual)
                {
                    s_location = reason switch
                    {
                        ConnectionGuard.ReasonOffline => "اینترنت گوشی قطع است؛ منتظر می‌ماند…",
                        ConnectionGuard.ReasonManual => "سرور سالم دیگری پیدا نشد؛ روی همین سرور ماند",
                        _ => "سرور جواب نمی‌دهد؛ دنبال سرور سالم…",
                    };
                    // «وصل است» و سرعت نه: عددها فقط درخواست‌های بی‌جواب برنامه‌ها بودند که وارد تونل می‌شدند، و کاربر فکر می‌کرد نت وصل است
                    s_trouble = reason switch
                    {
                        ConnectionGuard.ReasonOffline => "درفش منتظر اینترنت است",
                        ConnectionGuard.ReasonDown => "درفش دنبال سرور سالم است",
                        _ => null,
                    };
                    UpdateNotification();
                    // پیغام «پیدا نشد» چند ثانیه؛ بعد دوباره شهر همین سرور
                    if (reason == ConnectionGuard.ReasonManual)
                        _ = Task.Delay(8000).ContinueWith(_ => { if (IsRunning) { s_location = s_realLocation; UpdateNotification(); } });
                }
                ConnectionLost?.Invoke(reason);
            };
        }

        // وای‌فای، اینترنت موبایل یا کابل وصل است؟ خود VPN حساب نیست (با قطع بودن همه‌چیز هم «وصل» می‌ماند)
        private bool DeviceOnline()
        {
            try
            {
                if (GetSystemService(ConnectivityService) is not Android.Net.ConnectivityManager manager) return true;
#pragma warning disable CA1422   // جایگزینش (NetworkCallback) فقط خبر تغییر می‌دهد؛ اینجا وضعیت همین لحظه لازم است
                foreach (var network in manager.GetAllNetworks())
#pragma warning restore CA1422
                    if (manager.GetNetworkCapabilities(network) is { } caps && caps.HasCapability(Android.Net.NetCapability.Internet)
                        && !caps.HasTransport(Android.Net.TransportType.Vpn)) return true;
                return false;
            }
            catch { return true; }
        }

        // فقط موتور xray عوض می‌شه؛ رابط TUN و تونل hev سر جاشون می‌مونن (همون پورت SOCKS)، پس VPN قطع نمی‌شه
        private async Task<bool> SwitchEngineAsync(ConnectionGuard.Spare spare)
        {
            if (!File.Exists(spare.ConfigPath)) return false;
            await _engineLock.WaitAsync();
            try
            {
                if (!IsRunning) return false;
                _xray?.Dispose();
                _xray = XrayProc.Start(spare.ConfigPath);
                return await XrayProc.WaitForPortAsync(SocksPort, 6000);
            }
            catch { return false; }
            finally { _engineLock.Release(); }
        }

        // کاربر VPN رو از تنظیمات اندروید قطع کرده
        public override void OnRevoke()
        {
            ForgetStart();
            StopVpn();
            base.OnRevoke();
        }

        public override void OnDestroy()
        {
            ForgetStart();
            StopVpn();
            base.OnDestroy();
        }

        // ---------- اعلان ثابت: سرور، شهر، سرعت، «قطع اتصال» ----------
        private const int NotificationId = 1;
        private const string ChannelId = "derafsh_vpn";
        private static string? s_trouble;   // عنوان اعلان وقتی اتصال فعلاً کار نمی‌کند
        private static string? s_server, s_location, s_realLocation;   // s_realLocation: شهر سرور، زیر پیغام‌های موقت
        private Timer? _statsTimer;
        private long _lastDown, _lastUp;
        private DateTime _lastAt;
        private string _lastPosted = "";
        private bool _lastWasIdle;
        private static DerafshVpnService? s_current;

        internal static async Task<(string? ip, string? location)> LookupExitAsync()
        {
            var lookup = ExitLookup = ConnectionGuard.ExitLocationAsync();
            var result = await lookup;
            if (IsRunning && ExitLookup == lookup) SetLocation(result.location);
            return result;
        }

        // صفحه‌ی اصلی بعد از وصل شدن، شهر و کشور سرور رو اینجا می‌ده
        public static void SetLocation(string? location)
        {
            s_location = s_realLocation = location;
            s_current?.UpdateNotification();
        }

        private void ShowForeground()
        {
            s_current = this;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                var channel = new NotificationChannel(ChannelId, "اتصال VPN", NotificationImportance.Low) { Description = "وضعیت اتصال درفش، سرعت و دکمه‌ی قطع" };
                channel.SetShowBadge(false);
                ((NotificationManager)GetSystemService(NotificationService)!).CreateNotificationChannel(channel);
            }
            var stats = Hev.Stats();
            (_lastDown, _lastUp, _lastAt) = (stats.down, stats.up, DateTime.UtcNow);
            var n = BuildNotification("↓ 0 KB/s   ↑ 0 KB/s");
            if (OperatingSystem.IsAndroidVersionAtLeast(34)) StartForeground(NotificationId, n, ForegroundService.TypeSpecialUse);
            else StartForeground(NotificationId, n);
            _lastPosted = "";
            _lastWasIdle = true;
            _statsTimer = new Timer(_ => UpdateNotification(force: false), null, 2000, 2000);
        }

        // سرعت هر دو ثانیه در صورت تغییر و روشن بودن صفحه. تغییر وضعیت بلافاصله.
        private void UpdateNotification() => UpdateNotification(force: true);

        private void UpdateNotification(bool force)
        {
            if (!IsRunning) return;
            try
            {
                if (!force && GetSystemService(PowerService) is PowerManager pm && !pm.IsInteractive) return;
                var (down, up) = Hev.Stats();
                bool idle = down == _lastDown && up == _lastUp;
                if (!force && idle && _lastWasIdle)
                {
                    _lastAt = DateTime.UtcNow;
                    return;
                }
                _lastWasIdle = idle;
                var now = DateTime.UtcNow;
                double secs = Math.Max(0.2, (now - _lastAt).TotalSeconds);
                string speed = $"↓ {Speed((down - _lastDown) / secs)}   ↑ {Speed((up - _lastUp) / secs)}";
                (_lastDown, _lastUp, _lastAt) = (down, up, now);
                string key = s_trouble != null ? $"{s_trouble}|{s_location}" : $"{s_server}|{s_location}|{speed}";
                if (!force && key == _lastPosted) return;
                _lastPosted = key;
                NotificationManagerCompat.From(this).Notify(NotificationId, BuildNotification(speed));
            }
            catch { }
        }

        private Notification BuildNotification(string speed)
        {
            var flags = PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent;
            var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop), flags);
            var stop = PendingIntent.GetService(this, 1, new Intent(this, typeof(DerafshVpnService)).SetAction(ActionStop), flags);
            // «تعویض سرور» از همین اعلان، بدون باز کردن برنامه (مثلاً وسط ویدیو)
            var next = PendingIntent.GetService(this, 2, new Intent(this, typeof(DerafshVpnService)).SetAction(ActionSwitch), flags);
            string text = s_trouble != null ? s_location ?? "" : string.IsNullOrEmpty(s_location) ? speed : $"{s_location}   ·   {speed}";
            return new NotificationCompat.Builder(this, ChannelId)
                .SetSmallIcon(Resource.Drawable.ic_notify)!
                .SetContentTitle(s_trouble ?? (string.IsNullOrEmpty(s_server) ? "درفش وصل است" : $"درفش وصل است · {s_server}"))!
                .SetContentText(text)!
                .SetOngoing(true)!
                .SetOnlyAlertOnce(true)!
                .SetShowWhen(false)!
                .SetCategory(NotificationCompat.CategoryService)!
                .SetColor(unchecked((int)0xFFF2C14E))!   // طلایی درفش
                .SetContentIntent(open)!
                .AddAction(0, "تعویض سرور", next)!
                .AddAction(0, "قطع اتصال", stop)!
                .Build()!;
        }

        private static string Speed(double bytesPerSecond) => bytesPerSecond switch
        {
            >= 1024 * 1024 => $"{bytesPerSecond / (1024 * 1024):0.0} MB/s",
            >= 1024 => $"{bytesPerSecond / 1024:0} KB/s",
            _ => $"{Math.Max(0, bytesPerSecond):0} B/s",
        };
    }

    // صدا زدن hev-socks5-tunnel (کتابخانه‌ی AAR) از C#: کلاس جاوای hev.htproxy.TProxyService با متدهای native
    internal static class Hev
    {
        private static Java.Lang.Reflect.Method? _start, _stop, _stats;

        private static void Load(Context context)
        {
            if (_start != null) return;
            var cls = Java.Lang.Class.ForName("hev.htproxy.TProxyService", true, context.ClassLoader);
            _start = cls.GetMethod("TProxyStartService", Java.Lang.Class.FromType(typeof(Java.Lang.String)), Java.Lang.Integer.Type);
            _stop = cls.GetMethod("TProxyStopService");
            _stats = cls.GetMethod("TProxyGetStats");
        }

        public static void Start(Context context, string configPath, int tunFd)
        {
            Load(context);
            var ok = _start!.Invoke(null, new Java.Lang.String(configPath), Java.Lang.Integer.ValueOf(tunFd)) as Java.Lang.Boolean;
            if (ok != null && !ok.BooleanValue())
                throw new Exception("تونل VPN روشن نشد.");
        }

        public static void Stop()
        {
            try { _stop?.Invoke(null); } catch { }
        }

        // بایت‌های رد شده از تونل: [tx_packets, tx_bytes, rx_packets, rx_bytes]؛ hev وقتی از TUN می‌خونه tx رو می‌شمره
        // (یعنی فرستادن گوشی = آپلود) و وقتی توی TUN می‌نویسه rx رو (دانلود)
        public static (long down, long up) Stats()
        {
            try
            {
                using var arr = _stats?.Invoke(null);
                if (arr != null)
                {
                    var v = JNIEnv.GetArray<long>(arr.Handle);
                    if (v is { Length: 4 }) return (v[3], v[1]);
                }
            }
            catch { }
            return (0, 0);
        }
    }

    // از صفحه‌ی اصلی صدا زده می‌شه: اجازه‌ی VPN، روشن و خاموش کردن سرویس
    public static class VpnController
    {
        public static string? LastError { get; private set; }
        private static int s_request;

        public static async Task<bool> StartAsync(string configPath, string serverName, string link)
        {
            var activity = Platform.CurrentActivity ?? throw new Exception("پنجره‌ی برنامه هنوز آماده نیست.");

            // اندروید ۱۳ به بعد: اجازه‌ی اعلان، برای اعلان ثابت VPN (سرعت و دکمه‌ی قطع). اگه کاربر نده، VPN باز هم کار می‌کنه
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                try { await Permissions.RequestAsync<Permissions.PostNotifications>(); } catch { }

            // اولین بار اندروید از کاربر اجازه‌ی VPN می‌گیره
            var consent = VpnService.Prepare(activity);
            if (consent != null)
            {
                MainActivity.VpnPermission = new TaskCompletionSource<bool>();
                activity.StartActivityForResult(consent, MainActivity.VpnRequestCode);
                if (!await MainActivity.VpnPermission.Task)
                {
                    DerafshVpnService.Denied = true;
                    LastError = "اجازه‌ی VPN داده نشد. دوباره «اتصال» را بزنید و «OK» را انتخاب کنید.";
                    return false;
                }
            }

            DerafshVpnService.Denied = false;
            var done = new TaskCompletionSource<bool>();
            int request = ++s_request;   // فقط جواب همین درخواست
            void OnChanged(int finished) { if (finished == request) done.TrySetResult(DerafshVpnService.IsRunning); }
            DerafshVpnService.StartFinished += OnChanged;
            try
            {
                var intent = new Intent(activity, typeof(DerafshVpnService)).SetAction(DerafshVpnService.ActionStart)!
                    .PutExtra("config", configPath)!.PutExtra("name", serverName)!.PutExtra("link", link)!.PutExtra("request", request);
                activity.StartService(intent);
                var finished = await Task.WhenAny(done.Task, Task.Delay(15000));
                bool ok = finished == done.Task && done.Task.Result;
                LastError = ok ? null : DerafshVpnService.LastError ?? "VPN به‌موقع روشن نشد.";
                return ok;
            }
            finally { DerafshVpnService.StartFinished -= OnChanged; }
        }

        public static void Stop()
        {
            var context = Android.App.Application.Context;
            var intent = new Intent(context, typeof(DerafshVpnService)).SetAction(DerafshVpnService.ActionStop);
            context.StartService(intent);
        }

        // «تعویض سرور»: سرویس از لیست زاپاس‌ها (spares.json) اولین سالم رو انتخاب می‌کنه
        public static void SwitchNow()
        {
            var context = Android.App.Application.Context;
            var intent = new Intent(context, typeof(DerafshVpnService)).SetAction(DerafshVpnService.ActionSwitch);
            context.StartService(intent);
        }
    }
}
