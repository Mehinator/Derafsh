namespace Derafsh.Client
{
    // «حالت تونل» در تنظیمات (فقط ویندوز؛ منطقش توی Platforms/Windows/Tunnel.cs). تونل بعد از وصل شدن روشن می‌شه و با قطع
    // اتصال خاموش. بدون دسترسی مدیر، «اتصال» اول درفش رو با دسترسی مدیر دوباره باز می‌کنه که خودش وصل می‌شه.
    public partial class MainPage
    {
        private void OnTunnelLabelTapped(object sender, TappedEventArgs e) => TunnelCheck.IsToggled = !TunnelCheck.IsToggled;

        private async void OnTunnelChanged(object sender, ToggledEventArgs e)
        {
#if WINDOWS
            if (!_optionsReady) return;
            WinUI.Tunnel.Enabled = e.Value;
            ShowTunnelHint();
            ShowSites();   // متن لیست سایت‌ها: برای کدوم برنامه‌ها
            if (!isConnected || _connecting) return;
            if (e.Value && !WinUI.Tunnel.IsElevated)
            {
                StatusLabel.Text = "حالت تونل از اتصال بعدی روشن می‌شود؛ ویندوز موقع وصل شدن اجازه‌ی مدیر می‌خواهد.";
                return;
            }
            await ApplyTunnelAsync();
#else
            await Task.CompletedTask;
#endif
        }

#if WINDOWS
        private string? _exitIp;
        private int _tunnelGen;

        private void InitTunnelOption()
        {
            TunnelRow.IsVisible = true;
            TunnelCheck.IsToggled = WinUI.Tunnel.Enabled;
            ShowTunnelHint();
        }

        private void ShowTunnelHint()
        {
            TunnelHint.IsVisible = true;
            TunnelHint.Text = WinUI.Tunnel.Enabled
                ? (WinUI.Tunnel.IsElevated
                    ? "روشن است: بعد از وصل شدن، برنامه‌هایی مثل تلگرام دسکتاپ، بازی‌ها و ابزارهای برنامه‌نویسی هم از VPN می‌روند."
                    : "روشن است: موقع وصل شدن، درفش با اجازه‌ی مدیر ویندوز دوباره باز می‌شود و خودش وصل می‌شود.")
                : "خاموش: فقط برنامه‌هایی که از پروکسی ویندوز استفاده می‌کنند، مثل مرورگرها، از VPN می‌روند.";
        }

        // قبل از ساختن کانفیگ اتصال: اگه تونل روشن می‌شه، xray‌ها DNS خود دستگاه رو مستقیم بپرسن (ConfigService.OwnDnsServers)
        private static void PrepareTunnelDns() =>
            Services.ConfigService.OwnDnsServers = WinUI.Tunnel.WillRun ? WinUI.Tunnel.PhysicalDns() : null;

        private async Task StartTunnelAsync()
        {
            int gen = ++_tunnelGen;
            StatusLabel.Text = "در حال روشن کردن حالت تونل…";
            string? error = await WinUI.Tunnel.StartAsync(_exitIp);
            if (gen != _tunnelGen) return;
            if (!isConnected) { WinUI.Tunnel.StopSoon("disconnected while starting"); return; }
            StatusLabel.Text = error ?? "حالت تونل روشن است: همه‌ی برنامه‌های ویندوز از VPN می‌روند.";
        }

        private void StopTunnel(string why)
        {
            _tunnelGen++;
            WinUI.Tunnel.StopSoon(why);
            Services.ConfigService.OwnDnsServers = null;
        }

        // تیک همین الان (وصل، با دسترسی مدیر) عوض شد: کانفیگ اتصال با DNS درست دوباره ساخته می‌شه، بعد تونل روشن یا خاموش
        private async Task ApplyTunnelAsync()
        {
            bool on = WinUI.Tunnel.WillRun;
            if (!on) StopTunnel("turned off in settings");
            PrepareTunnelDns();
            await ApplyRoutingChangeAsync();
            if (on && isConnected) await StartTunnelAsync();
            else if (!on) StatusLabel.Text = "حالت تونل خاموش شد؛ مرورگرها مثل قبل از VPN می‌روند.";
        }

        // «اتصال» با حالت تونل ولی بدون دسترسی مدیر. true: درفش با دسترسی مدیر دوباره باز شد و این یکی بسته می‌شه
        private async Task<bool> RestartForTunnelAsync()
        {
            if (!WinUI.Tunnel.Enabled || WinUI.Tunnel.IsElevated) return false;
            bool restart = await DisplayAlertAsync("حالت تونل",
                "برای حالت تونل، درفش باید با اجازه‌ی مدیر ویندوز باز شود. بعد از «ادامه» ویندوز می‌پرسد؛ «Yes» را بزنید. درفش دوباره باز می‌شود و خودش وصل می‌شود.",
                "ادامه", "بدون تونل وصل شو");
            if (!restart) return false;
            KeepChosenServer();
            if (!WinUI.Tunnel.RestartElevated(reconnect: true))
            {
                StatusLabel.Text = "ویندوز اجازه‌ی مدیر نداد؛ بدون حالت تونل وصل می‌شوید.";
                return false;
            }
            _discoverGen++;   // تست تازه‌ای xray روشن نکنه
            CleanupOnExit();
            WinUI.Tray.Remove();
            Application.Current?.Quit();
            return true;
        }
#endif
    }
}
