using System.Text.Json;
using Derafsh.Client;

// Test versions: which release the app offers, and what the fuller log of a test version leaves out
static class BetaTests
{
    public static void Run(Action<bool, string> check)
    {
        AppVersion V(string s) => AppVersion.TryParse(s, out var v) ? v : throw new Exception(s);
        check(V("v1.19.0-beta.2").CompareTo(V("v1.19.0-beta.1")) > 0, "beta 2 is newer than beta 1");
        check(V("v1.19.0-beta.10").CompareTo(V("v1.19.0-beta.9")) > 0, "beta 10 is newer than beta 9");
        check(V("v1.19.0").CompareTo(V("v1.19.0-beta.9")) > 0, "the final version is newer than its betas");
        check(V("v1.19.0-beta.1").CompareTo(V("v1.18.0")) > 0, "a beta is newer than the version before");
        check(V("v1.18.0").CompareTo(V("1.18.0")) == 0, "the v does not matter");
        check(AppVersion.FromAssembly(new Version(1, 19, 0, 2)) == V("v1.19.0-beta.2"), "assembly version 1.19.0.2 is beta 2");
        check(AppVersion.FromAssembly(new Version(1, 19, 0, 0)) == V("v1.19.0"), "assembly version 1.19.0.0 is final");
        foreach (var bad in new[] { "", "latest", "v1.19.0-beta", "v1.19.0-beta.0", "v1.19.0-beta.x", "v1.19.0-rc.1", "v1.19.0-beta.1-beta.2" })
            check(!AppVersion.TryParse(bad, out _), $"tag '{bad}' is refused");

        string Newest(string json) { using var d = JsonDocument.Parse(json); return AppVersion.Newest(d.RootElement, out _) is { } r ? r.GetProperty("tag_name").GetString()! : ""; }
        check(Newest("""{"tag_name":"v1.18.0"}""") == "v1.18.0", "a single release (releases/latest)");
        check(Newest("""[{"tag_name":"v1.18.0"},{"tag_name":"v1.19.0-beta.2","prerelease":true},{"tag_name":"v1.19.0-beta.1","prerelease":true}]""") == "v1.19.0-beta.2", "the newest beta in the list");
        check(Newest("""[{"tag_name":"v1.19.0-beta.2"},{"tag_name":"v1.19.0"}]""") == "v1.19.0", "the final version wins over its beta");
        check(Newest("""[{"tag_name":"v1.20.0","draft":true},{"tag_name":"v1.18.0"},{"tag_name":"configs"}]""") == "v1.18.0", "drafts and other tags are skipped");
        check(Newest("[]") == "", "an empty list");

        string dirty = "HttpRequestException: No such host is known. (my-name.workers.dev:443)\r\n   at X vless://abc@1.2.3.4:443?x=1#n\n 104.16.1.2:443 [2606:4700::1111]:443 2606:4700:4408::ac40:9bd1 C:\\Users\\Someone\\file.txt";
        string clean = DebugLog.Clean(dirty);
        foreach (var secret in new[] { "my-name", "vless", "1.2.3.4", "104.16", "2606", "ac40", "Someone", "\n" })
            check(!clean.Contains(secret), $"'{secret.Trim()}' is left out of the log: {clean}");
        check(clean.Contains("HttpRequestException: No such host is known."), "the error itself stays: " + clean);
        check(DebugLog.Clean("پیام: وصل شد به Frankfurt در 12:30:45، نسخه 1.18.0") == "پیام: وصل شد به Frankfurt در 12:30:45، نسخه 1.18.0", "ordinary text is untouched");
        check(DebugLog.Clean("System.Net.Http.HttpRequestException at System.IO.File") == "System.Net.Http.HttpRequestException at System.IO.File", "type names stay");
        check(DebugLog.Tail(new[] { "aaaa", "bbbb", "cccc" }, 10) is ["bbbb", "cccc"], "the newest lines that fit");
        check(!DebugLog.On, "no fuller log outside a test version");
    }
}
