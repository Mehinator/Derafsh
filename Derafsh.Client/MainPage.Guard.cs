using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Derafsh.Client.Models;

namespace Derafsh.Client
{
    // کیفیت اتصال: صف سرورهای زاپاس برای نگهبان اتصال (ConnectionGuard)، پیغام وقتی خودکار عوض شد، و خبر نسخه‌ی تازه
    public partial class MainPage
    {
        // ---------- صف زاپاس‌ها ----------
        // صفحه فقط می‌گه کدوم سرورها روی این اینترنت سالم بودن: بهترین اول، فقط مکان انتخابی، و با گزینه‌ی Gemini اون‌هایی
        // که Gemini رو باز کردن اول (رد شده‌ها نه). خود نگهبان زاپاس‌ها رو تازه نگه می‌داره و عوض می‌کنه، حتی وقتی صفحه بسته‌ست.
        private void UpdatePool()
        {
            if (!isConnected) return;
            string? current = CurrentLink();
            IEnumerable<Server> working = WorkingServers().Where(s => s.Config != current);
            if (RequireGemini)
                working = working.Where(s => GeminiRank(_geminiCache.GetValueOrDefault(s.Config)) < 2)
                                 .OrderBy(s => GeminiRank(_geminiCache.GetValueOrDefault(s.Config)));
            ConnectionGuard.WritePool(working.Take(60).Select(s => new ConnectionGuard.Candidate(s.City, s.Config, Math.Max(0, _speedCache.GetValueOrDefault(s.Config, 0)))));
        }

        // لینک سروری که الان وصله (اندروید: سرویس VPN بعد از رفتن به زاپاس عوضش می‌کنه)
        private string? CurrentLink() =>
#if ANDROID
            DerafshVpnService.CurrentLink ?? _currentServer?.Config;
#else
            _currentServer?.Config;
#endif

        // ترتیب صف زاپاس با گزینه‌ی Gemini: باز می‌کنه، تست نشده، رد شده
        private static int GeminiRank(string? status) => IsGeminiOk(status) ? 0 : string.IsNullOrEmpty(status) || status is "testing" or "timeout" or "failed" ? 1 : 2;

        // ---------- رفتن خودکار به سرور دیگه ----------
        // (روی اندروید سرویس VPN خودش عوض می‌کنه و اینجا فقط صفحه به‌روز می‌شه)
        private void OnServerSwitched(ConnectionGuard.Spare spare, string reason)
        {
            if (!isConnected) return;
            string? oldName = _currentServer?.City;
            if (_currentServer != null)
            {
                // سرور قبلی دیگه خودکار انتخاب نمی‌شه؛ فقط قطعی واقعی توی حافظه‌ی این اینترنت «بد» ثبت می‌شه
                // (اینترنت عوض شده: سرور قبلی خراب نبود، فقط مال اینترنت قبلی بود)
                // لیست کوتاه خود کاربر: «تعویض سرور» یعنی بعدی، نه اینکه این یکی خراب است
                if (reason != ConnectionGuard.ReasonNetwork && !(AutoList.On && reason == ConnectionGuard.ReasonManual))
                {
                    _pingCache[_currentServer.Config] = NoReply;
                    foreach (var x in RowsOf(_currentServer.Config)) x.Ping = NoReply;
                }
                if (reason == ConnectionGuard.ReasonDown)
                {
                    NetworkHistory.Record(_currentServer.Config, ok: false);
                    NetworkHistory.Save();
                }
            }
            var next = AllServers.FirstOrDefault(x => x.Config == spare.Link) ?? NewServer(spare.Link);
            if (next != null)
            {
                _currentServer = next;
                if (!_autoServer) MarkRows(next.Config);
            }
            Preferences.Default.Set("connected_name", spare.Name);
            SetConnState(ConnState.Connected, Q(spare.Name));
            StatusLabel.Text = "";   // اسم سرور تازه همان بالا نوشته می‌شود
            UpdateHome();
            UpdatePool();
            CheckGeminiSoon();
#if ANDROID
            if (DerafshVpnService.ExitLookup is { } lookup)
                _ = ShowAndroidExitAsync(spare.Link, spare.Name, lookup);
#else
            _ = Task.Run(async () =>
            {
                var (ip, location) = await ConnectionGuard.ExitLocationAsync();
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (isConnected && _currentServer?.Config == spare.Link && ip != null)
                        SetConnState(ConnState.Connected, $"{Q(spare.Name)}  ·  {location}  ·  IP {ip}");
                });
            });
#endif
        }

        private string? _pinnedNotice;

        private void OnConnectionLost(string reason)
        {
            if (!isConnected) return;
            switch (reason)
            {
                case ConnectionGuard.ReasonSlow:
                case ConnectionGuard.ReasonVideo:
                    return;   // زاپاس بهتری جواب نداد؛ روی همین سرور می‌مونه
                case ConnectionGuard.ReasonBack:
                    StatusLabel.Text = "";
                    return;
                case ConnectionGuard.ReasonOffline:
                    StatusLabel.Text = "اینترنت جواب نمی‌دهد؛ وقتی برگشت، درفش خودش وصل می‌شود.";
                    return;
                case ConnectionGuard.ReasonManual:
                    StatusLabel.Text = "سرور دیگری جواب نداد. کمی بعد دوباره امتحان کنید.";
                    return;
                case ConnectionGuard.ReasonPinned:
                    // سرور رو خود کاربر انتخاب کرده: عوض نمی‌شه، فقط خبر
                    StatusLabel.Text = $"{Q(_currentServer?.City)} جواب نمی‌دهد. «تعویض سرور» یا «برگشت به سرور خودکار» را بزنید.";
                    _pinnedNotice = StatusLabel.Text;
                    return;
                case ConnectionGuard.ReasonPinnedBack:
                    if (StatusLabel.Text == _pinnedNotice) StatusLabel.Text = "";
                    return;
            }
            StatusLabel.Text = "سرور جواب نمی‌دهد؛ درفش دنبال سرور دیگری می‌گردد.";
            // سالم‌های قبلی مردن: لیست از نو روی همین اینترنت تست می‌شه و صف نگهبان پر می‌شه (نگهبان هم خودش بقیه‌ی لیست رو می‌گرده)
            if (!_discovering && !_isUpdating && !_isTestingAll)
                _ = DiscoverAsync(fresh: true).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(UpdatePool));
        }

        // «تعویض سرور»: همین الان برو روی یه سرور سالم دیگه (مثلاً وقتی ویدیو پخش نمی‌شه)
        private async void OnManualSwitchClicked(object sender, EventArgs e)
        {
            if (!isConnected) return;
            ManualSwitchButton.IsEnabled = false;
            StatusLabel.Text = "در حال تعویض سرور…";
            try
            {
                UpdatePool();
#if ANDROID
                VpnController.SwitchNow();   // سرویس VPN عوض می‌کنه و نتیجه با ServerSwitched / ConnectionLost برمی‌گرده
                await Task.Delay(3000);
#else
                if (_guard != null) await _guard.SwitchToNextAsync(ConnectionGuard.ReasonManual);
#endif
            }
            finally { ManualSwitchButton.IsEnabled = true; }
        }

#if WINDOWS
        private ConnectionGuard? _guard;

        private void StartGuard()
        {
            _guard?.Dispose();
            _guard = new ConnectionGuard(SwitchEngineAsync, () => _currentServer?.Config);
            _guard.Switched += (spare, reason) => MainThread.BeginInvokeOnMainThread(() => OnServerSwitched(spare, reason));
            _guard.Lost += reason => MainThread.BeginInvokeOnMainThread(() => OnConnectionLost(reason));
        }

        private void StopGuard()
        {
            _guard?.Dispose();
            _guard = null;
        }

        // ویندوز: فقط xray عوض می‌شه، روی همون پورت؛ پروکسی سیستم همون‌طور روشن می‌مونه
        private Task<bool> SwitchEngineAsync(ConnectionGuard.Spare spare) => MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (!isConnected || !File.Exists(spare.ConfigPath)) return false;
            xrayProcess?.Dispose(); xrayProcess = null;
            KillXray();
            if (await XrayProc.PortTakenAsync(XrayProc.SessionPort)) return false;
            xrayProcess = XrayProc.Start(spare.ConfigPath);
            return await XrayProc.WaitForPortAsync(XrayProc.SessionPort, 6000);
        });
#else
        // اندروید: نگهبان داخل سرویس VPN است (DerafshVpnService)
        private void StartGuard() { }
        private void StopGuard() { }
#endif

        // ---------- نسخه‌ی تازه ----------
        // DERAFSH_UPDATE_API: فقط برای تست به‌روزرسانی در جا با یه ریلیز ساختگی روی همین کامپیوتر
        // با «نسخه‌های آزمایشی» (تنظیمات) فهرست همه‌ی ریلیزها؛ releases/latest آزمایشی‌ها (pre-release) رو هیچ‌وقت نمی‌ده
        private static string UpdateApi => Environment.GetEnvironmentVariable("DERAFSH_UPDATE_API")
            ?? "https://api.github.com/repos/Mehinator/Derafsh/releases" + (BetaUpdates ? "?per_page=10" : "/latest");
        private static bool BetaUpdates
        {
            get => Preferences.Default.Get("beta_updates", false);
            set => Preferences.Default.Set("beta_updates", value);
        }

        private async void OnBetaUpdatesChanged(object sender, ToggledEventArgs e)
        {
            if (!_optionsReady || BetaUpdates == e.Value) return;
            BetaUpdates = e.Value;
            if (_updateCts != null) return;   // وسط دانلود
            Preferences.Default.Remove("update_dismissed");
            UpdateBanner.IsVisible = false;
            _updateTag = null;
            bool answered = await CheckForUpdateAsync();
            if (!e.Value || !BetaUpdates || _updateTag != null) return;
            string notice = answered ? "الان نسخه‌ی آزمایشی تازه‌ای نیست؛ وقتی بیاید همین‌جا خبر می‌دهیم." : "گیت‌هاب جواب نداد؛ درفش بعداً خودش دوباره نگاه می‌کند.";
            StatusLabel.Text = notice;
            await Task.Delay(8000);   // جواب همین کلید است؛ روی صفحه‌ی خانه و وسط اتصال نماند
            if (StatusLabel.Text == notice) StatusLabel.Text = "";
        }

        private string? _updateUrl, _updateTag, _updateDigest;

        // درفش خودش بسته و دوباره باز می‌شود (حالت تونل، به‌روزرسانی): سروری که کاربر انتخاب کرده همان بماند.
        // ۳۱ دسامبر ۲۰۲۶: بعد از «ادامه»ی حالت تونل، به‌جای سرور شخصی به سرور خودکار وصل شد
        private const string RestartServerKey = "restart_server";
        private void KeepChosenServer() =>
            Preferences.Default.Set(RestartServerKey, !_autoServer && _currentServer != null ? _currentServer.Config : "");

        private void RestoreChosenServer()
        {
            string link = Preferences.Default.Get(RestartServerKey, "");
            Preferences.Default.Remove(RestartServerKey);
            if (link.Length == 0 || !_autoServer) return;
            if ((AllServers.FirstOrDefault(x => x.Config == link) ?? NewServer(link)) is { } server) ChooseServer(server);
        }

        private void StartUpdateChecks()
        {
#if WINDOWS
            WinUI.SelfUpdate.CleanupSoon();   // فایل‌های «.old» به‌روزرسانی قبلی
            if (WinUI.SelfUpdate.JustUpdated)
            {
                // همین الان به‌روز شد: یه خط آروم بالای صفحه (خط وضعیت پایین زود با تست سرورها عوض می‌شه)
                UpdateText.Text = $"درفش به‌روز شد: نسخه‌ی {AppVersion.Current}";
                UpdateDetailsButton.IsVisible = false;
                UpdateButton.IsVisible = false;
                UpdateLaterButton.Text = "بستن";
                UpdateBanner.IsVisible = true;
            }
            // قبل از به‌روزرسانی وصل بود، یا برای حالت تونل با دسترسی مدیر دوباره باز شد: دوباره وصل شو
            if (WinUI.SelfUpdate.ShouldReconnect)
                Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(1.5), () => { if (isConnected || _connecting) return; RestoreChosenServer(); OnConnectButtonClicked(this, EventArgs.Empty); });
#elif ANDROID
            ApkInstall.Cleanup(AppVersion.Current);
            // همین الان از داخل برنامه به‌روز شد (نصب‌کننده‌ی اندروید درفش قبلی رو بست، و VPN رو هم)؛ اگه قبلش وصل بود، دوباره وصل شو
            if (AppVersion.TryParse(Preferences.Default.Get(InstallingKey, ""), out var installed) && AppVersion.Current.CompareTo(installed) >= 0)
            {
                bool reconnect = Preferences.Default.Get(ReconnectKey, false);
                Preferences.Default.Remove(InstallingKey);
                Preferences.Default.Remove(ReconnectKey);
                UpdateText.Text = $"درفش به‌روز شد: نسخه‌ی {AppVersion.Current}";
                UpdateDetailsButton.IsVisible = false;
                UpdateButton.IsVisible = false;
                UpdateLaterButton.Text = "بستن";
                UpdateBanner.IsVisible = true;
                if (reconnect)
                    Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(1.5), () => { if (isConnected || _connecting) return; RestoreChosenServer(); OnConnectButtonClicked(this, EventArgs.Empty); });
            }
#endif
            var timer = Dispatcher.CreateTimer();
            timer.Interval = TimeSpan.FromHours(12);
            timer.Tick += async (_, _) => await CheckForUpdateAsync();
            timer.Start();
            Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(5), async () => await CheckForUpdateAsync());
        }

        // false: گیت‌هاب جواب نداد
        private async Task<bool> CheckForUpdateAsync()
        {
            try
            {
                string api = UpdateApi;
                JsonDocument? doc = null;
                // اول از راه پروکسی سیستم (اگه وصلیم)، بعد مستقیم، بعد از داخل اتصال خود درفش (اندروید: خود برنامه بیرون از VPN
                // است و وقتی گیت‌هاب روی این اینترنت بسته‌ست، فقط از داخل اتصال جواب می‌ده)
                for (int way = 0; way < 3 && doc == null; way++)
                {
                    if (way == 2 && !isConnected) break;
                    try
                    {
                        using var client = way == 2 ? XrayProc.SocksClient(XrayProc.OwnPort, TimeSpan.FromSeconds(15))
                                                    : new HttpClient(new HttpClientHandler { UseProxy = way == 0 }) { Timeout = TimeSpan.FromSeconds(12) };
                        client.DefaultRequestHeaders.UserAgent.ParseAdd("Derafsh-App");   // گیت‌هاب بدون User-Agent جواب نمی‌ده
                        doc = JsonDocument.Parse(await client.GetStringAsync(api));
                    }
                    catch { }
                }
                if (doc == null) return false;
                using (doc)
                {
                    if (AppVersion.Newest(doc.RootElement, out var latest) is not { } root || latest.CompareTo(AppVersion.Current) <= 0) return true;
                    string tag = root.GetProperty("tag_name").GetString() ?? "";
                    if (Preferences.Default.Get("update_dismissed", "") == tag) return true;
                    if (api != UpdateApi) return true;   // همین وسط گزینه‌ی آزمایشی عوض شد؛ جوابِ درخواست تازه معتبره

                    // فایل مخصوص همین دستگاه؛ اگه پیدا نشد، صفحه‌ی ریلیز
                    string want = OperatingSystem.IsAndroid()
                        ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "-Android-arm64.apk" : "-Android-armv7.apk")
                        : "-Windows-x64.zip";
                    string url = root.GetProperty("html_url").GetString() ?? "https://github.com/Mehinator/Derafsh/releases/latest";
                    string? digest = null;
                    if (root.TryGetProperty("assets", out var assets))
                        foreach (var a in assets.EnumerateArray())
                            if ((a.GetProperty("name").GetString() ?? "").EndsWith(want, StringComparison.OrdinalIgnoreCase))
                            {
                                url = a.GetProperty("browser_download_url").GetString() ?? url;
                                digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                            }

                    if (_updateCts != null) return true;   // همین الان در حال به‌روزرسانیه
                    UpdateButton.IsVisible = true;
                    UpdateLaterButton.Text = "بعداً";
                    _updateUrl = url;
                    _updateTag = tag;
                    _updateDigest = digest;
#if WINDOWS
                    _manualUpdate = !url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || !WinUI.SelfUpdate.CanUpdateInPlace;
                    UpdateButton.Text = _manualUpdate ? "دانلود" : "به‌روزرسانی";
                    ToolTipProperties.SetText(UpdateButton, _manualUpdate ? "فایل نسخه‌ی تازه از گیت‌هاب دانلود می‌شود"
                                                                         : "نسخه‌ی تازه دانلود و نصب می‌شود؛ درفش یک لحظه بسته و دوباره باز می‌شود");
#elif ANDROID
                    _manualUpdate = !url.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || ApkInstall.Dir == null;
                    UpdateButton.Text = _manualUpdate ? "دانلود" : "به‌روزرسانی";
#endif
                    UpdateText.Text = $"نسخه‌ی تازه‌ی درفش آمده: {latest}";
                    _updateNotes = ReleaseHighlights(root.TryGetProperty("body", out var body) ? body.GetString() : null);
                    UpdateDetailsButton.IsVisible = _updateNotes.Length > 0;
                    UpdateBanner.IsVisible = true;
                    return true;
                }
            }
            catch { return false; }
        }

        // چه چیزهایی عوض شده: همان خط‌های «•» بخش تلگرام یادداشت‌های ریلیز، بدون عنوان و نشانه‌های مارک‌داون
        internal static string ReleaseHighlights(string? body)
        {
            var m = Regex.Match(body ?? "", @"<!--\s*telegram\s*-->(.*?)<!--\s*/telegram\s*-->", RegexOptions.Singleline);
            if (!m.Success) return "";
            var bullets = m.Groups[1].Value.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.StartsWith('•') || l.StartsWith("- "))
                .Select(l => "• " + Regex.Replace(l.TrimStart('•', '-', ' '), @"\*\*|`|\[([^\]]+)\]\([^)]*\)", "$1").Trim());
            return string.Join("\n\n", bullets);
        }

        private string _updateNotes = "";
        // «1.19.0 (آزمایشی 3)»، نه «1.19.0-beta.3» که وسط جمله‌ی فارسی برعکس دیده می‌شد
        private string UpdateVersion => AppVersion.TryParse(_updateTag, out var v) ? v.ToString() : (_updateTag ?? "").TrimStart('v', 'V');
        private async void OnUpdateDetailsClicked(object sender, EventArgs e) =>
            await DisplayAlertAsync($"نسخه‌ی {UpdateVersion}: چه چیزی عوض شد؟", _updateNotes, "بستن");

        private CancellationTokenSource? _updateCts;
#if WINDOWS || ANDROID
        private bool _manualUpdate = true;
#endif

        private async void OnUpdateDownloadClicked(object sender, EventArgs e)
        {
            if (_updateUrl == null) return;
#if WINDOWS || ANDROID
            if (_updateCts != null) { _updateCts.Cancel(); return; }   // «لغو» وسط دانلود
            if (!_manualUpdate) { await UpdateInPlaceAsync(); return; }
#endif
            try { await Launcher.OpenAsync(_updateUrl); }
            catch { StatusLabel.Text = "صفحه‌ی دانلود باز نشد. از github.com/Mehinator/Derafsh/releases دانلود کنید."; }
        }

#if ANDROID
        private const string InstallingKey = "update_installing", ReconnectKey = "update_reconnect";
#endif
#if WINDOWS || ANDROID
        // ویندوز: دانلود، نصب و باز شدن دوباره (WinUI.SelfUpdate)؛ اگه وصل بودیم، درفش تازه خودش دوباره وصل می‌شه.
        // اندروید: دانلود و باز کردن نصب‌کننده‌ی اندروید (ApkInstall)؛ بعد از نصب، درفش تازه اگه وصل بودیم دوباره وصل می‌شه
        private async Task UpdateInPlaceAsync()
        {
            string version = UpdateVersion;
            var cts = _updateCts = new CancellationTokenSource();
            UpdateButton.Text = "لغو";
            UpdateLaterButton.IsVisible = false;
            UpdateText.Text = $"در حال دانلود درفش {version}…";
            try
            {
                var progress = new Progress<(long got, long total)>(p =>
                {
                    if (_updateCts != cts) return;
                    long mb = p.got >> 20, all = p.total >> 20;
                    UpdateText.Text = p.total > 0
                        ? $"در حال دانلود درفش {version}… {Fa((int)(p.got * 100 / p.total))}٪ ({Fa((int)mb)} از {Fa((int)all)} مگابایت)"
                        : $"در حال دانلود درفش {version}… {Fa((int)mb)} مگابایت";
                });
                var ways = new List<Func<HttpClient>>();
                if (isConnected) ways.Add(() => XrayProc.SocksClient(XrayProc.OwnPort));   // از داخل اتصال: گیت‌هاب ممکنه مستقیم کند یا بسته باشه
                ways.Add(() => new HttpClient(new HttpClientHandler { UseProxy = true }));
                ways.Add(() => new HttpClient(new HttpClientHandler { UseProxy = false }));
#if ANDROID
                string apk = await Task.Run(() => UpdateDownload.FetchAsync(_updateUrl!, _updateDigest, ApkInstall.Dir!, ways, progress, cts.Token));
                UpdateText.Text = $"نصب درفش {version}: در پنجره‌ی اندروید «نصب» را بزنید. بعد از نصب درفش را باز کنید.";
                Preferences.Default.Set(InstallingKey, _updateTag ?? "");
                Preferences.Default.Set(ReconnectKey, isConnected);
                KeepChosenServer();
                try { ApkInstall.Install(apk); }
                catch (Exception e)
                {
                    DebugLog.Write("update install: " + e.Message);
                    throw new UpdateException("نصب‌کننده‌ی اندروید باز نشد. نسخه‌ی تازه را با «دانلود» از گیت‌هاب بگیرید.");
                }
#else
                string newDir = await Task.Run(() => WinUI.SelfUpdate.DownloadAsync(_updateUrl!, _updateDigest, ways, progress, cts.Token));
                UpdateText.Text = $"نصب درفش {version}؛ برنامه یک لحظه بسته و دوباره باز می‌شود…";
                UpdateButton.IsEnabled = false;
                await Task.Delay(400);   // تا متن دیده بشه
                bool reconnect = isConnected;
                _discoverGen++;   // تست تازه‌ای xray روشن نکنه
                if (isConnected) Disconnect();
                CleanupOnExit();   // پروکسی ویندوز برمی‌گرده و همه‌ی xrayها (تست‌ها هم) بسته می‌شن، وگرنه فایل‌هاشون عوض نمی‌شن
                KeepChosenServer();
                WinUI.SelfUpdate.Install(newDir, reconnect);
                WinUI.Tray.Remove();
                Application.Current?.Quit();
#endif
            }
            catch (OperationCanceledException)
            {
                UpdateText.Text = $"نسخه‌ی تازه‌ی درفش آمده: {version}";
            }
            catch (Exception ex)
            {
                // اگه موقع نصب نشد، اتصال قبلی بسته شده بود (Disconnect)؛ کاربر دوباره «اتصال» می‌زنه
                UpdateText.Text = ex is UpdateException ? ex.Message : $"به‌روزرسانی نشد: {ex.Message}";
                if (ex is UpdateException && ex.Message.Contains("«دانلود»")) _manualUpdate = true;
            }
            finally
            {
                if (_updateCts == cts)
                {
                    _updateCts = null;
                    UpdateButton.IsEnabled = true;
                    UpdateButton.Text = _manualUpdate ? "دانلود" : "به‌روزرسانی";
                    UpdateLaterButton.IsVisible = true;
                }
            }
        }
#endif

        private void OnUpdateLaterClicked(object sender, EventArgs e)
        {
            if (_updateTag != null) Preferences.Default.Set("update_dismissed", _updateTag);   // برای همین نسخه دیگه نشون داده نمی‌شه
            UpdateBanner.IsVisible = false;
        }
    }
}
