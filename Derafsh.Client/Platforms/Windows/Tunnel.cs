using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json.Nodes;

namespace Derafsh.Client.WinUI
{
    // «حالت تونل» ویندوز (۱۴ دسامبر ۲۰۲۶، مثل «Enable TUN» در PattN): همه‌ی برنامه‌های ویندوز از VPN، نه فقط
    // اون‌هایی که پروکسی ویندوز رو می‌خونن (مرورگرها). یه xray جدا یه کارت شبکه‌ی مجازی (Wintun، اسمش «Derafsh») می‌سازه،
    // مسیر پیش‌فرض ویندوز رو به اون می‌ده و هر چی ازش می‌رسه به پورت اتصال اصلی (10809) می‌فرسته؛ پس عوض شدن سرور (نگهبان)
    // کارت شبکه رو دوباره نمی‌سازه. xray‌ها (اتصال اصلی و تست‌ها) و خود درفش از روی اسم برنامه مستقیم می‌رن، وگرنه اتصال
    // به سرور هم توی تونل می‌افتاد و دور خودش می‌چرخید. ویندوز برای ساختن کارت شبکه دسترسی مدیر می‌خواد.
    // همه‌ی مراحل توی Core/tunnel-log.txt نوشته می‌شه (و لاگ خود xray توی tunnel-xray.log و tunnel-access.log)، تا اگه روی
    // کامپیوتر کاربر کار نکرد معلوم باشه کجاش.
    internal static class Tunnel
    {
        public const string ElevatedArg = "--elevated";
        private const string EnabledKey = "tunnel_mode";
        // کارت شبکه هر بار با اسم دیگه‌ای ساخته می‌شه (Derafsh، «Derafsh 2» … «Derafsh 9»). موتور شناسه‌ی کارت رو از روی اسمش می‌سازه و
        // ویندوز کارت قبلی رو چند ثانیه، گاهی چند دقیقه بعد از قطع برمی‌داره؛ با اسم ثابت، وصل دوباره بیشتر وقت‌ها «کارت شبکه‌ی تونل
        // ساخته نشد» می‌شد (۲۵ و ۲۸ دسامبر ۲۰۲۶، Wintun: 0xC0000035). شروع از روی ساعت، تا درفشی که تازه باز شده هم به کارت قبلی نخوره.
        private const string AdapterPrefix = "Derafsh";
        private static int s_adapterNumber = (int)(Environment.TickCount64 / 1000 % 9);
        private static string s_adapter = AdapterPrefix;
        private static bool IsOurs(NetworkInterface n) => n.Name == AdapterPrefix || n.Name.StartsWith(AdapterPrefix + " ", StringComparison.Ordinal);
        private static string NextAdapter()
        {
            var taken = NetworkInterface.GetAllNetworkInterfaces().Select(n => n.Name).ToHashSet();
            for (int i = 0; i < 9; i++)
            {
                s_adapterNumber = s_adapterNumber % 9 + 1;
                s_adapter = s_adapterNumber == 1 ? AdapterPrefix : $"{AdapterPrefix} {s_adapterNumber}";
                if (!taken.Contains(s_adapter)) break;
            }
            return s_adapter;
        }
        private const string Gateway = "172.19.0.1/30";

        public static bool Enabled
        {
            get => Preferences.Default.Get(EnabledKey, false);
            set => Preferences.Default.Set(EnabledKey, value);
        }

        public static bool IsElevated { get; } = CheckElevated();
        public static bool JustElevated => Environment.GetCommandLineArgs().Contains(ElevatedArg);
        // موقع اتصال تونل روشن می‌شه؟ (بدون دسترسی مدیر نه؛ اول درفش با دسترسی مدیر دوباره باز می‌شه)
        public static bool WillRun => Enabled && IsElevated;

        private static readonly object s_lock = new();
        private static Process? s_proc;
        private static int s_gen;
        private static Task? s_stopping;
        private static string s_state = "هنوز وصل نشده";

        private static string CoreDir => XrayProc.WorkDir;
        private static string LogPath => Path.Combine(CoreDir, "tunnel-log.txt");
        private static string XrayLog => Path.Combine(CoreDir, "tunnel-xray.log");
        private static string AccessLog => Path.Combine(CoreDir, "tunnel-access.log");
        // لاگ کامل xray (هر اتصال) فقط وقتی فایل Core/tunnel-debug هست؛ وگرنه فقط هشدارها. tunnel-log.txt همیشه نوشته می‌شه
        private static bool Verbose => File.Exists(Path.Combine(CoreDir, "tunnel-debug"));
        private static string ConfigPath => Path.Combine(CoreDir, "tunnel.json");

        public static bool IsTunnelProcess(int pid) { lock (s_lock) return s_proc is { } p && SafeId(p) == pid; }

        // برای «گزارش مشکل»
        public static string Describe() => !Enabled ? "خاموش" : !IsElevated ? "روشن؛ درفش بدون دسترسی مدیر باز است" : s_state;

        private static bool CheckElevated()
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // درفش با دسترسی مدیر دوباره باز می‌شه (ویندوز می‌پرسه). false: کاربر اجازه نداد یا نشد
        public static bool RestartElevated(bool reconnect)
        {
            string args = reconnect ? $"{ElevatedArg} {SelfUpdate.ReconnectArg}" : ElevatedArg;
            Log($"=== restart as administrator ({args}) ===");
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath) ?? "",
                });
                Log("  started; this (non-admin) Derafsh closes now");
                return true;
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                Log("  the user said no in the Windows prompt (UAC)");
                return false;
            }
            catch (Exception e)
            {
                Log("  failed: " + e.Message);
                return false;
            }
        }

        // DNS اینترنت خود دستگاه (مودم یا اینترنت‌دهنده)، قبل از اینکه تونل روشن بشه. xray‌ها اسم سرورها و سایت‌های مستقیم رو با
        // همین پیدا می‌کنن (ConfigService.OwnDnsServers)؛ وگرنه از DNS ویندوز می‌پرسیدن که توی تونل می‌ره، یعنی از داخل همون
        // اتصالی که هنوز باید به سرورش وصل بشه.
        public static string[] PhysicalDns()
        {
            var found = new List<string>();
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || IsVirtual(n)) continue;
                    var p = n.GetIPProperties();
                    if (!p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
                    foreach (var d in p.DnsAddresses)
                        if (d.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(d) && !InRange(d, "198.18.0.0", 15) && !InRange(d, "172.19.0.0", 30))
                            found.Add(d.ToString());
                }
            }
            catch (Exception e) { Log("physical DNS lookup failed: " + e.Message); }
            var result = found.Distinct().Take(3).ToList();
            if (result.Count == 0) result.AddRange(new[] { "8.8.8.8", "1.1.1.1" });
            return result.ToArray();
        }

        // VPN دیگه‌ای که الان کل اینترنت ویندوز رو می‌بره (تونل PattN، v2rayN، WireGuard، …)؛ null یعنی نیست. اتصال درفش هم از داخل
        // اون رد می‌شه: ۲۸ دسامبر ۲۰۲۶ با تونل روشن PattN همون کانفیگ‌ها ۰ از ۹ وصل شدن، بدونش ۹ از ۹. PPP حساب نیست (مودم ADSL)
        public static string? OtherVpn()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                    n.OperationalStatus == OperationalStatus.Up && !IsOurs(n)
                    && (n.Description + " " + n.Name).ToLowerInvariant() is var d && (d.Contains("wintun") || d.Contains("tap-") || d.Contains("wireguard"))
                    && n.GetIPProperties().GatewayAddresses.Count > 0)?.Name;
            }
            catch { return null; }
        }

        // کارت‌های مجازی (VPNهای دیگه، تونل خود درفش) حساب نیستن
        private static bool IsVirtual(NetworkInterface n)
        {
            if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp) return true;
            string d = (n.Description + " " + n.Name).ToLowerInvariant();
            return IsOurs(n) || d.Contains("wintun") || d.Contains("tap-") || d.Contains("wireguard") || d.Contains("tun") || d.Contains("virtual") || d.Contains("vpn");
        }

        private static bool InRange(IPAddress ip, string network, int bits)
        {
            uint a = ToUint(ip), n = ToUint(IPAddress.Parse(network)), mask = bits == 0 ? 0 : uint.MaxValue << (32 - bits);
            return (a & mask) == (n & mask);
        }
        private static uint ToUint(IPAddress ip) { var b = ip.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }

        // تونل رو روشن می‌کنه و امتحان می‌کنه. null یعنی کار می‌کنه؛ وگرنه متن خطا (تونل هم خاموش شده). exitIp: IP سرور
        // (از داخل اتصال اصلی) برای مقایسه
        public static Task<string?> StartAsync(string? exitIp) => Task.Run(async () =>
        {
            if (s_stopping is { } stopping) await stopping;
            int gen;
            lock (s_lock) gen = ++s_gen;
            var total = Stopwatch.StartNew();
            Log("");
            Log("=================== tunnel start ===================");
            Log($"Derafsh {typeof(Tunnel).Assembly.GetName().Version?.ToString(3)} · {RuntimeInformation.OSDescription} · {RuntimeInformation.OSArchitecture}");
            Log($"admin: {IsElevated} · user: {Environment.UserName} · exe: {Environment.ProcessPath}");
            Log($"xray: {XrayProc.EnginePath} (exists {File.Exists(XrayProc.EnginePath)}) · wintun.dll exists {File.Exists(Path.Combine(CoreDir, "wintun.dll"))}");
            Log($"exit IP of the connection: {exitIp ?? "unknown"} · own DNS for xray: {string.Join(", ", Services.ConfigService.OwnDnsServers ?? Array.Empty<string>())}");
            if (!IsElevated) return Fail(gen, "درفش بدون دسترسی مدیر باز است.");
            if (!File.Exists(Path.Combine(CoreDir, "wintun.dll"))) return Fail(gen, "فایل wintun.dll کنار موتور Xray نیست. درفش را دوباره نصب کنید.");
            LogInterfaces("interfaces before:");
            LogBestRoutes("best route before");
            Log("route table before:\n" + Run("route.exe", "print -4", 5000));

            foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(IsOurs))
                Log($"an earlier adapter is still there: {n.Name} ({n.OperationalStatus})");
            bool secondTry = false;
        again:
            Log("adapter name: " + NextAdapter());

            string config = BuildConfig();
            try { File.WriteAllText(ConfigPath, config); File.Delete(XrayLog); File.Delete(AccessLog); }
            catch (Exception e) { return Fail(gen, "فایل تنظیم تونل نوشته نشد: " + e.Message); }
            Log("config: " + config);

            Process p;
            try
            {
                p = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = XrayProc.EnginePath, Arguments = $"run -c \"{ConfigPath}\"", WorkingDirectory = CoreDir,
                        CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                        CreateNewProcessGroup = true,   // Ctrl+Break فقط به خودش برسه (CloseWithCtrlBreak)
                    },
                };
                int lines = 0;
                DataReceivedEventHandler echo = (_, e) => { if (e.Data is { Length: > 0 } line && Interlocked.Increment(ref lines) <= 200) Log("xray> " + line); };
                p.OutputDataReceived += echo;
                p.ErrorDataReceived += echo;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
            }
            catch (Exception e) { return Fail(gen, "موتور تونل روشن نشد: " + e.Message); }
            lock (s_lock) s_proc = p;
            Log($"tunnel xray started, pid {p.Id}");

            // کارت شبکه بالا بیاد
            NetworkInterface? tun = null;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(15))
            {
                if (gen != s_gen) return Cancelled(p);
                if (p.HasExited)
                {
                    Log($"tunnel xray exited early, code {SafeExit(p)}");
                    LogXrayTail(40);
                    return Fail(gen, "موتور تونل بسته شد. جزئیات در tunnel-log.txt کنار موتور.");
                }
                tun = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == s_adapter && n.OperationalStatus == OperationalStatus.Up
                          && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork));
                if (tun != null) break;
                await Task.Delay(250);
            }
            if (tun == null)
            {
                Log($"adapter {s_adapter} did not come up in 15 s");
                if (!secondTry && gen == s_gen)
                {
                    // یک بار دیگه، با اسم بعدی
                    secondTry = true;
                    lock (s_lock) { if (s_proc != p) return Cancelled(p); s_proc = null; }
                    if (!CloseWithCtrlBreak(p)) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
                    p.Dispose();
                    if (gen != s_gen) return Cancelled(null);
                    goto again;
                }
                LogInterfaces("interfaces now:");
                LogXrayTail(40);
                return Fail(gen, "کارت شبکه‌ی تونل ساخته نشد.");
            }
            int tunIndex = IndexOf(tun);
            Log($"adapter up after {sw.ElapsedMilliseconds} ms: index {tunIndex}, {string.Join(", ", tun.GetIPProperties().UnicastAddresses.Select(a => a.Address))}");

            // مسیر پیش‌فرض ویندوز به کارت تونل برسه
            sw.Restart();
            while (sw.Elapsed < TimeSpan.FromSeconds(5) && BestIndex("1.1.1.1") != tunIndex) await Task.Delay(200);
            Log($"best route to 1.1.1.1 after {sw.ElapsedMilliseconds} ms: {Describe(BestIndex("1.1.1.1"))} (tunnel is {tunIndex})");
            LogBestRoutes("best route after");
            LogInterfaces("interfaces after:");
            Log("route table after:\n" + Run("route.exe", "print -4", 5000));
            if (gen != s_gen) return Cancelled(p);

            // امتحان: curl ویندوز پروکسی رو نمی‌خونه، پس فقط از راه تونل به VPN می‌رسه و باید IP سرور رو ببینه؛ خود درفش
            // (مستقیم) باید IP واقعی رو ببینه
            string? dnsResult = await TimeAsync(async () => string.Join(",", (await Dns.GetHostAddressesAsync("www.google.com")).Select(a => a.ToString())));
            Log("DNS www.google.com through Windows (fake IP 198.18.x expected): " + dnsResult);
            string curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
            string? tunnelIp = null;
            if (File.Exists(curl))
            {
                for (int i = 0; i < 2 && tunnelIp == null; i++)
                {
                    var t = Stopwatch.StartNew();
                    string trace = Run(curl, "-4 -s -m 15 https://www.cloudflare.com/cdn-cgi/trace", 20000);
                    tunnelIp = TraceIp(trace);
                    Log($"curl through the tunnel ({t.ElapsedMilliseconds} ms): {(tunnelIp ?? "no reply: " + trace.Trim())}");
                }
            }
            else Log("curl.exe not found in " + Environment.SystemDirectory);
            string? directIp = null;
            try
            {
                using var direct = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
                directIp = TraceIp(await direct.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace"));
            }
            catch (Exception e) { Log("Derafsh direct request failed: " + e.Message); }
            Log($"Derafsh's own direct request: {directIp ?? "no reply"} (should be the real IP, not the server's)");
            if (gen != s_gen) return Cancelled(p);

            // IP سرور، یا هر IPای جز IP واقعی (بعضی سرورها برای هر اتصال از IP دیگه‌ای بیرون می‌رن)
            bool viaVpn = tunnelIp != null && (tunnelIp == exitIp || (directIp != null && tunnelIp != directIp));
            if (tunnelIp == null && !File.Exists(curl)) viaVpn = true;   // امتحان نشد؛ تونل بالاست
            if (!viaVpn)
            {
                Log($"RESULT: NOT WORKING (tunnel {tunnelIp ?? "no reply"}, server {exitIp ?? "?"}, direct {directIp ?? "?"}) after {total.ElapsedMilliseconds} ms");
                LogAccessSummary();
                LogXrayTail(40);
                Stop("self-test failed");
                s_state = tunnelIp == null ? "روشن نشد: از داخل تونل جوابی نیامد" : "روشن نشد: ترافیک تونل از VPN نرفت";
                return tunnelIp == null
                    ? "حالت تونل روشن نشد: از داخل تونل اینترنت باز نشد. مرورگرها مثل قبل از VPN می‌روند."
                    : "حالت تونل روشن نشد: ترافیک تونل از VPN نرفت. مرورگرها مثل قبل از VPN می‌روند.";
            }
            Log($"RESULT: TUNNEL OK (tunnel {tunnelIp}, server {exitIp ?? "?"}, direct {directIp ?? "?"}) after {total.ElapsedMilliseconds} ms");
            s_state = "روشن، کار می‌کند";
            return null;
        });

        private static string? Fail(int gen, string message)
        {
            Log("RESULT: FAILED: " + message);
            s_state = "روشن نشد: " + message;
            if (gen == s_gen) Stop("start failed");
            return "حالت تونل روشن نشد: " + message + " مرورگرها مثل قبل از VPN می‌روند.";
        }

        // وسط روشن شدن قطع شد: اگه پروسه‌ی همین بار هنوز مونده، بسته بشه
        private static string? Cancelled(Process? p)
        {
            Log("start cancelled (disconnected meanwhile)");
            bool mine;
            lock (s_lock) mine = p != null && s_proc == p;
            if (mine) Stop("cancelled");
            return null;
        }

        // قطع اتصال: در پس‌زمینه (صفحه منتظر نمی‌مونه)
        public static void StopSoon(string why)
        {
            lock (s_lock)
            {
                s_gen++;
                if (s_proc == null) return;
                var previous = s_stopping ?? Task.CompletedTask;
                s_stopping = previous.ContinueWith(_ => Stop(why));
            }
        }

        // xray تونل با Ctrl+Break بسته می‌شه تا خودش مسیرها و فیلترهای ویندوز رو برداره؛ اگه نشد، Kill (ویندوز کارت شبکه رو با بسته
        // شدن پروسه برمی‌داره)
        public static void Stop(string why)
        {
            Process? p;
            lock (s_lock) { s_gen++; p = s_proc; s_proc = null; }
            if (p == null) return;
            Log($"=== tunnel stop ({why}) ===");
            try
            {
                if (!p.HasExited)
                {
                    bool graceful = CloseWithCtrlBreak(p);
                    if (!graceful) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
                    Log(graceful ? "tunnel xray closed with Ctrl+Break" : "tunnel xray did not close with Ctrl+Break; killed");
                }
                else Log($"tunnel xray had already exited, code {SafeExit(p)}");
            }
            catch (Exception e) { Log("stop: " + e.Message); }
            p.Dispose();
            try
            {
                Thread.Sleep(500);
                var left = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == s_adapter);
                Log(left == null ? "adapter removed" : $"WARNING: adapter still present ({left.OperationalStatus})");
                Log($"best route to 1.1.1.1 now: {Describe(BestIndex("1.1.1.1"))}");
                LogAccessSummary();
                LogXrayTail(25);
            }
            catch { }
            if (s_state == "روشن، کار می‌کند") s_state = "خاموش شد (قطع اتصال)";
        }

        // صبر برای قطع در پس‌زمینه، بعد بستن هر چی مونده (بسته شدن درفش)
        public static void StopNow(string why)
        {
            try { s_stopping?.Wait(8000); } catch { }
            Stop(why);
        }

        // Ctrl+Break، نه Ctrl+C: xray‌ای که درفش (برنامه‌ی بدون کنسول) روشن کرده Ctrl+C رو نمی‌گیره، ولی Ctrl+Break رو مثل
        // Ctrl+C می‌فهمه و تمیز بسته می‌شه (تست ۱۴ دسامبر: حدود ۲۰ میلی‌ثانیه، کد خروج ۰). xray توی گروه پروسه‌ی جدای خودشه و رویداد
        // فقط به همون گروه فرستاده می‌شه. تا ۱.۱۸ به کل کنسول می‌رفت (گروه ۰)، یعنی به خود درفش هم، و درفش گاهی با «قطع اتصال»
        // بی‌صدا بسته می‌شد (دو بار، ۲۵ دسامبر ۲۰۲۶). گیرنده فقط برای احتیاط مونده.
        private delegate bool ConsoleHandler(uint ctrlType);
        private static readonly ConsoleHandler s_swallow = _ => true;
        private static readonly object s_console = new();
        private static bool CloseWithCtrlBreak(Process p)
        {
            lock (s_console)
            {
                bool handler = false;
                try
                {
                    if (!AttachConsole((uint)p.Id)) { Log("AttachConsole failed: " + Marshal.GetLastWin32Error()); return false; }
                    handler = SetConsoleCtrlHandler(s_swallow, true);
                    if (!handler) { Log("SetConsoleCtrlHandler failed: " + Marshal.GetLastWin32Error()); FreeConsole(); return false; }
                    bool sent = GenerateConsoleCtrlEvent(1, (uint)p.Id);   // CTRL_BREAK_EVENT
                    FreeConsole();
                    bool exited = sent && p.WaitForExit(5000);
                    Thread.Sleep(300);
                    return exited;
                }
                catch (Exception e) { Log("Ctrl+Break: " + e.Message); return false; }
                finally { if (handler) SetConsoleCtrlHandler(s_swallow, false); }
            }
        }

        private static string BuildConfig()
        {
            string Slash(string path) => path.Replace('\\', '/');
            string self = Environment.ProcessPath ?? "";
            // اسم برنامه بدون «.exe» (یا مسیر کامل با «/»)؛ xray همه‌ی xray‌ها رو از اسمشون می‌شناسه (اتصال اصلی، تست‌ها)
            var direct = new JsonArray("xray", Slash(XrayProc.EnginePath));
            if (self.Length > 0) { direct.Add(Path.GetFileNameWithoutExtension(self)); direct.Add(Slash(self)); }
            var config = new JsonObject
            {
                ["log"] = Verbose ? new JsonObject { ["loglevel"] = "info", ["error"] = XrayLog, ["access"] = AccessLog } : new JsonObject { ["loglevel"] = "warning", ["error"] = XrayLog },
                ["inbounds"] = new JsonArray(new JsonObject
                {
                    ["tag"] = "tun",
                    ["protocol"] = "tun",
                    ["settings"] = new JsonObject
                    {
                        ["name"] = s_adapter,
                        ["mtu"] = 1500,
                        ["gateway"] = new JsonArray(Gateway),
                        ["dns"] = new JsonArray("1.1.1.1"),
                        ["autoSystemRoutingTable"] = new JsonArray("0.0.0.0/0"),
                        ["autoOutboundsInterface"] = "auto",
                        // The TUN routes IPv4 only. Keep local IPv6, block public IPv6 outside it.
                        ["autoSystemWfpBlockLeak"] = new JsonArray("dns", "[::/0]:allexceptlan"),
                    },
                    // IP ساختگی برمی‌گرده به اسم سایت، پیش از مسیریابی؛ از روی همون اسم (نه محتوای اتصال)، پس بی‌معطلی
                    ["sniffing"] = new JsonObject { ["enabled"] = true, ["destOverride"] = new JsonArray("fakedns"), ["metadataOnly"] = true },
                }),
                // DNS برنامه‌ها: IP ساختگی (FakeDNS)، فوری. اسم سایت به اتصال اصلی می‌رسه و خود سرور پیداش می‌کنه، مثل مرورگرها
                // از راه پروکسی ویندوز. تست دوم با DoH از داخل VPN: هر اسم تازه ۰٫۵ تا ۴ ثانیه
                ["fakedns"] = new JsonArray(new JsonObject { ["ipPool"] = "198.18.0.0/15", ["poolSize"] = 65535 }),
                ["dns"] = new JsonObject { ["servers"] = new JsonArray("fakedns"), ["queryStrategy"] = "UseIPv4" },
                ["outbounds"] = new JsonArray(
                    new JsonObject { ["tag"] = "derafsh", ["protocol"] = "socks", ["settings"] = new JsonObject { ["address"] = "127.0.0.1", ["port"] = XrayProc.SessionPort } },
                    new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" },
                    new JsonObject { ["tag"] = "dns-out", ["protocol"] = "dns" },
                    new JsonObject { ["tag"] = "block", ["protocol"] = "blackhole" }),
                ["routing"] = new JsonObject
                {
                    ["domainStrategy"] = "AsIs",
                    ["rules"] = new JsonArray(
                        new JsonObject { ["inboundTag"] = new JsonArray("tun"), ["process"] = direct, ["outboundTag"] = "direct" },
                        new JsonObject { ["inboundTag"] = new JsonArray("tun"), ["network"] = "udp", ["port"] = "53", ["outboundTag"] = "dns-out" },
                        new JsonObject { ["ip"] = new JsonArray("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "224.0.0.0/4", "255.255.255.255/32", "fc00::/7", "fe80::/10", "ff00::/8"), ["outboundTag"] = "direct" },
                        new JsonObject { ["network"] = "udp", ["port"] = "443", ["outboundTag"] = "block" },
                        new JsonObject { ["inboundTag"] = new JsonArray("tun"), ["outboundTag"] = "derafsh" }),
                },
            };
            return config.ToJsonString();
        }

        // ---------- لاگ ----------
        private static readonly object s_log = new();
        private static bool s_logRotated;
        public static void Log(string line)
        {
            lock (s_log)
            {
                try
                {
                    Directory.CreateDirectory(CoreDir);
                    if (!s_logRotated)
                    {
                        s_logRotated = true;
                        var info = new FileInfo(LogPath);
                        if (info.Exists && info.Length > 2_000_000) File.Move(LogPath, Path.ChangeExtension(LogPath, ".old.txt"), true);
                    }
                    File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {line}{Environment.NewLine}");
                }
                catch { }
            }
        }

        private static void LogInterfaces(string title)
        {
            Log(title);
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.OperationalStatus != OperationalStatus.Up) continue;
                    var p = n.GetIPProperties();
                    Log($"  [{IndexOf(n)}] {n.Name} | {n.Description} | {n.NetworkInterfaceType} | ip {string.Join(",", p.UnicastAddresses.Select(a => a.Address))}"
                        + $" | gw {string.Join(",", p.GatewayAddresses.Select(g => g.Address))} | dns {string.Join(",", p.DnsAddresses)}");
                }
            }
            catch (Exception e) { Log("  interfaces: " + e.Message); }
        }

        private static void LogBestRoutes(string title)
        {
            foreach (var ip in new[] { "1.1.1.1", "8.8.8.8", "104.16.0.1" })
                Log($"{title} to {ip}: {Describe(BestIndex(ip))}");
        }

        private static void LogXrayTail(int lines)
        {
            try
            {
                if (!File.Exists(XrayLog)) { Log("(tunnel-xray.log missing)"); return; }
                var all = ReadShared(XrayLog).Split('\n');
                Log($"last lines of tunnel-xray.log ({all.Length} lines):");
                foreach (var l in all.TakeLast(lines)) if (l.Trim().Length > 0) Log("  " + l.TrimEnd());
            }
            catch (Exception e) { Log("xray log: " + e.Message); }
        }

        // چندتا اتصال از کدوم راه رفتن (مستقیم، VPN، DNS، بسته)، و چندتا نمونه از xray‌ها (باید مستقیم باشن)
        private static void LogAccessSummary()
        {
            try
            {
                if (!Verbose || !File.Exists(AccessLog)) return;
                var all = ReadShared(AccessLog).Split('\n').Where(l => l.Contains("accepted")).ToList();
                int Count(string tag) => all.Count(l => l.Contains("-> " + tag + "]"));
                Log($"access log: {all.Count} connections · derafsh {Count("derafsh")} · direct {Count("direct")} · dns-out {Count("dns-out")} · block {Count("block")}");
                foreach (var l in all.Where(l => l.Contains("-> direct]")).Take(8)) Log("  direct: " + l.Trim());
                foreach (var l in all.Where(l => l.Contains("-> derafsh]")).Take(8)) Log("  vpn: " + l.Trim());
            }
            catch (Exception e) { Log("access log: " + e.Message); }
        }

        private static string ReadShared(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            return reader.ReadToEnd();
        }

        private static async Task<string> TimeAsync(Func<Task<string>> work)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var task = work();
                if (await Task.WhenAny(task, Task.Delay(10000)) != task) return "timeout after 10 s";
                return $"{await task} ({sw.ElapsedMilliseconds} ms)";
            }
            catch (Exception e) { return $"failed after {sw.ElapsedMilliseconds} ms: {e.Message}"; }
        }

        private static string? TraceIp(string trace) =>
            trace.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("ip="))?[3..];

        private static string Run(string file, string args, int timeoutMs)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(file, args)
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                })!;
                var output = p.StandardOutput.ReadToEndAsync();
                var error = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return "(timeout)"; }
                return output.Result + error.Result;
            }
            catch (Exception e) { return $"({file} failed: {e.Message})"; }
        }

        private static int IndexOf(NetworkInterface n)
        {
            try { return n.GetIPProperties().GetIPv4Properties()?.Index ?? -1; } catch { return -1; }
        }

        private static int BestIndex(string ip)
        {
            try { return GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(ip).GetAddressBytes(), 0), out uint index) == 0 ? (int)index : -1; }
            catch { return -1; }
        }

        private static string Describe(int index)
        {
            if (index < 0) return "none";
            try
            {
                var n = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => IndexOf(x) == index);
                return n == null ? $"index {index}" : $"[{index}] {n.Name} ({n.Description})";
            }
            catch { return $"index {index}"; }
        }

        private static int SafeId(Process p) { try { return p.Id; } catch { return -1; } }
        private static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch { return "?"; } }

        [DllImport("iphlpapi.dll")] private static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint processId);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FreeConsole();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleCtrlHandler(ConsoleHandler handler, bool add);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroupId);
    }
}
