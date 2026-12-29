using Derafsh.Client.Models;

namespace Derafsh.Client
{
    // انتقال یا حذف چندتا کانفیگ با هم در لیست‌های خود کاربر (شخصی، اشتراک‌ها، ذخیره‌شده‌ها): انتخاب ردیف‌ها، یا حذف همه‌ی آن‌هایی که کار نمی‌کنند
    public partial class MainPage
    {
        private bool _selecting;
        private readonly HashSet<string> _marked = new();

        // حاشیه‌ی طلایی ردیف‌ها: موقع انتخاب چندتایی، انتخاب‌شده‌ها؛ وگرنه سرور انتخابی اتصال
        private void MarkRows(string? config)
        {
            foreach (var x in AllServers) x.IsSelected = _selecting ? _marked.Contains(x.Config) : x.Config == config;
        }

        private const string PickText = "کانفیگ‌ها را با زدن رویشان انتخاب کنید.";
        private void StartSelecting()
        {
            if (AllServers.Count == 0) return;
            _marked.Clear();
            SetSelecting(true);
            StatusLabel.Text = PickText;
        }

        private void SetSelecting(bool on)
        {
            if (!on && StatusLabel.Text == PickText) StatusLabel.Text = "";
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
            MoveMarkedButton.Text = MovesFromHere ? "انتقال" : "افزودن به لیست من";
            DeleteMarkedButton.IsEnabled = MoveMarkedButton.IsEnabled = _marked.Count > 0;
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

        private async void OnMoveMarkedClicked(object sender, EventArgs e)
        {
            var marked = AllServers.Select(s => s.Config).Where(_marked.Contains).Distinct().ToList();
            if (await SendToListAsync(marked)) SetSelecting(false);   // لغو کرد: انتخاب‌ها می‌مانند
        }

        private async void OnDeleteMarkedClicked(object sender, EventArgs e)
        {
            var marked = _marked.ToHashSet();
            if (marked.Count == 0) return;
            if (!await DisplayAlertAsync($"{Fa(marked.Count)} کانفیگ حذف شود؟", "فقط از همین لیست حذف می‌شوند و برنمی‌گردند.", "حذف", "لغو")) return;
            SetSelecting(false);
            await RemoveFromListAsync(marked);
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
                StatusLabel.Text = "در حال تست دوباره‌ی کانفیگ‌هایی که جواب ندادند…";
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
            if (_currentList == list) await RemoveFromListAsync(broken.ToHashSet());
        }

        private async Task<bool> RemoveFromListAsync(HashSet<string> configs)
        {
            try
            {
                if (_currentList == ListPersonal)
                    await File.WriteAllLinesAsync(UserPath, (await File.ReadAllLinesAsync(UserPath)).Where(l => !configs.Contains(LinkText.Trim(l))).ToList());
                else if (_currentList.StartsWith(SubPrefix))
                {
                    var subs = ReadSubscriptions();
                    if (CurrentSubscription(subs) is not { } sub) return false;
                    sub.Hidden = sub.Hidden.Union(sub.Links.Where(configs.Contains)).ToList();
                    sub.Links.RemoveAll(configs.Contains);
                    WriteSubscriptions(subs);
                }
                else if (_currentList.StartsWith(SavedPrefix))
                {
                    var lists = ReadSavedLists();
                    if (lists.FirstOrDefault(l => l.Name == _currentList[SavedPrefix.Length..]) is not { } saved) return false;
                    saved.Configs.RemoveAll(configs.Contains);
                    await WriteSavedLists(lists);
                }
                else return false;
                LoadConfigs();
                StatusLabel.Text = "";   // رفتن ردیف‌ها دیده می‌شود
                return true;
            }
            catch { StatusLabel.Text = "حذف نشد. دوباره امتحان کنید."; return false; }
        }
    }
}
