using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Derafsh.Client.Services;

namespace Derafsh.Client
{
    // «سایت‌ها و VPN» در تنظیمات، روی ویندوز و اندروید: کاربر آدرس سایت رو می‌نویسه، نه IP (قبلاً روی بعضی شبکه‌ها IP هر سایت رو
    // پیدا می‌کردن و دستی توی استثناهای پروکسی ویندوز می‌ذاشتن؛ ۱۴ دسامبر ۲۰۲۶). دو حالت، مثل «برنامه‌ها و VPN»:
    //   • همه با VPN جز این‌ها: سایت‌های لیست با اینترنت خود دستگاه (مثلاً سایتی که با IP خارج باز نمی‌شه)
    //   • فقط این‌ها با VPN: بقیه با اینترنت خود دستگاه، سریع‌تر؛ لیست خالی یعنی همه با VPN
    // هر حالت لیست خودش رو داره. قانون‌ها توی ConfigService.Rules، فقط برای اتصال اصلی (نه تست‌ها).
    public static class SiteRouting
    {
        public static bool OnlyListed
        {
            get => Preferences.Default.Get("sites_only", false);
            set => Preferences.Default.Set("sites_only", value);
        }

        private static List<string>? s_direct, s_vpn;
        private static List<string> Direct => s_direct ??= Load("sites_direct");
        private static List<string> ViaVpn => s_vpn ??= Load("sites_vpn");

        // لیست حالت فعلی
        public static List<string> Current => OnlyListed ? ViaVpn : Direct;

        // برای ساختن کانفیگ اتصال؛ بدون سایت هیچ قانونی اضافه نمی‌شه
        public static ConfigService.SiteRules? Rules => Current.Count > 0 ? new(OnlyListed, Current.ToList()) : null;

        private static List<string> Load(string key)
        {
            try { return JsonSerializer.Deserialize<List<string>>(Preferences.Default.Get(key, "[]")) ?? new(); }
            catch { return new(); }
        }

        private static void Save() => Preferences.Default.Set(OnlyListed ? "sites_vpn" : "sites_direct", JsonSerializer.Serialize(Current));

        public static bool Add(string site)
        {
            if (Current.Contains(site)) return false;
            Current.Add(site);
            Save();
            return true;
        }

        public static void Remove(string site)
        {
            if (Current.Remove(site)) Save();
        }

        private static readonly Regex Cidr = new(@"^\d{1,3}(\.\d{1,3}){3}/\d{1,2}$");
        private static readonly Regex Domain = new(@"^([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z0-9-]{2,}$");

        // هر چی کاربر نوشته یا چسبونده («https://www.ChatGPT.com/c/12»، «chatgpt.com:443»، «۱.۲.۳.۴») → «chatgpt.com» یا IP؛
        // درست نبود: null. زیردامنه‌ها خودشون حساب می‌شن، پس «www.» لازم نیست.
        public static string? Normalize(string? input)
        {
            string s = ToLatinDigits((input ?? "").Trim()).ToLowerInvariant();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s[(scheme + 3)..];
            if (Cidr.IsMatch(s))
            {
                var parts = s.Split('/');
                return IPAddress.TryParse(parts[0], out _) && int.Parse(parts[1]) <= 32 ? s : null;
            }
            s = s.Split('/', '?', '#')[0];
            if (s.Contains('@')) s = s[(s.LastIndexOf('@') + 1)..];
            if (s.StartsWith('['))
            {
                int end = s.IndexOf(']');
                return end > 0 && IPAddress.TryParse(s[1..end], out _) ? s[1..end] : null;
            }
            if (IPAddress.TryParse(s, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) return s;
            if (s.Count(c => c == ':') == 1) s = s[..s.IndexOf(':')];   // پورت
            s = s.Trim('.');
            if (s.StartsWith("*.")) s = s[2..];
            if (s.StartsWith("www.")) s = s[4..];
            if (IPAddress.TryParse(s, out _) && s.Count(c => c == '.') == 3) return s;
            try { s = new IdnMapping().GetAscii(s); } catch { return null; }   // دامنه‌ی فارسی → xn--
            return Domain.IsMatch(s) ? s : null;
        }

        private static string ToLatinDigits(string s)
        {
            var chars = s.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] is >= '۰' and <= '۹') chars[i] = (char)('0' + chars[i] - '۰');
                else if (chars[i] is >= '٠' and <= '٩') chars[i] = (char)('0' + chars[i] - '٠');
            }
            return new string(chars);
        }
    }
}
