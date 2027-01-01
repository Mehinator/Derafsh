namespace Derafsh.Client
{
    // پیغام‌ها و خطاها با ظاهر خود درفش (فونت، رنگ، دکمه‌ها)، روی گوشی و ویندوز یک شکل؛ به‌جای پنجره‌ی سیستم.
    // هم‌اسم متد MAUI است تا همه‌ی پیغام‌های این صفحه بدون تغییر از همین رد شوند.
    public partial class MainPage
    {
        private readonly SemaphoreSlim _dialogTurn = new(1, 1);   // دو پیغام هم‌زمان: یکی بعد از دیگری
        private TaskCompletionSource<bool>? _dialogAnswer;

        private new Task DisplayAlertAsync(string title, string message, string cancel) => ShowDialogAsync(title, message, null, cancel);
        private new Task<bool> DisplayAlertAsync(string title, string message, string accept, string cancel) => ShowDialogAsync(title, message, accept, cancel);

        private async Task<bool> ShowDialogAsync(string title, string message, string? accept, string cancel)
        {
            if (!MainThread.IsMainThread) return await MainThread.InvokeOnMainThreadAsync(() => ShowDialogAsync(title, message, accept, cancel));
            await _dialogTurn.WaitAsync();
            try
            {
                var answer = _dialogAnswer = new TaskCompletionSource<bool>();
                bool delete = accept?.StartsWith("حذف") == true;
                DialogTitle.Text = Rtl(title);
                DialogText.Text = Rtl(message);
                DialogAccept.IsVisible = accept != null;
                DialogAccept.Text = accept ?? "";
                DialogAccept.Style = Res<Style>(delete ? "SecondaryButton" : "PrimaryButton");
                DialogAccept.TextColor = Res<Color>(delete ? "Danger" : "OnAccent");
                DialogAccept.HeightRequest = 44;
                DialogAccept.MinimumWidthRequest = 0;
                DialogCancel.Text = cancel;

                // دو دکمه کنار هم؛ اگر نوشته‌شان بلند است زیر هم
                bool stacked = accept != null && (accept.Length > 12 || cancel.Length > 12);
                Grid.SetColumnSpan(DialogAccept, stacked ? 2 : 1);
                Grid.SetRow(DialogCancel, stacked ? 1 : 0);
                Grid.SetColumn(DialogCancel, accept != null && !stacked ? 1 : 0);
                Grid.SetColumnSpan(DialogCancel, accept != null && !stacked ? 1 : 2);

                AutomationProperties.SetExcludedWithChildren(RootGrid, true);   // صفحه‌خوان فقط پیغام را بخواند
                OnDialogSizeChanged(null, EventArgs.Empty);
                DialogView.IsVisible = true;
                SetUpDialogKeys();
                // کمی بعد: ویندوز تا چیده شدن پیغام فوکوس را قبول نمی‌کند و خودش روی دکمه‌ی اول می‌گذارد؛ برای «حذف»، Enter نباید حذف کند
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), () =>
                {
                    if (_dialogAnswer == answer) (accept == null || delete ? DialogCancel : DialogAccept).Focus();
                });
                _ = DialogScroll.ScrollToAsync(0, 0, false);
                return await answer.Task;
            }
            finally
            {
                DialogView.IsVisible = false;
                AutomationProperties.SetExcludedWithChildren(RootGrid, false);
                _dialogAnswer = null;
                _dialogTurn.Release();
            }
        }

        private void OnDialogAccept(object? sender, EventArgs e) => _dialogAnswer?.TrySetResult(true);
        private void OnDialogCancel(object? sender, EventArgs e) => _dialogAnswer?.TrySetResult(false);
        // صفحه‌ی کوتاه یا افقی: دکمه‌ها دیده شوند، متن پیمایش شود
        private void OnDialogSizeChanged(object? sender, EventArgs e)
        {
            DialogScroll.MaximumHeightRequest = Math.Max(90, Height - 260);
            // عرض از کد، نه Margin همراه MaximumWidthRequest: آن دو با هم در ویندوزِ راست‌به‌چپ کارت را جابه‌جا و لبه‌اش را بریده نشان می‌دهند
            if (Width > 0) DialogCard.WidthRequest = Math.Clamp(Width - 48, 200, 400);
        }
        private void OnDialogBackTapped(object? sender, TappedEventArgs e) { }   // ضربه بیرون پیغام به صفحه‌ی زیرش نرسد

#if WINDOWS
        private Microsoft.UI.Xaml.UIElement? _dialogKeys;
        private void SetUpDialogKeys()
        {
            if (DialogView.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement view || view == _dialogKeys) return;
            _dialogKeys = view;
            view.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;
            view.KeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Escape) return;
                e.Handled = true;
                _dialogAnswer?.TrySetResult(false);
            };
        }
#else
        private void SetUpDialogKeys() { }
#endif
    }
}
