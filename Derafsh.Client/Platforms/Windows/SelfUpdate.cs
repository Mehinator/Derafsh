using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace Derafsh.Client.WinUI
{
    // به‌روزرسانی در جا، مثل تلگرام دسکتاپ (۱۴ دسامبر ۲۰۲۶): قبلاً کاربر باید zip رو خودش دانلود می‌کرد، باز
    // می‌کرد و جای قبلی می‌ذاشت. حالا «به‌روزرسانی» → دانلود zip (اگه قطع شد، از همون‌جا ادامه) → چک با sha256 خود گیت‌هاب →
    // باز کردن کنار پوشه‌ی موقت → عوض کردن فایل‌ها → درفش تازه باز می‌شه و این یکی بسته می‌شه.
    // فایل‌های در حال اجرا رو ویندوز نمی‌ذاره بازنویسی بشن ولی تغییر اسم می‌ده: هر فایل قبلی «.old» می‌شه و نسخه‌ی تازه جاش
    // میاد؛ اگه وسطش چیزی نشد، همه برمی‌گردن. «.old»ها رو درفش تازه پاک می‌کنه (فقط همون‌هایی که اینجا ثبت شدن).
    internal static class SelfUpdate
    {
        public const string AfterUpdateArg = "--after-update", ReconnectArg = "--reconnect";
        private const string OldFilesKey = "update_old_files";
        private static string WorkDir => Path.Combine(Path.GetTempPath(), "Derafsh-update");

        private static string ExePath => Environment.ProcessPath ?? "";
        private static string AppDir => Path.GetDirectoryName(ExePath) ?? "";

        // پوشه‌ی درفش قابل نوشتنه؟ (مثلاً توی Program Files بدون دسترسی مدیر نیست؛ اون‌وقت همون دانلود دستی)
        public static bool CanUpdateInPlace
        {
            get
            {
                if (ExePath.Length == 0 || !File.Exists(ExePath)) return false;
                try
                {
                    string probe = Path.Combine(AppDir, ".derafsh-write-test");
                    File.WriteAllText(probe, "");
                    File.Delete(probe);
                    return true;
                }
                catch { return false; }
            }
        }

        // zip نسخه‌ی تازه → پوشه‌ای که Derafsh.exe تازه توشه. clients: راه‌های دانلود به ترتیب (از داخل اتصال، پروکسی، مستقیم)
        public static async Task<string> DownloadAsync(string url, string? digest, IEnumerable<Func<HttpClient>> clients,
                                                       IProgress<(long got, long total)> progress, CancellationToken token)
        {
            string zip = await UpdateDownload.FetchAsync(url, digest, WorkDir, clients, progress, token);
            string extracted = Path.Combine(WorkDir, "new");
            if (Directory.Exists(extracted)) Directory.Delete(extracted, true);
            try { ZipFile.ExtractToDirectory(zip, extracted); }
            catch
            {
                File.Delete(zip);
                throw new UpdateException("فایل دانلودشده سالم نبود. دوباره «به‌روزرسانی» را بزنید.");
            }
            string? exe = Directory.GetFiles(extracted, "Derafsh.exe", SearchOption.AllDirectories).FirstOrDefault();
            return Path.GetDirectoryName(exe) ?? throw new UpdateException("فایل دانلودشده برنامه‌ی درفش نبود.");
        }

        // فایل‌ها عوض می‌شن و درفش تازه باز می‌شه؛ بعدش صدا زننده باید این برنامه رو ببنده (xray و پروکسی رو قبلش بسته)
        public static void Install(string newDir, bool reconnect)
        {
            string exePath = ExePath, appDir = AppDir;
            var moved = new List<(string target, string old)>();
            var added = new List<string>();
            try
            {
                foreach (var src in Directory.GetFiles(newDir, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(newDir, src);
                    // اگه کاربر اسم exe رو عوض کرده بود، همون اسم می‌مونه
                    string dst = rel.Equals("Derafsh.exe", StringComparison.OrdinalIgnoreCase) ? exePath : Path.Combine(appDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    if (File.Exists(dst))
                    {
                        string old = dst + ".old";
                        if (File.Exists(old)) { try { File.Delete(old); } catch { old = $"{dst}.{DateTime.Now.Ticks}.old"; } }
                        File.Move(dst, old);
                        moved.Add((dst, old));
                    }
                    else added.Add(dst);
                    File.Copy(src, dst);
                }
            }
            catch (Exception e)
            {
                DebugLog.Write("update install: " + e);
                foreach (var f in added) { try { File.Delete(f); } catch { } }
                foreach (var (target, old) in Enumerable.Reverse(moved))
                {
                    try { if (File.Exists(target)) File.Delete(target); File.Move(old, target); } catch { }
                }
                throw new UpdateException("فایل‌های درفش عوض نشدند. نسخه‌ی تازه را با «دانلود» از گیت‌هاب بگیرید.");
            }
            Preferences.Default.Set(OldFilesKey, JsonSerializer.Serialize(moved.Select(m => m.old).ToList()));
            Process.Start(new ProcessStartInfo(exePath, reconnect ? $"{AfterUpdateArg} {ReconnectArg}" : AfterUpdateArg)
            {
                UseShellExecute = true,
                WorkingDirectory = appDir,
            });
        }

        public static bool JustUpdated => Environment.GetCommandLineArgs().Contains(AfterUpdateArg);
        public static bool ShouldReconnect => Environment.GetCommandLineArgs().Contains(ReconnectArg);

        // درفش تازه: فایل‌های «.old» به‌روزرسانی قبلی و پوشه‌ی موقت پاک می‌شن (چند ثانیه بعد، که برنامه‌ی قبلی کامل بسته شده باشه)
        public static void CleanupSoon()
        {
            string json = Preferences.Default.Get(OldFilesKey, "");
            if (json.Length == 0) return;
            Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                List<string> left = new();
                try
                {
                    foreach (var f in JsonSerializer.Deserialize<List<string>>(json) ?? new())
                    {
                        try { if (File.Exists(f)) File.Delete(f); } catch { left.Add(f); }
                    }
                }
                catch { }
                Preferences.Default.Set(OldFilesKey, left.Count > 0 ? JsonSerializer.Serialize(left) : "");
                try { Directory.Delete(WorkDir, true); } catch { }
            });
        }
    }
}
