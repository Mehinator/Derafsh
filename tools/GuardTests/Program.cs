using System.Net;
using Derafsh.Client;
using SlowVideo = Derafsh.Client.ConnectionGuard.SlowVideo;

// The linked guard runs unchanged. Network, engine, storage and UI services are fakes.
using var temp = new TemporaryDirectory();
int passed = 0;
void Check(bool ok, string msg)
{
    if (!ok) throw new Exception(msg);
    Console.WriteLine("OK " + msg);
    passed++;
}
if (args.Contains("warp")) { await WarpTests.RunAsync(Check); Console.WriteLine("Passed " + passed); return; }   // only this part, in seconds

// The provider's DNS gives a fake address for *.workers.dev: the config must carry a real Cloudflare IP
Check((await SessionConfig.BuildAsync("vless://a@x.workers.dev:443", 1)).Contains("104.16.0.9"), "a personal server gets a real address, not the provider's fake one");
Check(!(await SessionConfig.BuildAsync("vless://a@example.org:443", 1)).Contains("104.16.0.9"), "other servers keep their own address");
await OwnServerTests.RunAsync(Check, File.ReadAllText("Derafsh.Client/Resources/Raw/own_server.js"));
if (args.Contains("own")) return;   // dotnet run --project tools/GuardTests -- own

foreach (var (cf, cdn, video, replacement) in new[]
{
    (600_000, 0, true, true),
    (0, 147_088, true, true),
    (0, 145_164, true, true),
    (0, 38_000, false, false),
    (48_000, 147_088, false, false),
    (190_000, 147_088, false, true),
    (0, 0, false, false)
})
{
    Handler.CloudflareBytes = cf;
    Handler.FallbackBytes = cdn;
    Check(await ConnectionGuard.DownloadOkAsync(1, true, default) == video, $"video {cf}/{cdn}");
    Check(await ConnectionGuard.DownloadOkAsync(1, false, default) == replacement, $"download {cf}/{cdn}");
}
Handler.CloudflareBytes = 0;
Handler.FallbackBytes = 135_668;
var fallbackSample = await ConnectionGuard.VerifiedBytesAsync(1, true, default);
Check(fallbackSample == 135_668, "use the actual size of the completed alternate sample");
Check(ConnectionGuard.SampleKiBps(fallbackSample, 2540) == 52, "alternate sample stays below the video threshold");
Check(ConnectionGuard.SampleKiBps(400_000, 2540) == 153, "full video sample retains its rate");
Handler.CloudflareBytes = 400_123;
Check(await ConnectionGuard.VerifiedBytesAsync(1, true, default) == 400_123, "include the last read in the sample");
Handler.CloudflareBytes = 60_808;
Check(await ConnectionGuard.VerifiedBytesAsync(1, true, default) == 0, "partial primary is not a verified sample");
Handler.SampleBytes = 400_000;
Check(await ConnectionGuard.VerifiedBytesAsync(1, true, default) == 400_000 && Handler.RangeEnd == 399_999, "full independent video range recovers a truncated primary");
Handler.SampleBytes = 96_000;
Check((await ConnectionGuard.MeasureDownloadAsync(1, 5, 200_000)).speed == 0, "two incomplete downloads never add up");
Handler.SampleBytes = 400_000;
Handler.WrongType = true;
Check(await ConnectionGuard.VerifiedBytesAsync(1, true, default) == 0, "reject an HTML error page in place of the sample");
Handler.WrongType = false;
int retries = Handler.SampleCalls;
Check(await ConnectionGuard.VerifiedBytesAsync(1, true, new CancellationToken(true)) == 0 && Handler.SampleCalls == retries, "cancel before retry");
Handler.CloudflareBytes = 600000;
Check(await ConnectionGuard.DownloadOkAsync(1, true, default) && Handler.SampleCalls == retries, "healthy primary needs no independent sample");
Handler.SampleBytes = 0;
Handler.VerifyDelay = true;
var verifyClock = System.Diagnostics.Stopwatch.StartNew();
var verified = await ConnectionGuard.VerifySwitchAsync(default);
Check(verified.alive && verified.downloaded && Handler.Overlap, "post-switch liveness and transfer run together");
Console.WriteLine($"Parallel checks took {verifyClock.ElapsedMilliseconds} ms for two 400 ms operations");
Handler.VerifyDelay = false;
Handler.CloudflareBytes = 48_000;
var rejected = await ConnectionGuard.VerifySwitchAsync(default);
Check(rejected.alive && !rejected.downloaded, "a 204 alone cannot approve a replacement");
Handler.SlowPlain = true;
Handler.CloudflareBytes = 600000;
using (var limit = new CancellationTokenSource(2000))
{
    var ready = await ServerProbe.TestManyAsync(new[] { "https://video.invalid" }, 6, limit.Token, true, true, true);
    Check(ready.Count == 1 && ready.Values.Single().video && !limit.IsCancellationRequested, "successful video probe does not wait for a hanging plain probe");
}
Handler.SlowPlain = false;
Handler.CloudflareBytes = 180_000;
Handler.FallbackBytes = 135_668;
Check(await ConnectionGuard.DownloadOkAsync(1, false, default), "old small test alone accepts a short transfer");
Check((await ServerProbe.TestManyAsync(new[] { "https://short.invalid" }, 4, default, true, false, true, fullSample: true)).Count == 0,
      "manual replacement cannot win on 180 KB");
Handler.CloudflareBytes = 0;
Check(await ConnectionGuard.VerifiedBytesAsync(1, true, default, true, fullSample: true) == 0, "small subscription cannot qualify a new video server");
Handler.SampleBytes = 400_000;
Check((await ServerProbe.TestManyAsync(new[] { "https://sample.invalid" }, 4, default, true, false, true, fullSample: true)).Count == 1,
      "independent full range can qualify a manual replacement");
int cfCount = Handler.ActiveChecks;
Check((await ConnectionGuard.CheckVideoAsync(true, default, independent: true)).download && cfCount == Handler.ActiveChecks,
      "confirm a failed transfer without repeating Cloudflare");
Handler.BadNames = true;   // the server's own DNS is broken: kept as a spare only, whatever its download speed
Handler.SampleBytes = 400_000;
Handler.CloudflareBytes = 600000;
var badNames = await ServerProbe.TestManyAsync(new[] { "https://names.invalid" }, 6, default, true, false, true);
Check(badNames.Count == 1 && !badNames.Values.Single().video, "a server with broken DNS stays a spare");
Check(!(await ServerProbe.MeasureManyAsync(new[] { "https://names.invalid" }, default)).Values.Single().youtube, "broken DNS puts a listed server last");
Handler.BadNames = false;
Check((await ServerProbe.MeasureManyAsync(new[] { "https://names.invalid" }, default)).Values.Single().youtube, "working DNS keeps its place");
Handler.CloudflareBytes = 0;
Handler.SampleDelay = 6000;   // the first byte comes late, as on MCI: slow to start is not a dead server
Check((await ConnectionGuard.CheckVideoAsync(true, default, independent: true)).download, "a late start does not confirm a failure");
Handler.SampleDelay = 0;
Handler.RejectSampleHost = true;
var smallVideo = await ConnectionGuard.CheckVideoAsync(false, default);
Check(smallVideo.download && smallVideo.youtube && !smallVideo.fullSample, "403 plus a small completed fallback is live, not a full segment");
var weakReading = ConnectionGuard.RecordVideoSpeed(SlowVideo.None, true, 52, smallVideo.fullSample);
Check(weakReading == SlowVideo.Small && ConnectionGuard.RecordVideoSpeed(weakReading, true, 51, false) == SlowVideo.Small,
      "repeated small downloads cannot confirm low video capacity");
int cfBefore = Handler.ActiveChecks, cdnBefore = Handler.FallbackCalls, pngBefore = Handler.SampleCalls;
var verifiedVideo = await ConnectionGuard.CheckVideoAsync(false, default,
    independent: ConnectionGuard.UseIndependentVideoSample(weakReading, 0, false));
Check(!ConnectionGuard.UseIndependentVideoSample(SlowVideo.None, 1, false) &&
      ConnectionGuard.UseIndependentVideoSample(SlowVideo.None, 1, true) &&
      !ConnectionGuard.UseIndependentVideoSample(SlowVideo.Full, 0, false),
      "independent failure returns to primary, primary failure uses independent, full sample keeps ordinary checks");
Check(verifiedVideo.fullSample && verifiedVideo.download && verifiedVideo.youtube && Handler.RangeEnd == 399_999 &&
      cfBefore == Handler.ActiveChecks && cdnBefore == Handler.FallbackCalls && Handler.SampleCalls == pngBefore + 1,
      "second capacity reading uses just one independent 400 KB download");
Check(ConnectionGuard.RecordVideoSpeed(weakReading, true, 230, verifiedVideo.fullSample) == SlowVideo.None,
      "a fast full segment clears a misleading fallback");
Check(ConnectionGuard.RecordVideoSpeed(weakReading, true, 88, verifiedVideo.fullSample) == SlowVideo.Confirmed,
      "a second slow full segment confirms weak capacity");
Check(ConnectionGuard.RecordVideoSpeed(SlowVideo.None, true, 52, true) == SlowVideo.Full &&
      ConnectionGuard.RecordVideoSpeed(SlowVideo.Full, true, 52, true) == SlowVideo.Confirmed,
      "two full slow samples can still trigger a search");
Check(ConnectionGuard.RecordVideoSpeed(SlowVideo.Full, true, 52, false) == SlowVideo.Small &&
      ConnectionGuard.RecordVideoSpeed(SlowVideo.Full, false, 52, true) == SlowVideo.None &&
      ConnectionGuard.RecordVideoSpeed(SlowVideo.Full, true, MainPage.VideoSpeed, true) == SlowVideo.None,
      "small confirmation, idle traffic and adequate capacity never trigger a search");
Handler.SampleBytes = 135_668;
Check(!(await ConnectionGuard.CheckVideoAsync(false, default, independent: true)).download, "incomplete independent segment cannot confirm capacity");
Handler.RejectSampleHost = false;
Handler.SampleBytes = 0;
Handler.FallbackBytes = 0;
Handler.CloudflareBytes = 48000;
Check(await ConnectionGuard.MeasureSpeedAsync(1) == 0, "truncated download excluded");
Handler.FallbackBytes = 147088;
int previousFallbacks = Handler.FallbackCalls;
Check(await ConnectionGuard.MeasureSpeedAsync(1) == 0, "short burst cannot inherit CDN speed");
Check(Handler.FallbackCalls == previousFallbacks, "no wasted second request on partial download");
Handler.CloudflareBytes = 0;
Check(await ConnectionGuard.MeasureSpeedAsync(1) > 0, "CDN still used on unreachable primary");
Check(ConnectionGuard.SegmentCostMs(300, 800) < ConnectionGuard.SegmentCostMs(80, 160), "prefer faster estimated segment delivery");
Check(ConnectionGuard.SegmentCostMs(70, 250) < ConnectionGuard.SegmentCostMs(850, 270), "account for long setup delay");
Check(ConnectionGuard.SegmentCostMs(80, -1) == ConnectionGuard.SegmentCostMs(80, 0), "missing speed handled");
Handler.FallbackBytes = 0;
Handler.CloudflareBytes = 600000;
Check(await ConnectionGuard.MeasureSpeedAsync(1) > 150, "full speed accepted");
Check((await ConnectionGuard.MeasureDownloadAsync(1, 6, 600000)).received == 600000, "startup download byte count");
Check(await ConnectionGuard.MeasureSpeedAsync(1, token: new CancellationToken(true)) == 0, "cancelled speed excluded");
ConnectionGuard.WritePool(new[] { new ConnectionGuard.Candidate("other", "https://other.invalid", 200) });
foreach (var mode in new[] { "down", "resumed", "slow", "video", "manual", "pinned", "network", "badSpare", "concurrent" })
{
    long rx = 0;
    int switches = 0;
    ConnectionGuard.Pinned = mode == "pinned" || mode == "manual";
    Handler.Block = mode == "badSpare";
    using var guard = new ConnectionGuard(s =>
    {
        switches++;
        return Task.FromResult(true);
    }, () => "https://example.invalid", () => (rx, 0L));
    XrayProc.OnProbe = () =>
    {
        if (mode == "network") guard.NetworkChanged();
        if (mode == "concurrent") Check(!guard.SwitchToNextAsync("manual").Result, "no second switch");
        if (mode is "resumed" or "slow" or "video" or "manual") rx = 2_000_000;
    };
    await guard.SwitchToNextAsync(mode is "resumed" or "pinned" or "network" or "concurrent" ? "down" : mode == "badSpare" ? "video" : mode, before: 0);
    Check(switches == (mode is "down" or "manual" or "concurrent" ? 1 : 0), mode + " restarts=" + switches);
}
// "Automatic from this list": spares come only from the user's own list, also with the page closed
ConnectionGuard.Pinned = false;
Check(AutoList.Allows("https://other.invalid"), "no list chosen: every server allowed");
AutoList.Choose("personal", "p", new[] { "https://example.invalid", "https://mine.invalid#name" });
Check(AutoList.Allows("https://mine.invalid#other-name") && !AutoList.Allows("https://other.invalid"), "only the chosen list, whatever the server is called");
foreach (var spares in new[] { 1, 0 })
{
    if (spares == 0) AutoList.Choose("personal", "p", new[] { "https://example.invalid" });
    string? went = null;
    XrayProc.OnProbe = null;
    using var guard = new ConnectionGuard(s => { went = s.Link; return Task.FromResult(true); }, () => "https://example.invalid", () => (0L, 0L));
    await guard.SwitchToNextAsync("down", before: 0);
    Check(went == (spares == 1 ? "https://mine.invalid#name" : null), "guard stays inside the list, spares=" + spares + " went=" + went);
}
AutoList.Clear();
Check(!AutoList.On && AutoList.Links.Count == 0 && AutoList.Allows("https://other.invalid"), "list choice cleared");
ConnectionGuard.Pinned = false;
ConnectionGuard.WritePool(new[]
{
    new ConnectionGuard.Candidate("slow", "https://slow.invalid", 20),
    new ConnectionGuard.Candidate("other", "https://fast.invalid", 400),
    new ConnectionGuard.Candidate("mid", "https://mid.invalid", 190)
});
long incoming = 0;
string? selected = null;
using (var guard = new ConnectionGuard(s =>
{
    selected = s.Name;
    return Task.FromResult(true);
}, () => "https://example.invalid", () => (incoming, 0L)))
{
    XrayProc.OnProbe = () =>
    {
        Thread.Sleep(4000);
        incoming = 145_000;
    };
    await guard.SwitchToNextAsync("video", before: 0);
    Check(selected == "other", "multiple incomplete bursts do not cancel failover");
    Check(XrayProc.BatchSize is >= 2 and <= 4, "fast candidates first");
    Check(Handler.VideoDownload, "full video check for replacement");
}
XrayProc.OnProbe = null;
var start = DateTime.UtcNow;
bool Due(int elapsed, int? waiting, bool active = true) =>
    ConnectionGuard.ShouldCheckVideo(start.AddSeconds(elapsed), start.AddSeconds(120), start,
        waiting.HasValue ? start.AddSeconds(elapsed - waiting.Value) : DateTime.MaxValue, active, false, 0);
Check(!Due(150, null), "idle buffer gap needs no video check");
Check(!Due(60, 1), "short wait ignored");
Check(!Due(29, 10), "limit early probes");
Check(!Due(60, 8, false), "no recent active download");
Check(Due(30, 4), "sustained stall checked before two minutes");
Check(Due(120, 1, false), "normal check due");
var retry = start.AddSeconds(ConnectionGuard.VideoRetrySeconds);
Check(!ConnectionGuard.ShouldCheckVideo(start.AddSeconds(1), retry, start, DateTime.MaxValue, false, false, 1), "space retries");
Check(ConnectionGuard.ShouldCheckVideo(start.AddSeconds(2), retry, start, DateTime.MaxValue, false, false, 1), "retry after two seconds");

// Hold one download and queue two more. The other download succeeds only after all small probes started.
string[] links = ["https://a.invalid", "https://b.invalid", "https://c.invalid", "https://d.invalid"];
Handler.Race = true;
var timer = System.Diagnostics.Stopwatch.StartNew();
using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
{
    var found = await ServerProbe.TestManyAsync(links, 6, timeout.Token, true, true, firstVerified: true);
    Check(found.Count == 1 && found.ContainsKey(links[1]), "verified download wins with blocked peers");
    Check(Handler.Cancelled > 0 && !timeout.IsCancellationRequested, "cancel competing download before timeout");
    Check(Handler.Downloads <= 4, "queued probes never start downloads");
    Console.WriteLine($"Race completed after {timer.ElapsedMilliseconds} ms");
}
Handler.Race = false;
Check((await ServerProbe.TestManyAsync(links, 6, default, true, true)).Count == links.Length, "ordinary batch retains all results");
Handler.CloudflareBytes = 48000;
Check((await ServerProbe.TestManyAsync(links, 6, default, true, true, firstVerified: true)).Count == 0, "no winner on truncated downloads");
Check(XrayProc.Reserved == 0, "probe ports released");
// Run the live loop, including the network-change timer, with a route that stalls at 48 KB.
var switched = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
Handler.ActiveFailures = 0;
Handler.CloudflareBytes = 600000;
Handler.StallActive = true;
Handler.DelayConfirmation = true;
int searches = 0;
bool overlapped = false;
XrayProc.OnProbe = () => { searches++; overlapped |= Handler.Confirming; };
using (var guard = new ConnectionGuard(s =>
{
    Handler.StallActive = false;
    return Task.FromResult(true);
}, () => "https://old.invalid", () => (0L, 0L)))
{
    guard.Switched += (s, reason) => switched.TrySetResult(reason);
    await Task.Delay(250);
    guard.ConfirmStartupDownload();
    timer.Restart();
    guard.NetworkChanged();
    var reason = await switched.Task.WaitAsync(TimeSpan.FromSeconds(16));
    Check(reason == ConnectionGuard.ReasonVideo, "network change triggers video recovery");
    Check(Handler.ActiveFailures == 1, "one stalled download is enough right after a network change");
    Check(timer.ElapsedMilliseconds < 6000, "fast recovery after a network change");
    Check(searches == 1 && !overlapped, "one search, no speculative traffic");
    Console.WriteLine($"Simulated recovery after {timer.ElapsedMilliseconds} ms");
}
XrayProc.OnProbe = null;
Handler.DelayConfirmation = false;
Handler.CloudflareBytes = 600000;
var healthy = await ConnectionGuard.CheckVideoAsync(true, default);
Check(healthy.download && healthy.youtube, "healthy route passes both checks");
Handler.BlockYouTubePorts = [1];
var noYouTube = await ConnectionGuard.CheckVideoAsync(true, default);
Check(noYouTube.download && !noYouTube.youtube, "download works but YouTube is blocked");
// the first server to finish has YouTube blocked: the search keeps waiting for one that opens it
Handler.BlockYouTubePorts = [101];
var both = await ServerProbe.TestManyAsync(links[..2], 6, default, true, true, firstVerified: true);
Check(both.TryGetValue(links[1], out var yt) && yt.video, "video search does not stop at a YouTube-blocked server");
Handler.BlockYouTubePorts = [];
await RouteTests.RunAsync(Check);
BetaTests.Run(Check);
LinkTests.Run(Check);
// servers known to work on the new network: go there without waiting for the current one to fail
foreach (bool works in new[] { true, false })
{
    Handler.Block = !works;
    Handler.ActiveChecks = 0;
    int lostCalls = 0;
    var moved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    using var guard = new ConnectionGuard(s => Task.FromResult(true), () => "https://mobile.invalid", () => (0L, 0L));
    guard.Switched += (s, reason) => moved.TrySetResult(reason);
    guard.Lost += _ => lostCalls++;
    await Task.Delay(250);
    guard.ConfirmStartupDownload();
    timer.Restart();
    guard.NetworkChanged(betterKnown: true);
    if (works)
    {
        Check(await moved.Task.WaitAsync(TimeSpan.FromSeconds(6)) == ConnectionGuard.ReasonNetwork, "network change moves to a known server");
        Check(timer.ElapsedMilliseconds < 2500, "known server used at once");
    }
    else
    {
        await Task.Delay(4000);
        Check(!moved.Task.IsCompleted && lostCalls == 0, "no known server works: stay, no alarm");
        Check(Handler.ActiveChecks > 0, "then the current server is checked as usual");
    }
}
// known servers fail and the current server is silent too: the wide search starts right away, not after another wait
Handler.Block = Handler.DeadCurrent = true;
ConnectionGuard.WritePool(new[] { new ConnectionGuard.Candidate("other", "https://other.invalid", 200), new ConnectionGuard.Candidate("second", "https://second.invalid", 0) });
var searchTimes = new List<long>();
var wide = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
XrayProc.OnProbe = () =>
{
    searchTimes.Add(Environment.TickCount64);
    if (searchTimes.Count == 1) Thread.Sleep(4000);   // a slow first search, as on a throttled mobile network
    else wide.TrySetResult();
};
using (var guard = new ConnectionGuard(s => Task.FromResult(true), () => "https://silent.invalid", () => (0L, 0L)))
{
    await Task.Delay(250);
    guard.ConfirmStartupDownload();
    guard.NetworkChanged(betterKnown: true);
    await wide.Task.WaitAsync(TimeSpan.FromSeconds(15));
    long gap = searchTimes[1] - searchTimes[0];
    Console.WriteLine($"Wide search {gap} ms after the first one started");
    Check(gap < 6000, "current server is tested during the first search, not after it");
}
XrayProc.OnProbe = null;
Handler.DeadCurrent = false;
ConnectionGuard.WritePool(new[] { new ConnectionGuard.Candidate("other", "https://other.invalid", 200) });
Handler.Block = false;
// a search that started on the old network stops at once when the network changes, and keeps the current server
Handler.HangProbes = true;
bool engineTouched = false;
using (var guard = new ConnectionGuard(s => { engineTouched = true; return Task.FromResult(true); }, () => "https://searching.invalid", () => (0L, 0L)))
{
    timer.Restart();
    var search = guard.SwitchToNextAsync("video", before: 0);
    await Task.Delay(300);
    Check(!search.IsCompleted, "search is still waiting for its download");
    guard.NetworkChanged();
    Check(await search.WaitAsync(TimeSpan.FromSeconds(9)) && !engineTouched, "stale search keeps the current server");
    Check(timer.ElapsedMilliseconds < 1500, "network change cancels a stale search at once");
}
Handler.HangProbes = false;
using (var guard = new ConnectionGuard(s => Task.FromResult(true), () => "https://verified.invalid", () => (0L, 0L)))
{
    guard.ConfirmStartupDownload();
    Handler.HangAfterBurst = true;
    timer.Restart();
    Check(!await ConnectionGuard.DownloadOkAsync(1, true, default, watchStall: true), "reject stalled first sample");
    Check(timer.ElapsedMilliseconds is >= 2800 and < 6000, "stall timeout independent of full timeout");
    timer.Restart();
    Check(!await ConnectionGuard.DownloadOkAsync(1, true, default), "reject stalled confirmation");
    Check(timer.ElapsedMilliseconds >= 7700, "confirmation keeps full timeout");
    Handler.HangAfterBurst = false;
    int previous = Handler.ActiveChecks;
    await Task.Delay(6000);
    Check(Handler.ActiveChecks == previous, "no repeated startup download for verified connection");
}
// every server that answers is throttled (mobile network): a slow server is better than a dead one
Handler.Block = true;
ConnectionGuard.WritePool(new[] { new ConnectionGuard.Candidate("slowOne", "https://slow.invalid", 0) });
string? wentTo = null;
using (var guard = new ConnectionGuard(s => Task.FromResult(true), () => "https://dead.invalid", () => (0L, 0L)))
{
    guard.Switched += (s, _) => wentTo = s.Name;
    Check(await guard.SwitchToNextAsync(ConnectionGuard.ReasonDown).WaitAsync(TimeSpan.FromSeconds(20)) && wentTo == "slowOne", "a dead server is replaced by a slow one when nothing better answers");
    wentTo = null;
    Check(!await guard.SwitchToNextAsync(ConnectionGuard.ReasonVideo).WaitAsync(TimeSpan.FromSeconds(20)) && wentTo == null, "a working server is not left for a slow one");
}
Handler.Block = false;
// first connection: a server that passes some data but is too slow is reported as slow, not as working; one that passes none is not
var slowSeen = new List<(string link, long bytes)>();
Handler.Block = true;
var measured = await ServerProbe.MeasureManyAsync(new[] { "https://slowstart.invalid" }, default, onSlow: (l, _, b) => slowSeen.Add((l, b)));
Check(slowSeen.SequenceEqual(new[] { ("https://slowstart.invalid", 48000L) }) && measured["https://slowstart.invalid"].ping == 0, "slow server kept as a last resort");
Handler.Block = false;
slowSeen.Clear();
var (keepCf, keepCdn) = (Handler.CloudflareBytes, Handler.FallbackBytes);
Handler.CloudflareBytes = Handler.FallbackBytes = 0;
await ServerProbe.MeasureManyAsync(new[] { "https://nodata.invalid" }, default, onSlow: (l, _, b) => slowSeen.Add((l, b)));
Check(slowSeen.Count == 0, "a server that passes no data is never a last resort");
(Handler.CloudflareBytes, Handler.FallbackBytes) = (keepCf, keepCdn);
await ServerProbe.MeasureManyAsync(new[] { "https://good.invalid" }, default, onSlow: (l, _, b) => slowSeen.Add((l, b)));
Check(slowSeen.Count == 0, "a fast server is not reported as slow");
// Wi-Fi and mobile data both off: say so once, no searches; when it returns, clear the message
bool online = false;
int offlineSearches = 0;
var states = new List<string>();
XrayProc.OnProbe = () => offlineSearches++;
using (var guard = new ConnectionGuard(s => Task.FromResult(true), () => "https://offline.invalid", () => (0L, 0L), () => online))
{
    guard.Lost += r => { lock (states) states.Add(r); };
    Handler.ActiveChecks = 0;
    await Task.Delay(5000);
    Check(states.SequenceEqual(new[] { ConnectionGuard.ReasonOffline }) && offlineSearches == 0 && Handler.ActiveChecks == 0, "offline: one message, no traffic");
    online = true;
    await Task.Delay(5000);
    Console.WriteLine($"states {string.Join(',', states)}, checks {Handler.ActiveChecks}");
    Check(states.Contains(ConnectionGuard.ReasonBack) && Handler.ActiveChecks > 0, "online again: message cleared, server checked at once");
}
XrayProc.OnProbe = null;
// every server is slow for video: after two useless searches the guard rests, but a network change ends the rest at once
Check(new[] { 1, 2, 3, 9 }.Select(ConnectionGuard.QuietMinutes).SequenceEqual(new[] { 0, 5, 10, 10 }), "rest grows after useless searches");
ConnectionGuard.VideoSearchRetrySeconds = 1;
ConnectionGuard.WritePool(new[] { new ConnectionGuard.Candidate("slowOnly", "https://slowonly.invalid", 0) });
Handler.StallActive = Handler.Block = true;
int useless = 0;
using (var guard = new ConnectionGuard(s => Task.FromResult(true), () => "https://slownow.invalid"))
{
    guard.Lost += r => { if (r == ConnectionGuard.ReasonVideo) Interlocked.Increment(ref useless); };
    guard.NetworkChanged();
    for (int i = 0; i < 250 && useless < 2; i++) await Task.Delay(100);
    Check(useless == 2, "searches twice, " + useless);
    await Task.Delay(9000);
    Check(useless == 2, "then rests, " + useless);
    guard.NetworkChanged();
    for (int i = 0; i < 80 && useless < 3; i++) await Task.Delay(100);
    Check(useless >= 3, "a new network is searched at once, " + useless);
}
Handler.StallActive = Handler.Block = false;
ConnectionGuard.VideoSearchRetrySeconds = 30;
// slow for video: leave only for a server that is really faster now
Check(ConnectionGuard.LooksLikeVideo(3_000_000, 200_000) && !ConnectionGuard.LooksLikeVideo(600_000, 500_000) && !ConnectionGuard.LooksLikeVideo(3_000_000, 2_500_000), "video is told apart from calls");
foreach (var (rate, up, starved) in new[] { (0.0, 0.5, true), (1, 0.5, true), (2, 0.5, true), (4, 0.5, true), (5, 0.5, false), (40, 0.5, false), (50, 0.5, false), (2, 0.1, false) })
    Check(ConnectionGuard.Starved(5_000_000, 200_000, rate, up) == starved, $"after a video, {rate} KB/s down and {up} up: {(starved ? "checked" : "left alone")}");
Check(!ConnectionGuard.Starved(3_000_000, 2_500_000, 2, 1) && !ConnectionGuard.Starved(300_000, 20_000, 2, 1), "calls and light browsing are not a stalled video");
ConnectionGuard.WritePool(new[] { new ConnectionGuard.Candidate("fast", "https://fast.invalid", 900) });
wentTo = null;
using (var guard = new ConnectionGuard(s => Task.FromResult(true), () => "https://slowvideo.invalid", () => (0L, 0L)))
{
    guard.Switched += (s, _) => wentTo = s.Name;
    Check(await guard.SwitchToFasterAsync(80) && wentTo == "fast", "slow for video: moves to a faster server");
    wentTo = null;
    Handler.Block = true;
    Check(!await guard.SwitchToFasterAsync(80) && wentTo == null, "no faster server now: stays");
    Handler.Block = false;
    Check(!await guard.SwitchToFasterAsync(700) && wentTo == null, "a server that is not 1.5 times faster is not tried");
}
// events survive a restart (a crash loses memory), and the problem report shows only the readable ones
string eventFile = Path.Combine(TemporaryDirectory.Root, "guard_events.txt");
var stored = File.ReadAllLines(eventFile);
Check(stored.Length > 0 && ConnectionGuard.AllEvents.Contains(stored[0]), "events are on disk");
Check(ConnectionGuard.RecentEvents.Count is > 0 and <= 20 && ConnectionGuard.RecentEvents.All(e => !e.Contains("· ")), "report events have no timings");
for (int i = 0; i < 900; i++) ConnectionGuard.Log("filler " + i);
Check(File.ReadAllLines(eventFile).Length < 800 && ConnectionGuard.RecentEvents[^1].EndsWith("filler 899"), "event file stays small");
await WarpTests.RunAsync(Check);

// the engine does not start: with a working engine the batch is halved to find the bad config; without one it is not
foreach (bool runs in new[] { true, false })
{
    (XrayProc.Broken, XrayProc.EngineRuns, XrayProc.Starts, XrayProc.EngineProblem) = (true, runs, 0, null);
    await ServerProbe.MeasureManyAsync(new[] { "vless://a", "vless://b", "vless://c", "vless://d" }, default);
    Check(XrayProc.Starts == (runs ? 7 : 1) && (XrayProc.EngineProblem == null) == runs, $"engine runs {runs}: {XrayProc.Starts} starts, {XrayProc.EngineProblem}");
}
(XrayProc.Broken, XrayProc.EngineRuns) = (false, true);
// WARP: its own engine, once, whatever the batch looks like
foreach (var (mix, engines) in new[] { (new[] { "vless://a", "warp://x", "vless://b" }, 2), (new[] { "warp://x", "warp://x" }, 1), (new[] { "warp://x" }, 1) })
{
    XrayProc.Starts = 0;
    var found2 = await ServerProbe.MeasureManyAsync(mix, default);
    Check(XrayProc.Starts == engines && found2.Count == mix.Distinct().Count(), $"batch {string.Join(' ', mix)}: {XrayProc.Starts} engines, {found2.Count} results");
}
await ServerProbe.MeasureManyAsync(new[] { "vless://a" }, default);
Check(XrayProc.EngineProblem == null, "engine message cleared once it runs");
Console.WriteLine("Passed " + passed);
sealed class BurstStream : MemoryStream
{
    public BurstStream() : base(new byte[48000]) { }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        if (Position == Length) await Task.Delay(Timeout.Infinite, token);
        return await base.ReadAsync(buffer, token);
    }
}
sealed class TemporaryDirectory : IDisposable
{
    public static readonly string Root = Directory.CreateTempSubdirectory("derafsh-guard-").FullName;
    public void Dispose() => Directory.Delete(Root, true);
}
class Handler(int port) : HttpMessageHandler
{
    public static bool WrongType, VerifyDelay, Overlap, SlowPlain, RejectSampleHost;
    public static bool BadNames;
    public static int SampleBytes, SampleCalls, Pending, SampleDelay;
    public static long? RangeEnd;
    public static int CloudflareBytes, FallbackBytes, FallbackCalls;
    public static bool Block, VideoDownload, Race;
    public static bool StallActive;
    public static bool DelayConfirmation, Confirming;
    public static int ActiveFailures;
    public static bool HangAfterBurst, HangProbes, DeadCurrent;
    public static int ActiveChecks;
    public static int Cancelled, Downloads;
    public static int[] BlockYouTubePorts = [];
    private static readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
    {
        var host = req.RequestUri!.Host;
        if (SlowPlain && host.Contains("gstatic")) await Task.Delay(Timeout.Infinite, token);
        if (VerifyDelay)
        {
            Interlocked.Increment(ref Pending);
            try
            {
                if (host == "speed.cloudflare.com" && Pending > 1) Overlap = true;
                await Task.Delay(400, token);
            }
            finally { Interlocked.Decrement(ref Pending); }
        }
        if (BadNames && host == "one.one.one.one") throw new HttpRequestException("no such host");
        if (host == "raw.githubusercontent.com")
        {
            Interlocked.Increment(ref SampleCalls);
            if (SampleDelay > 0) await Task.Delay(SampleDelay, token);
            RangeEnd = req.Headers.Range?.Ranges.Single().To;
            if (SampleBytes == 0) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var size = Math.Min(SampleBytes, (int)RangeEnd!.Value + 1);
            var content = new ByteArrayContent(new byte[size]);
            content.Headers.ContentType = new(WrongType ? "text/html" : "image/png");
            content.Headers.ContentRange = new(0, size - 1, 680_564);
            return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
        }
        if (DeadCurrent && port == XrayProc.OwnPort) await Task.Delay(Timeout.Infinite, token);
        if (host.Contains("googlevideo") && BlockYouTubePorts.Contains(port)) throw new HttpRequestException("blocked");
        if (host == "cdn.jsdelivr.net") Interlocked.Increment(ref FallbackCalls);
        if (port == XrayProc.OwnPort && host == "speed.cloudflare.com")
        {
            ActiveChecks++;
            if (RejectSampleHost) return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (HangAfterBurst)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BurstStream()) };
        }
        if (StallActive && port == XrayProc.OwnPort && host == "speed.cloudflare.com")
        {
            ActiveFailures++;
            if (DelayConfirmation && ActiveFailures == 2)
            {
                Confirming = true;
                await Task.Delay(4200, token);
                Confirming = false;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[48000]) };
        }
        if (port != XrayProc.OwnPort && host == "speed.cloudflare.com")
        {
            VideoDownload = req.RequestUri.Query == "?bytes=600000";
            if (HangProbes) await Task.Delay(Timeout.Infinite, token);
            if (Block) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[48000]) };
            if (Race)
            {
                Interlocked.Increment(ref Downloads);
                if (port == 102) await Ready.Task.WaitAsync(token);
                else
                {
                    try { await Task.Delay(Timeout.Infinite, token); }
                    catch (OperationCanceledException) { Interlocked.Increment(ref Cancelled); throw; }
                }
            }
        }
        if (Race && port == 104 && host.Contains("googlevideo")) Ready.TrySetResult();
        var status = host == "speed.cloudflare.com" || host == "cdn.jsdelivr.net" ? HttpStatusCode.OK : HttpStatusCode.NoContent;
        return new HttpResponseMessage(status) { Content = new ByteArrayContent(new byte[host == "cdn.jsdelivr.net" ? FallbackBytes : host == "speed.cloudflare.com" ? CloudflareBytes : 0]) };
    }
}
namespace Derafsh.Client
{
    class XrayProc
    {
        public static string WorkDir => TemporaryDirectory.Root;
        public const int SessionPort = 1, OwnPort = 1;
        public static HttpClient SocksClient(int p, TimeSpan t) => new(new Handler(p)) { Timeout = t };
        public static bool OwnPortOpen;
        public static int Reserved, BatchSize;
        public static Action? OnProbe;
        public static int ReservePort() => 100 + ++Reserved;
        public static void ReleasePort(int p) => Reserved--;
        public static XrayProc Start(string path, bool isTest)
        {
            BatchSize = Reserved;
            Starts++;
            OnProbe?.Invoke();
            return new();
        }
        public static bool Broken, EngineRuns = true;
        public static int Starts;
        public static string? EngineProblem;
        public static Task<bool> WaitForPortAsync(int port, int timeout) => Task.FromResult(!Broken);
        public static Task<bool> EngineRunsAsync() { if (!EngineRuns) EngineProblem = "missing"; return Task.FromResult(EngineRuns); }
        public void Dispose() { }
    }
    class MainPage
    {
        public const int VideoSpeed = 150, OkSpeed = 60, MinUsefulSpeed = 10, SlowBytes = 16_000;
        public static int SpeedBucket(int speed) => speed >= 150 ? 0 : speed >= 60 || speed < 0 ? 1 : 2;
    }
    class Preferences
    {
        public static Preferences Default = new();
        public bool Get(string s, bool d) => d;
        public void Set(string s, bool d) { }
        private readonly Dictionary<string, string> _texts = new();
        public string Get(string s, string d) => _texts.GetValueOrDefault(s, d);
        public void Set(string s, string d) => _texts[s] = d;
    }
    class Locations
    {
        public static string Selected => "";
        public static bool Matches(string a, string b) => true;
        public static bool Matches(string a) => true;
    }
    class FileSystem
    {
        public static string AppDataDirectory => TemporaryDirectory.Root;
        public static Task<Stream> OpenAppPackageFileAsync(string path) => throw new NotSupportedException();
    }
    class CommunityReports { public static string HintsPath => ""; }
    class SiteRouting { public static object? Rules => null; }
    class WarpRoute { public static string? Link { get; set; } public static bool IsWarp(string? l) => l != null && l.StartsWith("warp://"); public static System.Text.Json.Nodes.JsonObject Outbound(bool test) => new(); }
    class AppBypass { public static bool IranDirect => false; }
    class OpenRoute { public const string DecoyName = "decoy.example"; public static Task<string?> NameIpAsync(string name) => Task.FromResult<string?>("104.16.0.9"); public static bool Needed, Found = true; public static Task<string?> IpAsync() => Task.FromResult<string?>(Needed && Found ? "1.1.1.1" : null); }
}
namespace Derafsh.Client.Services
{
    record Row(string Config, string Address, string City);
    class ConfigService
    {
        public static HashSet<string> CdnDomains = new();
        public static Func<System.Text.Json.Nodes.JsonObject>? Warp;
        public static string? CleanIp;
        public static string? CloudflareName(string link) => link.Contains("workers.dev") ? "x.workers.dev" : null;
        public static List<string> IranIpRanges = new();
        public string GenerateXrayConfig(string link, int port, bool direct, bool fragment, string? ip, object? sites, string? openIp = null, string? decoy = null, string? nameIp = null)
            => nameIp != null && openIp == null ? $$"""{"outbounds":[{"tag":"proxy","address":"{{nameIp}}"}]}""" : link.StartsWith("warp://") ? """{"outbounds":[{"tag":"proxy","protocol":"wireguard"}]}""" : openIp != null ? """{"outbounds":[{"tag":"proxy","dialMode":"x"}]}""" : """{"outbounds":[{"tag":"proxy"}]}""";
        public static System.Text.Json.Nodes.JsonObject FragmentOutbound() => new();
        public Row CreateServerObj(string s, bool x) => new(s, s, s);
        public List<Row> ParseFile(string s, bool x) => new();
    }
}
