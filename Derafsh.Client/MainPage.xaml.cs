using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Derafsh.Client.Models;
using Derafsh.Client.Services;
#if WINDOWS
using Microsoft.Win32;
#endif

namespace Derafsh.Client
{
    // صفحه‌ی اصلی: چند نما روی یک صفحه، هر بار یکی
    //   HomeView: دکمه‌ی گرد اتصال، «تعویض سرور»، و مکان سرور (یه کشور یا شهر، یا سروری که کاربر دستی زده)
    //   مکان‌ها (کشور و شهر) بالای لیست آنلاین صفحه‌ی سرورها (MainPage.Locations.cs)
    //   ServersView: لیست‌ها (آنلاین / شخصی / ذخیره‌شده‌ها)، تست، افزودن کانفیگ، انتخاب سرور
    //   SettingsView: «ایرانی‌ها بدون VPN»، «فقط Gemini»، لینک اشتراک، کانال تلگرام
    //   AppsView (اندروید): کدوم برنامه‌ها از VPN استفاده کنن (از تنظیمات)
    // تست سرورها: MainPage.Testing.cs؛ لیست‌های ذخیره‌شده: MainPage.Lists.cs
    public partial class MainPage : ContentPage
    {
        // لیست آنلاین از چند آینه: روی بعضی اینترنت‌ها (مثلاً وای‌فای مخابرات) گیت‌هاب یا jsDelivr بسته‌ست.
        // همه با هم امتحان می‌شن و اولین جواب سالم برداشته می‌شه (github.io فقط اگه GitHub Pages روشن باشه جواب می‌ده).
        private static readonly string[] ListMirrors =
        {
            "https://cdn.jsdelivr.net/gh/Mehinator/Derafsh@main/",
            "https://fastly.jsdelivr.net/gh/Mehinator/Derafsh@main/",
            "https://gcore.jsdelivr.net/gh/Mehinator/Derafsh@main/",
            "https://testingcf.jsdelivr.net/gh/Mehinator/Derafsh@main/",
            "https://raw.githubusercontent.com/Mehinator/Derafsh/main/",
            "https://raw.githack.com/Mehinator/Derafsh/main/",
            "https://mehinator.github.io/Derafsh/",
        };
        // لینک اشتراک برای برنامه‌های دیگر (v2rayNG، Hiddify، V2Box، Streisand)
        public const string SubscriptionUrl = "https://cdn.jsdelivr.net/gh/Mehinator/Derafsh@main/derafsh_sub.txt";
        private const string TelegramUrl = "https://t.me/DERAFSHVPN", GitHubUrl = "https://github.com/Mehinator/Derafsh", BotUrl = "https://t.me/DERAFSH_VPN_bot";
        private string CloudPath => Path.Combine(FileSystem.AppDataDirectory, "cloud_configs.txt");
        private string CloudSourcesPath => Path.Combine(FileSystem.AppDataDirectory, "cloud_sources.json");
        private string UserPath => Path.Combine(FileSystem.AppDataDirectory, "user_configs.txt");
        private string FavoritesPath => Path.Combine(FileSystem.AppDataDirectory, "favorites.json");

        [DllImport("wininet.dll")] private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        public ObservableCollection<ServerGroup> ServerGroups { get; } = new();
        private List<Server> AllServers => ServerGroups.SelectMany(g => g).ToList();

        private XrayProc? xrayProcess;
        private bool isConnected = false;
        // فقط وقتی خود درفش پروکسی ویندوز رو روشن کرده، موقع بستن برنامه خاموشش می‌کنیم
        private static bool s_proxyEnabled;
        private Server? _currentServer;
        private bool _isUpdating, _isTestingAll;

        // کدوم لیست توی صفحه‌ی سرورها نمایش داده می‌شه: ListOnline، ListPersonal یا "saved:" + اسم لیست
        private const string ListOnline = "online", ListPersonal = "personal", SavedPrefix = "saved:";
        private string _currentList = ListOnline;

        // true: «اتصال» خودش سریع‌ترین سرور سالم رو پیدا می‌کنه؛ false: سروری که کاربر توی لیست زده
        private bool _autoServer = true;

        private readonly ConfigService _configService = new ConfigService();

        // نتیجه تست‌ها در همین اجرای برنامه (با دانلود لیست یا عوض کردن لیست پاک نمی‌شن)
        private readonly Dictionary<string, string> _geminiCache = new();
        private readonly Dictionary<string, int> _pingCache = new();
        private readonly Dictionary<string, int> _speedCache = new();   // سرعت دانلود، کیلوبایت بر ثانیه

        public MainPage()
        {
            InitializeComponent();
            BindingContext = this;
            ServerListView.ItemsSource = ServerGroups;
            VersionLabel.Text = $"DERAFSH  ·  {typeof(MainPage).Assembly.GetName().Version?.ToString(3)}";

            GeminiCheck.IsToggled = Preferences.Default.Get("require_gemini", false);
            InitIranOption();
            RefreshListPicker();
            SetConnState(ConnState.Disconnected);
            HomeView.SizeChanged += (_, _) => LayoutHome();
            HomeHeader.SizeChanged += (_, _) => LayoutHome();
            HomeControls.SizeChanged += (_, _) => LayoutHome();
#if WINDOWS
            RestoreProxy();   // اگه دفعه‌ی قبل برنامه وسط اتصال بسته شده، پروکسی قبلی کاربر برمی‌گرده
#endif
#if ANDROID
            // اندروید: VPN بعد از بستن صفحه هم روشن می‌مونه؛ با باز شدن دوباره وضعیتش رو نشون بده
            DerafshVpnService.StateChanged += () => MainThread.BeginInvokeOnMainThread(SyncVpnState);
            // نگهبان اتصالِ سرویس VPN به زاپاس رفته یا هیچ زاپاسی جواب نداده: صفحه هم بدونه
            DerafshVpnService.ServerSwitched += (spare, reason) => MainThread.BeginInvokeOnMainThread(() => OnServerSwitched(spare, reason));
            DerafshVpnService.ConnectionLost += reason => MainThread.BeginInvokeOnMainThread(() => OnConnectionLost(reason));
            if (DerafshVpnService.IsRunning)
            {
                isConnected = true;
                _autoServer = !ConnectionGuard.Pinned;   // سرور رو خود کاربر انتخاب کرده بود؟ (پایین، بعد از لود لیست)
                SetConnState(ConnState.Connected, Preferences.Default.Get("connected_name", "") + "  ·  VPN روشن است");
                SendReportsSoon();
            }
#endif
            StartUpdateChecks();
            Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                LoadConfigs();
#if ANDROID
                // VPN از قبل روشنه با سروری که کاربر خودش انتخاب کرده بود: صفحه هم همون رو نشون بده (با «خودکار» برای برگشتن)
                if (isConnected && !_autoServer)
                {
                    string? pinned = DerafshVpnService.CurrentLink;
                    _currentServer = pinned == null ? null : AllServers.FirstOrDefault(x => x.Config == pinned) ?? NewServer(pinned);
                    if (_currentServer == null) { _autoServer = true; ConnectionGuard.Pinned = false; }
                    else foreach (var x in AllServers) x.IsSelected = x.Config == pinned;
                    UpdateHome();
                }
#endif
                _ = RefreshSubscriptionsAsync();   // لینک‌های اشتراک شخصی که بیشتر از ۶ ساعت پیش گرفته شدن، کنار
                // لیست آنلاین هر ۲ ساعت روی گیت‌هاب آپدیت می‌شه؛ اگه نسخه ما قدیمی‌تره اول دانلود (که خودش تست رو شروع می‌کنه)،
                // وگرنه همین الان تست خودکار روی همین اینترنت
                if (!File.Exists(CloudPath) || File.GetLastWriteTime(CloudPath) < DateTime.Now.AddHours(-2)) await UpdateOnlineConfigs();
                else await DiscoverAsync(fresh: false);
            });
        }

        // ---------- عوض شدن اینترنت ----------
        // مثلاً از وای‌فای به اینترنت موبایل: نتیجه‌ی تست‌ها مال اینترنت قبلیه و روی این یکی معمولاً جواب نمی‌دن. قبلاً برنامه این رو
        // نمی‌فهمید، «اتصال» سراغ همون سرورها می‌رفت و اولش «سرور مناسبی پیدا نشد» می‌اومد (گزارش ۱۳ دسامبر ۲۰۲۶)، و نتیجه‌های
        // تازه هم به اسم اینترنت قبلی ثبت می‌شدن. حالا با هر تغییر شبکه (چند ثانیه بعد، وقتی جا افتاد) اینترنت دوباره شناخته می‌شه و
        // اگه واقعاً عوض شده بود، تست‌های قبلی کنار می‌رن و روی اینترنت تازه از نو تست می‌شه (به ترتیب سالم‌های همین اینترنت).
        private Task? _networkCheck;
        private CancellationTokenSource? _networkDebounce;

        private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) => MainThread.BeginInvokeOnMainThread(() =>
        {
            _networkDebounce?.Cancel();
            var cts = _networkDebounce = new CancellationTokenSource();
            _networkCheck = CheckNetworkAsync(cts.Token);
        });

        private async Task CheckNetworkAsync(CancellationToken token)
        {
            try { await Task.Delay(2500, token); } catch (OperationCanceledException) { return; }
            string before = NetworkHistory.NetworkKey;
            await NetworkHistory.DetectAsync(force: true);
            string now = NetworkHistory.NetworkKey;
            if (token.IsCancellationRequested || now == before || now == "unknown") return;
            var cloud = _configService.ParseFile(CloudPath, false).Select(s => s.Config).ToHashSet();
            foreach (var c in cloud) { _pingCache.Remove(c); _speedCache.Remove(c); NoYouTube.Remove(c); }
            _discoverGen++;   // تستی که روی اینترنت قبلی در جریان بود دیگه نتیجه ثبت نکنه
            _discovering = false;
            _discoveryDone = false;
            _retryRound = 0;
            LoadConfigs();
            UpdateOnlineHeader();
            UpdateEmptyState();
            UpdateHome();
            string name = NetworkHistory.NetworkName.Length > 0 ? $" ({NetworkHistory.NetworkName})" : "";
            if (!isConnected) StatusLabel.Text = $"اینترنت عوض شد{name}؛ سرورها روی اینترنت تازه تست می‌شوند…";
            _ = DiscoverAsync(fresh: false);
        }

        // ---------- چیدمان و جابه‌جایی بین دو صفحه ----------

        // ستون صفحه‌ی سرورها حداکثر 880 پیکسل و وسط پنجره؛ روی گوشی ردیف‌های فشرده
        private bool? _compact;
        protected override void OnSizeAllocated(double width, double height)
        {
            base.OnSizeAllocated(width, height);
            if (width <= 0) return;
#if ANDROID
            ApplySystemBarInsets();
#endif
            double homeInset = Math.Max(16, (width - RootGrid.Padding.HorizontalThickness - 520) / 2);
            var homePadding = new Thickness(homeInset, 4, homeInset, 0);
            if (HomeView.Padding != homePadding)
            {
                HomeView.Padding = homePadding;
                LayoutHome();
            }
            bool compact = width < 640;
            double side = compact ? 16 : Math.Max(24, (width - 880) / 2);
            ServersView.Padding = new Thickness(side, compact ? 4 : 8, side, 8);
            if (_compact != compact)
            {
                _compact = compact;
                // ردیف‌هایی که الان نمایش داده می‌شن قالب قبلی رو نگه می‌دارن؛ لیست دوباره وصل می‌شه تا از نو ساخته بشن
                ServerListView.ItemTemplate = (DataTemplate)Resources[compact ? "CompactRow" : "WideRow"];
                ServerListView.ItemsSource = null;
                ServerListView.ItemsSource = ServerGroups;
            }
        }

#if ANDROID
        // نوار وضعیت (ساعت، باتری) و نوار پایین اندروید روی صفحه می‌افتن؛ اندازه‌ی واقعی‌شون از خود اندروید خونده می‌شه
        private void ApplySystemBarInsets()
        {
            var view = Platform.CurrentActivity?.Window?.DecorView;
            if (view == null) return;
            var insets = AndroidX.Core.View.ViewCompat.GetRootWindowInsets(view);
            if (insets == null) return;
            var bars = insets.GetInsets(AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars() | AndroidX.Core.View.WindowInsetsCompat.Type.DisplayCutout());
            double d = DeviceDisplay.MainDisplayInfo.Density;
            if (d <= 0) return;
            var pad = new Thickness(bars.Left / d, bars.Top / d, bars.Right / d, bars.Bottom / d);
            if (RootGrid.Padding != pad) RootGrid.Padding = pad;
        }

        // ریموت تلویزیون (و کیبورد): Shell صفحه را داخل یک ViewPager2 تمام‌صفحه می‌گذارد که خودش فوکوس می‌گیرد.
        // چون کل صفحه را می‌پوشاند، هیچ دکمه‌ای «زیر» یا «کنار» آن نیست و فوکوس هیچ‌وقت به دکمه‌ها نمی‌رسید
        // (تلویزیون سونی، ۱.۱۶: برنامه باز می‌شد ولی هیچ گزینه‌ای انتخاب نمی‌شد). قاب‌های دور صفحه دیگر فوکوس نمی‌گیرند.
        private void FreeRemoteFocus()
        {
            for (var p = (Handler?.PlatformView as Android.Views.View)?.Parent; p is Android.Views.ViewGroup g; p = g.Parent)
            {
                if (!g.Focusable) continue;
                g.DescendantFocusability = Android.Views.DescendantFocusability.AfterDescendants;
                g.FocusableInTouchMode = false;
                g.Focusable = false;
            }
            // فهرست سرورها: ListView اندروید خودش فوکوس نمی‌گرفت و دکمه‌ی «⋯» ردیف‌ها هم بسته است (ConditionalFocusLayout)،
            // پس ریموت از روی کل فهرست می‌پرید. حالا ردیف‌به‌ردیف جلو می‌رود، دور ردیف حلقه است و OK همان زدن روی ردیف است.
            if (FindChild<Android.Widget.ListView>(ServerListView.Handler?.PlatformView as Android.Views.View) is { Focusable: false } list)
            {
                list.Focusable = true;
                list.Selector = MauiProgram.FocusRing(list, 16, insetDp: 4);
                list.SetDrawSelectorOnTop(true);
            }
            // دایره‌ی اتصال خودش بنفش است؛ حلقه‌ی بنفش رویش دیده نمی‌شد، پس سفید و پهن‌تر
            if (ConnectButton.Handler?.PlatformView is Android.Views.View connect)
                connect.Foreground = MauiProgram.FocusRing(connect, ConnectButton.CornerRadius, color: "#FAF8FF", widthDp: 3);
        }

        private static T? FindChild<T>(Android.Views.View? v) where T : Android.Views.View
        {
            if (v is T found) return found;
            if (v is Android.Views.ViewGroup g)
                for (int i = 0; i < g.ChildCount; i++)
                    if (FindChild<T>(g.GetChildAt(i)) is { } child) return child;
            return null;
        }
#endif

        private void OnOpenServersClicked(object sender, EventArgs e) => OpenServers(online: false);
        // سه دکمه‌ی پایین صفحه (خانه، سرورها، تنظیمات)؛ روی همه‌ی صفحه‌ها همون‌جان
        private void OnBackToHomeClicked(object sender, EventArgs e) => ShowView(HomeView);
        private void OnOpenSettingsClicked(object sender, EventArgs e) => ShowView(SettingsView);

        private void ShowView(View view)
        {
            foreach (var v in new View[] { HomeView, ServersView, SettingsView, AppsView }) v.IsVisible = v == view;
            var current = view == HomeView ? NavHome : view == ServersView ? NavServers : NavSettings;   // «برنامه‌ها و VPN» زیر تنظیماته
            foreach (var (tab, icon, label) in new[] { (NavHome, NavHomeIcon, NavHomeLabel), (NavServers, NavServersIcon, NavServersLabel), (NavSettings, NavSettingsIcon, NavSettingsLabel) })
            {
                bool on = tab == current;
                tab.BackgroundColor = on ? Res<Color>("SurfaceRaised") : Colors.Transparent;
                var color = Res<Color>(on ? "Iris" : "TextSecondary");
                icon.Stroke = new SolidColorBrush(color);
                label.TextColor = color;
            }
            if (view == HomeView) { UpdateHome(); ShowSessionTime(); }
        }

        private const double HeroRatio = 870.0 / 1160;  // hero_night.jpg و hero_day.jpg (ارتفاع به عرض)
        private const double MaxHeroRatio = 1.0;         // روی گوشی‌های بلند عکس بلندتر می‌شه و از دو طرف بریده می‌شه (AspectFill)، تا جای خالی نمونه
        private const double RingOverlap = 44;          // دایره‌ی اتصال چقدر روی پایین عکس می‌افته
        private const double MinHero = 96;

        private void LayoutHome()
        {
            double inner = HomeView.Width - HomeView.Padding.HorizontalThickness;
            double room = HomeView.Height - HomeView.Padding.VerticalThickness - HomeHeader.Height;
            if (inner <= 0 || room <= 0 || HomeControls.Height <= 0) return;

            // «تغییر مکان» (not connected) and «تعویض سرور» (connected) share one slot under the card. While both are hidden
            // (connecting) the slot's room stays there, so the picture doesn't jump and no band opens above it.
            bool slotEmpty = !ManualSwitchButton.IsVisible && !ChangePlaceButton.IsVisible;
            var bodyMargin = new Thickness(0, 0, 0, slotEmpty ? ManualSwitchButton.HeightRequest + HomeControls.Spacing : 0);
            if (HomeBody.Margin != bodyMargin) HomeBody.Margin = bodyMargin;

            // Reserve room for the switch action so the centered banner stays steady.
            double controls = HomeControls.Height + bodyMargin.Bottom;
            double heroH = Math.Min(room - controls + RingOverlap - 8, inner * MaxHeroRatio);
            double heroW = Math.Min(inner, heroH / HeroRatio);
            bool showHero = heroH >= MinHero;
            Landscape.IsVisible = showHero;
            var margin = new Thickness(0, showHero ? -RingOverlap : 0, 0, 0);
            if (HomeControls.Margin != margin) HomeControls.Margin = margin;
            if (!showHero) return;
            if (Math.Abs(Landscape.WidthRequest - Math.Floor(heroW)) >= 1) Landscape.WidthRequest = Math.Floor(heroW);
            if (Math.Abs(Landscape.HeightRequest - Math.Floor(heroH)) >= 1) Landscape.HeightRequest = Math.Floor(heroH);
        }

        // دکمه‌ی برگشت اندروید: به صفحه‌ی قبلی، نه بیرون از برنامه
        protected override bool OnBackButtonPressed()
        {
            if (AppsView.IsVisible) { CloseApps(); return true; }
            if (!HomeView.IsVisible) { ShowView(HomeView); return true; }
            return base.OnBackButtonPressed();
        }

        private async void OnOpenTelegramClicked(object sender, EventArgs e) => await OpenLinkAsync(TelegramUrl);
        private async void OnOpenGitHubClicked(object sender, EventArgs e) => await OpenLinkAsync(GitHubUrl);

        // حمایت مالی: آدرس کیف پول TON (خود TON یا تتر روی شبکه‌ی TON؛ کاربرهای ایران با صرافی‌های داخلی می‌تونن بفرستن). آدرس کپی
        // می‌شه؛ روی اندروید اگه کیف پولی مثل Tonkeeper نصبه، صفحه‌ی فرستادنش با همین آدرس باز می‌شه
        private const string DonateTon = "UQAeVNpcO6P1fj9H7strVfPWSnOg7_Bmmuk8dFl9p_BDbBLH";
        private async void OnDonateClicked(object sender, EventArgs e)
        {
            await Clipboard.Default.SetTextAsync(DonateTon);
            DonateHint.Text = $"آدرس کپی شد ({DonateTon[..6]}…{DonateTon[^6..]}). فقط TON یا تتر روی شبکه‌ی TON بفرستید؛ شبکه‌ی دیگر (مثل ترون) گم می‌شود. ممنون از همراهی‌تان";
#if ANDROID
            try { await Launcher.OpenAsync($"ton://transfer/{DonateTon}"); } catch { }   // کیف پولی نصب نیست: همون کپی
#endif
        }

        // ربات درفش (bot/worker.js): ?start=channel مستقیم «معرفی کانال»، ?start=report مستقیم «گزارش مشکل»
        private async void OnSuggestChannelClicked(object sender, EventArgs e) => await OpenLinkAsync(BotUrl + "?start=channel");

        // «گزارش مشکل»: چیزهایی که برای پیدا کردن مشکل لازمه کپی می‌شه و ربات در حالت گزارش باز می‌شه، کاربر فقط می‌چسبونه.
        // (در گزارش شاهین، ۲۰ نوامبر ۲۰۲۶، نسخه و تعداد سرورهای تست‌شده و سن لیست معلوم نبود.) IP و لینک کانفیگ‌ها توش نیست.
        private async void OnReportProblemClicked(object sender, EventArgs e)
        {
            var cloud = _configService.ParseFile(CloudPath, false).Select(s => s.Config).Distinct().ToList();
            int tested = cloud.Count(c => _pingCache.ContainsKey(c));
            int working = cloud.Count(c => _pingCache.TryGetValue(c, out var p) && p is > 0 and < NoReply);
            string network = NetworkHistory.NetworkName.Length > 0 ? $"{NetworkHistory.NetworkName} ({NetworkHistory.NetworkKey})" : NetworkHistory.NetworkKey;
            string text = string.Join("\n", new[]
            {
                "— اطلاعات برنامه —",
                $"نسخه: {typeof(MainPage).Assembly.GetName().Version?.ToString(3)} · {(DeviceInfo.Current.Platform == DevicePlatform.WinUI ? "Windows" : DeviceInfo.Current.Platform.ToString())} {DeviceInfo.Current.VersionString}",
                $"اینترنت: {network}",
                $"لیست: {cloud.Count} کانفیگ{ListAgeSuffix()}",
                $"روی این اینترنت: {tested} تست شد، {working} سالم" + (_discovering ? " (تست در جریان است)" : ""),
                $"مکان: {(Locations.Selected.Length == 0 ? "خودکار" : Locations.Describe(Locations.Selected))}",
                $"وضعیت: {(isConnected ? "وصل" + (_currentServer != null ? " به " + _currentServer.City : "") : "وصل نیست")}",
                $"تکه‌تکه کردن TLS: {(SessionConfig.FragmentTls ? "روشن" : "خاموش")}",
                $"آی‌پی تمیز کلودفلر: {(SessionConfig.CleanIp.Length > 0 ? "دارد" : "ندارد")}",
                $"سایت‌ها: {DescribeSites()}",
#if WINDOWS
                $"حالت تونل: {WinUI.Tunnel.Describe()}",
#endif
            }.Concat(ConnectionGuard.RecentEvents.Count > 0
                ? new[] { "— رویدادهای اخیر اتصال —" }.Concat(ConnectionGuard.RecentEvents)
                : Array.Empty<string>())
             .Concat(new[] { "— مشکل را این پایین بنویسید —", "" }));
            try { await Clipboard.Default.SetTextAsync(text); } catch { }
            if (await DisplayAlertAsync("گزارش مشکل",
                    "اطلاعات برنامه کپی شد. در ربات درفش متن کپی‌شده را بچسبانید و مشکل را زیرش بنویسید. اگر تلگرام باز نشد، اول وصل شوید.",
                    "باز کردن ربات", "لغو"))
                await OpenLinkAsync(BotUrl + "?start=report");
        }

        private async Task OpenLinkAsync(string url)
        {
            try { await Launcher.OpenAsync(url); }
            catch { StatusLabel.Text = $"باز نشد. این آدرس را خودتان باز کنید: {url}"; }
        }

        private static T Res<T>(string key) => Application.Current!.Resources.TryGetValue(key, out var v) && v is T t ? t : default!;

        // ---------- لیست‌ها ----------

        // دکمه‌های لیست بالای صفحه‌ی سرورها: «آنلاین»، «شخصی»، و لیست‌های ذخیره‌شده (تازه‌ترها اول)
        private void RefreshListPicker()
        {
            var keys = new List<(string key, string text)> { (ListOnline, "آنلاین"), (ListPersonal, "شخصی") };
            foreach (var list in ReadSavedLists().OrderByDescending(l => l.Saved)) keys.Add((SavedPrefix + list.Name, list.Name));
            if (keys.All(k => k.key != _currentList)) _currentList = ListOnline;
            ListChips.ItemsSource = keys.Select(k => new ChipItem { Key = k.key, Text = k.text, IsSelected = k.key == _currentList }).ToList();
            RefreshLocationChips();   // ردیف مکان‌ها فقط برای لیست آنلاین
        }

        private void OnListChipClicked(object sender, EventArgs e)
        {
            if (sender is not Button { CommandParameter: ChipItem chip } || chip.Key == _currentList) return;
            _currentList = chip.Key;
            RefreshListPicker();
            LoadConfigs();
            RefreshLocationChips();   // بعد از LoadConfigs، با شمارش‌های همین لیست
            StartLocationScan();
            if (_currentList != ListOnline) _ = TestRowsAsync(onlyUntested: true);
            if (_currentList == ListPersonal) _ = RefreshSubscriptionsAsync();
        }

        private void LoadConfigs()
        {
            string? keep = _currentServer?.Config;
            ServerGroups.Clear();
            _onlineGroup = null;
            var favs = ReadFavorites();
            _cloudSources = ReadJsonDict(CloudSourcesPath);

            if (_currentList == ListPersonal)
            {
                var list = PersonalServers(favs);
                ServerGroups.Add(new ServerGroup($"شخصی  ·  {Fa(list.Count)} کانفیگ", Ordered(list)));
            }
            else if (_currentList == ListOnline)
            {
                // فقط کانفیگ‌هایی که روی همین اینترنت جواب دادن (تست خودکار)، توی مکان انتخابی، به‌علاوه‌ی ستاره‌دارها
                var list = _configService.ParseFile(CloudPath, false).DistinctBy(x => x.Config).ToList();
                Decorate(list, _cloudSources, favs);
                _onlineGroup = new ServerGroup("", Ordered(list.Where(x => x.IsFavorite || (x.Ping is > 0 and < NoReply && Locations.Matches(x.Config)))));
                ServerGroups.Add(_onlineGroup);
                UpdateOnlineHeader();
            }
            else AddSavedGroup(_currentList[SavedPrefix.Length..], favs);

            ServerListView.ItemsSource = null; ServerListView.ItemsSource = ServerGroups;

            // سرور انتخابی کاربر بعد از لود دوباره هم علامت‌دار بمونه
            var match = keep == null || _autoServer ? null : AllServers.FirstOrDefault(x => x.Config == keep);
            if (match != null) { foreach (var x in AllServers) x.IsSelected = false; match.IsSelected = true; }

            UpdateEmptyState();
        }

        private List<Server> PersonalServers(HashSet<string> favs)
        {
            var list = _configService.ParseFile(UserPath, true).DistinctBy(x => x.Config).ToList();
            Decorate(list, new(), favs);
            foreach (var s in list) s.Source = "شخصی";
            return list;
        }

        private void UpdateEmptyState()
        {
            bool empty = ServerGroups.All(g => g.Count == 0);
            EmptyState.IsVisible = empty;
            ServerListView.IsVisible = !empty;
            (EmptyTitle.Text, EmptyText.Text) = _currentList switch
            {
                ListPersonal => ("هنوز کانفیگ شخصی ندارید", "با «افزودن کانفیگ» لینک کانفیگ یا لینک اشتراک خودتان را اضافه کنید، یا در لیست آنلاین از دکمه‌ی «⋯» هر سرور «افزودن به لیست شخصی» را بزنید."),
                ListOnline when _isUpdating => ("در حال تست سرورها روی اینترنت شما…", "اول جدیدترین کانفیگ‌ها دانلود می‌شوند. سرورهایی که جواب بدهند اینجا می‌آیند، سریع‌ترین بالا."),
                ListOnline when _discoveryDone && !_discovering && Locations.Selected.Length > 0 =>
                    ($"در {Locations.Describe(Locations.Selected)} فعلاً سروری روی این اینترنت جواب نداد", "در صفحه‌ی اصلی مکان دیگری انتخاب کنید، یا «تست دوباره» را بزنید."),
                ListOnline when _discovering || (!_discoveryDone && File.Exists(CloudPath)) => ("در حال تست سرورها روی اینترنت شما…", "سرورهایی که جواب بدهند اینجا می‌آیند، سریع‌ترین بالا."),
                ListOnline when !File.Exists(CloudPath) => ("هنوز لیستی دانلود نشده", "از «بیشتر…» «دریافت لیست تازه» را بزنید."),
                ListOnline => ("فعلاً هیچ سروری روی این اینترنت جواب نداد", "چند دقیقه‌ی دیگر خودکار با لیست تازه دوباره امتحان می‌شود؛ یا «تست دوباره» را بزنید."),
                _ => ("این لیست خالی است", "یک لیست دیگر انتخاب کنید."),
            };
        }

        // ---------- دکمه‌های لیست ----------

        private async void OnUpdateOnlineClicked(object sender, EventArgs e) => await UpdateOnlineConfigs();
        private bool _listDownloadFailed;   // آخرین بار هیچ آینه‌ای جواب نداد؛ لیست تازه از داخل اولین سرور سالم گرفته می‌شه

        private async Task UpdateOnlineConfigs()
        {
            // وسط «تست دوباره» لیست عوض نمی‌شه: نتیجه‌ها به ردیف‌هایی می‌رسید که دیگه نمایش داده نمی‌شدن
            if (_isUpdating || _isTestingAll) return;
            _isUpdating = true;
            UpdateEmptyState();
            StatusLabel.Text = "در حال دانلود جدیدترین کانفیگ‌ها…";
            bool ok = false;
            try
            {
                ok = await DownloadListAnyWayAsync();
                // اولین اجرا و هیچ آینه‌ای باز نیست: لیستی که همراه خود برنامه اومده
                if (!ok && !File.Exists(CloudPath)) await UseSeedListAsync();
            }
            finally { _isUpdating = false; }

            _listDownloadFailed = !ok;
            if (!File.Exists(CloudPath))
            {
                StatusLabel.Text = "لیست دانلود نشد. اتصال اینترنت را بررسی کنید و از «بیشتر…» دوباره «دریافت لیست تازه» را بزنید.";
                return;
            }
            if (!ok) StatusLabel.Text = "لیست تازه دانلود نشد (روی این اینترنت گیت‌هاب و آینه‌هایش بسته‌اند). لیست قبلی تست می‌شود و لیست تازه از داخل اولین سرور سالم گرفته می‌شود.";
            await DiscoverAsync(fresh: false);   // کانفیگ‌هایی که همین الان تست شدن دوباره تست نمی‌شن
            if (!ok) await FetchListThroughServerAsync();
        }

        private async Task SaveListAsync((string list, string? sources, string? locations) data)
        {
            await File.WriteAllTextAsync(CloudPath, data.list);
            if (data.sources != null) await File.WriteAllTextAsync(CloudSourcesPath, data.sources);
            if (data.locations != null) await File.WriteAllTextAsync(Locations.FilePath, data.locations);
            _discoverGen++;   // تست خودکارِ لیست قبلی دیگه ردیف اضافه نمی‌کنه
            _discovering = false;
            LoadConfigs();
        }

        // لیست همون روزی که این نسخه ساخته شده (همراه برنامه). کهنه‌ست ولی برای شروع کافیه: اگه حتی یکی‌ش کار کنه،
        // لیست تازه از داخل همون گرفته می‌شه. تاریخش قدیمی گذاشته می‌شه تا دفعه‌ی بعد دوباره دانلود امتحان بشه.
        private async Task UseSeedListAsync()
        {
            try
            {
                using (var src = await FileSystem.OpenAppPackageFileAsync("seed_servers.txt"))
                using (var dst = File.Create(CloudPath))
                    await src.CopyToAsync(dst);
                File.SetLastWriteTime(CloudPath, DateTime.Now.AddDays(-1));
                _discoverGen++;
                _discovering = false;
                LoadConfigs();
            }
            catch { }
        }

        // آینه‌ها روی این اینترنت بسته‌ان: لیست تازه از داخل اتصال خود درفش، یا اگه وصل نیستیم، از داخل سریع‌ترین سرور سالم
        // (با یه xray موقت). بعدش سرورهای لیست تازه تست می‌شن.
        private async Task FetchListThroughServerAsync()
        {
            if (!_listDownloadFailed || _isUpdating) return;
            var best = isConnected ? null : WorkingServers(anyLocation: true).FirstOrDefault();
            if (!isConnected && best == null) return;
            _isUpdating = true;
            XrayProc? proc = null; int port = XrayProc.SessionPort; string? configPath = null;
            try
            {
                if (best != null) (proc, port, configPath) = await StartTestXray(best.Config);
                var data = await DownloadListAsync(socksPort: port);
                StopTestXray(proc, port, configPath); proc = null;
                await SaveListAsync(data);
                _listDownloadFailed = false;
                if (!_connecting) StatusLabel.Text = "لیست تازه از داخل یک سرور سالم گرفته شد.";
            }
            catch { return; }
            finally
            {
                if (proc != null) StopTestXray(proc, port, configPath);
                _isUpdating = false;
            }
            await DiscoverAsync(fresh: false);
        }

        // اول از راه پروکسی سیستم (اگه کاربر به یه VPN وصله)، بعد مستقیم، بعد از داخل اتصال خود درفش (اگه وصلیم)
        private async Task<bool> DownloadListAnyWayAsync()
        {
            for (int way = 0; way < 3; way++)
            {
                if (way == 2 && !isConnected) break;
                try { await SaveListAsync(await DownloadListAsync(useSystemProxy: way == 0, socksPort: way == 2 ? XrayProc.OwnPort : null)); return true; }
                catch { }
            }
            return false;
        }

        // لیست تازه بدون تست (جستجوی دوباره‌ی خودکار، که بعدش خودش همه رو از نو تست می‌کنه)
        private async Task<bool> DownloadFreshListAsync()
        {
            if (_isUpdating) return false;
            _isUpdating = true;
            try { return await DownloadListAnyWayAsync(); }
            finally { _isUpdating = false; }
        }

        private static async Task<(string list, string? sources, string? locations)> DownloadListAsync(bool useSystemProxy = false, int? socksPort = null)
        {
            var timeout = TimeSpan.FromSeconds(socksPort != null ? 25 : useSystemProxy ? 12 : 20);
            using var client = socksPort is int port ? XrayProc.SocksClient(port, timeout)
                                                     : new HttpClient(new HttpClientHandler { UseProxy = useSystemProxy }) { Timeout = timeout };
            var (list, mirror) = await FetchNewestListAsync(client);
            // منبع هر کانفیگ و مکانش (کشور و شهر) اختیاری‌ان؛ از همون آینه‌ای که لیست اومد، تا با همون نسخه جور باشن
            string? sources = await FetchJsonAsync(client, mirror, "derafsh_sources.json");
            string? locations = await FetchJsonAsync(client, mirror, "derafsh_locations.json");
            // تجربه‌ی بقیه‌ی کاربرها روی هر اینترنت (CommunityReports)؛ اختیاری
            string? networks = await FetchJsonAsync(client, mirror, "derafsh_networks.json");
            if (networks != null) try { await File.WriteAllTextAsync(CommunityReports.HintsPath, networks); } catch { }
            return (list, sources, locations);
        }

        private static bool IsJsonObject(string text) => text.TrimStart().StartsWith('{') && text.TrimEnd().EndsWith('}');

        private static async Task<string?> FetchJsonAsync(HttpClient client, string mirror, string file)
        {
            try
            {
                string text = await client.GetStringAsync(mirror + file);
                if (IsJsonObject(text)) return text;
            }
            catch { }
            try { return await FetchAnyMirrorAsync(client, file, IsJsonObject); } catch { return null; }
        }

        // لیست از همه‌ی آینه‌ها با هم. بعضی آینه‌ها (fastly، gcore، githack) تا مدتی نسخه‌ی قبلی رو می‌دن؛ بعد از اولین جواب
        // سالم، ۲ ثانیه برای بقیه صبر می‌شه و تازه‌ترین برداشته می‌شه (زمان ساخت توی خط اول: «# Derafsh 2026-11-12T15:09:20Z»).
        // لیست کامل ۵۰۰ خطه؛ کمتر از ۲۰۰ یعنی نصفه رسیده (بعضی آینه‌ها فایل بزرگ رو نصفه می‌دن).
        private static async Task<(string text, string mirror)> FetchNewestListAsync(HttpClient client)
        {
            var cts = new CancellationTokenSource(client.Timeout);
            async Task<(string? text, string mirror)> Fetch(string mirror)
            {
                try
                {
                    using var res = await client.GetAsync(mirror + "derafsh_servers.txt", HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    if (!res.IsSuccessStatusCode) return (null, mirror);
                    string text = await res.Content.ReadAsStringAsync(cts.Token);
                    return (text.Count(c => c == '\n') >= 200 && text.Contains("://") ? text : null, mirror);
                }
                catch { return (null, mirror); }
            }
            var pending = ListMirrors.Select(Fetch).ToList();
            (string text, string mirror)? best = null;
            DateTime? graceEnd = null;
            while (pending.Count > 0)
            {
                var next = Task.WhenAny(pending);
                if (graceEnd is { } end)
                {
                    var left = end - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || await Task.WhenAny(next, Task.Delay(left)) != next) break;
                }
                var done = await next;
                pending.Remove(done);
                var (text, mirror) = await done;
                if (text == null) continue;
                if (best == null || string.CompareOrdinal(Stamp(text), Stamp(best.Value.text)) > 0) best = (text, mirror);
                graceEnd ??= DateTime.UtcNow.AddSeconds(2);
            }
            cts.Cancel();
            return best ?? throw new HttpRequestException("No mirror answered.");

            static string Stamp(string list)
            {
                var m = Regex.Match(list.Length > 200 ? list[..200] : list, @"^# Derafsh (\S+)");
                return m.Success ? m.Groups[1].Value : "";   // لیست‌های قدیمی این خط رو ندارن
            }
        }

        // همه‌ی آینه‌ها با هم؛ اولین جوابی که سالم برسه برداشته می‌شه و بقیه لغو می‌شن
        private static async Task<string> FetchAnyMirrorAsync(HttpClient client, string file, Func<string, bool> valid)
        {
            using var cts = new CancellationTokenSource(client.Timeout);
            var pending = ListMirrors.Select(m => client.GetAsync(m + file, HttpCompletionOption.ResponseHeadersRead, cts.Token)).ToList();
            try
            {
                while (pending.Count > 0)
                {
                    var first = await Task.WhenAny(pending);
                    pending.Remove(first);
                    if (!first.IsCompletedSuccessfully) continue;
                    using var res = first.Result;
                    if (!res.IsSuccessStatusCode) continue;
                    try { string text = await res.Content.ReadAsStringAsync(cts.Token); if (valid(text)) return text; }
                    catch { }
                }
                throw new HttpRequestException("No mirror answered.");
            }
            finally
            {
                cts.Cancel();
                foreach (var t in pending) _ = t.ContinueWith(x => { if (x.IsCompletedSuccessfully) x.Result.Dispose(); });
            }
        }

        // کانفیگ شخصی: لینک‌های خود کاربر، یا لینک اشتراک (https://…) که دانلود می‌شه و کانفیگ‌هاش اضافه می‌شن. دکمه توی همه‌ی
        // لیست‌ها هست (قبلاً فقط وقتی لیست «شخصی» انتخاب شده بود دیده می‌شد و کاربرها پیداش نمی‌کردن)؛ بعدش لیست شخصی باز می‌شه
        // و کانفیگ‌های تازه تست می‌شن.
        private static readonly Regex ConfigLinkRegex = new(@"(vmess|vless|ss|trojan|hysteria2?)://[a-zA-Z0-9\-\._~:/\?#@!$&'()*+,;=%]+");
        private static readonly Regex SubscriptionRegex = new(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase);

        private async void OnAddCustomConfigClicked(object sender, EventArgs e)
        {
            // فقط اگه توی کلیپ‌بورد لینک کانفیگ هست، از قبل پرش کن (متن‌های دیگه کاربر نمایش داده نشه)
            string initial = "";
            if (Clipboard.Default.HasText)
            {
                string clip = await Clipboard.Default.GetTextAsync() ?? "";
                if (ConfigLinkRegex.IsMatch(clip)) initial = clip;
            }
            string input = await DisplayPromptAsync("افزودن کانفیگ شخصی",
                "لینک کانفیگ (vless، vmess، ss، trojan، hysteria2) یا لینک اشتراک (https://…) را اینجا بچسبانید. چندتا با هم هم می‌شود.",
                "افزودن", "لغو", initialValue: initial);
            if (string.IsNullOrWhiteSpace(input)) return;

            var found = ConfigLinkRegex.Matches(input).Select(m => m.Value.Trim()).ToList();
            // لینک اشتراک: هر آدرس http(s) که خودش تکه‌ای از لینک یه کانفیگ نبود
            var subs = SubscriptionRegex.Matches(ConfigLinkRegex.Replace(input, " ")).Select(m => m.Value.TrimEnd('.', '،', ',', ')', ']')).Distinct().Take(5).ToList();
            int failedSubs = 0;
            if (subs.Count > 0)
            {
                AddConfigButton.IsEnabled = false;
                StatusLabel.Text = "در حال دریافت لینک اشتراک…";
                try
                {
                    foreach (var url in subs)
                    {
                        string? text = await DownloadSubscriptionAsync(url);
                        var links = text == null ? new List<string>() : ConfigLinkRegex.Matches(ConfigService.ExpandSubscription(text)).Select(m => m.Value.Trim()).ToList();
                        if (links.Count == 0) failedSubs++;
                        else RememberSubscription(url, links);   // از این به بعد هر ۶ ساعت خودکار تازه می‌شه (MainPage.Subscriptions.cs)
                        found.AddRange(links);
                    }
                }
                finally { AddConfigButton.IsEnabled = true; }
            }

            var existing = File.Exists(UserPath) ? (await File.ReadAllLinesAsync(UserPath)).Select(l => l.Trim()).ToHashSet() : new HashSet<string>();
            var fresh = found.Distinct().Where(l => !existing.Contains(l)).ToList();
            if (fresh.Count > 0)
            {
                await File.AppendAllLinesAsync(UserPath, fresh);
                if (_currentList != ListPersonal) { _currentList = ListPersonal; RefreshListPicker(); }
                LoadConfigs();
                StatusLabel.Text = $"{Fa(fresh.Count)} کانفیگ به لیست شخصی اضافه شد" + (failedSubs > 0 ? $"؛ {Fa(failedSubs)} لینک اشتراک باز نشد" : "") + ". در حال تست…";
                _ = TestRowsAsync(onlyUntested: true);
            }
            else if (failedSubs > 0)
                await DisplayAlertAsync("لینک اشتراک باز نشد",
                    "از این آدرس لیست کانفیگی دریافت نشد. آدرس را دوباره بررسی کنید؛ اگر سایتش فیلتر است، اول با درفش وصل شوید و دوباره «افزودن کانفیگ» را بزنید.", "باشه");
            else
                await DisplayAlertAsync("لینک تازه‌ای پیدا نشد",
                    "لینک کانفیگ باید با vless://، vmess://، ss://، trojan:// یا hysteria2:// شروع شود، و لینک اشتراک با https://. لینک‌هایی که از قبل در لیست شخصی هستند دوباره اضافه نمی‌شوند.", "باشه");
        }

        // لینک اشتراک: اول مستقیم (ویندوز با پروکسی سیستم، که اگه وصلید همون درفشه)؛ اگه نشد و وصلیم، از داخل اتصال درفش
        // (اندروید: خود برنامه بیرون از VPN است، پس سایت‌های فیلتر فقط از این راه باز می‌شن).
        // SocketsHttpHandler نه HttpClientHandler: روی اندروید HttpClientHandler همون کلاینت خود اندرویده که لینک http:// رو رد
        // می‌کنه (cleartext)، و پنل خیلی از فروشنده‌ها لینک اشتراک http با IP و پورت می‌ده.
        private async Task<string?> DownloadSubscriptionAsync(string url)
        {
            foreach (bool throughDerafsh in isConnected ? new[] { false, true } : new[] { false })
            {
                try
                {
                    using var client = throughDerafsh ? XrayProc.SocksClient(XrayProc.OwnPort, TimeSpan.FromSeconds(20))
                                                      : new HttpClient(new SocketsHttpHandler { UseProxy = true }) { Timeout = TimeSpan.FromSeconds(15) };
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Derafsh");
                    string text = await client.GetStringAsync(url);
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
                catch { }
            }
            return null;
        }

        // ---------- اشتراک‌گذاری کانفیگ‌ها ----------

        // اشتراک یک کانفیگ: QR (برای اسکن با گوشی دیگه) به‌علاوه‌ی «کپی لینک» و «فرستادن»
        private async Task ShareServerAsync(Server s) =>
            await Navigation.PushModalAsync(new QrPage(string.IsNullOrEmpty(s.City) ? "کانفیگ" : s.City, s.Config,
                "با دوربین برنامه‌ی VPN یک گوشی دیگر اسکن کنید، مثلاً v2rayNG یا Hiddify یا V2Box یا Streisand. یا لینک را کپی کنید یا بفرستید."));

        // لینک اشتراک درفش (برای آیفون و برنامه‌های دیگر)، با QR
        private async void OnShareSubscriptionClicked(object sender, EventArgs e) =>
            await Navigation.PushModalAsync(new QrPage("لینک اشتراک درفش", SubscriptionUrl,
                "برای آیفون و برنامه‌های دیگر: این QR را در Hiddify یا V2Box یا Streisand یا v2rayNG اسکن کنید، یا لینک را به‌عنوان اشتراک اضافه کنید. لیست هر ۲ ساعت خودکار تازه می‌شود."));

        // اشتراک همه‌ی سرورهایی که الان جواب می‌دن، یکجا (هر لینک در یک خط)
        private async void OnShareWorkingClicked(object sender, EventArgs e)
        {
            var working = WorkingServers(anyLocation: true).Select(s => s.Config).Distinct().ToList();
            if (!working.Any())
            {
                await DisplayAlertAsync("هنوز سرور سالمی نیست", "فقط سرورهایی اشتراک گذاشته می‌شوند که در تست جواب داده‌اند. صبر کنید تست تمام شود، یا «تست دوباره» را بزنید.", "باشه");
                return;
            }
            try
            {
                await Share.Default.RequestAsync(new ShareTextRequest
                {
                    Text = string.Join("\n", working),
                    Title = $"Derafsh — {working.Count} working server(s)",
                });
                StatusLabel.Text = $"{Fa(working.Count)} سرور سالم برای اشتراک آماده شد";
            }
            catch { StatusLabel.Text = "اشتراک‌گذاری انجام نشد."; }
        }

        // ---------- کارهای هر ردیف (دکمه‌ی «⋯») و کارهای کم‌استفاده‌ی لیست («بیشتر…») ----------

        private async void OnRowMoreClicked(object sender, EventArgs e)
        {
            if (sender is not Button { CommandParameter: Server s }) return;
            const string Connect = "اتصال به همین سرور", Test = "تست سرعت و پینگ", Gemini = "بررسی Gemini", ShareIt = "اشتراک: QR و لینک",
                         Save = "افزودن به لیست شخصی", Delete = "حذف از لیست شخصی";
            string star = s.IsFavorite ? "برداشتن ستاره" : "ستاره (همیشه اول لیست)";
            var buttons = new List<string> { Connect, Test, Gemini, ShareIt, star };
            if (s.ShowSave) buttons.Add(Save);
            string? choice = await DisplayActionSheetAsync(s.City, "لغو", s.IsRemovable ? Delete : null, buttons.ToArray());
            switch (choice)
            {
                case Connect: SelectServer(s); break;
                case Test: _ = PingSingle(s.Config); break;
                case Gemini: _ = TestGemini(s.Config); break;
                case ShareIt: await ShareServerAsync(s); break;
                case Save: await SaveToPersonal(s); break;
                case Delete: await DeleteServer(s); break;
                default: if (choice == star) ToggleFavorite(s); break;
            }
        }

        private async void OnListMoreClicked(object sender, EventArgs e)
        {
            bool online = _currentList == ListOnline, personal = _currentList == ListPersonal;
            const string SaveList = "ذخیره‌ی سالم‌ها به‌عنوان لیست", ShareWorking = "اشتراک همه‌ی سالم‌ها", DeleteList = "حذف این لیست",
                         Subscriptions = "لینک‌های اشتراک", Refresh = "دریافت لیست تازه";
            var buttons = new List<string>();
            if (online) buttons.Add(Refresh);   // کم پیش می‌آد لازم بشه: هر ۲ ساعت تازه می‌شه و وقتی هیچ سروری پیدا نشه خودش می‌گیره
            if (personal) buttons.Add(Subscriptions);
            if (online || personal) buttons.Add(SaveList);
            buttons.Add(ShareWorking);
            string? choice = await DisplayActionSheetAsync("این لیست", "لغو", online || personal ? null : DeleteList, buttons.ToArray());
            switch (choice)
            {
                case SaveList: OnSaveListClicked(sender, e); break;
                case ShareWorking: OnShareWorkingClicked(sender, e); break;
                case DeleteList: OnDeleteSavedListClicked(sender, e); break;
                case Subscriptions: await ManageSubscriptionsAsync(); break;
                case Refresh: await UpdateOnlineConfigs(); break;
            }
        }

        private async Task SaveToPersonal(Server s)
        {
            try
            {
                var lines = File.Exists(UserPath) ? await File.ReadAllLinesAsync(UserPath) : Array.Empty<string>();
                if (lines.Any(l => l.Trim() == s.Config)) { StatusLabel.Text = $"{Q(s.City)} از قبل در لیست شخصی هست"; return; }
                await File.AppendAllLinesAsync(UserPath, new[] { s.Config });
                StatusLabel.Text = $"{Q(s.City)} به لیست شخصی اضافه شد";
            }
            catch { StatusLabel.Text = "این کانفیگ ذخیره نشد."; }
        }

        private async Task DeleteServer(Server s)
        {
            if (!await DisplayAlertAsync("این کانفیگ حذف شود؟", $"{Q(s.City)} از لیست شخصی شما حذف می‌شود.", "حذف", "لغو")) return;
            try
            {
                var lines = (await File.ReadAllLinesAsync(UserPath)).ToList();
                lines.RemoveAll(l => l.Trim() == s.Config);
                await File.WriteAllLinesAsync(UserPath, lines);
                LoadConfigs();
                StatusLabel.Text = $"{Q(s.City)} حذف شد";
            }
            catch { StatusLabel.Text = "این کانفیگ حذف نشد."; }
        }

        // زدن روی یه ردیف: همین سرور برای اتصال انتخاب می‌شه (انتخاب دستی)
        private void OnServerSelected(object sender, SelectedItemChangedEventArgs e)
        {
            if (e.SelectedItem is not Server s) return;
            ServerListView.SelectedItem = null;   // انتخاب رو خودمون با حاشیه‌ی طلایی نشون می‌دیم
            SelectServer(s);
        }

        private void SelectServer(Server s)
        {
            if (!_autoServer && _currentServer?.Config == s.Config) return;
            ChooseServer(s);
            if (isConnected)
            {
                StatusLabel.Text = $"در حال رفتن به {Q(s.City)}…";
                Disconnect();
                Task.Delay(500).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => OnConnectButtonClicked(this, EventArgs.Empty)));
            }
            else StatusLabel.Text = $"{Q(s.City)} انتخاب شد. «اتصال» را بزنید.";
        }

        private void ChooseServer(Server s)
        {
            _autoServer = false;
            foreach (var item in AllServers) item.IsSelected = item.Config == s.Config;
            _currentServer = s;
            UpdateHome();
        }

        private void OnAutoServerClicked(object sender, EventArgs e)
        {
            _autoServer = true;
            ConnectionGuard.Pinned = false;   // وصلیم: از همین الان نگهبان اگه لازم شد عوض می‌کنه
            foreach (var item in AllServers) item.IsSelected = false;
            if (!isConnected) _currentServer = null;
            UpdateHome();
            StatusLabel.Text = isConnected
                ? "از این به بعد اگر این سرور قطع یا کند شود، درفش خودش به سرور سالم دیگری می‌رود."
                : "سرور خودکار انتخاب می‌شود: سریع‌ترین سروری که روی این اینترنت جواب بدهد.";
        }

        private void ToggleFavorite(Server s)
        {
            var favs = ReadFavorites();
            s.IsFavorite = !s.IsFavorite;
            if (s.IsFavorite) favs.Add(FavKey(s.Config)); else favs.Remove(FavKey(s.Config));
            try { File.WriteAllText(FavoritesPath, JsonSerializer.Serialize(favs.ToList())); } catch { }

            foreach (var x in RowsOf(s.Config)) x.IsFavorite = s.IsFavorite;
            ResortList();
        }

        // ستاره‌دارها: لینک بدون اسم، چون اسم کانفیگ‌های لیست آنلاین هر بار ممکنه عوض بشه («🇩🇪 Berlin 2» → «🇩🇪 Berlin 3»)
        private HashSet<string> ReadFavorites()
        {
            try { if (File.Exists(FavoritesPath)) return (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FavoritesPath)) ?? new()).Select(FavKey).ToHashSet(); } catch { }
            return new();
        }

        private static string FavKey(string link) => link.Split('#')[0].Trim();

        private static Dictionary<string, string> ReadJsonDict(string path)
        {
            try { if (File.Exists(path)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new(); } catch { }
            return new();
        }

        // منبع، ستاره و نتیجه تست‌های قبلی رو به هر کانفیگ می‌ده
        private void Decorate(List<Server> list, Dictionary<string, string> sources, HashSet<string> favs)
        {
            foreach (var s in list)
            {
                if (sources.TryGetValue(s.Config, out var src)) s.Source = src;
                s.IsFavorite = favs.Contains(FavKey(s.Config));
                s.GeminiStatus = _geminiCache.TryGetValue(s.Config, out var g) ? g : "";
                s.Ping = _pingCache.TryGetValue(s.Config, out var p) ? p : -1;
                s.Speed = _speedCache.TryGetValue(s.Config, out var sp) ? sp : -1;
                s.IsPinging = _pinging.Contains(s.Config);
                s.IsSelected = !_autoServer && _currentServer?.Config == s.Config;
            }
        }

        // ---------- صفحه‌ی اصلی ----------

        private bool RequireGemini => GeminiCheck.IsToggled;

        private void OnGeminiLabelTapped(object sender, TappedEventArgs e) => GeminiCheck.IsToggled = !GeminiCheck.IsToggled;
        private void OnGeminiOptionChanged(object sender, ToggledEventArgs e)
        {
            Preferences.Default.Set("require_gemini", e.Value);
            UpdateHome();
            UpdatePool();   // وصلیم: صف زاپاس‌های نگهبان با همین گزینه
        }

        // متن‌های صفحه‌ی اصلی: «اتصال» کجا وصل می‌شه (یه کشور یا شهر، یا سروری که کاربر دستی زده)
        private void UpdateHome()
        {
            bool manual = !_autoServer && _currentServer != null;
            AutoServerButton.IsVisible = manual;
            string selected = Locations.Selected;
            LocationTitleLabel.IsVisible = !manual;   // سرور دستی رو خط بالایی (ConnDetailLabel) همین الان نشون می‌ده
            LocationTitleLabel.Text = selected.Length == 0 ? "مکان: خودکار، هر کشوری"
                : $"مکان: {Locations.Flag(Locations.Split(selected).cc)} {Locations.Describe(selected)}".Replace("  ", " ");
            if (!isConnected && !_connecting) SetConnState(ConnState.Disconnected);
        }

        // ---------- اتصال ----------

        private enum ConnState { Disconnected, Finding, Connecting, Connected }
        private bool _connecting, _cancelFind;

        private readonly Stopwatch _session = new();
        private IDispatcherTimer? _sessionTimer;

        private string _connectionDetails = "";

        private async void OnDetailsClicked(object sender, EventArgs e)
        {
            // One fact per line. Latin parts (place, IP) are isolated (LRI…PDI) so they keep their own order in RTL text.
            var lines = new List<string>();
            if (LocationTitleLabel.IsVisible) lines.Add(LocationTitleLabel.Text);
            var parts = _connectionDetails.Split("  ·  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (i == 0) lines.Add($"سرور: {part}");
                else if (part.StartsWith("IP ", StringComparison.Ordinal))
                {
                    string ip = part[3..];
                    lines.Add(System.Net.IPAddress.TryParse(ip, out _) ? $"آی‌پی خروجی: \u2066{ip}\u2069" : $"آی‌پی {ip}");
                }
                else if (part.Any(c => c is >= '\u0600' and <= '\u06FF')) lines.Add(part);
                else lines.Add($"محل خروجی: \u2066{part}\u2069");
            }
            await DisplayAlertAsync("جزئیات اتصال", string.Join("\n", lines), "بستن");
        }

        private void ShowSession(bool connected)
        {
            if (connected == _session.IsRunning) return;
            Sunrise.CancelAnimations();
            _ = Sunrise.FadeToAsync(connected ? 1 : 0, 450, Easing.CubicInOut);
            if (!connected)
            {
                _sessionTimer?.Stop();
                _session.Reset();
                SessionTime.Text = "00:00:00";
                return;
            }

            _session.Start();
            if (_sessionTimer == null)
            {
                _sessionTimer = Dispatcher.CreateTimer();
                _sessionTimer.Interval = TimeSpan.FromSeconds(1);
                _sessionTimer.Tick += (_, _) => { if (HomeView.IsVisible) ShowSessionTime(); };
            }
            _sessionTimer.Start();
        }

        private void ShowSessionTime()
        {
            var elapsed = _session.Elapsed;
            SessionTime.Text = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        }

        private void SetConnState(ConnState state, string? detail = null)
        {
            string text, stateText, mini;
            bool on = state == ConnState.Connected, busy = state is ConnState.Finding or ConnState.Connecting;
            switch (state)
            {
                case ConnState.Finding:
                    text = "لغو"; stateText = "در حال پیدا کردن سرور…";
                    detail ??= (Locations.Selected.Length > 0 ? $"سرورهای {Locations.Describe(Locations.Selected)} روی همین اینترنت تست می‌شوند" : "سرورها روی همین اینترنت تست می‌شوند")
                               + (RequireGemini ? "، همراه با Gemini" : "");
                    mini = stateText;
                    break;
                case ConnState.Connecting:
                    text = "در حال اتصال…"; stateText = "در حال اتصال…";
                    detail ??= _currentServer?.City ?? "";
                    mini = $"در حال اتصال به {Q(_currentServer?.City)}…";
                    break;
                case ConnState.Connected:
                    text = "قطع اتصال"; stateText = "وصل هستید";
                    detail ??= "";
                    mini = $"وصل به {Q(_currentServer?.City ?? Preferences.Default.Get("connected_name", ""))}";
                    break;
                default:
                    text = "اتصال"; stateText = "وصل نیستید";
                    detail ??= DisconnectedDetail();
                    mini = _autoServer || _currentServer == null ? "وصل نیستید · سرور خودکار" : $"وصل نیستید · {Q(_currentServer.City)}";
                    break;
            }

#if WINDOWS
            WinUI.Tray.SetTooltip(on ? $"درفش · وصل به {_currentServer?.City ?? Preferences.Default.Get("connected_name", "")}" : $"درفش · {stateText}");
#endif
            ShowSession(on);
            // دایره: بنفش (اتصال)، طلایی (در حال کار؛ وسط پیدا کردن سرور «لغو»)، سبز (وصل). اسمش برای صفحه‌خوان همون کاریه که می‌کنه
            ConnCircle.BackgroundColor = Res<Color>(on ? "Success" : busy ? "Accent" : "Iris");
            ConnCircle.Opacity = state == ConnState.Connecting ? 0.75 : 1;
            ConnBusyLabel.IsVisible = state == ConnState.Finding;
            ConnStateLabel.TextColor = Res<Color>(on ? "Success" : busy ? "Accent" : "TextPrimary");
            SemanticProperties.SetDescription(ConnectButton, text);
            ToolTipProperties.SetText(ConnectButton, text);
            ConnectButton.IsEnabled = state != ConnState.Connecting;
            ConnRing.Stroke = new SolidColorBrush(Res<Color>(on ? "Success" : busy ? "Warning" : "Hairline"));
            ConnStateLabel.Text = stateText;
            ConnDetailLabel.IsVisible = !string.IsNullOrWhiteSpace(detail);
            SunriseCaption.IsVisible = on;
            SessionTime.IsVisible = on;
            _connectionDetails = on ? detail : "";
            DetailsButton.IsVisible = on && !string.IsNullOrWhiteSpace(detail);
            // Keep verification failures visible. Only collapse the technical IP report.
            int ipStart = detail.IndexOf("  ·  IP ", StringComparison.Ordinal);
            bool verified = on && ipStart > 0 && System.Net.IPAddress.TryParse(detail[(ipStart + "  ·  IP ".Length)..].Trim(), out _);
            ConnDetailLabel.Text = verified ? detail.Split("  ·  ")[0] : detail;
            ManualSwitchButton.IsVisible = on;
            ChangePlaceButton.IsVisible = !on && !busy;

            MiniDot.Color = Res<Color>(on ? "Success" : busy ? "Warning" : "TextMuted");
            MiniStateLabel.Text = mini;
            MiniConnectButton.Style = Res<Style>(on ? "SecondaryButton" : "PrimaryButton");
            MiniConnectButton.Text = text;
            MiniConnectButton.IsEnabled = state != ConnState.Connecting;
        }

        private string DisconnectedDetail()
        {
            if (!_autoServer && _currentServer != null)
                return $"سرور انتخابی شما: {Q(_currentServer.City)}" + (_currentServer.Ping is > 0 and < NoReply ? $"  ·  {Ms(_currentServer.Ping)}" : "");
            var best = WorkingServers().FirstOrDefault();
            if (best != null && !RequireGemini) return $"بهترین سرور الان: {Q(best.City)}  ·  " + (best.Speed > 0 ? $"{Kbs(best.Speed)}  ·  " : "") + Ms(best.Ping);
            if (_discovering)
                return Locations.Selected.Length > 0 ? $"سرورهای {Locations.Describe(Locations.Selected)} روی همین اینترنت تست می‌شوند…" : "سرورها روی همین اینترنت تست می‌شوند…";
            string where = Locations.Selected.Length > 0 ? $" در {Locations.Describe(Locations.Selected)}" : "";
            return RequireGemini ? $"سریع‌ترین سروری{where} که Gemini را باز کند انتخاب می‌شود" : $"سریع‌ترین سروری{where} که روی همین اینترنت جواب بدهد انتخاب می‌شود";
        }

        private async void OnConnectButtonClicked(object sender, EventArgs e)
        {
            if (_connecting) { _cancelFind = true; return; }   // وسط «پیدا کردن سرور» دکمه «لغو» است
            if (isConnected) { Disconnect(); return; }
#if WINDOWS
            if (await RestartForTunnelAsync()) return;   // حالت تونل: اول درفش با دسترسی مدیر دوباره باز می‌شه
#endif
            _connecting = true; _cancelFind = false;
            try
            {
                // اینترنت همین الان عوض شده: اول بفهمه کدوم اینترنته، وگرنه سراغ سرورهای اینترنت قبلی می‌رفت
                if (_networkCheck is { IsCompleted: false } check)
                {
                    SetConnState(ConnState.Finding, "اینترنت عوض شده؛ در حال شناختن اینترنت تازه…");
                    await check;
                }
                if (!_autoServer && _currentServer != null) { await ConnectToAsync(_currentServer, quiet: false); return; }

                // خودکار: اگه سرور انتخاب‌شده بعد از وصل شدن جواب نداد، سرور بعدی (تا سه تا)
                for (int attempt = 1; attempt <= 3 && !_cancelFind; attempt++)
                {
                    var target = await PickBestServerAsync();
                    if (target == null) return;
                    if (await ConnectToAsync(target, quiet: attempt < 3)) return;
                    StatusLabel.Text = $"{Q(target.City)} جواب نداد؛ سرور بعدی امتحان می‌شود…";
                }
            }
            finally
            {
                _connecting = false;
                if (!isConnected) SetConnState(ConnState.Disconnected);
            }
        }

        // سریع‌ترین سرور سالم (و اگه گزینه‌ی جمینی روشنه، سریع‌ترینی که جمینی رو باز می‌کنه).
        // اگه هنوز چیزی پیدا نشده، صبر می‌کنه تا تست خودکار اولین سرورهای سالم رو پیدا کنه.
        private async Task<Server?> PickBestServerAsync()
        {
            SetConnState(ConnState.Finding);
            var sw = Stopwatch.StartNew();
            bool retested = false;
            while (!_cancelFind)
            {
                var working = WorkingServers();
                // روی اینترنت‌هایی مثل همراه اول بیشتر سرورها خیلی کندن (حدود ۵ کیلوبایت بر ثانیه، ویدیو می‌ایسته)؛ تا وقتی
                // تست ادامه داره، تا ۴۰ ثانیه صبر برای یه سرور سریع، وگرنه همون کندها
                int bucket = working.Any() ? SpeedBucket(_speedCache.GetValueOrDefault(working[0].Config, -1)) : 3;
                bool onlySlow = bucket == 2;
                if (onlySlow && _discovering && sw.Elapsed < TimeSpan.FromSeconds(40))
                {
                    SetConnState(ConnState.Finding, "فقط سرورهای کند جواب داده‌اند؛ دنبال یک سرور سریع‌تر…");
                    await Task.Delay(700);
                    continue;
                }
                // نتیجه‌ها یکی‌یکی می‌رسن؛ اولین سرور سالم اگه برای ویدیو کنده یا یوتیوب رو باز نمی‌کنه، تا ۱۵ ثانیه صبر برای یه بهتر.
                // ۱.۱۴.۰ فوراً همون اولی رو برمی‌داشت و سرورهای متوسط وسط کار قطع می‌شدن؛ ۱.۱۳ آخر هر دسته بهترین رو برمی‌داشت.
                bool weak = working.Any() && (bucket == 1 || NoYouTube.Contains(working[0].Config));
                if (weak && _discovering && sw.Elapsed < TimeSpan.FromSeconds(15))
                {
                    await Task.Delay(700);
                    continue;
                }
                if (working.Any())
                {
                    if (!RequireGemini) return working.First();
                    var withGemini = await FirstWithGeminiAsync(working);
                    if (withGemini != null) return withGemini;
                }
                bool searching = _discovering || _isUpdating;
                if (!searching && !_discoveryDone) { _ = DiscoverAsync(fresh: false); searching = true; }
                // کل لیست قبلاً تست شده و هیچی سالم نمونده (مثلاً همون سالم‌ها یکی‌یکی مردن): یه بار همه از نو، بعد «پیدا نشد»
                if (!searching && !retested && !working.Any()) { retested = true; _ = DiscoverAsync(fresh: true); searching = true; }
                if (!searching || sw.Elapsed > TimeSpan.FromMinutes(3))
                {
                    // توی مکان انتخابی هیچی جواب نداد: کل همون کشور، یا هر کشوری
                    string selected = Locations.Selected;
                    if (selected.Length > 0 && !(RequireGemini && working.Any()))
                    {
                        var (cc, city) = Locations.Split(selected);
                        string wider = $"هر شهری در {Locations.CountryName(cc)}", anywhere = "خودکار، هر کشوری";
                        var options = city.Length > 0 ? new[] { wider, anywhere } : new[] { anywhere };
                        string? pick = await DisplayActionSheetAsync($"در {Locations.Describe(selected)} فعلاً سروری روی این اینترنت جواب نداد. کجا وصل شود؟",
                                                                     "لغو", null, options);
                        if (pick != wider && pick != anywhere) { StatusLabel.Text = "اتصال لغو شد. می‌توانید مکان دیگری انتخاب کنید."; return null; }
                        Locations.Selected = pick == anywhere ? "" : cc;
                        UpdateHome();
                        LoadConfigs();
                        _discoveryDone = false;
                        _ = DiscoverAsync(fresh: false);
                        SetConnState(ConnState.Finding);
                        sw.Restart();
                        continue;
                    }
                    await DisplayAlertAsync("سرور مناسبی پیدا نشد",
                        RequireGemini && working.Any()
                            ? "سرورهایی که روی این اینترنت جواب می‌دهند Gemini را باز نکردند. تیک Gemini را بردارید، یا کمی بعد دوباره امتحان کنید."
                            : "فعلاً هیچ سروری روی این اینترنت جواب نداد. کمی بعد دوباره «اتصال» را بزنید؛ لیست هر ۲ ساعت تازه می‌شود.",
                        "باشه");
                    return null;
                }
                await Task.Delay(700);
            }
            StatusLabel.Text = "پیدا کردن سرور لغو شد.";
            return null;
        }

        // سرورهای سالم روی همین اینترنت از همه‌ی لیست‌ها (آنلاین، شخصی، ذخیره‌شده‌ها)، سریع‌ترین اول؛ فقط مکان انتخابی
        private List<Server> WorkingServers(bool anyLocation = false)
        {
            var configs = new List<string>();
            try { if (File.Exists(UserPath)) configs.AddRange(File.ReadAllLines(UserPath).Select(l => l.Trim())); } catch { }
            configs.AddRange(_pingCache.Keys);
            var shown = AllServers;
            // سرعت مهم‌تر از پینگه (ویدیو با سرعت کم وسطش می‌ایسته)؛ بعد اون‌هایی که روی همین اینترنت قبلاً خوب بودن؛ بعد پینگ
            return configs.Distinct()
                .Where(c => _pingCache.TryGetValue(c, out var p) && p is > 0 and < NoReply)
                .Where(c => anyLocation || Locations.Matches(c))
                .OrderBy(c => NoYouTube.Contains(c))   // یوتیوب رو باز نمی‌کنه: ویدیو پخش نمی‌شه
                .ThenBy(c => SpeedBucket(_speedCache.GetValueOrDefault(c, -1)))
                .ThenByDescending(c => NetworkHistory.Score(c) + CommunityReports.Score(c) > 0.5)
                .ThenBy(c => _pingCache[c])
                .Select(c => shown.FirstOrDefault(x => x.Config == c) ?? NewServer(c))
                .OfType<Server>()
                .ToList();
        }

        // گزارش ناشناس نتیجه‌ی تست‌ها (CommunityReports)، از داخل همین اتصال؛ نیم دقیقه بعد از وصل شدن که اتصال جا افتاده
        private void SendReportsSoon() =>
            Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (isConnected) _ = CommunityReports.SendAsync();
            }));

        private Server? NewServer(string config)
        {
            var s = _configService.CreateServerObj(config, false);
            if (s != null) Decorate(new List<Server> { s }, _cloudSources, ReadFavorites());
            return s;
        }

        // وصل شدن به یه سرور و اطمینان از اینکه واقعاً از داخلش اینترنت باز می‌شه.
        // quiet: اگه نشد پیغام نده (حالت خودکار سرور بعدی رو امتحان می‌کنه)
        private async Task<bool> ConnectToAsync(Server target, bool quiet)
        {
            _currentServer = target;
            SetConnState(ConnState.Connecting);
            try
            {
                if (!XrayProc.EngineExists)
                {
                    await DisplayAlertAsync("موتور Xray پیدا نشد", "فایل موتور Xray کنار برنامه نیست. درفش را دوباره نصب کنید.", "باشه");
                    return false;
                }

#if WINDOWS
                PrepareTunnelDns();
#endif
                string configPath = Path.Combine(XrayProc.WorkDir, "config.json");
                await File.WriteAllTextAsync(configPath, await BuildXrayConfigAsync(target.Config, XrayProc.SessionPort));
                ConnectionGuard.CleanupFiles();

#if ANDROID
                // اندروید: سرویس VPN خودش xray و تونل رو بالا میاره (و نگهبان اتصال رو)
                if (!await VpnController.StartAsync(configPath, target.City, target.Config))
                    throw new Exception(VpnController.LastError ?? "VPN روشن نشد.");
#else
                xrayProcess?.Dispose(); xrayProcess = null;
                KillXray();
                xrayProcess = XrayProc.Start(configPath);
                if (!await XrayProc.WaitForPortAsync(XrayProc.SessionPort, 5000)) throw new Exception("موتور Xray با این کانفیگ روشن نشد.");
#endif

                // یه درخواست واقعی از داخل همین اتصال؛ سروری که فقط «وصل» می‌شه ولی اینترنت نمی‌ده قبول نیست
                if (!await ConnectionGuard.ProbeAsync(8) && !await ConnectionGuard.ProbeAsync(8))
                    throw new Exception("سرور وصل شد ولی اینترنت از داخلش باز نشد.");
                // یه دانلود کوتاه واقعی هم: بعضی سرورها تست رو رد می‌کنن و به درخواست کوچک جواب می‌دن، ولی درست بعد از وصل شدن بعد از
                // چند کیلوبایت می‌ایستن (مثلاً «London 1» روی همراه اول، ۶ دسامبر ۲۰۲۶: وصل شد و دانلود صفر). سرور خودکار: سرور بعدی؛
                // سرور انتخابی خود کاربر وصل می‌مونه (خودش خواسته)
                if (_autoServer && await ConnectionGuard.MeasureSpeedAsync(XrayProc.OwnPort, maxSeconds: 5, maxBytes: 250_000) < MinUsefulSpeed)
                    throw new Exception("سرور وصل شد ولی دانلود از داخلش رد نشد.");
#if WINDOWS
                EnableProxy();   // پروکسی سیستم فقط وقتی سرور واقعاً جواب داد؛ وگرنه اینترنت کاربر قطع می‌شد
#endif

                // IP و شهرِ سرور، از داخل خود اتصال
                var (ip, location) = await ConnectionGuard.ExitLocationAsync();
#if ANDROID
                DerafshVpnService.SetLocation(location);   // توی اعلان ثابت VPN هم نشون داده می‌شه
#endif

                isConnected = true;
                Preferences.Default.Set("connected_name", target.City);
                SetConnState(ConnState.Connected, ip != null
                    ? $"{Q(target.City)}  ·  {location}  ·  IP {ip}"
                    : $"{Q(target.City)}  ·  IP بررسی نشد؛ یک سایت را باز کنید تا مطمئن شوید");
                StatusLabel.Text = "";
                UpdateHome();
                ConnectionGuard.Pinned = !_autoServer;   // سرور انتخابی خود کاربر: نگهبان عوضش نمی‌کنه
                StartGuard();
                UpdatePool();
                SendReportsSoon();
                if (_listDownloadFailed) _ = FetchListThroughServerAsync();
                if (_updateTag == null) _ = CheckForUpdateAsync();   // شاید گیت‌هاب قبل از اتصال جواب نداده بود
#if WINDOWS
                _exitIp = ip;
                if (WinUI.Tunnel.WillRun) _ = StartTunnelAsync();
#endif
                return true;
            }
            catch (Exception ex)
            {
                _pingCache[target.Config] = NoReply;   // دفعه‌ی بعد سراغ سرور بعدی بره
                foreach (var x in RowsOf(target.Config)) x.Ping = NoReply;
                Disconnect();
                if (!quiet) await DisplayAlertAsync("وصل نشد", $"{ex.Message}\nدوباره «اتصال» را بزنید تا سرور دیگری امتحان شود.", "باشه");
                return false;
            }
        }


#if ANDROID
        // VPN از اعلان («قطع اتصال») یا تنظیمات اندروید قطع شده: صفحه هم «وصل نیستید» بشه
        private void SyncVpnState()
        {
            if (isConnected && !_connecting && !DerafshVpnService.IsRunning)
            {
                isConnected = false;
                if (_autoServer) _currentServer = null;
                SetConnState(ConnState.Disconnected);
                UpdateHome();
            }
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();
            SyncVpnState();
            // اندازه‌ی نوارهای سیستم گاهی بعد از اولین چیدمان آماده می‌شه
            ApplySystemBarInsets();
            FreeRemoteFocus();
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(400), () => { ApplySystemBarInsets(); FreeRemoteFocus(); });
        }
#endif

        private void Disconnect()
        {
            StopGuard();
#if ANDROID
            VpnController.Stop();
#else
            StopTunnel("disconnect");
            DisableProxy(); xrayProcess?.Dispose(); xrayProcess = null; KillXray();
#endif
            isConnected = false;
            if (_autoServer) _currentServer = null;
            // تست همه‌ی لیست (صفحه‌ی «سرورها») بعد از قطع اتصال ادامه پیدا نکنه
            _scanAllWhenDone = false;
            if (_discovering && _fullScanGen == _discoverGen)
            {
                _discoverGen++;
                _discovering = false;
                UpdateOnlineHeader();
                UpdateEmptyState();
            }
            SetConnState(ConnState.Disconnected);
            UpdateHome();
        }

        private static void KillXray()
        {
#if WINDOWS
            // xray‌های خود درفش که از اجرای قبلی مونده‌ن؛ xray‌های تستِ همین الان دست نمی‌خورن، و xray برنامه‌های دیگه
            // (مثلاً v2rayN که کاربر کنار درفش داره) هم نه: قبلاً هر xray روی سیستم بسته می‌شد
            string own = Path.GetFullPath(XrayProc.EnginePath);
            foreach (var p in Process.GetProcessesByName("xray"))
                try
                {
                    if (XrayProc.IsTestProcess(p.Id) || WinUI.Tunnel.IsTunnelProcess(p.Id)) continue;   // xray حالت تونل رو Tunnel خودش می‌بنده
                    string? path = p.MainModule?.FileName;
                    if (path != null && string.Equals(Path.GetFullPath(path), own, StringComparison.OrdinalIgnoreCase)) p.Kill();
                }
                catch { }
#endif
        }

        public static void CleanupOnExit()
        {
#if WINDOWS
            WinUI.Tunnel.StopNow("exit");   // اول تونل، با Ctrl+Break تا مسیرهای ویندوز رو خودش برداره
            RestoreProxy();   // فقط اگه خود درفش پروکسی رو عوض کرده بود
            KillXray();
#endif
        }

#if WINDOWS
        // پروکسی ویندوز: موقع اتصال تنظیم قبلی کاربر (مثلاً پروکسی یه VPN دیگه) ذخیره می‌شه و موقع قطع همون برمی‌گرده؛
        // قبلاً پروکسی کلاً خاموش می‌شد و تنظیم کاربر از دست می‌رفت. اگه برنامه وسط اتصال بسته بشه، دفعه‌ی بعد برمی‌گرده.
        private const string InternetSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        // پروکسی HTTP برای همه، نه «socks=»: کروم، اج و برنامه‌های Electron مقدار socks= ویندوز رو SOCKS4 می‌فهمن، یعنی اسم سایت
        // رو اول خود ویندوز با DNS اینترنت ایران پیدا می‌کنه (یه معطلی اضافه برای هر سایت تازه، و برای سایت‌های فیلتر جواب
        // دروغ)؛ خیلی از برنامه‌ها هم socks رو اصلاً نمی‌شناسن و بی‌پروکسی می‌رفتن. با HTTP اسم سایت مستقیم به xray می‌رسه.
        // پورت همونه: ورودی socks خود xray به درخواست HTTP هم جواب می‌ده (تست: CONNECT و GET معمولی، Xray 26.10.22).
        private const string DerafshProxy = "127.0.0.1:10809";
        private const string OldDerafshProxy = "socks=127.0.0.1:10809";   // تا ۱.۱۰.۵؛ اگه از اون موقع جا مونده، باز هم مال درفشه
        private static bool IsDerafshProxy(object? value) => value is DerafshProxy or OldDerafshProxy;

        private static void EnableProxy()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InternetSettings, true);
                if (key == null) return;
                if (!s_proxyEnabled && !IsDerafshProxy(key.GetValue("ProxyServer")))
                {
                    Preferences.Default.Set("prev_proxy_enable", key.GetValue("ProxyEnable") is int on ? on : 0);
                    Preferences.Default.Set("prev_proxy_server", key.GetValue("ProxyServer") as string ?? "");
                    Preferences.Default.Set("prev_proxy_saved", true);
                }
                key.SetValue("ProxyEnable", 1);
                key.SetValue("ProxyServer", DerafshProxy);
                s_proxyEnabled = true;
                RefreshProxy();
            }
            catch { }
        }

        private static void DisableProxy() => RestoreProxy();

        private static void RestoreProxy()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InternetSettings, true);
                if (key == null) return;
                // پروکسی الان مال درفش نیست (کاربر یا برنامه‌ی دیگه عوضش کرده): دست نمی‌زنیم
                if (!IsDerafshProxy(key.GetValue("ProxyServer"))) { s_proxyEnabled = false; return; }
                if (Preferences.Default.Get("prev_proxy_saved", false))
                {
                    key.SetValue("ProxyEnable", Preferences.Default.Get("prev_proxy_enable", 0));
                    key.SetValue("ProxyServer", Preferences.Default.Get("prev_proxy_server", ""));
                }
                else key.SetValue("ProxyEnable", 0);
                Preferences.Default.Remove("prev_proxy_saved");
                s_proxyEnabled = false;
                RefreshProxy();
            }
            catch { }
        }

        private static void RefreshProxy() { InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); }
#else
        private static void EnableProxy() {} private static void DisableProxy() {}
#endif

        // اسم سرورها و لیست‌ها اغلب لاتینه («@filembad»)؛ داخل جمله‌ی فارسی بدون «جداکننده‌ی جهت» (FSI…PDI)
        // ترتیب کلمه‌ها به هم می‌ریخت. FSI…PDI برای اندروید، و علامت راست‌به‌چپ (RLM) بعدش برای ویندوز که FSI رو نمی‌شناسه
        public static string Q(string? name) => $"\u200F«\u2068\u200E{name}\u200E\u2069»\u200F";
        public static string Ms(int ms) => $"\u200E{ms}\u00A0ms\u200E\u200F";

        // عدد با رقم فارسی، برای جمله‌های فارسی (پینگ‌ها لاتین می‌مونن تا ستونی مرتب باشن)
        public static string Fa(int n) => string.Concat(n.ToString().Select(c => char.IsAsciiDigit(c) ? (char)('۰' + (c - '0')) : c));
    }
}
