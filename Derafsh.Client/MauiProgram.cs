using Microsoft.Maui.LifecycleEvents;

namespace Derafsh.Client
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("Katibeh-Regular.ttf", "Katibeh");
                    fonts.AddFont("Sahel.ttf", "SahelRegular");
                    fonts.AddFont("Sahel-SemiBold.ttf", "SahelSemiBold");
                    fonts.AddFont("Sahel-Bold.ttf", "SahelBold");
                });

#if WINDOWS
            // دکمه‌های کمینه/بستن پنجره روی نوار عنوان تیره دیده بشن
            builder.ConfigureLifecycleEvents(events => events.AddWindows(windows => windows.OnWindowCreated(window =>
            {
                var bar = window.AppWindow.TitleBar;
                bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
                bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
                bar.ButtonForegroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 0xBE, 0xB3, 0xC9);          // TextSecondary
                bar.ButtonInactiveForegroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 0x9A, 0x8D, 0xA8);  // TextMuted
                bar.ButtonHoverBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 0x2A, 0x20, 0x35);     // SurfaceHover
                bar.ButtonHoverForegroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 0xF3, 0xEE, 0xF7);     // TextPrimary
                bar.ButtonPressedBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 0x23, 0x1A, 0x2D);   // SurfaceRaised
                bar.ButtonPressedForegroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 0xF3, 0xEE, 0xF7);
                // آیکون کنار ساعت؛ کمینه کردن برنامه رو اونجا می‌بره
                Derafsh.Client.WinUI.Tray.Attach(window);
            })));
#endif
#if ANDROID
            // ریموت تلویزیون: دکمه یا کلیدی که الان انتخاب شده یک حلقه‌ی بنفش (Iris) دارد. فقط وقتی فوکوس دارد دیده می‌شود،
            // پس روی گوشی (لمسی) هیچ فرقی نمی‌کند
            Microsoft.Maui.Handlers.ButtonHandler.Mapper.AppendToMapping("RemoteFocusRing", (h, v) =>
                h.PlatformView.Foreground = FocusRing(h.PlatformView, v.CornerRadius >= 0 ? v.CornerRadius : 4));
            Microsoft.Maui.Handlers.SwitchHandler.Mapper.AppendToMapping("RemoteFocusRing", (h, v) =>
                h.PlatformView.Foreground = FocusRing(h.PlatformView, 16));
            // متن کنار کلیدهای تنظیمات (با OK ریموت کلید را روشن/خاموش می‌کند)
            Microsoft.Maui.Handlers.LayoutHandler.Mapper.AppendToMapping("RemoteFocusRing", (h, v) =>
            {
                if (v is Microsoft.Maui.Controls.View { GestureRecognizers.Count: > 0 }) h.PlatformView.Foreground = FocusRing(h.PlatformView, 12);
            });
#endif

            return builder.Build();
        }

#if ANDROID
        // Shown only while the view has focus. insetDp: the list's selector covers a row with its margin; the inset brings it onto the card.
        internal static Android.Graphics.Drawables.Drawable FocusRing(Android.Views.View view, double cornerRadius, int insetDp = 0,
                                                                     string color = "#C2AEFF", double widthDp = 2)   // Iris
        {
            float d = view.Resources?.DisplayMetrics?.Density ?? 1;
            var ring = new Android.Graphics.Drawables.GradientDrawable();
            ring.SetCornerRadius((float)cornerRadius * d);
            ring.SetStroke((int)Math.Ceiling(widthDp * d), Android.Graphics.Color.ParseColor(color));
            Android.Graphics.Drawables.Drawable shown = insetDp > 0
                ? new Android.Graphics.Drawables.InsetDrawable(ring, 0, (int)(insetDp * d), 0, (int)(insetDp * d)) : ring;
            var states = new Android.Graphics.Drawables.StateListDrawable();
            states.AddState(new[] { Android.Resource.Attribute.StateFocused }, shown);
            return states;
        }
#endif
    }
}
