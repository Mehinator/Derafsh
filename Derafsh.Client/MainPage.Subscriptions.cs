using System.Text.Json;
using Derafsh.Client.Models;
using Derafsh.Client.Services;

namespace Derafsh.Client
{
    // لینک‌های اشتراک کاربر (فروشنده‌ها و پنل‌ها کانفیگ‌ها رو مرتب عوض می‌کنن): هر اشتراک یک لیست جدا کنار «آنلاین» و «شخصی»، با
    // کانفیگ‌هایی که آخرین بار داد؛ هر SubscriptionRefreshHours ساعت دوباره گرفته می‌شه. تا ۱.۱۷ کانفیگ‌هاش قاطی لیست شخصی می‌رفتن؛
    // یک اشتراک ۳۸۶تایی لیست شخصی رو پر می‌کرد (۲۴ دسامبر ۲۰۲۶).
    public partial class MainPage
    {
        private const int SubscriptionRefreshHours = 6;
        private const string SubPrefix = "sub:";
        private string SubscriptionsPath => Path.Combine(FileSystem.AppDataDirectory, "user_subs.json");

        private sealed class Subscription
        {
            public string Url { get; set; } = "";
            public List<string> Links { get; set; } = new();
            public List<string> Hidden { get; set; } = new();   // کاربر از لیست حذفشون کرده؛ با تازه شدن برنگردن
            public long Updated { get; set; }   // unix seconds
            public bool OwnList { get; set; }   // false: از نسخه‌ی قبلی، کانفیگ‌هاش هنوز توی لیست شخصیه
        }

        private List<Subscription> ReadSubscriptions()
        {
            try { if (File.Exists(SubscriptionsPath)) return JsonSerializer.Deserialize<List<Subscription>>(File.ReadAllText(SubscriptionsPath)) ?? new(); }
            catch { }
            return new();
        }

        private void WriteSubscriptions(List<Subscription> subs)
        {
            try { File.WriteAllText(SubscriptionsPath, JsonSerializer.Serialize(subs)); } catch { }
        }

        private Subscription? CurrentSubscription(List<Subscription> subs) =>
            _currentList.StartsWith(SubPrefix) ? subs.FirstOrDefault(s => SubPrefix + s.Url == _currentList) : null;

        // اسم لیست: چیزی که پنل بعد از # گذاشته، وگرنه آدرس سایت
        private static string SubscriptionName(string url)
        {
            string name = "";
            int hash = url.IndexOf('#');
            try { name = hash >= 0 ? Uri.UnescapeDataString(url[(hash + 1)..]).Trim() : ""; } catch { }
            if (name.Length == 0) try { name = new Uri(url).Host; } catch { name = url; }
            return name.Length > 24 ? name[..23].TrimEnd() + "…" : name;
        }

        // ردیف‌های ساختگی پنل‌ها («حجم باقی‌مانده: …») سرور نیستن
        private static List<string> SubscriptionLinks(string text) =>
            ConfigLinkRegex.Matches(ConfigService.ExpandSubscription(text)).Select(m => m.Value.Trim())
                           .Where(l => !l.Contains("@0.0.0.0:") && !l.Contains("@127.0.0.1:")).Distinct().ToList();

        // بعد از «افزودن کانفیگ» با لینک اشتراک
        private void RememberSubscription(string url, List<string> links)
        {
            var subs = ReadSubscriptions();
            subs.RemoveAll(s => s.Url == url);
            subs.Add(new Subscription { Url = url, Links = links, Updated = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), OwnList = true });
            WriteSubscriptions(subs);
        }

        // اشتراک‌های نسخه‌ی قبلی: کانفیگ‌هاشون از لیست شخصی به لیست خودشون می‌رن (یک بار، موقع باز شدن برنامه).
        // فقط کانفیگ‌هایی که توی خود اشتراک هم نگه داشته شدن برداشته می‌شن، پس چیزی گم نمی‌شه.
        private void MoveOldSubscriptions()
        {
            var subs = ReadSubscriptions();
            var old = subs.Where(s => !s.OwnList).ToList();
            if (old.Count == 0) return;
            try
            {
                if (File.Exists(UserPath))
                {
                    var moved = old.SelectMany(s => s.Links).ToHashSet();
                    File.WriteAllLines(UserPath, File.ReadAllLines(UserPath).Where(l => !moved.Contains(l.Trim())).ToList());
                }
                foreach (var s in old) s.OwnList = true;
                WriteSubscriptions(subs);
            }
            catch { }
        }

        private void AddSubscriptionGroup(HashSet<string> favs)
        {
            var sub = CurrentSubscription(ReadSubscriptions());
            if (sub == null) return;
            var rows = sub.Links.Distinct().Select(c => _configService.CreateServerObj(c, true)).OfType<Server>().ToList();
            Decorate(rows, new(), favs);
            ShowSlowRows(rows);
            ServerGroups.Add(new ServerGroup($"{Q(SubscriptionName(sub.Url))}  ·  {Fa(rows.Count)} کانفیگ", Ordered(rows)));
        }

        // اشتراک‌هایی که بیشتر از SubscriptionRefreshHours ساعت پیش گرفته شدن (یا همین یکی: only)؛ برمی‌گردونه چند کانفیگ عوض شد،
        // -1 یعنی باز نشد
        private async Task<int> RefreshSubscriptionsAsync(string? only = null)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var due = ReadSubscriptions().Where(s => only != null ? s.Url == only : now - s.Updated >= SubscriptionRefreshHours * 3600)
                                         .Select(s => s.Url).ToList();
            int changed = 0;
            bool failed = false;
            foreach (string url in due)
            {
                string? text = await DownloadSubscriptionAsync(url);
                var fresh = text == null ? new List<string>() : SubscriptionLinks(text);
                // باز نشد، یا لیست خالی (پنل موقتاً خراب): کانفیگ‌های قبلی می‌مونن و دفعه‌ی بعد دوباره
                if (fresh.Count == 0) { failed = true; continue; }
                var subs = ReadSubscriptions();   // شاید وسط دانلود کاربر چیزی حذف کرده
                var sub = subs.FirstOrDefault(s => s.Url == url);
                if (sub == null) continue;
                sub.Hidden = sub.Hidden.Intersect(fresh).ToList();
                var links = fresh.Except(sub.Hidden).ToList();
                int diff = links.Except(sub.Links).Count() + sub.Links.Except(links).Count();
                changed += diff;
                sub.Links = links;
                sub.Updated = now;
                WriteSubscriptions(subs);
                if (diff > 0 && _currentList == SubPrefix + url && !_selecting)
                {
                    LoadConfigs();
                    _ = TestRowsAsync(onlyUntested: true);
                }
            }
            return failed && changed == 0 ? -1 : changed;
        }

        private async Task RefreshCurrentSubscriptionAsync()
        {
            if (CurrentSubscription(ReadSubscriptions()) is not { } sub) return;
            StatusLabel.Text = "در حال تازه کردن این لیست…";
            int n = await RefreshSubscriptionsAsync(only: sub.Url);
            StatusLabel.Text = n < 0 ? "لینک اشتراک باز نشد؛ کانفیگ‌های قبلی ماندند. اگر سایتش فیلتر است، اول وصل شوید و دوباره بزنید."
                             : n > 0 ? $"این لیست تازه شد؛ {Fa(n)} کانفیگ عوض شد." : "این لیست تازه شد؛ چیزی عوض نشده بود.";
        }

        private async Task DeleteCurrentSubscriptionAsync()
        {
            var subs = ReadSubscriptions();
            if (CurrentSubscription(subs) is not { } sub) return;
            string name = Q(SubscriptionName(sub.Url));
            if (!await DisplayAlertAsync($"لیست {name} حذف شود؟", $"لینک اشتراک و {Fa(sub.Links.Count)} کانفیگ آن از برنامه پاک می‌شود. لیست شخصی دست نمی‌خورد.", "حذف لیست", "لغو")) return;
            subs.Remove(sub);
            WriteSubscriptions(subs);
            _rowTest?.Cancel();
            _currentList = ListPersonal;
            RefreshListPicker();
            LoadConfigs();
            StatusLabel.Text = $"لیست {name} حذف شد";
        }
    }
}
