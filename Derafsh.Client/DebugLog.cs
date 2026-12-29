using System.Text.RegularExpressions;

namespace Derafsh.Client
{
    // لاگ کامل‌تر، فقط در نسخه‌های آزمایشی (AppVersion.Beta): پیام‌های صفحه و خطاها کنار رویدادهای اتصال (guard_events.txt).
    // روی همین دستگاه می‌ماند و فقط با «گزارش مشکل» که خود کاربر می‌فرستد بیرون می‌رود. نسخه‌ی عادی هیچ‌کدام را نمی‌نویسد.
    public static class DebugLog
    {
        public static bool On => AppVersion.Current.Beta > 0;

        public static void Write(string msg)
        {
#if DEBUG
            System.Diagnostics.Debug.WriteLine(msg);
#endif
            if (On) ConnectionGuard.Log(Clean(msg));
        }

        // بدون لینک کانفیگ، آی‌پی، نشانی سرور و مسیر فایل (اسم کاربر ویندوز توشه)؛ یک خط و کوتاه
        internal static string Clean(string msg)
        {
            string s = Regex.Replace(msg, @"\w+://\S+", "[لینک]");
            s = Regex.Replace(s, @"\b[A-Za-z]:\\[^\r\n'""]*|/(?:data|storage)/[^\s'""]*", "[مسیر]");
            s = Regex.Replace(s, @"\b(?:\d{1,3}\.){3}\d{1,3}\b(?::\d+)?", "[آی‌پی]");
            s = Regex.Replace(s, @"\[?\b(?:[0-9A-Fa-f]{1,4}:){3,}[0-9A-Fa-f:]*\]?|\[?\b[0-9A-Fa-f]{1,4}(?::[0-9A-Fa-f]{1,4})*::[0-9A-Fa-f:]*\]?", "[آی‌پی]");
            s = Regex.Replace(s, @"\b[\w-]+(?:\.[\w-]+)+:\d+\b|\b(?:[\w-]+\.)+(?:com|net|org|dev|ir|io|xyz|info|site|online|top|shop|cloud|app|me)\b", "[نشانی]");
            s = Regex.Replace(s, @"\s*[\r\n]+\s*", " | ");
            return s.Length <= 600 ? s : s[..600] + "…";
        }

        // آخرین خط‌ها برای «گزارش مشکل»، تا جایی که همه‌ی گزارش توی یک پیام تلگرام (۴۰۹۶ نویسه) جا شود
        internal static List<string> Tail(IReadOnlyList<string> lines, int maxChars)
        {
            var tail = new List<string>();
            for (int i = lines.Count - 1; i >= 0 && (maxChars -= lines[i].Length + 1) >= 0; i--) tail.Insert(0, lines[i]);
            return tail;
        }
    }
}
