using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Derafsh.Client
{
    // یک پروسه‌ی Xray. ویندوز: Core/xray.exe کنار برنامه؛ اندروید: libxray.so از پوشه‌ی کتابخانه‌های native
    // (اندروید فقط اجازه‌ی اجرای فایل‌های همون پوشه رو می‌ده)
    public sealed class XrayProc : IDisposable
    {
        public const int SessionPort = 10809;   // پورت SOCKS اتصال اصلی (اندروید و ویندوز یکی)

        // درخواست‌های خود برنامه از داخل اتصال (نگهبان، تست سرعت، مکان سرور، نسخه‌ی تازه، لیست): وقتی کاربر لیست سایت داره،
        // از یه پورت جدا که همیشه از VPN می‌ره (ConfigService.AppPort)؛ وگرنه در حالت «فقط این سایت‌ها با VPN» مستقیم می‌رفتن و
        // سرور مرده سالم دیده می‌شد. بدون لیست سایت همون پورت اصلی (اون پورت جدا اصلاً باز نمی‌شه).
        public static bool OwnPortOpen;
        public static int OwnPort => OwnPortOpen ? Services.ConfigService.AppPort : SessionPort;

#if ANDROID
        private readonly Java.Lang.Process _p;
        private XrayProc(Java.Lang.Process p) { _p = p; }
#else
        private readonly Process _p;
        private XrayProc(Process p) { _p = p; }

        // پروسه‌های xray تست (پینگ و جمینی)؛ وصل شدن نباید این‌ها رو ببنده
        private static readonly HashSet<int> s_testIds = new();
        private bool _isTest;
        public static bool IsTestProcess(int id) { lock (s_testIds) return s_testIds.Contains(id); }
#endif

#if !ANDROID
        // پوشه‌ی خود Derafsh.exe. نسخه‌ی تک‌فایل ویندوز بقیه‌ی فایل‌هاش رو توی پوشه‌ی موقت باز می‌کنه (BaseDirectory همون‌جاست)،
        // ولی Core کنار exe می‌مونه
        private static string AppDir => Path.GetDirectoryName(Environment.ProcessPath) ?? AppDomain.CurrentDomain.BaseDirectory;
#endif

        // پوشه‌ای که کانفیگ‌ها توش نوشته می‌شن
        public static string WorkDir =>
#if ANDROID
            FileSystem.CacheDirectory;
#else
            Path.Combine(AppDir, "Core");
#endif

        public static string EnginePath =>
#if ANDROID
            Path.Combine(Android.App.Application.Context.ApplicationInfo!.NativeLibraryDir!, "libxray.so");
#else
            Path.Combine(AppDir, "Core", "xray.exe");
#endif

        public static bool EngineExists => File.Exists(EnginePath);

        // ویندوز: وقتی آنتی‌ویروس xray.exe را پاک می‌کند یا نمی‌گذارد اجرا شود، همهٔ سرورها «بی‌جواب» دیده می‌شدند
        // (گزارش ۳۰ دسامبر ۲۰۲۶: ۵۰۰ تست، ۰ سالم) و نه کاربر دلیلش را می‌فهمید نه از گزارش معلوم بود
        public static string? EngineProblem
        {
            get => s_engineProblem;
            internal set { s_engineProblem = value; EngineState = value == null ? "سالم" : $"اجرا نشد ({value})"; }
        }
        private static string? s_engineProblem;
        public static string EngineState { get; private set; } = "بررسی نشده";   // برای «گزارش مشکل»

#if WINDOWS
        private static readonly SemaphoreSlim s_engineCheck = new(1);
        private static long s_engineCheckedAt = -60_000;
#endif
        // true: موتور اجرا می‌شود. نتیجه ۳۰ ثانیه نگه داشته می‌شود
        public static async Task<bool> EngineRunsAsync()
        {
#if WINDOWS
            await s_engineCheck.WaitAsync();
            try
            {
                if (Environment.TickCount64 - s_engineCheckedAt < 30_000) return EngineProblem == null;
                bool silent = false;
                string? problem = EngineExists ? null : "missing";
                if (problem == null)
                {
                    try
                    {
                        using var p = Process.Start(new ProcessStartInfo { FileName = EnginePath, Arguments = "version", CreateNoWindow = true, UseShellExecute = false })!;
                        using var limit = new CancellationTokenSource(10_000);
                        try { await p.WaitForExitAsync(limit.Token); if (p.ExitCode != 0) problem = $"exit {p.ExitCode}"; }
                        catch (OperationCanceledException) { silent = true; try { p.Kill(); } catch { } }   // سیستم کند است، نه موتور خراب
                    }
                    catch (System.ComponentModel.Win32Exception ex) { problem = $"error {ex.NativeErrorCode}"; }
                }
                EngineProblem = problem;
                if (silent) EngineState = "تا ۱۰ ثانیه جواب نداد";
                s_engineCheckedAt = Environment.TickCount64;
                return problem == null;
            }
            finally { s_engineCheck.Release(); }
#else
            await Task.CompletedTask;
            return true;
#endif
        }

#if ANDROID
        // cacert.pem (فهرست گواهی‌های ریشه‌ی موزیلا) از داخل بسته‌ی برنامه یه بار کنار کانفیگ‌ها کپی می‌شه
        private static string? s_caBundle;
        private static string? CaBundlePath()
        {
            if (s_caBundle != null) return s_caBundle;
            try
            {
                string path = Path.Combine(WorkDir, "cacert.pem");
                if (!File.Exists(path))
                {
                    using var src = FileSystem.OpenAppPackageFileAsync("cacert.pem").GetAwaiter().GetResult();
                    using var dst = File.Create(path);
                    src.CopyTo(dst);
                }
                return s_caBundle = path;
            }
            catch { return null; }
        }
#endif

        public static XrayProc Start(string configPath, bool isTest = false)
        {
            int warp = isTest ? 0 : WarpRoute.Prepare(configPath);
            try
            {
                var proc = StartEngine(configPath, isTest);
                proc._warp = warp;
                return proc;
            }
            catch { if (warp != 0) WarpRoute.Release(warp); throw; }
        }

        private int _warp;   // اتصال اصلی روی WARP؛ با بسته شدنش WarpRoute.InUse خاموش می‌شود

        private static XrayProc StartEngine(string configPath, bool isTest)
        {
#if ANDROID
            var pb = new Java.Lang.ProcessBuilder(EnginePath, "run", "-c", configPath);
            pb.Directory(new Java.IO.File(WorkDir));
            pb.Environment()!["XRAY_LOCATION_ASSET"] = WorkDir;
            // اندروید ۷ و قدیمی‌تر: گواهی‌های ریشه‌ی گوشی قدیمی‌ان (مثلاً ریشه‌ی Let's Encrypt رو ندارن) و TLS خیلی از
            // سرورها رد می‌شد؛ فهرست به‌روز موزیلا (cacert.pem همراه برنامه) به xray داده می‌شه
            if (!OperatingSystem.IsAndroidVersionAtLeast(25) && CaBundlePath() is string ca) pb.Environment()!["SSL_CERT_FILE"] = ca;
            pb.RedirectErrorStream(true);
            // خروجی باید جایی خونده/نوشته بشه وگرنه بافرش پر می‌شه و xray گیر می‌کنه.
            // اندروید ۸ به بعد: مستقیم توی فایل؛ اندروید ۷ (بدون RedirectOutput): خودمون می‌خونیم و دور می‌ریزیم
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                pb.RedirectOutput(new Java.IO.File(Path.Combine(WorkDir, Path.GetFileNameWithoutExtension(configPath) + ".log")));
            var proc = pb.Start()!;
            if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                var output = proc.InputStream;
                _ = Task.Run(() => { var buf = new byte[4096]; try { while (output.Read(buf, 0, buf.Length) > 0) { } } catch { } });
            }
            return new XrayProc(proc);
#else
            var p = new Process { StartInfo = new ProcessStartInfo { FileName = EnginePath, Arguments = $"run -c \"{configPath}\"", WorkingDirectory = WorkDir, CreateNoWindow = true, UseShellExecute = false } };
            p.Start();
            if (isTest)
            {
                lock (s_testIds) s_testIds.Add(p.Id);
#if WINDOWS
                TestJob.Add(p);
#endif
            }
            return new XrayProc(p) { _isTest = isTest };
#endif
        }

#if WINDOWS
        // xrayهای تست توی یه «Job» ویندوز می‌رن که با بسته شدن درفش (حتی کرش یا بستن از Task Manager) بسته می‌شه و ویندوز
        // اون‌ها رو هم می‌بنده. قبلاً اگه درفش وسط تست سرورها بسته می‌شد، xray تست همون‌طور روشن می‌موند.
        // xray اتصال اصلی توش نیست: اگه درفش کرش کنه، پروکسی ویندوز هنوز به اون اشاره می‌کنه و اینترنت کاربر نباید قطع بشه.
        private static class TestJob
        {
            private const int JobObjectExtendedLimitInformation = 9, JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
            private static readonly IntPtr s_job = Create();   // تا آخر اجرا باز می‌مونه؛ ویندوز موقع خروج می‌بنده

            public static void Add(Process p)
            {
                if (s_job != IntPtr.Zero) try { AssignProcessToJobObject(s_job, p.Handle); } catch { }
            }

            private static IntPtr Create()
            {
                try
                {
                    IntPtr job = CreateJobObject(IntPtr.Zero, null);
                    if (job == IntPtr.Zero) return IntPtr.Zero;
                    var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                    if (SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, System.Runtime.InteropServices.Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                        return job;
                    CloseHandle(job);
                }
                catch { }
                return IntPtr.Zero;
            }

            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
                public int LimitFlags;
                public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
                public int ActiveProcessLimit;
                public UIntPtr Affinity;
                public int PriorityClass, SchedulingClass;
            }

            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            private struct IO_COUNTERS { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }

            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
                public IO_COUNTERS IoInfo;
                public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
            }

            [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
            [System.Runtime.InteropServices.DllImport("kernel32.dll")]
            private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);
            [System.Runtime.InteropServices.DllImport("kernel32.dll")]
            private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
            [System.Runtime.InteropServices.DllImport("kernel32.dll")]
            private static extern bool CloseHandle(IntPtr handle);
        }
#endif

#if WINDOWS
        // قبل از روشن کردن موتور اتصال: پورتش هنوز گرفته است؟ (موتوری که از قبل مانده و مثلاً با دسترسی مدیر روشن شده را درفش معمولی
        // نمی‌تواند ببندد؛ موتور تازه پورت نمی‌گرفت ولی چون پورت «باز» بود، درفش به همان موتور قدیمی وصل می‌شد). تا یک ثانیه برای بسته شدن قبلی
        public static async Task<bool> PortTakenAsync(int port)
        {
            for (int i = 0; i < 10; i++)
            {
                try { if (System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().All(e => e.Port != port)) return false; }
                catch { return false; }
                await Task.Delay(100);
            }
            return true;
        }
#endif

        public void Kill()
        {
            if (_warp != 0) WarpRoute.Release(_warp);
#if ANDROID
            try { _p.Destroy(); } catch { }
#else
            try { if (!_p.HasExited) _p.Kill(); } catch { }
            if (_isTest) try { lock (s_testIds) s_testIds.Remove(_p.Id); } catch { }
#endif
        }

        public void Dispose()
        {
            Kill();
#if ANDROID
            _p.Dispose();
#else
            _p.Dispose();
#endif
        }

        // صبر تا xray پورت SOCKS رو باز کنه
        public static async Task<bool> WaitForPortAsync(int port, int timeoutMs = 3000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                try { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, port); return true; }
                catch { await Task.Delay(100); }
            }
            return false;
        }

        // پورت آزاد برای xray تست: از سیستم‌عامل گرفته می‌شه؛ پورت تصادفی بین تست‌های همزمان تکراری می‌شد و نتیجه‌ی یه
        // کانفیگ به اسم کانفیگ دیگه ثبت می‌شد. بعد از تست ReleasePort.
        private static readonly HashSet<int> s_ports = new();
        public static int ReservePort()
        {
            lock (s_ports)
            {
                for (int i = 0; i < 20; i++)
                {
                    var l = new TcpListener(IPAddress.Loopback, 0);
                    l.Start();
                    int port = ((IPEndPoint)l.LocalEndpoint).Port;
                    l.Stop();
                    if (port != SessionPort && port != Services.ConfigService.AppPort && s_ports.Add(port)) return port;
                }
                throw new Exception("No free local port for the test.");
            }
        }
        public static void ReleasePort(int port) { lock (s_ports) s_ports.Remove(port); }

        // HttpClient از راه پراکسی SOCKS محلی xray؛ SocketsHttpHandler روی ویندوز و اندروید هر دو SOCKS رو پشتیبانی می‌کنه
        public static HttpClient SocksClient(int port, TimeSpan? timeout = null)
        {
            var handler = new SocketsHttpHandler { Proxy = new WebProxy($"socks5://127.0.0.1:{port}"), UseProxy = true };
            var client = new HttpClient(handler);
            if (timeout != null) client.Timeout = timeout.Value;
            return client;
        }
    }
}
