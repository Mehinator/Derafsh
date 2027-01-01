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
            VersionLabel.Text = $"DERAFSH  ·  {AppVersion.Current}";
            if (DebugLog.On)
                StatusLabel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Label.Text) && StatusLabel.Text is { Length: > 0 } t) DebugLog.Write("پیام: " + t); };

            GeminiCheck.IsToggled = Preferences.Default.Get("require_gemini", false);
            InitIranOption();
            RefreshListPicker();
            SetConnState(ConnState.Disconnected);
            HomeView.SizeChanged += (_, _) => LayoutHome();
            HomeHeader.SizeChanged += (_, _) => LayoutHome();
            HomeControls.SizeChanged += (_, _) => LayoutHome();
#if WINDOWS
            RestoreProxy();   // اگه دفعه‌ی قبل برنامه وسط اتصال بسته شده، پروکسی قبلی کاربر برمی‌گرده
            DropDeadProxy();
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
                SetConnState(ConnState.Connected, Rtl(Preferences.Default.Get("connected_name", "") + "  ·  VPN روشن است"));
                SendReportsSoon();
            }
#endif
            _ = ShowOpeningOnceAsync();
            StartUpdateChecks();
            Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                MoveOldSubscriptions();
                RefreshListPicker();
                LoadConfigs();
#if ANDROID
                // VPN از قبل روشنه با سروری که کاربر خودش انتخاب کرده بود: صفحه هم همون رو نشون بده (با «خودکار» برای برگشتن)
                if (isConnected && !_autoServer)
                {
                    string? pinned = DerafshVpnService.CurrentLink;
                    _currentServer = pinned == null ? null : AllServers.FirstOrDefault(x => x.Config == pinned) ?? NewServer(pinned);
                    if (_currentServer == null) { _autoServer = true; ConnectionGuard.Pinned = false; }
                    else MarkRows(pinned);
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

        // ---------- صفحه‌ی شروع ----------
        // یک جمله به یاد جان‌باختگان، روی صفحه‌ای که همون موقع پشتش داره کارش رو می‌کنه؛ با یک لمس زودتر می‌ره.
        // فقط اولین بار بعد از نصب: در ۱.۱۸ هر بار می‌اومد و باز شدن برنامه حدود ۳ ثانیه طولانی‌تر بود. کسی که از قبل لیست داره
        // تازه نصب نکرده (آپدیت)، پس نمی‌بیندش.
        private readonly TaskCompletionSource _openingTapped = new();
        private void OnOpeningTapped(object? sender, TappedEventArgs e) => _openingTapped.TrySetResult();

        private async Task ShowOpeningOnceAsync()
        {
            bool seen = Preferences.Default.Get("opening_seen", false) || File.Exists(CloudPath);
            Preferences.Default.Set("opening_seen", true);
            if (seen) return;
            OpeningView.IsVisible = true;
            // از وقتی که صفحه واقعاً دیده می‌شه، نه از وقت ساخته شدنش؛ وگرنه روی گوشی کند جمله خونده نمی‌شه
            if (!OpeningView.IsLoaded)
            {
                var shown = new TaskCompletionSource();
                OpeningView.Loaded += (_, _) => shown.TrySetResult();
                await Task.WhenAny(shown.Task, Task.Delay(5000));
            }
            // لوگو از صفحه‌ی شروع خود اندروید سر جاشه؛ جمله آروم زیرش میاد، بعد هر دو توی تاریکی محو می‌شن و
            // برنامه از همون تاریکی پیدا می‌شه (نه همه با هم، وگرنه لوگو روی دکمه‌ی اتصال می‌افته).
            // Delayها: اگه وسطش برنامه بره پشت، محو شدن می‌تونه نیمه‌کاره بمونه
            _ = OpeningText.FadeToAsync(1, 600, Easing.SinInOut);
            await Task.WhenAny(_openingTapped.Task, Task.Delay(1500));
            await Task.WhenAny(OpeningContent.FadeToAsync(0, 800, Easing.SinInOut), Task.Delay(1500));
            await Task.WhenAny(OpeningView.FadeToAsync(0, 500, Easing.SinInOut), Task.Delay(1200));
            OpeningView.IsVisible = false;
        }

        // ---------- عوض شدن اینترنت ----------
        // مثلاً از وای‌فای به اینترنت موبایل: نتیجه‌ی تست‌ها مال اینترنت قبلیه و روی این یکی معمولاً جواب نمی‌دن. قبلاً برنامه این رو
        // نمی‌فهمید، «اتصال» سراغ همون سرورها می‌رفت و اولش «سرور مناسبی پیدا نشد» می‌اومد (گزارش ۱۳ دسامبر ۲۰۲۶)، و نتیجه‌های
        // تازه هم به اسم اینترنت قبلی ثبت می‌شدن. حالا با هر تغییر شبکه (چند ثانیه بعد، وقتی جا افتاد) اینترنت دوباره شناخته می‌شه و
        // اگه واقعاً عوض شده بود، تست‌های قبلی کنار می‌رن و روی اینترنت تازه از نو تست می‌شه (به ترتیب سالم‌های همین اینترنت).
        private Task? _networkCheck;
        private CancellationTokenSource? _networkDebounce;
        private string _physicalNetwork = NetworkHistory.Physical;
        private bool _networkAssumed;   // اسم اینترنت فعلاً حدسه (NetworkHistory.Assume)؛ CheckNetworkAsync باید کارش رو کامل کنه

        private void NotifyGuardNetworkChanged(bool betterKnown = false)
        {
#if ANDROID
            DerafshVpnService.NetworkChanged(betterKnown);
#elif WINDOWS
            _guard?.NetworkChanged(betterKnown);
#endif
        }

        private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) => MainThread.BeginInvokeOnMainThread(() =>
        {
            // شبکه‌ی خود دستگاه؛ روشن و خاموش شدن VPN هم همین رویداد رو می‌فرسته و تغییر اینترنت نیست
            string physical = NetworkHistory.PhysicalOf(e.ConnectionProfiles);
            bool changed = physical.Length > 0 && _physicalNetwork.Length > 0 && physical != _physicalNetwork;
            if (physical.Length > 0) _physicalNetwork = physical;
            // همون لحظه: سرورهای مناسب این اینترنت روی صفحه و توی صف نگهبان، نه بعد از شناختن اسم اینترنت‌دهنده
            if (changed)
            {
                string old = NetworkHistory.NetworkKey;
                if (NetworkHistory.Assume(physical))
                {
                    _networkAssumed = true;
                    ShowNetworkServers(old, notifyGuard: true);
                }
                else if (isConnected) NotifyGuardNetworkChanged();
            }
            _networkDebounce?.Cancel();
            var cts = _networkDebounce = new CancellationTokenSource();
            _networkCheck = CheckNetworkAsync(cts.Token);
        });

        private async Task CheckNetworkAsync(CancellationToken token)
        {
            try { await Task.Delay(2500, token); } catch (OperationCanceledException) { return; }
            string before = NetworkHistory.NetworkKey;
            long lookup = Environment.TickCount64;
            await NetworkHistory.DetectAsync(force: true, token: token);
            if (!token.IsCancellationRequested) ConnectionGuard.Timing("network_lookup", lookup);
            string now = NetworkHistory.NetworkKey;
            if (token.IsCancellationRequested || (now == before && !_networkAssumed) || now == "unknown") return;
            _networkAssumed = false;
            // حدس درست بود: لیست و صف همون لحظه عوض شدن. وگرنه حالا (مثلاً از یک وای‌فای به وای‌فای دیگر، که نگهبان هنوز خبر ندارد)
            if (now != before) ShowNetworkServers(before, notifyGuard: true);
            string name = NetworkHistory.NetworkName.Length > 0 ? $" ({NetworkHistory.NetworkName})" : "";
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
            // IgnoringVisibility: اگر برنامه پشت صفحه‌ی قفل باز شود، نوار پایین اندروید هنوز پنهان است و اندازه‌اش صفر خوانده می‌شد؛
            // بعد از باز شدن قفل، نوار خانه/سرورها/تنظیمات زیر دکمه‌های اندروید می‌ماند (۲۵ دسامبر ۲۰۲۶، در ۱.۱۷ هم بود)
            var bars = insets.GetInsetsIgnoringVisibility(AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars() | AndroidX.Core.View.WindowInsetsCompat.Type.DisplayCutout());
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
            foreach (var v in new View[] { HomeView, ServersView, SettingsView, AppsView, OwnView }) v.IsVisible = v == view;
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

        private const double MaxHeroRatio = 1.0;         // روی گوشی‌های بلند عکس بلندتر می‌شه و از دو طرف بریده می‌شه (AspectFill)، تا جای خالی نمونه
        private const double RingOverlap = 44;          // دایره‌ی اتصال چقدر روی پایین عکس می‌افته
        private const double MinHero = 96;
        private const double WideHeroRatio = 0.5;       // صفحه‌ی کوتاه: عکس تا نصف عرض کوتاه می‌شود ولی باریک نه (بالا و پایینش بریده می‌شود)
        private const double ShortRoom = 500;           // گوشی‌های کوتاه (۳۶۰ در ۶۴۰): دایره کوچک‌تر، وگرنه روی کاوه می‌افتاد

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

            double dial = room < ShortRoom ? 88 : 112, overlap = room < ShortRoom ? 26 : RingOverlap;
            if (ConnDial.WidthRequest != dial)
            {
                ConnDial.WidthRequest = ConnDial.HeightRequest = dial;   // HomeControls اندازه‌اش عوض می‌شود و همین‌جا دوباره صدا زده می‌شود
                ConnectButton.CornerRadius = (int)dial / 2;
            }

            // Reserve room for the switch action so the centered banner stays steady.
            double controls = HomeControls.Height + bodyMargin.Bottom;
            double heroH = Math.Min(room - controls + overlap - 8, inner * MaxHeroRatio);
            double heroW = Math.Min(inner, heroH / WideHeroRatio);
            bool showHero = heroH >= MinHero;
            Landscape.IsVisible = showHero;
            var margin = new Thickness(0, showHero ? -overlap : 0, 0, 0);
            if (HomeControls.Margin != margin) HomeControls.Margin = margin;
            if (!showHero) return;
            if (Math.Abs(Landscape.WidthRequest - Math.Floor(heroW)) >= 1) Landscape.WidthRequest = Math.Floor(heroW);
            if (Math.Abs(Landscape.HeightRequest - Math.Floor(heroH)) >= 1) Landscape.HeightRequest = Math.Floor(heroH);
        }

        // دکمه‌ی برگشت اندروید: به صفحه‌ی قبلی، نه بیرون از برنامه
        protected override bool OnBackButtonPressed()
        {
            if (DialogView.IsVisible) { _dialogAnswer?.TrySetResult(false); return true; }
            if (AppsView.IsVisible) { CloseApps(); return true; }
            if (OwnView.IsVisible) { ShowView(SettingsView); return true; }
            if (_selecting) { SetSelecting(false); return true; }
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

        // «گزارش مشکل»: چیزهایی که برای پیدا کردن مشکل لازمه کپی می‌شه و ربات مستقیم در حالت گزارش باز می‌شه؛ کاربر متن رو می‌چسبونه،
        // مشکل رو زیرش می‌نویسه و خودش می‌فرسته. در ۱.۱۸ متن با ?text= می‌رفت: برای کسی که ربات رو قبلاً شروع نکرده نه متن
        // می‌اومد نه حالت گزارش روشن می‌شد («نمیاد، چی بفرستم؟»). IP و لینک کانفیگ‌ها توش نیست.
        private async void OnReportProblemClicked(object sender, EventArgs e)
        {
            if (!await DisplayAlertAsync("گزارش مشکل",
                    "نسخه، نوع اینترنت و رویدادهای اتصال کپی می‌شود؛ بدون IP و لینک کانفیگ‌ها. در ربات «Start» را بزنید، متن را بچسبانید و مشکل را زیرش بنویسید.\n\nاگر تلگرام باز نشد، اول وصل شوید.",
                    "کپی و باز کردن ربات", "لغو")) return;
            try { await Clipboard.Default.SetTextAsync(ReportText(20)); }
            catch
            {
                await DisplayAlertAsync("کپی نشد", "گزارش کپی نشد. دوباره امتحان کنید.", "باشه");
                return;
            }
            await OpenLinkAsync(BotUrl + "?start=report");
        }

        // خط اول رو ربات می‌شناسه (bot/worker.js، APP_INFO)؛ عوضش نکنید
        private string ReportText(int maxEvents)
        {
            var events = DebugLog.On ? DebugLog.Tail(ConnectionGuard.AllEvents, 2600)   // نسخه‌ی آزمایشی: لاگ کامل‌تر
                                     : ConnectionGuard.RecentEvents.TakeLast(maxEvents).ToList();
            var cloud = _configService.ParseFile(CloudPath, false).Select(s => s.Config).Distinct().ToList();
            int tested = cloud.Count(c => _pingCache.ContainsKey(c));
            int working = cloud.Count(c => _pingCache.TryGetValue(c, out var p) && p is > 0 and < NoReply);
            string network = NetworkHistory.NetworkName.Length > 0 ? $"{NetworkHistory.NetworkName} ({NetworkHistory.NetworkKey})" : NetworkHistory.NetworkKey;
            return string.Join("\n", new[]
            {
                "— اطلاعات برنامه —",
                $"نسخه: {AppVersion.Current} · {(DeviceInfo.Current.Platform == DevicePlatform.WinUI ? "Windows" : DeviceInfo.Current.Platform.ToString())} {DeviceInfo.Current.VersionString}",
                $"اینترنت: {network}",
                $"لیست: {cloud.Count} کانفیگ{ListAgeSuffix()}",
                $"روی این اینترنت: {tested} تست شد، {working} سالم" + (_discovering ? " (تست در جریان است)" : ""),
                $"مکان: {(AutoList.On ? "خودکار از یک لیست خودم" : Locations.Selected.Length == 0 ? "خودکار" : Locations.Describe(Locations.Selected))}",
                $"وضعیت: {(isConnected ? "وصل" + (_currentServer != null ? " به " + _currentServer.City : "") : "وصل نیست")}",
                $"فقط Gemini و Claude: {(RequireGemini ? "روشن" : "خاموش")}{(isConnected && CurrentLink() is { } now && _geminiCache.TryGetValue(now, out var gemini) ? $" · سرور فعلی: {gemini}" : "")}",
                $"تکه‌تکه کردن TLS: {(SessionConfig.FragmentTls ? "روشن" : "خاموش")}",
                $"آی‌پی تمیز کلودفلر: {(SessionConfig.CleanIp.Length > 0 ? "دارد" : "ندارد")}",
                $"سایت‌ها: {DescribeSites()}",
                $"WARP: {WarpRoute.Describe()}",
#if WINDOWS
                $"حالت تونل: {WinUI.Tunnel.Describe()}",
                $"موتور: {XrayProc.EngineState}{(WinUI.Tunnel.OtherVpn() is { } vpn ? $" · VPN دیگر روشن است: {vpn}" : "")}",
#endif
            }.Concat(events.Count > 0
                ? new[] { "— رویدادهای اخیر اتصال —" }.Concat(events.Select(DebugLog.Clean))
                : Array.Empty<string>())
             .Concat(new[] { "— مشکل را این پایین بنویسید —", "" }));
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
            foreach (var sub in ReadSubscriptions()) keys.Add((SubPrefix + sub.Url, SubscriptionName(sub.Url)));
            foreach (var list in ReadSavedLists().OrderByDescending(l => l.Saved)) keys.Add((SavedPrefix + list.Name, list.Name));
            if (keys.All(k => k.key != _currentList)) _currentList = ListOnline;
            ListChips.ItemsSource = keys.Select(k => new ChipItem { Key = k.key, Text = k.text, IsSelected = k.key == _currentList }).ToList();
            RefreshLocationChips();   // ردیف مکان‌ها فقط برای لیست آنلاین
        }

        private void OnListChipClicked(object sender, EventArgs e)
        {
            if (sender is not Button { CommandParameter: ChipItem chip } || chip.Key == _currentList) return;
            _currentList = chip.Key;
            _rowTest?.Cancel();   // تست لیست قبلی
            if (_selecting) SetSelecting(false);
            RefreshListPicker();
            LoadConfigs();
            RefreshLocationChips();   // بعد از LoadConfigs، با شمارش‌های همین لیست
            StartLocationScan();
            // همین لیست، همین الان در DiscoverAsync تست می‌شود (خودکار از همین لیست)
            if (_currentList != ListOnline && !(_discovering && _scanOfOwnList && !isConnected && AutoList.Key == _currentList)) _ = TestRowsAsync(onlyUntested: true);
            if (_currentList.StartsWith(SubPrefix)) _ = RefreshSubscriptionsAsync();
        }

        private void LoadConfigs()
        {
            SyncAutoList();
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
                if (WarpRoute.Link is { } warp && _configService.CreateServerObj(warp, false) is { } warpRow) list.Insert(0, warpRow);
                Decorate(list, _cloudSources, favs);
                // هیچ سرور سالمی نیست: کندها هم دیده شوند. صفحه «هیچ سروری جواب نداد» می‌گفت، در حالی که «اتصال» به آن‌ها وصل می‌شد
                if (!list.Any(x => x.Ping is > 0 and < NoReply && Locations.Matches(x.Config)))
                    foreach (var x in list)
                        if (_slowCache.TryGetValue(x.Config, out var slow)) { x.Ping = slow.ping; x.Speed = SlowSpeed(slow.received); }
                // WARP را خود کاربر روشن کرده: وقتی جواب نمی‌دهد هم ته لیست بماند، نه اینکه غیب شود
                _onlineGroup = new ServerGroup("", Ordered(list.Where(x => x.IsFavorite || (WarpRoute.IsWarp(x.Config) && Locations.Matches(x.Config)) || (x.Ping is > 0 and < NoReply && Locations.Matches(x.Config)))));
                ServerGroups.Add(_onlineGroup);
                UpdateOnlineHeader();
            }
            else if (_currentList.StartsWith(SubPrefix)) AddSubscriptionGroup(favs);
            else AddSavedGroup(_currentList[SavedPrefix.Length..], favs);

            ServerListView.ItemsSource = null; ServerListView.ItemsSource = ServerGroups;

            // سرور انتخابی کاربر بعد از لود دوباره هم علامت‌دار بمونه
            var match = keep == null || _autoServer ? null : AllServers.FirstOrDefault(x => x.Config == keep);
            if (match != null) MarkRows(match.Config);

            UpdateEmptyState();
        }

        private List<Server> PersonalServers(HashSet<string> favs)
        {
            var list = _configService.ParseFile(UserPath, true).DistinctBy(x => x.Config).ToList();
            Decorate(list, new(), favs);
            foreach (var s in list) s.Source = "شخصی";
            ShowSlowRows(list);
            return list;
        }

        private void UpdateEmptyState()
        {
            // ردیف WARP که جواب نداده تنها مانده: برای کاربر لیست هنوز خالی است
            bool empty = ServerGroups.All(g => g.All(x => _currentList == ListOnline && WarpRoute.IsWarp(x.Config) && x.Ping is not (> 0 and < NoReply)));
            EmptyState.IsVisible = empty;
            ServerListView.IsVisible = !empty;
            (EmptyTitle.Text, EmptyText.Text) = _currentList switch
            {
                ListPersonal => ("هنوز کانفیگ شخصی ندارید", "لینک کانفیگ یا اشتراک را کپی کنید و دکمه‌ی چسباندن بالای همین صفحه را بزنید، یا در لیست آنلاین از دکمه‌ی «⋯» هر سرور «افزودن به لیست شخصی» را بزنید."),
                ListOnline when _isUpdating => ("در حال تست سرورها روی اینترنت شما…", "اول جدیدترین کانفیگ‌ها دانلود می‌شوند. سرورهایی که جواب بدهند اینجا می‌آیند، سریع‌ترین بالا."),
                ListOnline when _discoveryDone && !_discovering && Locations.Selected.Length > 0 =>
                    ($"در {Locations.Describe(Locations.Selected)} فعلاً سروری روی این اینترنت جواب نداد", "در صفحه‌ی اصلی مکان دیگری انتخاب کنید، یا دکمه‌ی تازه کردن را بزنید."),
                ListOnline when (_discovering && !_scanOfOwnList) || (!_discoveryDone && File.Exists(CloudPath)) => ("در حال تست سرورها روی اینترنت شما…", "سرورهایی که جواب بدهند اینجا می‌آیند، سریع‌ترین بالا."),
                ListOnline when !File.Exists(CloudPath) => ("هنوز لیستی دانلود نشده", "دکمه‌ی تازه کردن بالای همین صفحه را بزنید."),
                ListOnline => ("فعلاً هیچ سروری روی این اینترنت جواب نداد", NoServerText("چند دقیقه‌ی دیگر خودکار با لیست تازه دوباره امتحان می‌شود؛ یا دکمه‌ی تازه کردن را بزنید.")),
                _ => ("این لیست خالی است", "یک لیست دیگر انتخاب کنید."),
            };
        }

        // ---------- دکمه‌های لیست ----------

        private bool _listDownloadFailed;   // آخرین بار هیچ آینه‌ای جواب نداد؛ لیست تازه از داخل اولین سرور سالم گرفته می‌شه

        private async Task UpdateOnlineConfigs()
        {
            // وسط «تست دوباره» لیست عوض نمی‌شه: نتیجه‌ها به ردیف‌هایی می‌رسید که دیگه نمایش داده نمی‌شدن
            if (_isUpdating || _isTestingAll) return;
            _isUpdating = true;
            UpdateEmptyState();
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
                StatusLabel.Text = "لیست سرورها دانلود نشد. اینترنت را بررسی کنید و در «سرورها» دکمه‌ی تازه کردن را بزنید.";
                return;
            }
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
        private static readonly Regex SubscriptionRegex = new(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase);

        private HashSet<string> PersonalLinks()
        {
            try { return File.Exists(UserPath) ? File.ReadAllLines(UserPath).Select(LinkText.Trim).ToHashSet() : new(); }
            catch { return new(); }
        }

        private async void OnAddCustomConfigClicked(object sender, EventArgs e)
        {
            // لینکی که کپی شده یک‌راست اضافه می‌شود (مثل دکمه‌ی Paste برنامه‌های دیگر). کادر فقط وقتی باز می‌شود که لینکی کپی نشده؛
            // متن‌های دیگر کاربر نشان داده نمی‌شوند. آدرس معمولی (https) باید تنها چیز کپی‌شده باشد تا لینک اشتراک حساب شود
            string input = "";
            try
            {
                string clip = Clipboard.Default.HasText ? (await Clipboard.Default.GetTextAsync() ?? "").Trim() : "";
                // همه‌ی لینک‌هایش از قبل در لیست شخصی: کادر باز می‌شود، وگرنه تا وقتی همان لینک کپی مانده چیز دیگری نمی‌شد اضافه کرد
                var copied = LinkText.FromPaste(clip, out _);
                var have = PersonalLinks();
                if (copied.Any(l => !have.Contains(l)) || (SubscriptionRegex.Match(clip) is { Success: true } only && only.Value == clip)) input = clip;
            }
            catch { }
            if (input.Length == 0)
                input = await DisplayPromptAsync("افزودن کانفیگ",
                    "لینک کانفیگ یا لینک اشتراک را اینجا بچسبانید. چندتا با هم هم می‌شود.", "افزودن", "لغو");
            if (string.IsNullOrWhiteSpace(input)) return;

            var found = LinkText.FromPaste(input, out string rest);
            // لینک اشتراک: هر آدرس http(s) که خودش تکه‌ای از لینک یه کانفیگ نبود؛ هر کدوم یه لیست جدا (MainPage.Subscriptions.cs)
            var subs = SubscriptionRegex.Matches(rest).Select(m => m.Value.TrimEnd('.', '،', ',', ')', ']')).Distinct().Take(5).ToList();
            int failedSubs = 0, subConfigs = 0;
            string? target = null;
            if (subs.Count > 0)
            {
                AddConfigButton.IsEnabled = false;
                try
                {
                    foreach (var url in subs)
                    {
                        string? text = await DownloadSubscriptionAsync(url);
                        var links = text == null ? new List<string>() : SubscriptionLinks(text);
                        if (links.Count == 0) { failedSubs++; continue; }
                        RememberSubscription(url, links);
                        subConfigs += links.Count;
                        target = SubPrefix + url;
                    }
                }
                finally { AddConfigButton.IsEnabled = true; }
            }

            var existing = PersonalLinks();
            var fresh = found.Distinct().Where(l => !existing.Contains(l)).ToList();
            if (fresh.Count > 0)
            {
                await File.AppendAllLinesAsync(UserPath, fresh);
                target ??= ListPersonal;
            }
            if (target != null)
            {
                _currentList = target;
                RefreshListPicker();
                LoadConfigs();
                StatusLabel.Text = string.Join("؛ ", new[]
                {
                    subConfigs > 0 ? $"لیست اشتراک با {Fa(subConfigs)} کانفیگ اضافه شد" : "",
                    fresh.Count > 0 ? $"{Fa(fresh.Count)} کانفیگ به لیست شخصی اضافه شد" : "",
                    failedSubs > 0 ? $"{Fa(failedSubs)} لینک اشتراک باز نشد" : "",
                }.Where(x => x.Length > 0)) + ".";
                _ = TestRowsAsync(onlyUntested: true);
            }
            else if (failedSubs > 0)
                await DisplayAlertAsync("لینک اشتراک باز نشد",
                    "از این آدرس لیست کانفیگی دریافت نشد. آدرس را دوباره بررسی کنید؛ اگر سایتش فیلتر است، اول با درفش وصل شوید و دوباره امتحان کنید.", "باشه");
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

        // فرستادن خود برنامه: فایل نصبی که روی همین گوشی هست، برای کسی که گیت‌هاب برایش باز نمی‌شود
        private bool _sendingApp;
        private async void OnSendAppClicked(object sender, EventArgs e)
        {
#if ANDROID
            if (_sendingApp) return;
            _sendingApp = true;
            try
            {
                if (AppVersion.Current.Beta > 0 && !await DisplayAlertAsync("این نسخه آزمایشی است",
                        "شاید مشکل داشته باشد. فقط برای کسی بفرستید که می‌خواهد در تست کمک کند.", "فرستادن", "لغو")) return;
                string apk = await Task.Run(ApkInstall.CopyForSharing);
                await Share.Default.RequestAsync(new ShareFileRequest("درفش", new ShareFile(apk, "application/vnd.android.package-archive")));
            }
            catch { StatusLabel.Text = "فایل برنامه آماده نشد. شاید حافظه‌ی گوشی پر است."; }
            finally { _sendingApp = false; }
#else
            await Task.CompletedTask;
#endif
        }

        // لینک اشتراک درفش (برای آیفون و برنامه‌های دیگر)، با QR
        private async void OnShareSubscriptionClicked(object sender, EventArgs e) =>
            await Navigation.PushModalAsync(new QrPage("لینک اشتراک درفش", SubscriptionUrl,
                "برای آیفون و برنامه‌های دیگر: این QR را در Hiddify یا V2Box یا Streisand یا v2rayNG اسکن کنید، یا لینک را به‌عنوان اشتراک اضافه کنید. لیست هر ۲ ساعت خودکار تازه می‌شود."));

        // اشتراک همه‌ی سرورهایی که الان جواب می‌دن، یکجا (هر لینک در یک خط)
        private async void OnShareWorkingClicked(object sender, EventArgs e)
        {
            var working = WorkingServers(anyLocation: true).Select(s => s.Config).Where(c => !WarpRoute.IsWarp(c)).Distinct().ToList();
            if (!working.Any())
            {
                await DisplayAlertAsync("هنوز سرور سالمی نیست", "فقط سرورهایی اشتراک گذاشته می‌شوند که در تست جواب داده‌اند. صبر کنید تست تمام شود، یا دکمه‌ی تازه کردن را بزنید.", "باشه");
                return;
            }
            try
            {
                await Share.Default.RequestAsync(new ShareTextRequest
                {
                    Text = string.Join("\n", working),
                    Title = $"Derafsh — {working.Count} working server(s)",
                });
            }
            catch { StatusLabel.Text = "اشتراک‌گذاری انجام نشد."; }
        }

        // ---------- کارهای هر ردیف (دکمه‌ی «⋯») و کارهای کم‌استفاده‌ی لیست («بیشتر…») ----------

        private async void OnRowMoreClicked(object sender, EventArgs e)
        {
            if (sender is not Button { CommandParameter: Server s }) return;
            const string Connect = "اتصال به همین سرور", Test = "تست سرعت و پینگ", Gemini = "بررسی Gemini و Claude", ShareIt = "اشتراک: QR و لینک",
                         Delete = "حذف از این لیست";
            string move = MovesFromHere ? "انتقال به لیست دیگر" : "افزودن به لیست من";
            string star = s.IsFavorite ? "برداشتن ستاره" : "ستاره (همیشه اول لیست)";
            var buttons = new List<string> { Connect, Test, Gemini, ShareIt, star, move };
            if (WarpRoute.IsWarp(s.Config)) { buttons.Remove(ShareIt); buttons.Remove(move); }   // کلیدش مال همین دستگاه است
            string? choice = await DisplayActionSheetAsync(s.City, "لغو", s.IsRemovable ? Delete : null, buttons.ToArray());
            switch (choice)
            {
                case Connect: SelectServer(s); break;
                case Test: _ = PingSingle(s.Config); break;
                case Gemini: _ = TestGemini(s.Config); break;
                case ShareIt: await ShareServerAsync(s); break;
                case Delete: await DeleteServer(s); break;
                default:
                    if (choice == star) ToggleFavorite(s);
                    else if (choice == move) await SendToListAsync(new() { s.Config });
                    break;
            }
        }

        private async void OnListMoreClicked(object sender, EventArgs e)
        {
            bool online = _currentList == ListOnline, personal = _currentList == ListPersonal, sub = _currentList.StartsWith(SubPrefix);
            const string SaveList = "ذخیره‌ی سالم‌ها به‌عنوان لیست", ShareWorking = "اشتراک همه‌ی سالم‌ها", DeleteList = "حذف این لیست",
                         DeleteBroken = "حذف آن‌هایی که کار نمی‌کنند", Pick = "انتخاب چندتایی: انتقال یا حذف", Own = "ساخت سرور شخصی";
            var buttons = new List<string>();
            if (personal) buttons.Add(Own);
            if (!online && AllServers.Count > 0) { buttons.Add(DeleteBroken); buttons.Add(Pick); }
            if (online || personal || sub) buttons.Add(SaveList);
            buttons.Add(ShareWorking);
            string? choice = await DisplayActionSheetAsync("این لیست", "لغو", online || personal ? null : DeleteList, buttons.ToArray());
            switch (choice)
            {
                case SaveList: OnSaveListClicked(sender, e); break;
                case ShareWorking: OnShareWorkingClicked(sender, e); break;
                case DeleteList: if (sub) await DeleteCurrentSubscriptionAsync(); else OnDeleteSavedListClicked(sender, e); break;
                case DeleteBroken: await RemoveBrokenAsync(); break;
                case Pick: StartSelecting(); break;
                case Own: OpenOwnServer(); break;
            }
        }

        private async Task DeleteServer(Server s)
        {
            if (!await DisplayAlertAsync("این کانفیگ حذف شود؟", $"{Q(s.City)} از همین لیست حذف می‌شود.", "حذف", "لغو")) return;
            await RemoveFromListAsync(new() { s.Config });
        }

        // زدن روی یه ردیف: همین سرور برای اتصال انتخاب می‌شه (انتخاب دستی)
        private void OnServerSelected(object sender, SelectedItemChangedEventArgs e)
        {
            if (e.SelectedItem is not Server s) return;
            ServerListView.SelectedItem = null;   // انتخاب رو خودمون با حاشیه‌ی طلایی نشون می‌دیم
            if (_selecting) ToggleMark(s); else SelectServer(s);
        }

        private void SelectServer(Server s)
        {
            if (!_autoServer && _currentServer?.Config == s.Config) return;
            // خودکار همین الان روی همین سرور است: فقط ثابتش کن، بدون قطع و وصل. ۲۵ دسامبر ۲۰۲۶: درفش خودش به «سرور من» رفته بود، صفحه
            // «وصل به سرور من» می‌گفت و با عوض شدن اینترنت رفت سراغ سرور دیگر؛ برای کاربر انگار انتخابش نادیده گرفته شد
            bool already = isConnected && _autoServer && !_connecting && CurrentLink() == s.Config;
            ChooseServer(s);
            if (already)
            {
                ConnectionGuard.Pinned = true;
                MiniStateLabel.Text = ConnectedText();
                StatusLabel.Text = $"{Q(s.City)} ثابت شد؛ با عوض شدن اینترنت هم روی همین سرور می‌مانید.";
            }
            else if (isConnected)
            {
                Disconnect();
                Task.Delay(500).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => OnConnectButtonClicked(this, EventArgs.Empty)));
            }
            else StatusLabel.Text = "";
        }

        // «خودکار» یعنی درفش اگر لازم شد عوضش می‌کند؛ «ثابت» یعنی کاربر انتخابش کرده و عوض نمی‌شود
        private string ConnectedText() => $"وصل به {Q(_currentServer?.City ?? Preferences.Default.Get("connected_name", ""))} · {(_autoServer ? "خودکار" : "ثابت")}";

        private void ChooseServer(Server s)
        {
            _autoServer = false;
            MarkRows(s.Config);
            _currentServer = s;
            UpdateHome();
            if (_currentList != ListOnline) RefreshLocationChips();   // «خودکار از همین لیست» دیگر روشن نیست
        }

        private void OnAutoServerClicked(object sender, EventArgs e)
        {
            _autoServer = true;
            ConnectionGuard.Pinned = false;   // وصلیم: از همین الان نگهبان اگه لازم شد عوض می‌کنه
            MarkRows(null);
            if (!isConnected) _currentServer = null;
            else MiniStateLabel.Text = ConnectedText();
            UpdateHome();
            StatusLabel.Text = "";
            if (_currentList != ListOnline) RefreshLocationChips();
            _geminiMove++;
            if (isConnected && RequireGemini && !_connecting) _ = MoveToGeminiAsync();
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
                s.IsSelected = _selecting ? _marked.Contains(s.Config) : !_autoServer && _currentServer?.Config == s.Config;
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
            _geminiMove++;
            if (e.Value && isConnected && !_connecting) _ = MoveToGeminiAsync();
        }

        // گزینه وسط اتصال روشن شد: سرور فعلی هم باید Gemini را باز کند. تا ۱.۱۹ بتای ۲ فقط زاپاس‌ها عوض می‌شدند و کاربر
        // روی همان سرور می‌ماند (گزارش ۳۱ دسامبر ۲۰۲۶، فیبر مخابرات). تا جایگزین پیدا نشده، اتصال قطع نمی‌شود.
        private int _geminiMove;

        // سروری که از «فقط Gemini» رد نشده و حالا وصل است: دستی انتخاب شده، گزینه وسط وصل شدن روشن شده، یا نگهبان بعد از
        // قطعی روی زاپاس تست‌نشده رفته (۳۱ دسامبر ۲۰۲۶ روی گوشی: Köln 1 با خطای ۴۰۳ گوگل). صفحه که جلو نیست، موقع برگشت.
        private void CheckGeminiSoon()
        {
            string? link = CurrentLink();
            if (!RequireGemini || link == null || IsGeminiOk(_geminiCache.GetValueOrDefault(link))) return;
            Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(3), () =>
            {
                if (isConnected && !_connecting && RequireGemini && PageInFront && CurrentLink() == link) _ = MoveToGeminiAsync();
            });
        }

        private async Task MoveToGeminiAsync()
        {
            string? link = CurrentLink();
            if (link == null) return;
            int move = _geminiMove;
            bool Stale() => move != _geminiMove || !isConnected || _connecting || CurrentLink() != link;
            const string checking = "بررسی Gemini و Claude روی همین سرور…";
            StatusLabel.Text = checking;
            await TestGemini(link);
            if (StatusLabel.Text == checking) StatusLabel.Text = "";
            if (Stale()) return;
            if (IsGeminiOk(_geminiCache.GetValueOrDefault(link))) { StatusLabel.Text = Rtl("Gemini و Claude روی همین سرور باز می‌شوند."); return; }
            if (!_autoServer)
            {
                StatusLabel.Text = $"{Q(_currentServer?.City)} Gemini یا Claude را باز نمی‌کند. «برگشت به سرور خودکار» را بزنید.";
                return;
            }
            Server? better = null;
            for (int i = 0; i < 3 && better == null && !Stale(); i++)   // تست لیست وسط کار از نو شروع شد: دوباره
            {
                int gen = _discoverGen;
                better = await FirstWithGeminiAsync(WorkingServers().Where(s => s.Config != link).ToList());
                if (gen == _discoverGen) break;
            }
            if (Stale()) return;
            if (better == null) { StatusLabel.Text = "فعلاً سروری پیدا نشد که Gemini و Claude را باز کند؛ روی همین سرور می‌مانید."; return; }
            Disconnect();
            await Task.Delay(500);
            if (!isConnected && !_connecting) OnConnectButtonClicked(this, EventArgs.Empty);   // نتیجهٔ تست مانده؛ همان را برمی‌دارد
        }

        // متن‌های صفحه‌ی اصلی: «اتصال» کجا وصل می‌شه (یه کشور یا شهر، یا سروری که کاربر دستی زده)
        private void UpdateHome()
        {
            bool manual = !_autoServer && _currentServer != null;
            AutoServerButton.IsVisible = manual;
            string selected = Locations.Selected;
            LocationTitleLabel.IsVisible = !manual;   // سرور دستی رو خط بالایی (ConnDetailLabel) همین الان نشون می‌ده
            LocationTitleLabel.Text = AutoList.On ? $"خودکار از لیست {Q(AutoList.Name)}" : selected.Length == 0 ? "مکان: خودکار، هر کشوری"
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
#if ANDROID
            if (_pagePaused) return;
#endif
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
                    detail ??= "کمی صبر کنید";
                    mini = stateText;
                    break;
                case ConnState.Connecting:
                    text = "لغو"; stateText = "در حال اتصال…";
                    detail ??= _currentServer?.City ?? "";
                    mini = $"در حال اتصال به {Q(_currentServer?.City)}…";
                    break;
                case ConnState.Connected:
                    text = "قطع اتصال"; stateText = "وصل هستید";
                    detail ??= "";
                    mini = ConnectedText();
                    break;
                default:
                    text = "اتصال"; stateText = "وصل نیستید";
                    detail ??= DisconnectedDetail();
                    mini = _autoServer || _currentServer == null ? $"وصل نیستید · {(AutoList.On ? Q(AutoList.Name) : "سرور خودکار")}" : $"وصل نیستید · {Q(_currentServer.City)}";
                    break;
            }

#if WINDOWS
            WinUI.Tray.SetTooltip(on ? $"درفش · وصل به {_currentServer?.City ?? Preferences.Default.Get("connected_name", "")}" : $"درفش · {stateText}");
#endif
            ShowSession(on);
            // دایره: بنفش (اتصال)، طلایی (در حال کار؛ وسط پیدا کردن سرور «لغو»)، سبز (وصل). اسمش برای صفحه‌خوان همون کاریه که می‌کنه
            ConnCircle.BackgroundColor = Res<Color>(on ? "Success" : busy ? "Accent" : "Iris");
            ConnBusyLabel.IsVisible = busy;
            ConnStateLabel.TextColor = Res<Color>(on ? "Success" : busy ? "Accent" : "TextPrimary");
            SemanticProperties.SetDescription(ConnectButton, text);
            ToolTipProperties.SetText(ConnectButton, text);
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
        }

        private string DisconnectedDetail()
        {
            if (!_autoServer && _currentServer != null)
                return $"سرور انتخابی شما: {Q(_currentServer.City)}";
            string where = AutoList.On ? " همین لیست" : Locations.Selected.Length > 0 ? $" در {Locations.Describe(Locations.Selected)}" : "";
            return RequireGemini ? $"سریع‌ترین سروری{where} که Gemini و Claude را باز کند انتخاب می‌شود" : $"سریع‌ترین سرور{where} خودکار انتخاب می‌شود";
        }

        private async void OnConnectButtonClicked(object sender, EventArgs e)
        {
            if (_connecting) { _cancelFind = true; _cancelSignal.TrySetResult(); return; }   // وسط پیدا کردن سرور و وصل شدن، دکمه «لغو» است
            if (isConnected) { Disconnect(); return; }
#if WINDOWS
            if (await RestartForTunnelAsync()) return;   // حالت تونل: اول درفش با دسترسی مدیر دوباره باز می‌شه
#endif
            _connecting = true; _cancelFind = false;
            _cancelSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                // اینترنت همین الان عوض شده: اول بفهمه کدوم اینترنته، وگرنه سراغ سرورهای اینترنت قبلی می‌رفت
                if (_networkCheck is { IsCompleted: false } check)
                {
                    SetConnState(ConnState.Finding, "اینترنت عوض شده؛ در حال شناختن اینترنت تازه…");
                    await Task.WhenAny(check, _cancelSignal.Task);
                }
                if (_cancelFind) return;
                // WARP را خودش انتخاب کرده و بعد از تنظیمات خاموشش کرده بود
                if (_currentServer != null && WarpRoute.IsWarp(_currentServer.Config) && WarpRoute.Link == null) { _autoServer = true; _currentServer = null; }
                if (!_autoServer && _currentServer != null) { await ConnectToAsync(_currentServer, quiet: false); return; }

                // خودکار: اگه سرور انتخاب‌شده بعد از وصل شدن جواب نداد، سرور بعدی. قبلاً بعد از سه تا می‌گفت «وصل نشد، دوباره
                // بزنید»: نتیجه‌های مانده از تست قبلی کهنه بودن و بار دوم وصل می‌شد. حالا خودش همه رو از نو تست می‌کنه و ادامه می‌ده
                _failedNow.Clear();
                _deviceFails = 0;
                _videoSkipped.Clear();
                _deadNow.Clear();
                var sw = Stopwatch.StartNew();
                for (int attempt = 1; !_cancelFind; attempt++)
                {
                    bool last = attempt >= 6 || (attempt > 3 && sw.Elapsed > TimeSpan.FromSeconds(75));
                    var target = await PickBestServerAsync(waited: attempt is 2 or 3);
                    if (_cancelFind || target == null) return;
                    if (await ConnectToAsync(target, quiet: !last))
                    {
                        // یکی وصل شد، پس اینترنت سالم بود و آن‌هایی که نشدند واقعاً خراب‌اند: دفعه‌ی بعد اول صف نباشند
                        foreach (var (failed, network) in _deadNow)
                            if (failed != target.Config && network == NetworkHistory.NetworkKey) NetworkHistory.Record(failed, ok: false);
                        return;
                    }
                    if (last || _cancelFind) return;
                    // ایراد از خود دستگاه (DeviceException) شکست سرور نیست
                    if (_pingCache.GetValueOrDefault(target.Config) == NoReply) _failedNow[target.Config] = _failedNow.GetValueOrDefault(target.Config) + 1;
                    if (attempt == 3)
                    {
                        SetConnState(ConnState.Finding);
                        if (!await ConnectionGuard.InternetUpAsync())
                        {
                            if (!_cancelFind) await DisplayAlertAsync("اینترنت قطع است", "درفش به اینترنت شما نرسید. اینترنت را بررسی کنید و دوباره «اتصال» را بزنید.", "باشه");
                            return;
                        }
                        if (_cancelFind) return;
                        _ = DiscoverAsync(fresh: true);
                    }
                    StatusLabel.Text = $"{Q(target.City)} جواب نداد؛ سرور بعدی امتحان می‌شود…";
                }
            }
            finally
            {
                _connecting = false;
                if (!isConnected) SetConnState(ConnState.Disconnected);
            }
        }

        // «لغو» وسط وصل شدن: همان لحظه، نه بعد از تمام شدن مهلت همین سرور
        private TaskCompletionSource _cancelSignal = new();
        private async Task<T> OrCancel<T>(Task<T> step)
        {
            await Task.WhenAny(step, _cancelSignal.Task);
            if (_cancelSignal.Task.IsCompleted) throw new System.OperationCanceledException();
            return await step;
        }

        // همین بار «اتصال»: سرورهایی که بعد از وصل شدن جواب ندادن؛ دو بار که شد، دیگه انتخاب نمی‌شن
        private readonly Dictionary<string, int> _failedNow = new();
        private bool GaveUpOn(string link) => _failedNow.GetValueOrDefault(link) >= 2;

        // ایراد از خود دستگاهه، نه سرور: سرور «جواب نداد» حساب نمی‌شه. بار دوم همون ایراد: پیغام درست، نه شش تلاش با سرورهای دیگه
        private int _deviceFails;

        // وصل شد و دانلود داد، ولی یوتیوب از داخلش باز نشد و سرور دیگری هست (حداکثر دو بار در هر «اتصال»)
        private readonly HashSet<string> _videoSkipped = new();
        // موتور روشن شد ولی خود سرور داده‌ای رد نکرد (نه ایراد موتور یا گوشی)؛ روی کدام اینترنت
        private readonly Dictionary<string, string> _deadNow = new();
        private sealed class DeadServerException(string message) : Exception(message);
        private sealed class NoVideoException() : Exception("یوتیوب از داخل این سرور باز نشد.");
        private sealed class DeviceException(string message) : Exception(message);

        // سریع‌ترین سرور سالم (و اگه گزینه‌ی جمینی روشنه، سریع‌ترینی که جمینی رو باز می‌کنه).
        // اگه هنوز چیزی پیدا نشده، صبر می‌کنه تا تست خودکار اولین سرورهای سالم رو پیدا کنه.
        private async Task<Server?> PickBestServerAsync(bool waited)
        {
            SetConnState(ConnState.Finding);
            var sw = Stopwatch.StartNew();
            bool retested = false;
            // آخرین تست مال لیست دیگری بود (آنلاین یا لیست خود کاربر)
            if (AutoList.On && !_scanOfOwnList) _ = DiscoverAsync(fresh: false);
            while (!_cancelFind)
            {
                var working = WorkingServers().Where(s => !GaveUpOn(s.Config)).OrderBy(s => _videoSkipped.Contains(s.Config)).ToList();
                // روی اینترنت‌هایی مثل همراه اول بیشتر سرورها خیلی کندن (حدود ۵ کیلوبایت بر ثانیه، ویدیو می‌ایسته)؛ تا وقتی
                // تست ادامه داره، تا ۴۰ ثانیه صبر برای یه سرور سریع، وگرنه همون کندها
                int bucket = working.Any() ? SpeedBucket(_speedCache.GetValueOrDefault(working[0].Config, -1)) : 3;
                bool onlySlow = bucket == 2;
                if (onlySlow && _discovering && !_firstStageDone && sw.Elapsed < TimeSpan.FromSeconds(40))
                {
                    SetConnState(ConnState.Finding, "فقط سرورهای کند جواب داده‌اند؛ دنبال یک سرور سریع‌تر…");
                    await Task.Delay(700);
                    continue;
                }
                // لیست خود کاربر کوتاه است: چند ثانیه صبر تا بهترین‌شان معلوم شود، نه اولین جواب
                if (working.Any() && AutoList.On && _discovering && !_firstStageDone && sw.Elapsed < TimeSpan.FromSeconds(5))
                {
                    await Task.Delay(300);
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
                    int gen = _discoverGen;
                    string scope = AutoScope;
                    var withGemini = await FirstWithGeminiAsync(working);
                    if (_cancelFind) break;   // لغو: نه پیغام «پیدا نشد»
                    // وسط کار مکان، اینترنت یا خود گزینه عوض شد: از نو
                    if (gen != _discoverGen || scope != AutoScope || !RequireGemini) continue;
                    if (withGemini != null) return withGemini;
                }
                bool searching = _discovering || _isUpdating;
                // سه سرور کند و ۱۵ ثانیه (روی همراه اول اندازه گرفتن ۱۰ سرور کند، سه‌تا سه‌تا، ۴۰ ثانیه طول می‌کشید)،
                // مرحلهٔ اول تمام شد، ۴۰ ثانیه گذشت (یا کل لیست تست شد) و هیچ سرور سالمی نیست: بهترین سرور کند، نه ۳ دقیقه انتظار و بعد هیچی.
                // بعد از وصل شدن نگهبان خودش دنبال سریع‌تر می‌گردد
                if (!working.Any() && !RequireGemini && (waited || _firstStageDone || (_slowCache.Count >= 3 && sw.Elapsed > TimeSpan.FromSeconds(15)) || sw.Elapsed > TimeSpan.FromSeconds(40) || (!searching && _discoveryDone))
                    && BestSlowServer() is { } slow) return slow;
                if (!searching && !_discoveryDone) { _ = DiscoverAsync(fresh: false); searching = true; }
                // کل لیست قبلاً تست شده و هیچی سالم نمونده (مثلاً همون سالم‌ها یکی‌یکی مردن): یه بار همه از نو، بعد «پیدا نشد»
                if (!searching && !retested && !working.Any()) { retested = true; _ = DiscoverAsync(fresh: true); searching = true; }
                if (!searching || sw.Elapsed > TimeSpan.FromMinutes(3))
                {
                    if (AutoList.On && !working.Any())
                    {
                        if (!await DisplayAlertAsync("سروری جواب نداد", $"از لیست {Q(AutoList.Name)} فعلاً سروری روی این اینترنت جواب نداد. از سرورهای آنلاین وصل شود؟", "وصل شود", "لغو"))
                        {
                            StatusLabel.Text = "";
                            return null;
                        }
                        AutoList.Clear();
                        UpdateHome();
                        RefreshLocationChips();
                        _ = DiscoverAsync(fresh: false);
                        SetConnState(ConnState.Finding);
                        sw.Restart();
                        retested = false;
                        continue;
                    }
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
                            ? "سرورهایی که روی این اینترنت جواب می‌دهند Gemini و Claude را باز نکردند. این گزینه را در تنظیمات خاموش کنید، یا کمی بعد دوباره امتحان کنید."
                            : NoServerText("فعلاً هیچ سروری روی این اینترنت جواب نداد. کمی بعد دوباره «اتصال» را بزنید؛ لیست هر ۲ ساعت تازه می‌شود."),
                        "باشه");
                    return null;
                }
                await Task.Delay(700);
            }
            StatusLabel.Text = "پیدا کردن سرور لغو شد.";
            return null;
        }

        private Server? BestSlowServer()
        {
            string? link = _slowCache.Where(x => AutoList.Allows(x.Key) && !GaveUpOn(x.Key)).OrderByDescending(x => x.Value.received).ThenBy(x => x.Value.ping)
                                     .Select(x => x.Key).FirstOrDefault();
            return link == null ? null : AllServers.FirstOrDefault(x => x.Config == link) ?? NewServer(link);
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
                .Where(c => anyLocation || AutoList.Allows(c))
                .Where(c => !WarpRoute.IsWarp(c) || WarpRoute.Link != null)
                .OrderBy(c => NoYouTube.Contains(c))   // یوتیوب رو باز نمی‌کنه: ویدیو پخش نمی‌شه
                .ThenBy(c => SpeedBucket(_speedCache.GetValueOrDefault(c, -1)))
                .ThenByDescending(c => NetworkHistory.Score(c) + CommunityReports.Score(c) > 0.5)
                .ThenBy(c => ConnectionGuard.SegmentCostMs(_pingCache[c], _speedCache.GetValueOrDefault(c, -1)))
                .ThenBy(WarpRoute.IsWarp)   // با سرعت برابر، سرورهای دیگر: سایت‌ها WARP را ایران می‌بینند (تحریم‌ها)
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
            string attemptNetwork = NetworkHistory.NetworkKey;
            _currentServer = target;
            bool slowOnly = _slowCache.ContainsKey(target.Config);   // سرور سالمی نبود؛ BestSlowServer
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
                if (_cancelSignal.Task.IsCompleted) throw new System.OperationCanceledException();

#if ANDROID
                // اندروید: سرویس VPN خودش xray و تونل رو بالا میاره (و نگهبان اتصال رو)
                if (!await OrCancel(VpnController.StartAsync(configPath, target.City, target.Config)))
                {
                    string error = VpnController.LastError ?? "VPN روشن نشد.";
                    if (!DerafshVpnService.Denied) throw new Exception(error);
                    _cancelFind = true; quiet = false;   // اجازه‌ی VPN داده نشد: سرور بعدی فایده نداره
                    throw new DeviceException(error);
                }
#else
                xrayProcess?.Dispose(); xrayProcess = null;
                KillXray();
                if (await OrCancel(XrayProc.PortTakenAsync(XrayProc.SessionPort)))
                {
                    if (++_deviceFails >= 2) { _cancelFind = true; quiet = false; }
                    throw new DeviceException("موتور قبلی درفش یا یک برنامه‌ی دیگر هنوز باز است و پورت اتصال را گرفته. ویندوز را یک بار دوباره راه‌اندازی کنید.");
                }
                xrayProcess = XrayProc.Start(configPath);
                if (!await OrCancel(XrayProc.WaitForPortAsync(XrayProc.SessionPort, 5000))) throw new Exception("موتور Xray با این کانفیگ روشن نشد.");
#endif

                // یه درخواست واقعی از داخل همین اتصال؛ سروری که فقط «وصل» می‌شه ولی اینترنت نمی‌ده قبول نیست
                if (!await OrCancel(ConnectionGuard.ProbeAsync(8)) && !await OrCancel(ConnectionGuard.ProbeAsync(8, alternate: true)))
                    throw new DeadServerException("سرور وصل شد ولی اینترنت از داخلش باز نشد.");
                // یه دانلود کوتاه واقعی هم: بعضی سرورها تست رو رد می‌کنن و به درخواست کوچک جواب می‌دن، ولی درست بعد از وصل شدن بعد از
                // چند کیلوبایت می‌ایستن (مثلاً «London 1» روی همراه اول، ۶ دسامبر ۲۰۲۶: وصل شد و دانلود صفر). سرور خودکار: سرور بعدی؛
                // سرور انتخابی خود کاربر وصل می‌مونه (خودش خواسته)
                if (_autoServer)
                {
                    using var check = new CancellationTokenSource();
                    var youtube = ConnectionGuard.YouTubeOkAsync(check.Token);   // همراه دانلود، نه بعدش
                    var download = await OrCancel(ConnectionGuard.MeasureDownloadAsync(XrayProc.OwnPort, maxSeconds: 6, maxBytes: 600_000));
                    if (download.speed < MinUsefulSpeed && !(slowOnly && download.received >= SlowBytes)) throw new DeadServerException("سرور وصل شد ولی دانلود از داخلش رد نشد.");
                    // «وصل هستید» وقتی یوتیوب باز می‌شود: سروری که فقط به کلودفلر راه داشت قبول می‌شد و تا عوض شدنش ۲۰ ثانیه هیچ چیز باز نمی‌شد
                    await OrCancel(Task.WhenAny(youtube, Task.Delay(3000)));
                    bool answered = youtube.IsCompleted, video = answered && await youtube;
                    check.Cancel();
                    // جواب نیامده یعنی کند، نه «یوتیوب بسته»؛ فقط جواب قطعی در نتیجه‌ها می‌ماند
                    if (video) NoYouTube.Remove(target.Config); else if (answered) NoYouTube.Add(target.Config);
                    // با Gemini نه: سرور دیگری که آن را باز کند شاید نباشد
                    if (!video && quiet && !slowOnly && !RequireGemini && _videoSkipped.Count < 2
                        && WorkingServers().Any(s => s.Config != target.Config && !GaveUpOn(s.Config) && !NoYouTube.Contains(s.Config) && !_videoSkipped.Contains(s.Config)))
                    {
                        _videoSkipped.Add(target.Config);
                        throw new NoVideoException();
                    }
#if ANDROID
                    // بدون یوتیوب، نگهبان بررسی اولش را عقب نیندازد
                    if (video && download.received >= 400_000) DerafshVpnService.ConfirmStartupDownload(target.Config);
#endif
                }
#if WINDOWS
                if (!EnableProxy())
                {
                    _cancelFind = true;
                    Disconnect();
                    await DisplayAlertAsync("پراکسی ویندوز فعال نشد", "دسترسی درفش به تنظیمات پراکسی ویندوز را بررسی کنید.", "باشه");
                    return false;
                }
#endif

#if ANDROID
                if (!DerafshVpnService.IsRunning || _cancelFind)
                {
                    _cancelFind = true;
                    Disconnect();
                    return false;
                }
#else
                // Tunnel verification needs the exit IP. In proxy mode the lookup is only for display.
                bool verifyTunnel = WinUI.Tunnel.WillRun;
                (string? ip, string? location) = verifyTunnel
                    ? await OrCancel(ConnectionGuard.ExitLocationAsync())
                    : (null, null);
#endif

                if (_cancelSignal.Task.IsCompleted) throw new System.OperationCanceledException();
                if (_autoServer && !AutoList.Allows(target.Config)) throw new DeviceException("مکان عوض شد؛ دوباره «اتصال» را بزنید.");   // وسط وصل شدن: تلاش بعدی همان مکان تازه
                isConnected = true;
                Preferences.Default.Set("connected_name", target.City);
#if ANDROID
                // کاربر بعد از تأیید اتصال می‌تواند فوراً قطع کند، حتی اگر سرویس شهر هنوز پاسخ نداده باشد.
                SetConnState(ConnState.Connected, Q(target.City));
                _ = ShowAndroidExitAsync(target.Config, target.City, DerafshVpnService.LookupExitAsync());
#else
                if (!verifyTunnel) SetConnState(ConnState.Connected, Q(target.City));
                else SetConnState(ConnState.Connected, ip != null
                    ? $"{Q(target.City)}  ·  {location}  ·  IP {ip}"
                    : $"{Q(target.City)}  ·  IP بررسی نشد؛ یک سایت را باز کنید تا مطمئن شوید");
#endif
                StatusLabel.Text = slowOnly && _autoServer ? "الان فقط سرور کند پیدا شد؛ درفش دنبال سرور سریع‌تر می‌گردد." : "";
                UpdateHome();
                ConnectionGuard.Pinned = !_autoServer;   // سرور انتخابی خود کاربر: نگهبان عوضش نمی‌کنه
                StartGuard();
                UpdatePool();
                SendReportsSoon();
                Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(5), () => { if (isConnected) _ = SetUpWarpAsync(); });
                // سرور دستی، یا گزینه‌ای که وسط وصل شدن روشن شد: این سرور هنوز از «فقط Gemini» رد نشده
                CheckGeminiSoon();
                if (_listDownloadFailed) _ = FetchListThroughServerAsync();
                if (_updateTag == null) _ = CheckForUpdateAsync();   // شاید گیت‌هاب قبل از اتصال جواب نداده بود
#if WINDOWS
                _exitIp = ip;
                if (WinUI.Tunnel.WillRun) _ = StartTunnelAsync();
                else if (!verifyTunnel && xrayProcess != null) _ = ShowWindowsExitAsync(target, xrayProcess);
#endif
                return true;
            }
            catch (System.OperationCanceledException) when (_cancelSignal.Task.IsCompleted)
            {
                Disconnect();
                StatusLabel.Text = "اتصال لغو شد.";
                return false;
            }
            catch (Exception ex)
            {
                if (ex is not (DeviceException or NoVideoException))
                {
                    _pingCache[target.Config] = NoReply;   // دفعه‌ی بعد سراغ سرور بعدی بره
                    _slowCache.Remove(target.Config);
                    foreach (var x in RowsOf(target.Config)) x.Ping = NoReply;
                }
                if (ex is DeadServerException && attemptNetwork != "unknown" && attemptNetwork == NetworkHistory.NetworkKey)
                    _deadNow[target.Config] = attemptNetwork;
                ConnectionGuard.Log($"وصل نشد: {target.City}: {DebugLog.Clean(ex.Message)}");
                Disconnect();
                if (ex is DeviceException && !quiet) await DisplayAlertAsync("وصل نشد", ex.Message, "باشه");
                else if (!quiet) await DisplayAlertAsync("وصل نشد", NoServerText($"{ex.Message}\nدوباره «اتصال» را بزنید تا سرور دیگری امتحان شود."), "باشه");
                return false;
            }
        }


#if WINDOWS
        private async Task ShowWindowsExitAsync(Server target, XrayProc engine)
        {
            string? ip = null, location = null;
            try { (ip, location) = await ConnectionGuard.ExitLocationAsync(); }
            catch { }   // Optional location data must not tear down a working connection.
            if (!isConnected || !ReferenceEquals(xrayProcess, engine) || CurrentLink() != target.Config) return;
            _exitIp = ip;
            SetConnState(ConnState.Connected, ip != null
                ? $"{Q(target.City)}  ·  {location}  ·  IP {ip}"
                : $"{Q(target.City)}  ·  IP بررسی نشد؛ یک سایت را باز کنید تا مطمئن شوید");
        }
#endif

#if ANDROID
        private async Task ShowAndroidExitAsync(string link, string name, Task<(string? ip, string? location)> lookup)
        {
            var request = DerafshVpnService.ExitLookup;
            var (ip, location) = await lookup;
            if (!isConnected || !DerafshVpnService.IsRunning || CurrentLink() != link ||
                request != DerafshVpnService.ExitLookup) return;
            SetConnState(ConnState.Connected, ip != null
                ? $"{Q(name)}  ·  {location}  ·  IP {ip}"
                : $"{Q(name)}  ·  IP بررسی نشد");
        }

        private bool _pagePaused, _discoveryPaused;
        private void PauseSessionDisplay(object? sender, EventArgs e)
        {
            _pagePaused = true;
            _sessionTimer?.Stop();
        }

        private void ResumeSessionDisplay(object? sender, EventArgs e)
        {
            _pagePaused = false;
            ApplySystemBarInsets();
            if (_discoveryPaused)
            {
                _discoveryPaused = false;
                if (!isConnected && !_connecting && !_isUpdating) _ = DiscoverAsync(fresh: false);
            }
            SyncVpnState();
            if (isConnected && (_autoServer || !_geminiCache.ContainsKey(CurrentLink() ?? ""))) CheckGeminiSoon();   // پشت صفحه سرور عوض شده
            if (!_session.IsRunning) return;
            ShowSessionTime();
            _sessionTimer?.Start();
        }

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
            if (Window is { } window)
            {
                window.Stopped += PauseSessionDisplay;
                window.Resumed += ResumeSessionDisplay;
            }
            ResumeSessionDisplay(this, EventArgs.Empty);
            // اندازه‌ی نوارهای سیستم گاهی بعد از اولین چیدمان آماده می‌شه
            ApplySystemBarInsets();
            FreeRemoteFocus();
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(400), () => { ApplySystemBarInsets(); FreeRemoteFocus(); });
        }

        protected override void OnDisappearing()
        {
            if (Window is { } window)
            {
                window.Stopped -= PauseSessionDisplay;
                window.Resumed -= ResumeSessionDisplay;
            }
            PauseSessionDisplay(this, EventArgs.Empty);
            base.OnDisappearing();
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
                _discoveryCts?.Cancel();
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

        private static bool EnableProxy()
        {
            bool addressWritten = false;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InternetSettings, true);
                if (key == null) return false;
                var prefs = Preferences.Default;
                var server = key.GetValue("ProxyServer") as string;
                // وصل شدن دوباره بدون قطع، یا بازگردانی نیمه‌کاره: تنظیم قبلی کاربر از پیش ذخیره است، رویش نوشته نمی‌شود
                if (!prefs.Get("prev_proxy_saved", false) || !IsDerafshProxy(server))
                {
                    var enable = key.GetValue("ProxyEnable");
                    // آدرس خود درفش (مانده از نسخه‌های قبلی) «تنظیم قبلی» نیست: برگرداندنش بعد از قطع، اینترنت را می‌بست
                    bool leftover = IsDerafshProxy(server);
                    prefs.Set("prev_proxy_enable", enable is int on && !leftover ? on : 0);
                    prefs.Set("prev_proxy_server", leftover ? "" : server ?? "");
                    prefs.Set("prev_proxy_had_server", server != null && !leftover);
                    prefs.Set("prev_proxy_had_enable", enable != null);
                    prefs.Set("prev_proxy_saved", true);
                }
                prefs.Remove("prev_proxy_restoring");
                key.SetValue("ProxyServer", DerafshProxy);
                addressWritten = true;
                key.SetValue("ProxyEnable", 1);
                RefreshProxy();
                return true;
            }
            catch
            {
                RestoreProxy(rollback: addressWritten);
                return false;
            }
        }

        private static void DisableProxy() => RestoreProxy();

        // پروکسی روی آدرس درفش روشن مانده، بی‌نشان ذخیره (نسخه‌های قبلی)، و هیچ برنامه‌ای پشت آن پورت نیست: اینترنت کاربر بسته است
        private static void DropDeadProxy()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InternetSettings, true);
                if (key == null || Preferences.Default.Get("prev_proxy_saved", false)) return;
                if (!IsDerafshProxy(key.GetValue("ProxyServer")) || key.GetValue("ProxyEnable") is not 1) return;
                if (System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == 10809)) return;
                key.SetValue("ProxyEnable", 0);
                RefreshProxy();
            }
            catch { }
        }

        private static void RestoreProxy(bool rollback = false)
        {
            try
            {
                var prefs = Preferences.Default;
                // Other applications may use exactly the same local proxy address.
                if (!prefs.Get("prev_proxy_saved", false)) return;
                using var key = Registry.CurrentUser.OpenSubKey(InternetSettings, true);
                if (key == null) return;
                bool ours = IsDerafshProxy(key.GetValue("ProxyServer"));
                bool enabled = key.GetValue("ProxyEnable") is 1;
                // Preserve both an external address change and a manual switch to off.
                if (ours && (enabled || rollback || prefs.Get("prev_proxy_restoring", false)))
                {
                    prefs.Set("prev_proxy_restoring", true);
                    if (prefs.Get("prev_proxy_had_enable", true))
                        // نسخه‌های قبلی گاهی آدرس خود درفش را «تنظیم قبلی» ذخیره کرده بودند: روشن برنگردد، وگرنه اینترنت بسته می‌ماند
                        key.SetValue("ProxyEnable", IsDerafshProxy(prefs.Get("prev_proxy_server", "")) ? 0 : prefs.Get("prev_proxy_enable", 0));
                    else key.DeleteValue("ProxyEnable", false);
                    if (prefs.Get("prev_proxy_had_server", true))
                        key.SetValue("ProxyServer", prefs.Get("prev_proxy_server", ""));
                    else key.DeleteValue("ProxyServer", false);
                    RefreshProxy();
                }
                prefs.Remove("prev_proxy_restoring");
                prefs.Remove("prev_proxy_saved");
                prefs.Remove("prev_proxy_server");
                prefs.Remove("prev_proxy_enable");
                prefs.Remove("prev_proxy_had_server");
                prefs.Remove("prev_proxy_had_enable");
            }
            catch { }   // Preserve the saved state for recovery on the next launch.
        }

        private static void RefreshProxy() { InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); }
#else
        private static void EnableProxy() {} private static void DisableProxy() {}
#endif

        // اسم سرورها و لیست‌ها اغلب لاتینه («@filembad»)؛ داخل جمله‌ی فارسی بدون «جداکننده‌ی جهت» (FSI…PDI)
        // ترتیب کلمه‌ها به هم می‌ریخت. FSI…PDI برای اندروید، و علامت راست‌به‌چپ (RLM) بعدش برای ویندوز که FSI رو نمی‌شناسه
        public static string Q(string? name) => $"\u200F«\u2068\u200E{name}\u200E\u2069»\u200F";
        // سطر فارسی که با کلمه‌ی لاتین شروع می‌شود («Gemini روی…») چپ‌به‌راست چیده می‌شد؛ علامت راست‌به‌چپ اول همان سطر
        public static string Rtl(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"(?m)^(?=[^\p{L}\r\n\u200F]*[A-Za-z].*[\u0600-\u06FF])", "\u200F");
        public static string Ms(int ms) => $"\u200E{ms}\u00A0ms\u200E\u200F";

        // عدد با رقم فارسی، برای جمله‌های فارسی (پینگ‌ها لاتین می‌مونن تا ستونی مرتب باشن)
        public static string Fa(int n) => string.Concat(n.ToString().Select(c => char.IsAsciiDigit(c) ? (char)('۰' + (c - '0')) : c));
    }
}
