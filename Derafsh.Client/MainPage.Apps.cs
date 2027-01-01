using System.Collections.ObjectModel;
using Derafsh.Client.Models;

namespace Derafsh.Client
{
    // گزینه‌ی «برنامه‌ها و سایت‌های ایرانی بدون VPN» و صفحه‌ی «برنامه‌ها و VPN» (اندروید): کدوم برنامه‌ها از VPN استفاده کنن،
    // به دو حالت (همه جز چندتا / فقط چندتا). منطقش توی AppBypass.
    public partial class MainPage
    {
        private readonly ObservableCollection<AppEntry> _appRows = new();
        private List<AppEntry>? _allApps;
        private bool _appsChanged, _optionsReady;

        private void InitIranOption()
        {
            IranDirectCheck.IsToggled = AppBypass.IranDirect;
#if ANDROID
            ChooseAppsRow.IsVisible = true;
#else
            IranDirectLabel.Text = "سایت‌های ایرانی بدون VPN";
            SemanticProperties.SetDescription(IranDirectCheck, "سایت‌های ایرانی بدون VPN");
#endif
            FragmentCheck.IsToggled = SessionConfig.FragmentTls;
            WarpCheck.IsToggled = WarpRoute.Enabled;
            ReportsCheck.IsToggled = CommunityReports.Enabled;
            BetaCheck.IsToggled = BetaUpdates;
            CleanIpEntry.Text = SessionConfig.CleanIp;
            AppsList.ItemsSource = _appRows;
            (AppBypass.OnlySelected ? OnlyAppsMode : AllAppsMode).IsChecked = true;
            UpdateAppsHint();
            InitSitesOption();
#if WINDOWS
            InitTunnelOption();
#endif
            _optionsReady = true;
        }

        private void OnIranDirectLabelTapped(object sender, TappedEventArgs e) => IranDirectCheck.IsToggled = !IranDirectCheck.IsToggled;
        private void OnFragmentLabelTapped(object sender, TappedEventArgs e) => FragmentCheck.IsToggled = !FragmentCheck.IsToggled;
        private void OnWarpLabelTapped(object sender, TappedEventArgs e) => WarpCheck.IsToggled = !WarpCheck.IsToggled;
        private void OnBetaLabelTapped(object sender, TappedEventArgs e) => BetaCheck.IsToggled = !BetaCheck.IsToggled;
        private void OnReportsLabelTapped(object sender, TappedEventArgs e) => ReportsCheck.IsToggled = !ReportsCheck.IsToggled;

        // آی‌پی تمیز کلودفلر (ConfigService.CleanIp): فقط IP خود کلودفلر قبوله. کانفیگ‌های پشت کلودفلر از نو تست می‌شن، و اگه
        // همین الان به یکی‌شون وصلیم، اتصال با آی‌پی تازه
        private void OnCleanIpSaveClicked(object sender, EventArgs e)
        {
            string text = (CleanIpEntry.Text ?? "").Trim();
            if (text.Length > 0 && !(System.Net.IPAddress.TryParse(text, out var ip) && Services.ConfigService.IsCloudflareIp(ip)))
            {
                CleanIpHint.Text = $"«{text}» آی‌پی کلودفلر نیست. یک آی‌پی از رنج‌های کلودفلر بنویسید، مثلاً 104.18.12.34؛ ذخیره نشد.";
                return;
            }
            if (text == SessionConfig.CleanIp) { CleanIpHint.Text = text.Length == 0 ? "آی‌پی تمیزی تنظیم نشده است." : $"آی‌پی {text} از قبل ذخیره شده است."; return; }
            SessionConfig.CleanIp = text;
            SessionConfig.LoadCdnDomains();
            var cloud = _configService.ParseFile(CloudPath, false).Select(s => s.Config).Distinct()
                                      .Concat(PersonalServers(new()).Select(s => s.Config))
                                      .Where(Services.ConfigService.GoesThroughCloudflare).ToList();
            foreach (var c in cloud) _pingCache.Remove(c);
            CleanIpHint.Text = text.Length == 0
                ? "آی‌پی تمیز برداشته شد؛ هر کانفیگ از آدرس خودش وصل می‌شود."
                : $"ذخیره شد. {Fa(cloud.Count)} کانفیگ پشت کلودفلر از این به بعد از {text} وصل می‌شوند و از نو تست می‌شوند.";
            LoadConfigs();
            if (!_discovering && !_isUpdating) _ = DiscoverAsync(fresh: false);
            if (isConnected && _currentServer != null && Services.ConfigService.GoesThroughCloudflare(CurrentLink() ?? "")) _ = ApplyRoutingChangeAsync();
        }

        // «پیدا کردن آی‌پی تمیز» (CleanIpScanner): بهترین آی‌پی توی خونه‌ی آی‌پی تمیز نوشته می‌شه، ذخیره با خود کاربر.
        // همین دکمه وسط جستجو «لغو جستجو» است.
        private CancellationTokenSource? _scanCts;
        private async void OnCleanIpScanClicked(object sender, EventArgs e)
        {
            if (_scanCts != null) { _scanCts.Cancel(); return; }
            SessionConfig.LoadCdnDomains();
            var cloudflare = _configService.ParseFile(CloudPath, false).Select(s => s.Config).Distinct()
                                           .Where(Services.ConfigService.GoesThroughCloudflare).ToList();
            _scanCts = new CancellationTokenSource();
            CleanIpScanButton.Text = "لغو جستجو";
            // اگه کاربر وسط جستجو از برنامه بیرون بره و حافظه‌ی گوشی کم باشه، اندروید برنامه رو می‌بنده و جستجو از دست می‌ره (روی گوشی
            // تست، ۷ دسامبر ۲۰۲۶، lmkd)؛ تا آخر جستجو این یادآوری زیر پیشرفتش می‌مونه
            const string stay = "تا تمام شدن (حدود ۴ دقیقه) در برنامه بمانید؛ اگر بیرون بروید، ممکن است گوشی برنامه را ببندد.";
            CleanIpHint.Text = $"در حال امتحان آی‌پی‌های کلودفلر روی همین اینترنت… {stay}";
            try
            {
                var progress = new Progress<string>(text => { if (_scanCts != null) CleanIpHint.Text = $"{text} {stay}"; });
                var token = _scanCts.Token;
                var r = await Task.Run(() => CleanIpScanner.ScanAsync(cloudflare, progress, token), token);
                if (r.Reachable == 0)
                    CleanIpHint.Text = $"از {Fa(r.Tested)} آی‌پی کلودفلر هیچ‌کدام روی این اینترنت جواب نداد. چند دقیقه بعد دوباره امتحان کنید.";
                else if (cloudflare.Count == 0)
                {
                    CleanIpEntry.Text = r.BestIp;
                    CleanIpHint.Text = $"{Fa(r.Reachable)} آی‌پی جواب دادند و سریع‌ترین {r.BestIp} است، ولی در لیست آنلاین کانفیگ پشت کلودفلری نیست که با آن امتحان شود.";
                }
                else if (r.BestIp == null)
                    CleanIpHint.Text = $"آی‌پی بهتری پیدا نشد: بدون آی‌پی تمیز {Fa(r.Baseline)} کانفیگ پشت کلودفلر با سرعت کافی کار کرد و هیچ آی‌پی بیشتر نداد. روی این اینترنت آی‌پی تمیز لازم نیست.";
                else
                {
                    CleanIpEntry.Text = r.BestIp;
                    CleanIpHint.Text = $"بهترین آی‌پی: {r.BestIp}، با {Fa(r.BestWorking)} کانفیگ سریع در برابر {Fa(r.Baseline)} بدون آی‌پی تمیز. برای استفاده «ذخیره‌ی آی‌پی» را بزنید.";
                }
            }
            catch (OperationCanceledException) { CleanIpHint.Text = "جستجو لغو شد."; }
            catch { CleanIpHint.Text = "جستجو کامل نشد. دوباره امتحان کنید."; }
            finally
            {
                _scanCts?.Dispose();
                _scanCts = null;
                CleanIpScanButton.Text = "پیدا کردن آی‌پی تمیز";
            }
        }

        // گزارش ناشناس نتیجه‌ی تست‌ها (CommunityReports)؛ خاموش کردنش گزارش‌های فرستاده‌نشده رو هم پاک می‌کنه
        private void OnReportsChanged(object sender, ToggledEventArgs e)
        {
            if (!_optionsReady) return;
            CommunityReports.Enabled = e.Value;
        }

        // تکه‌تکه کردن TLS: تست‌های بعدی و اتصال با تنظیم تازه؛ اگه وصلیم، همین الان
        private void OnFragmentChanged(object sender, ToggledEventArgs e)
        {
            if (!_optionsReady) return;
            SessionConfig.FragmentTls = e.Value;
            _ = ApplyRoutingChangeAsync();
        }

        // خاموش: همین اتصال تا قطع یا تعویض می‌ماند، ولی دیگر انتخاب نمی‌شود
        private async void OnWarpChanged(object sender, ToggledEventArgs e)
        {
            if (!_optionsReady) return;
            // اولین بار از خود تنظیمات: همان توضیح و تأیید؛ تا قبلش هیچ درخواستی به کلودفلر نمی‌رود
            if (e.Value && !WarpRoute.HasKey && !_warpAccepted && !await AskWarpAsync()) { WarpCheck.IsToggled = false; return; }
            if (WarpCheck.IsToggled != e.Value) return;
            string? before = WarpRoute.Link;
            WarpRoute.Enabled = e.Value;
            if (!e.Value)
            {
                if (before != null) ForgetWarpResults(before);
                if (isConnected && WarpRoute.InUse) StatusLabel.Text = Rtl("WARP خاموش شد؛ همین اتصال تا وقتی قطعش کنید می‌ماند.");
            }
            else if (WarpRoute.Link != null) _ = TestWarpAsync();
            else _ = SetUpWarpAsync();
        }

        private void OnIranDirectChanged(object sender, ToggledEventArgs e)
        {
            if (!_optionsReady) return;
            AppBypass.IranDirect = e.Value;
            // برنامه‌های ایرانی که کاربر خودش انتخابی براشون نکرده با گزینه عوض می‌شن
            foreach (var app in _allApps ?? new()) app.Show(AppBypass.UsesVpn(app.Package, app.Name));
            _ = ApplyRoutingChangeAsync();
        }

        private void OnAppsModeChanged(object sender, CheckedChangedEventArgs e)
        {
            if (!_optionsReady || !e.Value) return;
            AppBypass.OnlySelected = sender == OnlyAppsMode;
            foreach (var app in _allApps ?? new()) app.Show(AppBypass.UsesVpn(app.Package, app.Name));
            SortApps();
            UpdateAppsHint();
            _appsChanged = true;
        }

        private void UpdateAppsHint() => AppsHint.Text = !AppBypass.OnlySelected
            ? "برنامه‌ای که خاموش کنید بدون VPN و با اینترنت خود گوشی کار می‌کند؛ مثلاً بانک‌ها. برنامه‌های ایرانی خودکار خاموش شده‌اند."
            : AppBypass.Selected.Count == 0
                ? "هنوز برنامه‌ای روشن نیست؛ تا یکی را روشن نکنید، همه‌ی برنامه‌ها با VPN می‌مانند."
                : $"فقط {Fa(AppBypass.Selected.Count)} برنامه‌ی روشن از VPN استفاده می‌کنند؛ بقیه با اینترنت خود گوشی.";

        // ---------- صفحه‌ی «برنامه‌ها و VPN» ----------
        private void OnOpenAppsClicked(object sender, EventArgs e)
        {
            ShowView(AppsView);
            if (_allApps == null) _ = LoadAppsAsync();
        }

        private void OnAppsBackClicked(object sender, EventArgs e) => CloseApps();

        private void CloseApps()
        {
            ShowView(SettingsView);
            if (_appsChanged) { _appsChanged = false; _ = ApplyRoutingChangeAsync(); }
        }

        private async Task LoadAppsAsync()
        {
#if ANDROID
            var context = Platform.CurrentActivity ?? Android.App.Application.Context;
            var apps = await Task.Run(() => InstalledApps.Launchable(context));
            _allApps = apps.Select(a => new AppEntry { Package = a.Package, Name = a.Label, IsIranian = AppBypass.IsIranian(a.Package, a.Label) }).ToList();
            foreach (var app in _allApps)
            {
                app.Show(AppBypass.UsesVpn(app.Package, app.Name));
                app.Toggled += a => { AppBypass.SetUsesVpn(a.Package, a.Name, a.UsesVpn); _appsChanged = true; UpdateAppsHint(); };
            }
            SortApps();
            ShowApps(AppSearch.Text);
            if (_allApps.Count == 0) AppsEmptyLabel.Text = "برنامه‌ای پیدا نشد.";
            // آیکون‌ها بعد از لیست، توی پس‌زمینه
            foreach (var app in _allApps.ToList())
            {
                var png = await Task.Run(() => InstalledApps.IconPng(context, app.Package));
                if (png != null) app.Icon = ImageSource.FromStream(() => new MemoryStream(png));
            }
#else
            await Task.CompletedTask;
#endif
        }

        // اون‌هایی که با حالت عادی فرق دارن بالای لیست: «همه جز…»: خاموش‌ها؛ «فقط…»: روشن‌ها. بعد ایرانی‌ها، بعد الفبا.
        private void SortApps()
        {
            if (_allApps == null) return;
            bool only = AppBypass.OnlySelected;
            _allApps = _allApps.OrderByDescending(x => only ? x.UsesVpn : !x.UsesVpn).ThenByDescending(x => x.IsIranian).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            ShowApps(AppSearch.Text);
        }

        private void OnAppSearchChanged(object sender, TextChangedEventArgs e) => ShowApps(e.NewTextValue);

        private void ShowApps(string? filter)
        {
            if (_allApps == null) return;
            _appRows.Clear();
            foreach (var app in _allApps.Where(a => string.IsNullOrWhiteSpace(filter)
                         || a.Name.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase) || a.Package.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)))
                _appRows.Add(app);
            if (_appRows.Count == 0 && _allApps.Count > 0) AppsEmptyLabel.Text = "برنامه‌ای با این اسم نیست.";
        }

        // اگه وصلیم، تغییر همین الان اعمال می‌شه: کانفیگ همین سرور دوباره ساخته می‌شه و موتور (و در اندروید VPN) دوباره روشن می‌شه
        private async Task ApplyRoutingChangeAsync()
        {
            if (!isConnected || _connecting || _currentServer == null) return;
            var server = _currentServer;
#if ANDROID
            string link = DerafshVpnService.CurrentLink ?? server.Config;
#else
            string link = server.Config;
#endif
            StatusLabel.Text = "در حال اعمال تغییر…";
            try
            {
                string configPath = ConnectionGuard.CurrentConfigPath;
                await File.WriteAllTextAsync(configPath, await BuildXrayConfigAsync(link, XrayProc.SessionPort));
#if ANDROID
                if (!await VpnController.StartAsync(configPath, server.City, link)) throw new Exception(VpnController.LastError);
#else
                if (!await SwitchEngineAsync(new ConnectionGuard.Spare(server.City, link, configPath))) throw new Exception();
#endif
                StatusLabel.Text = "تغییر اعمال شد.";   // زاپاس‌ها موقع رفتن با تنظیم تازه ساخته می‌شن
            }
            catch { StatusLabel.Text = "تغییر از اتصال بعدی اعمال می‌شود."; }
        }
    }
}
