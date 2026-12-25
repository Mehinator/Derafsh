using Derafsh.Client.Models;

namespace Derafsh.Client
{
    // حذف چندتا کانفیگ با هم از لیست‌های خود کاربر (شخصی، اشتراک‌ها، ذخیره‌شده‌ها): انتخاب ردیف‌ها، یا همه‌ی آن‌هایی که کار نمی‌کنند
    public partial class MainPage
    {
        private bool _selecting;
        private readonly HashSet<string> _marked = new();

        // حاشیه‌ی طلایی ردیف‌ها: موقع انتخاب برای حذف، انتخاب‌شده‌ها؛ وگرنه سرور انتخابی اتصال
        private void MarkRows(string? config)
        {
            foreach (var x in AllServers) x.IsSelected = _selecting ? _marked.Contains(x.Config) : x.Config == config;
        }

        private void StartSelecting()
        {
            if (AllServers.Count == 0) return;
            _marked.Clear();
            SetSelecting(true);
            StatusLabel.Text = "روی کانفیگ‌هایی که می‌خواهید حذف شوند بزنید.";
        }

        private void SetSelecting(bool on)
        {
            _selecting = on;
            if (!on) _marked.Clear();
            ActionsBar.IsVisible = !on;
            SelectBar.IsVisible = on;
            MarkRows(_autoServer ? null : _currentServer?.Config);
            UpdateSelectBar();
        }

        private void ToggleMark(Server s)
        {
            if (!_marked.Remove(s.Config)) _marked.Add(s.Config);
            s.IsSelected = _marked.Contains(s.Config);
            UpdateSelectBar();
        }

        private void UpdateSelectBar()
        {
            DeleteMarkedButton.Text = _marked.Count == 0 ? "حذف" : $"حذف {Fa(_marked.Count)} تا";
            DeleteMarkedButton.IsEnabled = _marked.Count > 0;
            MarkAllButton.Text = _marked.Count > 0 && AllServers.All(s => _marked.Contains(s.Config)) ? "هیچ‌کدام" : "انتخاب همه";
        }

        private void OnMarkAllClicked(object sender, EventArgs e)
        {
            var all = AllServers.Select(s => s.Config).ToList();
            bool none = all.All(_marked.Contains);
            _marked.Clear();
            if (!none) _marked.UnionWith(all);
            MarkRows(null);
            UpdateSelectBar();
        }

        private void OnStopSelectingClicked(object sender, EventArgs e)
        {
            SetSelecting(false);
            StatusLabel.Text = "";
        }

        private async void OnDeleteMarkedClicked(object sender, EventArgs e)
        {
            var marked = _marked.ToHashSet();
            if (marked.Count == 0) return;
            if (!await DisplayAlertAsync($"{Fa(marked.Count)} کانفیگ حذف شود؟", "فقط از همین لیست حذف می‌شوند و برنمی‌گردند.", "حذف", "لغو")) return;
            SetSelecting(false);
            RemoveFromList(marked);
        }

        // «حذف خراب‌ها»: هر کدام باید دو بار جواب نداده باشد؛ یک تست ناموفق روی اینترنت ضعیف کافی نیست. کندها خراب حساب نمی‌شوند.
        private async Task RemoveBrokenAsync()
        {
            string list = _currentList;
            List<string> Broken() => AllServers.Where(s => s.Ping >= NoReply && !_slowCache.ContainsKey(s.Config)).Select(s => s.Config).Distinct().ToList();
            if (!await TestRowsAsync(onlyUntested: true) || _currentList != list) return;
            var broken = Broken();
            if (broken.Count > 0)
            {
                StatusLabel.Text = $"تست دوباره‌ی {Fa(broken.Count)} کانفیگی که جواب ندادند…";
                if (!await TestRowsAsync(onlyUntested: false, only: broken) || _currentList != list) return;
                broken = Broken().Intersect(broken).ToList();
            }
            if (broken.Count == 0)
            {
                await DisplayAlertAsync("کانفیگ خرابی نیست", "همه‌ی کانفیگ‌های این لیست روی همین اینترنت جواب می‌دهند.", "باشه");
                return;
            }
            bool all = broken.Count == AllServers.Select(s => s.Config).Distinct().Count();
            if (!await DisplayAlertAsync($"{Fa(broken.Count)} کانفیگ خراب حذف شود؟",
                    (all ? "هیچ کانفیگی از این لیست جواب نداد؛ شاید اینترنتتان قطع یا ضعیف است. " : "") +
                    "این‌ها دو بار روی همین اینترنت جواب ندادند، ولی شاید روی اینترنت دیگری (وای‌فای یا سیم‌کارت دیگر) کار کنند.", "حذف", "لغو")) return;
            if (_currentList == list) RemoveFromList(broken.ToHashSet());
        }

        private async void RemoveFromList(HashSet<string> configs)
        {
            try
            {
                if (_currentList == ListPersonal)
                    await File.WriteAllLinesAsync(UserPath, (await File.ReadAllLinesAsync(UserPath)).Where(l => !configs.Contains(l.Trim())).ToList());
                else if (_currentList.StartsWith(SubPrefix))
                {
                    var subs = ReadSubscriptions();
                    if (CurrentSubscription(subs) is not { } sub) return;
                    sub.Hidden = sub.Hidden.Union(sub.Links.Where(configs.Contains)).ToList();
                    sub.Links.RemoveAll(configs.Contains);
                    WriteSubscriptions(subs);
                }
                else if (_currentList.StartsWith(SavedPrefix))
                {
                    var lists = ReadSavedLists();
                    if (lists.FirstOrDefault(l => l.Name == _currentList[SavedPrefix.Length..]) is not { } saved) return;
                    saved.Configs.RemoveAll(configs.Contains);
                    await WriteSavedLists(lists);
                }
                else return;
                LoadConfigs();
                StatusLabel.Text = $"{Fa(configs.Count)} کانفیگ حذف شد";
            }
            catch { StatusLabel.Text = "حذف نشد. دوباره امتحان کنید."; }
        }
    }
}
