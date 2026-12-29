using Derafsh.Client;

// Links pasted by the user: names, IPv6, several at once, and text around them
static class LinkTests
{
    public static void Run(Action<bool, string> check)
    {
        const string A = "vless://11111111-1111-1111-1111-111111111111@example.com:443?type=ws&security=tls&path=%2Fa";
        List<string> Find(string s) => LinkText.FromPaste(s, out _);
        string Name(string link) => Uri.UnescapeDataString(new Uri(link).Fragment.TrimStart('#'));

        check(Find(A).SequenceEqual(new[] { A }), "a link without a name stays as it is");
        check(Find(A + "#Berlin%201").Single() == A + "#Berlin%201", "an encoded name stays as it is");
        check(Name(Find(A + "#🇩🇪 آلمان ۱ (S104)").Single()) == "🇩🇪 آلمان ۱ (S104)", "a raw Persian name with a flag, spaces and brackets");
        check(Find(A + "#🇩🇪 x\r\n" + A + "2#y").Count == 2, "two lines, two links");
        check(Find(A + "#one " + A + "2#two") is { Count: 2 } two && Name(two[0]) == "one", "two links on one line");
        check(Find(A + "#n\n" + A + "#n").Count == 1, "the same link twice is added once");
        check(Find("سلام (" + A + ") امتحان کن").Single() == A, "brackets around a link are not part of it");
        string six = "vless://11111111-1111-1111-1111-111111111111@[2001:db8::1]:8443?security=tls#six";
        check(Find(six).Single() == six && LinkText.Links.Match(six).Value == six && new Uri(six).Port == 8443, "an IPv6 address");
        check(LinkText.Links.Match("[" + A + "]").Value == A, "square brackets around a link");
        check(Find("hy2://pw@example.com:443?sni=a.com#h").Single() == "hysteria2://pw@example.com:443?sni=a.com#h", "hy2 is hysteria2");
        check(Find("hysteria://example.com:443?auth=x").Count == 0, "hysteria 1 is refused");
        check(Find("wss://example.com/socket").Count == 0 && !LinkText.Links.IsMatch("wss://example.com/x"), "wss is not a Shadowsocks link");
        check(Find("vmess://eyJhZGQiOiJhIn0=").Single() == "vmess://eyJhZGQiOiJhIn0=", "a vmess link");
        check(Find("ss://YWVzOnB3@1.2.3.4:8388#ss").Count == 1, "a Shadowsocks link");
        foreach (var l in Find(A + "#🇩🇪 (S104)\n" + six + "\n" + A))
            check(LinkText.Trim(LinkText.Links.Match(l).Value) == l, "a pasted link reads back the same from the list file");
        LinkText.FromPaste(A + "#https://t.me/x\nhttps://panel.example.com/sub/abc", out string rest);
        check(rest.Contains("https://panel.example.com/sub/abc") && !rest.Contains("t.me"), "a subscription address is left, an address in a name is not");
    }
}
