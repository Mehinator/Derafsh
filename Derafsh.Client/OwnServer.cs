using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Derafsh.Client
{
    // «سرور شخصی من»: ساختن یک Worker در حساب کلودفلر خود کاربر، با API رسمی کلودفلر. کاربر فقط توکن رو از صفحه‌ای که از قبل پر
    // شده کپی می‌کنه؛ توکن فقط به api.cloudflare.com می‌ره، ذخیره نمی‌شه و توی هیچ لاگ یا پیامی نمی‌آد.
    // کد سرور: Resources/Raw/own_server.js (از TCB، مجوز MIT؛ THIRD_PARTY_NOTICES.md).
    public sealed record OwnServerInfo(string Name, string Id, string Password, string Host)
    {
        // اسم Worker خنثی و تصادفی: چیزی از درفش یا VPN توش نیست
        public static OwnServerInfo New() => new($"notes-{OwnServer.RandomName(6)}", Guid.NewGuid().ToString(), OwnServer.RandomName(24), "");
        public string Link => $"vless://{Id}@{Host}:443?encryption=none&type=ws&security=tls&sni={Host}&host={Host}&fp=chrome&path=%2F#{Uri.EscapeDataString("سرور من")}";
    }

    public enum OwnServerError { BadToken, EmailNotVerified, NoAccount, Network, Other }

    public sealed class OwnServerException(OwnServerError kind, string detail = "") : Exception(detail)
    {
        public OwnServerError Kind { get; } = kind;
    }

    public static class OwnServer
    {
        public const string EmailUrl = "https://atomicmail.io";   // ایمیل رایگان جدا، برای کسی که ایمیل اصلی‌اش را نمی‌دهد
        public const string SignUpUrl = "https://dash.cloudflare.com/sign-up";
        private const string Api = "https://api.cloudflare.com/client/v4";

        // صفحه‌ی ساخت توکن با تنها دسترسی لازم (ساختن Worker) از قبل انتخاب شده
        // https://developers.cloudflare.com/fundamentals/api/how-to/account-owned-token-template/
        public static string TokenUrl =>
            "https://dash.cloudflare.com/profile/api-tokens?permissionGroupKeys=" +
            Uri.EscapeDataString("[{\"key\":\"workers_scripts\",\"type\":\"edit\"}]") + "&accountId=*&zoneId=all&name=notes";

        // متن کلیپ‌بورد توکنه؟ (یه کلمه‌ی بلند؛ لینک، UUID و متن معمولی نه)
        public static string? TokenIn(string? text)
        {
            text = text?.Trim() ?? "";
            return Regex.IsMatch(text, "^[A-Za-z0-9_-]{38,200}$") ? text : null;
        }

        public static string RandomName(int length) => RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", length);

        // همون رمزگذاری TCB (XOR 75): رمز به شکل متن ساده توی کد دیده نمی‌شه
        public static string Fill(string template, OwnServerInfo server) =>
            template.Replace("__TOKEN__", Codes(server.Id)).Replace("__PASSWORD__", Codes(server.Password));
        private static string Codes(string text) => "[" + string.Join(",", text.Select(c => c ^ 75)) + "]";

        // می‌سازه (یا همون Worker قبلی رو تازه می‌کنه) و آدرسش رو برمی‌گردونه.
        // pickAccount: توکن به چند حساب می‌رسه؛ شماره‌ی انتخاب کاربر، منفی یعنی لغو
        public static async Task<OwnServerInfo> CreateAsync(HttpClient client, string token, string template, OwnServerInfo server,
                                                            Func<IReadOnlyList<string>, Task<int>> pickAccount, CancellationToken cancel)
        {
            var accounts = (await SendAsync(client, token, HttpMethod.Get, "/accounts?per_page=50", null, cancel)).EnumerateArray()
                .Select(a => (id: a.GetProperty("id").GetString()!, name: a.GetProperty("name").GetString() ?? "")).ToList();
            if (accounts.Count == 0) throw new OwnServerException(OwnServerError.NoAccount);
            int chosen = accounts.Count == 1 ? 0 : await pickAccount(accounts.Select(a => a.name).ToList());
            if (chosen < 0) throw new OperationCanceledException();
            string account = "/accounts/" + accounts[chosen].id + "/workers";

            string subdomain = await SubdomainAsync(client, token, account, cancel);
            string script = account + "/scripts/" + server.Name;
            var form = new MultipartFormDataContent
            {
                Part("metadata", "{\"main_module\":\"worker.js\",\"compatibility_date\":\"2026-11-01\",\"bindings\":[]}", "application/json"),
                Part("worker.js", Fill(template, server), "application/javascript+module", file: true),
            };
            await SendAsync(client, token, HttpMethod.Put, script, form, cancel);
            await SendAsync(client, token, HttpMethod.Post, script + "/subdomain", Json(new { enabled = true, previews_enabled = false }), cancel);
            return server with { Host = $"{server.Name}.{subdomain}.workers.dev" };
        }

        // آدرس workers.dev حساب؛ حساب تازه هنوز نداره و یکی تصادفی می‌گیره
        private static async Task<string> SubdomainAsync(HttpClient client, string token, string account, CancellationToken cancel)
        {
            try
            {
                var found = await SendAsync(client, token, HttpMethod.Get, account + "/subdomain", null, cancel);
                if (Subdomain(found) is { Length: > 0 } name) return name;
            }
            catch (OwnServerException e) when (e.Kind == OwnServerError.Other && e.Message.StartsWith("10007")) { }
            return Subdomain(await SendAsync(client, token, HttpMethod.Put, account + "/subdomain", Json(new { subdomain = RandomName(10) }), cancel))
                   ?? throw new OwnServerException(OwnServerError.Other, "subdomain");
        }

        private static string? Subdomain(JsonElement result) =>
            result.ValueKind == JsonValueKind.Object && result.TryGetProperty("subdomain", out var s) ? s.GetString() : null;

        private static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
        private static StringContent Part(string name, string text, string type, bool file = false)
        {
            var part = new StringContent(text, Encoding.UTF8);
            part.Headers.ContentType = new MediaTypeHeaderValue(type);
            part.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = $"\"{name}\"", FileName = file ? $"\"{name}\"" : null };
            return part;
        }

        private static async Task<JsonElement> SendAsync(HttpClient client, string token, HttpMethod method, string path, HttpContent? body, CancellationToken cancel)
        {
            using var request = new HttpRequestMessage(method, Api + path) { Content = body };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            int status;
            string text;
            try
            {
                using var response = await client.SendAsync(request, cancel);
                status = (int)response.StatusCode;
                text = await response.Content.ReadAsStringAsync(cancel);
            }
            catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !cancel.IsCancellationRequested))
            {
                throw new OwnServerException(OwnServerError.Network);
            }

            JsonElement root;
            try { root = JsonDocument.Parse(text).RootElement; }
            catch (JsonException) { throw new OwnServerException(OwnServerError.Network); }   // صفحه‌ی فیلتر یا خطای میانی، نه جواب کلودفلر
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)
                return root.TryGetProperty("result", out var result) ? result : default;

            int code = 0;
            string message = "";
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            {
                var first = errors[0];
                if (first.TryGetProperty("code", out var c) && c.TryGetInt32(out int n)) code = n;
                if (first.TryGetProperty("message", out var m)) message = m.GetString() ?? "";
            }
            if (code == 10034 || message.Contains("verify your email", StringComparison.OrdinalIgnoreCase)) throw new OwnServerException(OwnServerError.EmailNotVerified);
            if (status is 401 or 403 || code is 1000 or 6003 or 6111 or 9109 or 10000) throw new OwnServerException(OwnServerError.BadToken);
            throw new OwnServerException(OwnServerError.Other, $"{(code != 0 ? code : status)} {message}".Trim());
        }
    }
}
