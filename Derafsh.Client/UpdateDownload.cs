using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Derafsh.Client
{
    // پیامش همونیه که به کاربر نشون داده می‌شه
    internal sealed class UpdateException(string message) : Exception(message);

    // دانلود فایل نسخه‌ی تازه از گیت‌هاب (zip ویندوز، apk اندروید): اگه قطع شد از همون‌جا ادامه می‌ده، بعد چک با sha256 خود گیت‌هاب
    internal static class UpdateDownload
    {
        // clients: راه‌های دانلود به ترتیب (از داخل اتصال، پروکسی، مستقیم). جواب: مسیر فایل کامل توی dir
        public static async Task<string> FetchAsync(string url, string? digest, string dir, IEnumerable<Func<HttpClient>> clients,
                                                    IProgress<(long got, long total)> progress, CancellationToken token)
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, Path.GetFileName(new Uri(url).LocalPath));   // اسمش نسخه رو داره؛ نیمه‌کاره‌ی همین نسخه ادامه پیدا می‌کنه
            bool done = false;
            foreach (var make in clients)
            {
                for (int attempt = 0; attempt < 2 && !done; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    try { await DownloadToAsync(make, url, path, progress, token); done = true; }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception e) { DebugLog.Write("update download: " + e.Message); }
                }
                if (done) break;
            }
            if (!done) throw new UpdateException("دانلود نشد؛ اینترنت یا گیت‌هاب جواب نداد. کمی بعد دوباره «به‌روزرسانی» را بزنید؛ از همان‌جا که مانده ادامه می‌دهد.");

            if (digest is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                await using var file = File.OpenRead(path);
                string hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
                if (!hash.Equals(d[7..], StringComparison.OrdinalIgnoreCase))
                {
                    file.Close();
                    File.Delete(path);
                    throw new UpdateException("فایل دانلودشده سالم نبود. دوباره «به‌روزرسانی» را بزنید.");
                }
            }
            return path;
        }

        private static async Task DownloadToAsync(Func<HttpClient> make, string url, string path,
                                                  IProgress<(long got, long total)> progress, CancellationToken token)
        {
            using var client = make();
            client.Timeout = Timeout.InfiniteTimeSpan;   // ۱۲۸ مگابایت روی اینترنت کند؛ به‌جاش اگه ۴۰ ثانیه هیچی نرسید، این راه کنار می‌ره
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Derafsh-App");
            long have = File.Exists(path) ? new FileInfo(path).Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
            stall.CancelAfter(TimeSpan.FromSeconds(40));
            using var res = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            if (res.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && have > 0) return;   // از قبل کامل بود
            res.EnsureSuccessStatusCode();
            bool append = have > 0 && res.StatusCode == HttpStatusCode.PartialContent;
            if (!append) have = 0;
            long total = res.Content.Headers.ContentLength is long length ? have + length : -1;
            await using var input = await res.Content.ReadAsStreamAsync(stall.Token);
            await using var output = new FileStream(path, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            var buffer = new byte[1 << 16];
            long got = have, reported = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, stall.Token)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), token);
                got += n;
                stall.CancelAfter(TimeSpan.FromSeconds(40));
                if (got - reported >= 256 * 1024) { progress.Report((got, total)); reported = got; }
            }
            progress.Report((got, total));
            if (total > 0 && got < total) throw new IOException("incomplete");
        }
    }
}
