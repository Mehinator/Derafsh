using System.Collections.ObjectModel;

namespace Derafsh.Client
{
    // «سایت‌ها و VPN» در تنظیمات (منطقش توی SiteRouting): نوشتن آدرس سایت، «افزودن سایت»، «حذف»، و دو حالت.
    // اگه وصلیم، تغییر کمی بعد از آخرین افزودن/حذف اعمال می‌شه (چند سایت پشت هم = یه بار راه‌اندازی دوباره).
    public partial class MainPage
    {
        private readonly ObservableCollection<string> _siteRows = new();
        private CancellationTokenSource? _sitesApply;

        private void InitSitesOption()
        {
            BindableLayout.SetItemsSource(SitesList, _siteRows);
            (SiteRouting.OnlyListed ? SitesOnlyMode : SitesExceptMode).IsChecked = true;
            ShowSites();
        }

        private void ShowSites()
        {
            _siteRows.Clear();
            foreach (var site in SiteRouting.Current) _siteRows.Add(site);
            bool only = SiteRouting.OnlyListed;
            SiteEntry.Placeholder = only ? "chatgpt.com" : "example.com";
            string how = "فقط آدرس سایت را بنویسید؛ زیردامنه‌هایش هم حساب می‌شوند. آی‌پی هم می‌شود نوشت.";
            SitesHint.Text = (only
                ? "فقط سایت‌های این لیست از VPN رد می‌شوند و بقیه با اینترنت خود دستگاه، سریع‌تر. تا لیست خالی است، همه‌ی سایت‌ها با VPN می‌روند. "
                : "سایت‌های این لیست بدون VPN، با اینترنت خود دستگاه باز می‌شوند؛ مثلاً سایتی که با آی‌پی خارج باز نمی‌شود. ") + how
#if WINDOWS
                // حالت تونل: همه‌ی برنامه‌ها از اتصال اصلی رد می‌شن (با اسم سایت، از DNS ساختگی تونل)، پس لیست برای همه‌شون کار می‌کنه
                + (WinUI.Tunnel.Enabled
                    ? " با حالت تونل، برای همه‌ی برنامه‌های ویندوز."
                    : " روی ویندوز برای برنامه‌هایی که از پروکسی ویندوز استفاده می‌کنند، مثل مرورگرها؛ با «حالت تونل» برای همه‌ی برنامه‌ها.")
#endif
                ;
        }

        private void ShowSitesNote(string text)
        {
            SitesNote.Text = text;
            SitesNote.IsVisible = text.Length > 0;
        }

        private void OnSitesModeChanged(object sender, CheckedChangedEventArgs e)
        {
            if (!_optionsReady || !e.Value) return;
            SiteRouting.OnlyListed = sender == SitesOnlyMode;
            ShowSitesNote("");
            ShowSites();
            ApplySitesSoon();
        }

        private void OnSiteAddClicked(object sender, EventArgs e)
        {
            string typed = (SiteEntry.Text ?? "").Trim();
            if (typed.Length == 0) { ShowSitesNote($"اول آدرس سایت را بنویسید، مثلاً {SiteEntry.Placeholder}"); return; }
            string? site = SiteRouting.Normalize(typed);
            if (site == null) { ShowSitesNote($"این آدرس سایت نیست: {typed}\nفقط اسم سایت را بنویسید، مثلاً {SiteEntry.Placeholder}"); return; }
            if (!SiteRouting.Add(site)) { ShowSitesNote($"از قبل در لیست هست: {site}"); return; }
            SiteEntry.Text = "";
            ShowSitesNote(isConnected ? $"اضافه شد و همین الان اعمال می‌شود: {site}" : $"اضافه شد: {site}");
            ShowSites();
            ApplySitesSoon();
        }

        private void OnSiteRemoveClicked(object sender, EventArgs e)
        {
            if ((sender as Button)?.CommandParameter is not string site) return;
            SiteRouting.Remove(site);
            ShowSitesNote($"از لیست برداشته شد: {site}");
            ShowSites();
            ApplySitesSoon();
        }

        private async void ApplySitesSoon()
        {
            _sitesApply?.Cancel();
            var cts = _sitesApply = new CancellationTokenSource();
            try { await Task.Delay(1500, cts.Token); } catch (OperationCanceledException) { return; }
            await ApplyRoutingChangeAsync();
        }

        // برای «گزارش مشکل»
        private static string DescribeSites()
        {
            int n = SiteRouting.Current.Count;
            if (n == 0) return "همه با VPN (لیستی ندارد)";
            return SiteRouting.OnlyListed ? $"فقط {n} سایت با VPN" : $"همه با VPN جز {n} سایت";
        }
    }
}
