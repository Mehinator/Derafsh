using System.Net;
using System.Text;
using Derafsh.Client;

// Fake Cloudflare API: the own-server page must work without a real account or token.
sealed class FakeCloudflare : HttpMessageHandler
{
    public List<string> Calls = new();
    public string Upload = "", Accounts = "[{\"id\":\"a1\",\"name\":\"One\"}]", Reply = "";
    public string? Subdomain;
    public int FailStatus;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken token)
    {
        string path = r.RequestUri!.AbsolutePath.Replace("/client/v4", "");
        Calls.Add(r.Method + " " + path);
        if (r.RequestUri.Host != "api.cloudflare.com" || r.Headers.Authorization?.ToString() != "Bearer " + OwnServerTests.Token) throw new Exception("token sent wrongly");
        string body = r.Content == null ? "" : await r.Content.ReadAsStringAsync(token);
        if (FailStatus != 0) return Text(FailStatus, Reply);
        if (path == "/accounts") return Ok(Accounts);
        if (path.EndsWith("/workers/subdomain"))
        {
            if (r.Method == HttpMethod.Put) Subdomain = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("subdomain").GetString();
            return Subdomain == null ? Text(404, "{\"success\":false,\"errors\":[{\"code\":10007,\"message\":\"none\"}]}") : Ok("{\"subdomain\":\"" + Subdomain + "\"}");
        }
        if (r.Method == HttpMethod.Put) Upload = body;
        return Ok("{}");
    }
    private static HttpResponseMessage Ok(string result) => Text(200, "{\"success\":true,\"errors\":[],\"result\":" + result + "}");
    private static HttpResponseMessage Text(int status, string text) => new((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8) };
}

static class OwnServerTests
{
    public const string Token = "test_0123456789abcdefghijABCDEFGHIJ0123456789";

    public static async Task RunAsync(Action<bool, string> check, string template)
    {
        check(OwnServer.TokenIn(" " + Token + "\n") == Token, "token found in clipboard text");
        check(OwnServer.TokenIn(Guid.NewGuid().ToString()) == null && OwnServer.TokenIn("https://example.com/" + Token) == null && OwnServer.TokenIn(null) == null, "other text is not a token");
        check(Uri.UnescapeDataString(OwnServer.TokenUrl).Contains("[{\"key\":\"workers_scripts\",\"type\":\"edit\"}]"), "token page asks for one permission");

        static Task<int> First(IReadOnlyList<string> _) => Task.FromResult(0);
        Task<OwnServerInfo> Create(FakeCloudflare api, OwnServerInfo s, Func<IReadOnlyList<string>, Task<int>>? pick = null) =>
            OwnServer.CreateAsync(new HttpClient(api), Token, template, s, pick ?? First, default);
        async Task<OwnServerError?> Error(FakeCloudflare api)
        {
            try { await Create(api, OwnServerInfo.New()); return null; }
            catch (OwnServerException e) { return e.Kind; }
        }

        var api = new FakeCloudflare();
        var info = OwnServerInfo.New();
        var made = await Create(api, info);
        check(made.Host == $"{info.Name}.{api.Subdomain}.workers.dev", "new account gets an address");
        check(string.Join("|", api.Calls) == $"GET /accounts|GET /accounts/a1/workers/subdomain|PUT /accounts/a1/workers/subdomain|PUT /accounts/a1/workers/scripts/{info.Name}|POST /accounts/a1/workers/scripts/{info.Name}/subdomain", "calls in order");
        check(api.Upload.Contains("name=\"metadata\"") && api.Upload.Contains("name=\"worker.js\"; filename=\"worker.js\"") && api.Upload.Contains("application/javascript+module"), "upload format");
        check(!api.Upload.Contains("__TOKEN__") && !api.Upload.Contains("__PASSWORD__") && !api.Upload.Contains(info.Id), "secrets filled in, not in plain text");
        check(made.Link.StartsWith($"vless://{info.Id}@{made.Host}:443?") && Uri.TryCreate(made.Link, UriKind.Absolute, out _), "link");
        string old = api.Subdomain!;
        check((await Create(api, info)).Link == made.Link && api.Subdomain == old, "building again keeps the same link");

        var two = new FakeCloudflare { Accounts = "[{\"id\":\"a1\",\"name\":\"One\"},{\"id\":\"b2\",\"name\":\"Two\"}]", Subdomain = "mine" };
        await Create(two, info, _ => Task.FromResult(1));
        check(two.Calls[^1].Contains("/accounts/b2/"), "chosen account used");
        bool cancelled = false;
        try { await Create(two, info, _ => Task.FromResult(-1)); } catch (OperationCanceledException) { cancelled = true; }
        check(cancelled, "account choice cancelled");

        check(await Error(new() { Accounts = "[]" }) == OwnServerError.NoAccount, "no account");
        check(await Error(new() { FailStatus = 403, Reply = "{\"success\":false,\"errors\":[{\"code\":9109,\"message\":\"Invalid access token\"}]}" }) == OwnServerError.BadToken, "bad token");
        check(await Error(new() { FailStatus = 403, Reply = "{\"success\":false,\"errors\":[{\"code\":10034,\"message\":\"verify your email\"}]}" }) == OwnServerError.EmailNotVerified, "email not verified");
        check(await Error(new() { FailStatus = 403, Reply = "<html>blocked</html>" }) == OwnServerError.Network, "filter page is a network problem");
        check(await Error(new() { FailStatus = 500, Reply = "{\"success\":false,\"errors\":[{\"code\":1,\"message\":\"x\"}]}" }) == OwnServerError.Other, "other error");
        if (Environment.GetEnvironmentVariable("OWN_SERVER_OUT") is { } path) File.WriteAllText(path, OwnServer.Fill(template, info));
    }
}
