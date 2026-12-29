using System.Globalization;
using System.Text.Json;
using Derafsh.Client.Models;

namespace Derafsh.Client
{
    // لیست‌های ذخیره‌شده: کاربر سرورهایی رو که الان جواب می‌دن با اسم دلخواه ذخیره می‌کنه (مثلاً «ایرانسل»، «وای‌فای خونه»)
    // و توی صفحه‌ی سرورها از منوی «لیست» انتخابشون می‌کنه
    public partial class MainPage
    {
        private string SavedListsPath => Path.Combine(FileSystem.AppDataDirectory, "saved_lists.json");

        public sealed class SavedList
        {
            public string Name { get; set; } = "";
            public DateTime Saved { get; set; }
            public List<string> Configs { get; set; } = new();
        }

        private List<SavedList> ReadSavedLists()
        {
            try { if (File.Exists(SavedListsPath)) return JsonSerializer.Deserialize<List<SavedList>>(File.ReadAllText(SavedListsPath)) ?? new(); } catch { }
            return new();
        }

        private async Task WriteSavedLists(List<SavedList> lists) =>
            await File.WriteAllTextAsync(SavedListsPath, JsonSerializer.Serialize(lists));

        private async void OnSaveListClicked(object sender, EventArgs e)
        {
            var working = AllServers.Where(s => s.Ping is > 0 and < NoReply).OrderBy(s => s.Ping).Select(s => s.Config).Distinct().ToList();
            if (!working.Any())
            {
                await DisplayAlertAsync("هنوز چیزی برای ذخیره نیست", "فقط سرورهایی ذخیره می‌شوند که در تست جواب داده‌اند. صبر کنید تست تمام شود، یا دکمه‌ی تازه کردن را بزنید.", "باشه");
                return;
            }

            // هر اسمی که کاربر بخواد؛ هر اسم یه لیست جدا
            var existing = ReadSavedLists().Select(l => l.Name).ToList();
            string? name = await DisplayPromptAsync("ذخیره به‌عنوان لیست",
                $"{Fa(working.Count)} سرور روی همین اینترنت جواب می‌دهند. برای این لیست یک اسم بگذارید:" +
                (existing.Any() ? $"\nلیست‌های شما: {string.Join("، ", existing)}" : ""),
                "ذخیره", "لغو", placeholder: "مثلاً: ایرانسل، وای‌فای خانه", maxLength: 40);
            name = name?.Trim();
            if (string.IsNullOrEmpty(name)) return;

            var lists = ReadSavedLists();
            var old = lists.FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (old != null && !await DisplayAlertAsync($"لیست {Q(old.Name)} جایگزین شود؟",
                    $"این لیست الان {Fa(old.Configs.Count)} سرور دارد و با این {Fa(working.Count)} سرور جایگزین می‌شود.", "جایگزین کن", "لغو"))
                return;
            if (old != null) lists.Remove(old);
            lists.Add(new SavedList { Name = name, Saved = DateTime.Now, Configs = working });
            try
            {
                await WriteSavedLists(lists);
                RefreshListPicker();
                StatusLabel.Text = $"{Fa(working.Count)} سرور با اسم {Q(name)} ذخیره شد؛ بالای همین صفحه کنار لیست‌های دیگر است";
            }
            catch { StatusLabel.Text = "لیست ذخیره نشد."; }
        }

        // ---------- انتقال بین لیست‌ها ----------
        // از لیست شخصی و ذخیره‌شده‌ها منتقل می‌شود؛ از آنلاین و اشتراک کپی، چون آن لیست‌ها از بیرون می‌آیند. مقصد اشتراک نیست:
        // با هر تازه شدن، چیزی که دستی اضافه شده بود می‌رفت
        private bool MovesFromHere => _currentList == ListPersonal || _currentList.StartsWith(SavedPrefix);

        private async Task<bool> SendToListAsync(List<string> configs)
        {
            const string New = "＋ لیست تازه…";
            string from = _currentList;
            bool move = MovesFromHere, toPersonal = false;
            if (configs.Count == 0) return false;
            var names = ReadSavedLists().OrderByDescending(l => l.Saved).Select(l => l.Name).Where(n => SavedPrefix + n != from).ToList();
            var rows = names.Append(New).ToList();
            if (from != ListPersonal) rows.Insert(0, "شخصی");
            int pick = rows.IndexOf(await DisplayActionSheetAsync(move ? "به کدام لیست برود؟" : "به کدام لیست اضافه شود؟", "لغو", null, rows.ToArray()));
            if (pick < 0) return false;
            string? name = rows[pick];
            if (pick == rows.Count - 1)
            {
                name = (await DisplayPromptAsync("لیست تازه", "برای این لیست یک اسم بگذارید:", "ساختن", "لغو", placeholder: "مثلاً: ایرانسل، وای‌فای خانه", maxLength: 40))?.Trim();
                if (string.IsNullOrEmpty(name) || SavedPrefix + name == from) return false;
            }
            else toPersonal = from != ListPersonal && pick == 0;
            try
            {
                // اول مقصد نوشته می‌شود، بعد از مبدأ برداشته می‌شود؛ وسطش هر اتفاقی بیفتد چیزی گم نمی‌شود
                if (toPersonal)
                {
                    var have = PersonalLinks();
                    await File.AppendAllLinesAsync(UserPath, configs.Where(c => !have.Contains(c)).ToList());
                }
                else
                {
                    var lists = ReadSavedLists();
                    var list = lists.FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (list == null) lists.Add(list = new SavedList { Name = name, Saved = DateTime.Now });
                    if (SavedPrefix + list.Name == from) return false;
                    name = list.Name;
                    list.Configs.AddRange(configs.Except(list.Configs).ToList());
                    await WriteSavedLists(lists);
                }
            }
            catch { StatusLabel.Text = "انجام نشد. دوباره امتحان کنید."; return false; }
            RefreshListPicker();
            if (move)
            {
                // رفتن ردیف از لیست خودش دیده می‌شود؛ متنی لازم نیست
                if (_currentList == from) await RemoveFromListAsync(configs.ToHashSet());
                return true;
            }
            // کپی: در این لیست چیزی عوض نمی‌شود، پس کوتاه گفته می‌شود و خودش می‌رود
            string done = $"به لیست {Q(name)} اضافه شد";
            StatusLabel.Text = done;
            _ = Task.Delay(3000).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => { if (StatusLabel.Text == done) StatusLabel.Text = ""; }));
            return true;
        }

        private async void OnDeleteSavedListClicked(object sender, EventArgs e)
        {
            if (!_currentList.StartsWith(SavedPrefix)) return;
            string name = _currentList[SavedPrefix.Length..];
            if (!await DisplayAlertAsync($"لیست {Q(name)} حذف شود؟", "فقط همین لیست ذخیره‌شده پاک می‌شود؛ سرورها در لیست آنلاین می‌مانند.", "حذف لیست", "لغو")) return;
            var lists = ReadSavedLists();
            lists.RemoveAll(l => l.Name == name);
            try
            {
                await WriteSavedLists(lists);
                _currentList = ListOnline;
                RefreshListPicker();
                LoadConfigs();
                StatusLabel.Text = "";
            }
            catch { StatusLabel.Text = "لیست حذف نشد."; }
        }

        private void AddSavedGroup(string name, HashSet<string> favs)
        {
            var list = ReadSavedLists().FirstOrDefault(l => l.Name == name);
            if (list == null) return;
            var rows = list.Configs.Select(c => _configService.CreateServerObj(c, true)).OfType<Server>().ToList();
            Decorate(rows, _cloudSources, favs);
            ShowSlowRows(rows);
            ServerGroups.Add(new ServerGroup($"{Q(list.Name)}  ·  {Fa(rows.Count)} سرور  ·  ذخیره‌شده {PersianDate(list.Saved)}", Ordered(rows)) { SavedListName = list.Name });
        }

        // تاریخ شمسی کوتاه، مثلاً «۱ آبان»
        private static readonly string[] PersianMonths = { "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند" };
        private static string PersianDate(DateTime d)
        {
            var pc = new PersianCalendar();
            return $"{Fa(pc.GetDayOfMonth(d))} {PersianMonths[pc.GetMonth(d) - 1]}";
        }
    }
}
