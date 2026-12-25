using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Derafsh.Client.Services;
using static Derafsh.Client.MainPage;

namespace Derafsh.Client
{
    // پیدا کردن آی‌پی تمیز کلودفلر روی همین اینترنت (تنظیمات، «پیدا کردن آی‌پی تمیز»). دو مرحله:
    //   ۱. حدود ۲۵۰ آی‌پی از رنج‌های کلودفلر، از بلوک‌های مختلف: اتصال و دست‌دادن TLS با هر کدوم (مستقیم، نه از راه VPN).
    //      آی‌پی‌ای که فیلتر بسته یا کنده، اینجا جواب نمی‌ده یا دیر جواب می‌ده؛ ۶ تای سریع‌تر می‌مونن.
    //   ۲. کانفیگ‌های پشت کلودفلر لیست آنلاین با هر کدوم از اون ۶ تا واقعاً تست می‌شن، با سرعت دانلود (و یه بار بدون آی‌پی تمیز،
    //      برای مقایسه)؛ آی‌پی‌ای پیشنهاد می‌شه که بیشترین کانفیگ «با سرعت کافی» (OkSpeed) رو داد، فقط اگه از بدون آی‌پی تمیز بهتر
    //      باشه. فقط شمردن سالم‌ها کافی نبود: روی همراه اول (۶ دسامبر ۲۰۲۶) آی‌پی‌ای که ۱۳ سالم در برابر ۱۱ داد، دو کانفیگ کند اضافه
    //      کرده بود و وصل شدن رو کندتر کرد (برنامه وقتی فقط سرور کند پیدا کرده، منتظر یه سرور سریع می‌مونه).
    // تست دستی روی همراه اول (۳ دسامبر ۲۰۲۶، ۵۷ کانفیگ پشت کلودفلر): بدون آی‌پی تمیز ۱۰ سالم، با بهترین آی‌پی ۱۸، با آی‌پی بد ۳.
    public static class CleanIpScanner
    {
        public sealed record Result(string? BestIp, int BestWorking, int Baseline, int Tested, int Reachable);

        private const int Candidates = 250, Finalists = 6, MaxConfigs = 24, Parallel = 32;
        private const string HandshakeHost = "speed.cloudflare.com";

        // فقط IPv4 (اینترنت‌های ایران اغلب IPv6 ندارن)؛ وزن هر رنج به اندازه‌ش، حداقل ۸ تا
        private static readonly string[] Ranges =
        {
            "104.16.0.0/13", "104.24.0.0/14", "172.64.0.0/13", "162.158.0.0/15", "141.101.64.0/18", "108.162.192.0/18",
            "188.114.96.0/20", "190.93.240.0/20", "173.245.48.0/20", "198.41.128.0/17", "197.234.240.0/22",
            "103.21.244.0/22", "103.22.200.0/22", "103.31.4.0/22", "131.0.72.0/22",
        };

        public static async Task<Result> ScanAsync(IReadOnlyList<string> cloudflareConfigs, IProgress<string> progress, CancellationToken token)
        {
            // ۱. دست‌دادن TLS
            var ips = SampleIps(Candidates);
            var times = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            int done = 0;
            using (var slots = new SemaphoreSlim(Parallel))
            {
                await Task.WhenAll(ips.Select(async ip =>
                {
                    await slots.WaitAsync(token);
                    try
                    {
                        int ms = await HandshakeAsync(ip, token);
                        if (ms > 0) times[ip.ToString()] = ms;
                    }
                    finally
                    {
                        slots.Release();
                        int n = Interlocked.Increment(ref done);
                        if (n % 25 == 0) progress.Report($"مرحله‌ی ۱ از ۲: {Fa(n)} از {Fa(ips.Count)} آی‌پی امتحان شد، {Fa(times.Count)} جواب دادند…");
                    }
                }));
            }
            var finalists = times.OrderBy(x => x.Value).Take(Finalists).Select(x => x.Key).ToList();
            if (finalists.Count == 0 || cloudflareConfigs.Count == 0)
                return new Result(finalists.FirstOrDefault(), 0, 0, ips.Count, times.Count);

            // ۲. کانفیگ‌های واقعی با هر آی‌پی (یه xray برای همه‌شون، مثل تست زاپاس‌ها)
            var configs = cloudflareConfigs.Take(MaxConfigs).ToList();
            progress.Report($"مرحله‌ی ۲ از ۲: {Fa(configs.Count)} کانفیگ پشت کلودفلر بدون آی‌پی تمیز تست می‌شوند…");
            int baseline = await GoodAsync(configs, "", token);
            string? best = null;
            int bestWorking = baseline;
            for (int i = 0; i < finalists.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                progress.Report($"مرحله‌ی ۲ از ۲: آی‌پی {Fa(i + 1)} از {Fa(finalists.Count)} ({finalists[i]})… بهترین تا الان: {(best == null ? $"بدون آی‌پی تمیز، {Fa(bestWorking)} سریع" : $"{best}، {Fa(bestWorking)} سریع")}");
                int working = await GoodAsync(configs, finalists[i], token);
                if (working > bestWorking) { best = finalists[i]; bestWorking = working; }
            }
            return new Result(best, bestWorking, baseline, ips.Count, times.Count);
        }

        // چندتا از کانفیگ‌ها با این آی‌پی («» یعنی بدون آی‌پی تمیز) جواب می‌دن و دست‌کم OkSpeed دانلود می‌کنن
        private static async Task<int> GoodAsync(List<string> configs, string cleanIp, CancellationToken token)
        {
            var results = await ServerProbe.MeasureManyAsync(configs, token, cleanIp: cleanIp);
            return results.Values.Count(r => r.ping > 0 && r.speed >= MainPage.OkSpeed);
        }

        // اتصال TCP و دست‌دادن TLS با اسم یه سایت کلودفلر؛ میلی‌ثانیه، یا ۰ اگه نشد (۲٫۵ ثانیه)
        internal static async Task<int> HandshakeAsync(IPAddress ip, CancellationToken token)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(2500);
                using var tcp = new TcpClient(AddressFamily.InterNetwork);
                var sw = Stopwatch.StartNew();
                await tcp.ConnectAsync(ip, 443, cts.Token);
                using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = HandshakeHost }, cts.Token);
                return Math.Max(1, (int)sw.ElapsedMilliseconds);
            }
            catch { return 0; }
        }

        private static List<IPAddress> SampleIps(int count)
        {
            var rnd = new Random();
            var nets = Ranges.Select(r =>
            {
                var parts = r.Split('/');
                byte[] b = IPAddress.Parse(parts[0]).GetAddressBytes();
                uint start = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
                uint size = 1u << (32 - int.Parse(parts[1]));
                return (start, size);
            }).ToList();
            double total = nets.Sum(n => (double)n.size);
            var picked = new HashSet<uint>();
            foreach (var (start, size) in nets)
            {
                int k = Math.Max(8, (int)(count * size / total));
                for (int i = 0, tries = 0; i < k && tries < k * 4; tries++)
                {
                    // یه بلوک /۲۴ تصادفی و یه میزبان .۲ تا .۲۵۴ توش
                    uint block = start + (uint)rnd.NextInt64(size / 256) * 256;
                    uint ip = block + (uint)rnd.Next(2, 255);
                    if (picked.Add(ip)) i++;
                }
            }
            return picked.OrderBy(_ => rnd.Next()).Take(count)
                         .Select(v => new IPAddress(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v })).ToList();
        }
    }
}
