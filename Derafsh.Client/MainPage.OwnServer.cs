using System.Text.Json;
using Derafsh.Client.Models;

namespace Derafsh.Client
{
    // صفحه‌ی «سرور شخصی من» (از تنظیمات و از «بیشتر…» لیست شخصی): ساختن سرور در حساب کلودفلر خود کاربر (OwnServer.cs).
    // توکن از کلیپ‌بورد خونده می‌شه، بعد از کار از کلیپ‌بورد پاک می‌شه و هیچ‌جا ذخیره نمی‌شه.
    public partial class MainPage
    {
        private const int OwnServerReadySeconds = 180;   // آدرس workers.dev حساب تازه تا چند دقیقه گواهی TLS نداره
        private string OwnServerPath => Path.Combine(FileSystem.AppDataDirectory, "own_server.json");
        private bool _buildingOwn;

        private OwnServerInfo? ReadOwnServer()
        {
            try { if (File.Exists(OwnServerPath)) return JsonSerializer.Deserialize<OwnServerInfo>(File.ReadAllText(OwnServerPath)); }
            catch { }
            return null;
        }

        // برای انتخاب خودکار و صف زاپاس: سرور شخصی، تا وقتی در لیست شخصی مانده. ۲۵ دسامبر ۲۰۲۶: روی همراه اول ۱۶ سرور رایگان پشت سر
        // هم جواب ندادند و سرور خود کاربر که کار می‌کرد اصلاً امتحان نشد.
        private string? OwnServerLink()
        {
            try
            {
                return ReadOwnServer() is { Host.Length: > 0 } own && Locations.Matches(own.Link) && File.Exists(UserPath)
                       && File.ReadLines(UserPath).Any(l => l.Trim() == own.Link) ? own.Link : null;
            }
            catch { return null; }
        }

        private void OpenOwnServer()
        {
            if (!_buildingOwn) ShowOwnState();
            ShowView(OwnView);
        }

        private void OnOpenOwnServerClicked(object sender, EventArgs e) => OpenOwnServer();
        private void OnOwnBackClicked(object sender, EventArgs e) => ShowView(SettingsView);
        private async void OnOwnEmailClicked(object sender, EventArgs e) => await OpenLinkAsync(OwnServer.EmailUrl);
        private async void OnOwnSignUpClicked(object sender, EventArgs e) => await OpenLinkAsync(OwnServer.SignUpUrl);
        private async void OnOwnTokenClicked(object sender, EventArgs e) => await OpenLinkAsync(OwnServer.TokenUrl);

        private void ShowOwnState(string? text = null)
        {
            bool ready = ReadOwnServer() is { Host.Length: > 0 };
            OwnConnectButton.IsVisible = ready && !_buildingOwn;
            OwnBuildButton.Text = ready ? "چسباندن توکن و ساخت دوباره" : "چسباندن توکن و ساخت سرور";
            OwnBuildButton.IsEnabled = !_buildingOwn;
            OwnBusy.IsVisible = OwnBusy.IsRunning = _buildingOwn;
            OwnResult.Text = text ?? (ready ? "سرور شما ساخته شده و در لیست شخصی است." : "");
            OwnResult.IsVisible = OwnResult.Text.Length > 0;
        }

        private async void OnOwnBuildClicked(object sender, EventArgs e)
        {
            if (_buildingOwn) return;
            string? token = null;
            try { token = OwnServer.TokenIn(await Clipboard.Default.GetTextAsync()); } catch { }
            bool copied = token != null;
            if (token == null)
            {
                string? typed = await DisplayPromptAsync("توکن کلودفلر", "توکن کپی‌شده پیدا نشد. اگر آن را دارید، اینجا بچسبانید.", "ساخت سرور", "لغو");
                if (string.IsNullOrWhiteSpace(typed)) return;
                token = OwnServer.TokenIn(typed);
                if (token == null) { ShowOwnState("این متن توکن کلودفلر نیست. در صفحه‌ی کلودفلر دکمه‌ی Copy کنار توکن را بزنید و دوباره امتحان کنید."); return; }
            }

            _buildingOwn = true;
            ShowOwnState("در حال ساخت سرور در حساب شما…");
            string result;
            try
            {
                var server = await BuildOwnServerAsync(token);
                if (copied) try { await Clipboard.Default.SetTextAsync(""); } catch { }
                await AddOwnServerAsync(server);
                ShowOwnState("سرور ساخته شد. منتظر آماده شدن آدرسش هستیم؛ برای حساب تازه تا ۳ دقیقه طول می‌کشد.");
                result = await WaitForOwnServerAsync(server)
                    ? "سرور شما آماده است و در لیست شخصی اضافه شد. توکن دیگر لازم نیست؛ می‌توانید در کلودفلر پاکش کنید."
                    : "سرور ساخته و به لیست شخصی اضافه شد، ولی هنوز جواب نمی‌دهد. چند دقیقه‌ی دیگر در لیست شخصی دکمه‌ی تازه کردن را بزنید.";
            }
            catch (OperationCanceledException) { result = "ساخت سرور لغو شد."; }
            catch (OwnServerException x) { result = OwnServerMessage(x); }
            catch (Exception x) { result = $"سرور ساخته نشد ({x.GetType().Name}). دوباره امتحان کنید."; }
            _buildingOwn = false;
            ShowOwnState(result);
        }

        private string OwnServerMessage(OwnServerException x) => x.Kind switch
        {
            OwnServerError.BadToken => "کلودفلر این توکن را قبول نکرد. از قدم ۲ یک توکن تازه بسازید و چیزی را در آن صفحه عوض نکنید.",
            OwnServerError.EmailNotVerified => "ایمیل حساب کلودفلر هنوز تأیید نشده. لینک داخل ایمیل کلودفلر را باز کنید و بعد دوباره همین دکمه را بزنید.",
            OwnServerError.NoAccount => "این توکن به هیچ حسابی دسترسی ندارد. از قدم ۲ یک توکن تازه بسازید.",
            OwnServerError.Network => isConnected
                ? "به کلودفلر نرسیدیم. سرور درفش را عوض کنید و دوباره همین دکمه را بزنید."
                : "به کلودفلر نرسیدیم. اول با درفش وصل شوید و دوباره همین دکمه را بزنید.",
            _ => $"کلودفلر سرور را نساخت. پیام کلودفلر: {x.Message}",
        };

        // وصلیم: اول از داخل درفش (در ایران سایت کلودفلر همیشه باز نیست)، بعد مستقیم. اسم و رمز سرور ثابت می‌مونه، پس تلاش
        // دوباره همون سرور رو کامل می‌کنه و دومی نمی‌سازه.
        private async Task<OwnServerInfo> BuildOwnServerAsync(string token)
        {
            using var reader = new StreamReader(await FileSystem.OpenAppPackageFileAsync("own_server.js"));
            string template = await reader.ReadToEndAsync();
            var server = ReadOwnServer();
            if (server == null) SaveOwnServer(server = OwnServerInfo.New());

            int picked = -1;
            async Task<int> Pick(IReadOnlyList<string> names)
            {
                if (picked >= 0 && picked < names.Count) return picked;
                var rows = names.Select((n, i) => $"{Fa(i + 1)}. {n}").ToArray();
                return picked = Array.IndexOf(rows, await DisplayActionSheetAsync("سرور در کدام حساب ساخته شود؟", "لغو", null, rows));
            }

            OwnServerException? failed = null;
            foreach (bool throughDerafsh in isConnected ? new[] { true, false } : new[] { false })
            {
                try
                {
                    using var client = throughDerafsh ? XrayProc.SocksClient(XrayProc.OwnPort, TimeSpan.FromSeconds(30))
                                                      : new HttpClient(new SocketsHttpHandler { UseProxy = true }) { Timeout = TimeSpan.FromSeconds(30) };
                    server = await OwnServer.CreateAsync(client, token, template, server, Pick, CancellationToken.None);
                    SaveOwnServer(server);
                    return server;
                }
                catch (OwnServerException x) when (x.Kind == OwnServerError.Network) { failed = x; }
            }
            throw failed!;
        }

        private void SaveOwnServer(OwnServerInfo server) => File.WriteAllText(OwnServerPath, JsonSerializer.Serialize(server));

        private async Task AddOwnServerAsync(OwnServerInfo server)
        {
            var lines = File.Exists(UserPath) ? await File.ReadAllLinesAsync(UserPath) : Array.Empty<string>();
            if (!lines.Any(l => l.Trim() == server.Link)) await File.AppendAllLinesAsync(UserPath, new[] { server.Link });
            if (_currentList == ListPersonal && !_selecting) LoadConfigs();
        }

        private static async Task<bool> WaitForOwnServerAsync(OwnServerInfo server)
        {
            var until = DateTime.UtcNow.AddSeconds(OwnServerReadySeconds);
            while (true)
            {
                try { if ((await ServerProbe.TestManyAsync(new[] { server.Link }, 10, CancellationToken.None)).Count > 0) return true; }
                catch { }
                if (DateTime.UtcNow >= until) return false;
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }

        private async void OnOwnConnectClicked(object sender, EventArgs e)
        {
            if (ReadOwnServer() is not { Host.Length: > 0 } server) return;
            await AddOwnServerAsync(server);   // شاید از لیست شخصی حذفش کرده
            _currentList = ListPersonal;
            RefreshListPicker();
            LoadConfigs();
            if (_configService.CreateServerObj(server.Link, true) is not Server row) return;
            ShowView(HomeView);
            bool wasConnected = isConnected;
            SelectServer(RowsOf(server.Link).FirstOrDefault() ?? row);   // وصل بودیم: خودش به این سرور می‌ره
            if (!wasConnected) OnConnectButtonClicked(this, EventArgs.Empty);
        }
    }
}
