using Derafsh.Client.Services;

namespace Derafsh.Client
{
    // راه باز کلودفلر روی همراه اول. همراه اول هر اتصال رو بعد از حدود ۶۴ کیلوبایت تقریباً متوقف می‌کنه، مگه IP مقصد باز باشه و
    // اسم سایت (SNI) هم مجاز. پس کانفیگ‌های TLS پشت کلودفلر از یکی از این IPها می‌رن و موتور (Xray ۲۶٫۱۲٫۲۲ به بعد، dialMode)
    // قبل از دست‌دادن واقعی، یه دست‌دادن طعمه با اسم DecoyName می‌فرسته که به سرور نمی‌رسه.
    // تست روی گوشی (۲۴ دسامبر ۲۰۲۶، همراه اول 4G، دانلود ۶۰۰ کیلوبایت): بدون طعمه ۰ از ۱۸ کامل شد، با این ۱۷ از ۱۸ (۲ تا ۵ ثانیه).
    public static class OpenRoute
    {
        public const string DecoyName = "cdnjs.cloudflare.com";
        private const string HamrahAval = "AS197207";
        private static readonly string[] Ips = { "188.114.96.3", "188.114.97.3", "188.114.99.0" };

        private static readonly object s_lock = new();
        private static Task<string?>? s_pick;
        private static DateTime s_until;

        public static bool Needed => NetworkHistory.NetworkKey == HamrahAval;

        // اولین IPای که الان جواب می‌ده؛ null یعنی هیچ‌کدوم، و کانفیگ‌ها از آدرس خودشون می‌رن. نتیجه ده دقیقه می‌مونه
        // (اگه هیچ‌کدوم جواب نداد، ده ثانیه: موقع رفتن از وای‌فای به موبایل، اینترنت هنوز جا نیفتاده) و همه‌ی تست‌های همزمان منتظر همون یه بررسی می‌مونن.
        public static Task<string?> IpAsync()
        {
            lock (s_lock)
            {
                if (s_pick != null && (!s_pick.IsCompleted || DateTime.UtcNow < s_until)) return s_pick;
                return s_pick = PickAsync();
            }
        }

        // IP سروری که با اسمش پشت کلودفلر است. DNS اینترنت ایران برای *.workers.dev آدرس تقلبی 10.10.34.36 می‌دهد و سرور شخصی
        // «کار نمی‌کند» می‌شد (گزارش ۳۱ دسامبر ۲۰۲۶)، جز روی همراه اول که IpAsync به کار می‌رود. هر IP کلودفلر از روی SNI به
        // همان سرور می‌رسد، پس وقتی جواب DNS مال کلودفلر نیست، یکی از IPهای خودمان. null یعنی اسم دست نخورد.
        public static async Task<string?> NameIpAsync(string name)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var found = (await System.Net.Dns.GetHostAddressesAsync(name, System.Net.Sockets.AddressFamily.InterNetwork, cts.Token)).FirstOrDefault(ConfigService.IsCloudflareIp);
                if (found != null) return found.ToString();
            }
            catch { }
            return await IpAsync();
        }

        private static async Task<string?> PickAsync()
        {
            var answers = await Task.WhenAll(Ips.Select(ip => CleanIpScanner.HandshakeAsync(System.Net.IPAddress.Parse(ip), CancellationToken.None)));
            int i = Array.FindIndex(answers, ms => ms > 0);
            lock (s_lock) s_until = DateTime.UtcNow + (i >= 0 ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(10));
            return i >= 0 ? Ips[i] : null;
        }
    }
}
