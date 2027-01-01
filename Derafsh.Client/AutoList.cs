namespace Derafsh.Client
{
    // «خودکار از همین لیست»: اتصال خودکار و زاپاس‌های نگهبان فقط از یک لیست خود کاربر (شخصی، اشتراک یا ذخیره‌شده)، نه از لیست
    // آنلاین. خاموش که باشد، همان مکان انتخابی (Locations). لینک‌ها در یک فایل‌اند، چون نگهبان (سرویس VPN) وقتی صفحه بسته است
    // هم به آن‌ها نیاز دارد؛ صفحه با هر تغییر لیست تازه‌اش می‌کند (MainPage.SyncAutoList).
    public static class AutoList
    {
        private static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "auto_list.txt");
        private static readonly object s_lock = new();
        private static List<string>? s_links;
        private static HashSet<string> s_keys = new();

        public static string Key => Preferences.Default.Get("auto_list", "");   // کلید لیست در MainPage؛ "" یعنی خاموش
        public static string Name => Preferences.Default.Get("auto_list_name", "");
        public static bool On => Key.Length > 0;

        public static List<string> Links
        {
            get
            {
                lock (s_lock)
                {
                    if (s_links == null)
                    {
                        try { s_links = File.Exists(FilePath) ? File.ReadAllLines(FilePath).Where(l => l.Length > 0).ToList() : new(); }
                        catch { s_links = new(); }
                        s_keys = s_links.Select(Plain).ToHashSet();
                    }
                    return s_links;
                }
            }
        }

        public static void Choose(string key, string name, IEnumerable<string> links)
        {
            lock (s_lock)
            {
                var list = links.ToList();
                if (key != Key || !list.SequenceEqual(Links))
                {
                    try { File.WriteAllLines(FilePath, list); } catch { }
                    s_keys = list.Select(Plain).ToHashSet();
                    s_links = list;
                }
                Preferences.Default.Set("auto_list_name", name);
                Preferences.Default.Set("auto_list", key);
            }
        }

        public static void Clear()
        {
            lock (s_lock)
            {
                Preferences.Default.Set("auto_list", "");
                Preferences.Default.Set("auto_list_name", "");
                s_links = new();
                s_keys = new();
                try { File.Delete(FilePath); } catch { }
            }
        }

        // انتخاب خودکار اجازه دارد سراغ این سرور برود؟
        public static bool Allows(string link)
        {
            if (!On) return Locations.Matches(link);
            lock (s_lock) { _ = Links; return s_keys.Contains(Plain(link)); }
        }

        private static string Plain(string link) => link.Split('#')[0].Trim();
    }
}
