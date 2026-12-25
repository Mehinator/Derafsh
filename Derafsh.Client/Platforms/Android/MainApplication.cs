using Android.App;
using Android.Runtime;

namespace Derafsh.Client
{
    [Application]
    public class MainApplication : MauiApplication
    {
        public MainApplication(IntPtr handle, JniHandleOwnership ownership)
            : base(handle, ownership)
        {
            // یه خطای پیش‌بینی‌نشده نباید کل برنامه رو ببنده
            AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
            {
                DebugLog.Write("Unhandled: " + e.Exception);
                e.Handled = true;
            };
        }

        public override void OnCreate()
        {
            base.OnCreate();
            Task.Run(LogStart);
        }

        // دلیل بسته شدن قبلی (کرش، کمبود حافظه، بستن توسط کاربر) به رویدادهای اتصال اضافه می‌شود. همهٔ رویدادها در logcat هم
        // نوشته می‌شوند تا با کابل خوانده شوند؛ برنامه‌های دیگر به آن دسترسی ندارند.
        private void LogStart()
        {
            try
            {
                string last = "";
                if (OperatingSystem.IsAndroidVersionAtLeast(30) && GetSystemService(ActivityService) is ActivityManager manager
                    && manager.GetHistoricalProcessExitReasons(PackageName, 0, 1)?.FirstOrDefault() is { } exit)
                {
                    int code = (int)exit.Reason;
                    string why = code switch
                    {
                        2 => "سیگنال", 3 => "کمبود حافظه", 4 => "کرش", 5 => "کرش موتور", 6 => "هنگ", 10 or 11 => "بستن یا به‌روزرسانی", _ => "دلیل " + code,
                    };
                    last = $"؛ بسته شدن قبلی {DateTimeOffset.FromUnixTimeMilliseconds(exit.Timestamp).LocalDateTime:MM-dd HH:mm:ss}: {why} ({exit.Status})";
                }
                ConnectionGuard.Log("برنامه باز شد" + last);
                foreach (var line in ConnectionGuard.AllEvents) Android.Util.Log.Info("DerafshLog", line);
            }
            catch { }
        }

        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
