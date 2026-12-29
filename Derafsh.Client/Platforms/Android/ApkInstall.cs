using System.Text.RegularExpressions;
using Android.Content;
using Android.OS;

namespace Derafsh.Client
{
    // به‌روزرسانی از داخل برنامه (۲۰ دسامبر ۲۰۲۶): قبلاً «دانلود» فایل apk رو توی مرورگر باز می‌کرد و کاربر باید خودش پیداش
    // می‌کرد و نصبش می‌کرد. حالا درفش خودش دانلود می‌کنه (UpdateDownload) و نصب‌کننده‌ی اندروید رو باز می‌کنه؛ کاربر فقط «نصب» می‌زنه.
    // بار اول اندروید ۸ به بعد می‌پرسه «نصب برنامه از این منبع» مجاز باشه یا نه (REQUEST_INSTALL_PACKAGES توی مانیفست).
    internal static class ApkInstall
    {
        // اندروید ۷ به بعد: پوشه‌ی cache خود برنامه، که نصب‌کننده از راه FileProvider خود MAUI (cache-path) می‌خونه.
        // اندروید ۶ نصب‌کننده فقط file:// قبول می‌کنه و باید خودش فایل رو بخونه: پوشه‌ی cache حافظه‌ی بیرونی
        public static string? Dir
        {
            get
            {
                var ctx = Android.App.Application.Context;
                var root = Build.VERSION.SdkInt >= BuildVersionCodes.N ? ctx.CacheDir : ctx.ExternalCacheDir;
                return root == null ? null : Path.Combine(root.AbsolutePath, "update");
            }
        }

        public static void Install(string apk)
        {
            var ctx = Android.App.Application.Context;
            var file = new Java.IO.File(apk);
            var uri = Build.VERSION.SdkInt >= BuildVersionCodes.N
                ? AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, ctx.PackageName + ".fileProvider", file)
                : Android.Net.Uri.FromFile(file);
            // INSTALL_PACKAGE، نه VIEW: VIEW رو خیلی برنامه‌ها جواب می‌دن (روی یه گوشی سامسونگ ۸ تا: App Cloner، فایل‌منیجر…) و
            // اندروید اول «باز کردن با…» نشون می‌ده؛ INSTALL_PACKAGE فقط نصب‌کننده‌ی خود اندروید. از اندروید ۱۰ «منسوخ» شده ولی کار می‌کنه
#pragma warning disable CS0618, CA1422
            var intent = new Intent(Intent.ActionInstallPackage);
#pragma warning restore CS0618, CA1422
            intent.SetDataAndType(uri, "application/vnd.android.package-archive");
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            if (Platform.CurrentActivity is { } activity) activity.StartActivity(intent);
            else { intent.AddFlags(ActivityFlags.NewTask); ctx.StartActivity(intent); }
        }

        // کپی فایل نصب خود درفش با اسم خوانا (اسم اصلی base.apk است و بیرون از برنامه خوانده نمی‌شود). پوشه‌ی cache، که Share از راه
        // FileProvider می‌فرستد. نوع پردازنده مثل فایل‌های گیت‌هاب توی اسم می‌آید: فایل arm64 روی گوشی ۳۲ بیتی نصب نمی‌شود
        private static string ShareDir => Path.Combine(FileSystem.CacheDirectory, "share");
        public static string CopyForSharing()
        {
            string source = Android.App.Application.Context.ApplicationInfo!.SourceDir!;
            string kind;
            using (var zip = System.IO.Compression.ZipFile.OpenRead(source))
            {
                bool Has(string abi) => zip.Entries.Any(x => x.FullName.StartsWith($"lib/{abi}/"));
                kind = !Has("armeabi-v7a") ? "arm64" : Has("arm64-v8a") ? "universal" : "armv7";
            }
            var v = AppVersion.Current;
            string file = Path.Combine(ShareDir, $"Derafsh-v{v.Number.ToString(3)}{(v.Beta > 0 ? $"-beta.{v.Beta}" : "")}-Android-{kind}.apk");
            if (File.Exists(file) && new FileInfo(file).Length == new FileInfo(source).Length) return file;
            if (Directory.Exists(ShareDir)) Directory.Delete(ShareDir, true);
            Directory.CreateDirectory(ShareDir);
            File.Copy(source, file, true);
            return file;
        }

        // فایل‌های نسخه‌هایی که الان نصب‌ان یا قدیمی‌ترن (هر کدوم ۳۰ تا ۶۰ مگابایت)
        public static void Cleanup(AppVersion current)
        {
            try
            {
                // کپی فرستادن: یک روز می‌ماند، شاید برنامه‌ی مقصد هنوز در حال خواندنش باشد
                if (Directory.Exists(ShareDir) && Directory.GetCreationTimeUtc(ShareDir) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(ShareDir, true);
                if (Dir is not { } dir || !Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    var m = Regex.Match(Path.GetFileName(f), @"v(\d+\.\d+\.\d+(?:-beta\.\d+)?)");
                    if (!m.Success || !AppVersion.TryParse(m.Groups[1].Value, out var v) || v.CompareTo(current) <= 0) File.Delete(f);
                }
            }
            catch { }
        }
    }
}
