using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace Derafsh.Client
{
    [Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    public class MainActivity : MauiAppCompatActivity
    {
        public const int VpnRequestCode = 4711;

        // نتیجه‌ی پنجره‌ی «اجازه‌ی VPN» اندروید
        public static TaskCompletionSource<bool>? VpnPermission;

        // برنامه تیره است: آیکون‌های نوار وضعیت (ساعت، باتری) و نوار پایین روشن باشن، وگرنه روی زمینه‌ی تیره دیده نمی‌شن
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            if (Window is { } window)
            {
                var bars = AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView);
                bars.AppearanceLightStatusBars = false;
                bars.AppearanceLightNavigationBars = false;
                // نوار پایین هم‌رنگ برنامه، نه سیاه: وگرنه بعد از صفحه‌ی شروع یک‌دفعه رنگ عوض می‌کنه (از اندروید ۱۵ خودش شفافه)
                if (!OperatingSystem.IsAndroidVersionAtLeast(35)) window.SetNavigationBarColor(Android.Graphics.Color.ParseColor("#100F24"));
            }
        }

        protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
        {
            base.OnActivityResult(requestCode, resultCode, data);
            if (requestCode == VpnRequestCode) VpnPermission?.TrySetResult(resultCode == Result.Ok);
        }
    }
}
