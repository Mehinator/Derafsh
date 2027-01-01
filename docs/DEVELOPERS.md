# Derafsh for developers

[Back to the front page](../README.md)

## How it works

**Derafsh** collects free V2Ray/Xray configs from public Telegram channels and public GitHub lists every 2 hours, (plus channels people suggest to the bot [@DERAFSH_VPN_bot](https://t.me/DERAFSH_VPN_bot): a suggested channel joins the sources when at least 5 of its recent configs pass the test), and tests each one with Xray (through the app's own config builder, [`tools/ConfigTester`](../tools/ConfigTester)) so dead ones never reach the list (GitHub Actions + [`collector.py`](../collector.py)). The test also finds the country and city each config comes out in (configs are named like "🇩🇪 Berlin"), and the best 500 are kept. The ranking puts speed first, then TLS or REALITY over plain, then how many runs in a row a config kept working, then closeness to Iran. Every city keeps a few servers, and no server gets more than two entries.

The app (in Persian) connects with one button. It tests the configs on the network you're on (ping and download speed, remembering per network which servers worked) and picks the fastest one that answers. You can limit it to a country or a city, or to servers that open Gemini. While connected, a guard inside the VPN service keeps a few tested spares. When your apps send but nothing comes back, or a running download stops, it checks the connection at once. If the server is dead, it tests 8 others at a time and moves to the first that answers, walking the whole list if it has to. A clean Cloudflare IP can be set: configs that go through Cloudflare (ws, xhttp, grpc, httpupgrade; not Reality) then connect to that IP and keep their SNI and Host, for networks that block the usual Cloudflare addresses. A server you pick by hand is never switched by the guard. On Android, Hamrah-e Aval (MCI) users reach TLS servers behind Cloudflare through an address that network leaves open. The app can also build a personal server on your own free Cloudflare account (Cloudflare's terms forbid VPN use, so use a separate account). The TLS ClientHello to the server can be sent in small, paced fragments (a setting, off by default because some mobile networks block every fragmented connection), and "switch server" is also a button in the Android notification. Iranian sites (.ir, Iranian IPs) go direct, and on Android you choose which apps use the VPN (all except some, or only some); Iranian and banking apps are left out automatically. A second screen lists the servers (online, personal, and lists you save under your own names) for testing and choosing by hand; your own configs or subscription links can be added from any list. On Windows the app runs once (starting it again brings back the open window) and connects through the system proxy (HTTP, so browsers don't resolve site names through Iran's DNS); on Android it is a VPN. News and releases: [t.me/DERAFSHVPN](https://t.me/DERAFSHVPN).

- **Protocols:** VLESS (TCP, WebSocket, gRPC, XHTTP, HTTPUpgrade; TLS, REALITY), VMess, Shadowsocks, Trojan, Hysteria2 — on **Xray-core** (the patterniha fork). Configs the engine can't start, or that don't really download, are dropped by the collector.

## Build from source

Requirements: Windows 10 1809+, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) with the MAUI Windows workload (`dotnet workload install maui-windows`), or Visual Studio with the .NET MAUI workload.

```powershell
# run from source
dotnet build Derafsh.Client -c Debug
# self-contained release folder (what the release zip contains)
dotnet publish Derafsh.Client -f net10.0-windows10.0.19041.0 -p:TargetFrameworks=net10.0-windows10.0.19041.0 -c Release -r win-x64 --self-contained true `
  -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:PublishReadyToRun=true -o publish\Derafsh
# Android APK (needs the MAUI Android workload and a JDK); DerafshAndroidAbis = arm64 (default), armv7 or universal
dotnet build Derafsh.Client -f net10.0-android -c Release -p:DerafshAndroidAbis=arm64
```

The first build downloads Xray-core (and, for Android, hev-socks5-tunnel) from their official releases and checks their SHA-256.
Pushing a `v*` tag runs [`release.yml`](../.github/workflows/release.yml), which builds both and attaches them to the release.

The config collector: `pip install requests` then `python collector.py`.

## Project layout

| Path | What it is |
|---|---|
| `Derafsh.Client/` | .NET MAUI app (`MainPage.xaml` UI, `Service/ConfigService.cs` link parsing and Xray config, `XrayProc.cs` engine process, `Resources/Styles/Theme.xaml` design tokens) |
| `Derafsh.Client/Platforms/Android/DerafshVpn.cs` | Android VPN: TUN → hev-socks5-tunnel → Xray SOCKS |
| `Derafsh.Client/SiteRouting.cs` | the user's site list (all but these / only these through the VPN), turned into Xray routing rules |
| `Derafsh.Client/Platforms/Windows/SelfUpdate.cs` | in-place Windows update: resumable download, sha256 check, file swap, restart |
| `Derafsh.Client/Platforms/Windows/Tunnel.cs` | tunnel mode: a second Xray with a TUN inbound (Wintun) in front of the connection port, fake DNS, admin restart, step log |
| `collector.py`, `.github/workflows/update_configs.yml` | the 2-hourly config collector |
| `iran_reports.py`, `Derafsh.Client/CommunityReports.cs` | anonymous test results from the app (ASN + short config hash, sent through the tunnel) and the per-network hints built from them |
| `bot/worker.js`, `.github/workflows/bot.yml` | Telegram bot and report endpoint on Cloudflare Workers (Durable Object + D1) |
| `.github/workflows/release.yml` | release builds (Windows zip, signed APK) |
