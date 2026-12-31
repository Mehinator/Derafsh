using Derafsh.Client;

// The current server must be rebuilt for the new network: Cloudflare's open route is only for Hamrah-e Aval.
static class RouteTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        string running = ConnectionGuard.CurrentConfigPath, plain = """{"outbounds":[{"tag":"proxy"}]}""";
        File.WriteAllText(running, plain);
        var started = new List<string>();
        bool engineStarts = true;
        using (var guard = new ConnectionGuard(s => { started.Add(File.ReadAllText(s.ConfigPath)); return Task.FromResult(engineStarts); }, () => "https://own.invalid", () => (0L, 0L)))
        {
            check(await guard.RefreshRouteAsync("https://own.invalid", 0) && started.Count == 0, "same route: engine left alone");
            OpenRoute.Needed = true; OpenRoute.Found = false;
            check(!await guard.RefreshRouteAsync("https://own.invalid", 0) && started.Count == 0, "open route not found yet: try again later");
            OpenRoute.Found = true;
            check(await guard.RefreshRouteAsync("https://own.invalid", 0) && started.Count == 1 && File.ReadAllText(running).Contains("dialMode"), "Wi-Fi to mobile: same server, open route");
            check(await guard.RefreshRouteAsync("https://own.invalid", 0) && started.Count == 1, "done once");
            check(await guard.RefreshRouteAsync("https://old.invalid", 0) && started.Count == 1, "server changed meanwhile: left alone");
            OpenRoute.Needed = false;
            check(await guard.RefreshRouteAsync("https://own.invalid", 0) && started.Count == 2 && !File.ReadAllText(running).Contains("dialMode"), "mobile to Wi-Fi: plain route again");
            OpenRoute.Needed = true; engineStarts = false;
            check(!await guard.RefreshRouteAsync("https://own.invalid", 0) && File.ReadAllText(running) == started[^1] && !started[^1].Contains("dialMode"), "engine did not start: old route back");
        }
        // through the live loop, for a server the user picked: it stays, with the new route
        engineStarts = true; started.Clear();
        ConnectionGuard.Pinned = true;
        int switched = 0;
        using (var guard = new ConnectionGuard(s => { started.Add(File.ReadAllText(s.ConfigPath)); return Task.FromResult(true); }, () => "https://own.invalid", () => (0L, 0L)))
        {
            guard.Switched += (_, _) => switched++;
            await Task.Delay(200);
            guard.NetworkChanged();
            await Task.Delay(2500);
        }
        check(started.Count == 1 && started[0].Contains("dialMode") && switched == 0, "picked server gets the new route by itself");
        // Hold the first engine start open until the newer decision is observable.
        foreach (var change in new[] { "network", "selection", "selection-failure" })
        {
            string current = "https://first.invalid", engine = plain;
            const string chosen = """{"outbounds":[{"tag":"chosen"}]}""";
            int calls = 0;
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            File.WriteAllText(running, plain);
            OpenRoute.Needed = true;
            using var guard = new ConnectionGuard(async s =>
            {
                string config = File.ReadAllText(s.ConfigPath);
                if (Interlocked.Increment(ref calls) == 1)
                {
                    engine = config;
                    entered.TrySetResult();
                    return await resume.Task;
                }
                engine = config;
                return true;
            }, () => current, () => (0L, 0L));
            guard.NetworkChanged();
            var first = guard.RefreshRouteAsync(current, 1);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (change == "network")
                {
                    OpenRoute.Needed = false;
                    guard.NetworkChanged();
                }
                else
                {
                    current = "https://selected.invalid";
                    engine = chosen;
                    File.WriteAllText(running, chosen);
                }
            }
            finally { resume.TrySetResult(change != "selection-failure"); }
            await first.WaitAsync(TimeSpan.FromSeconds(5));
            if (change == "network")
            {
                check(await guard.RefreshRouteAsync(current, 2) && !engine.Contains("dialMode") &&
                      File.ReadAllText(running) == engine, "latest network wins in both engine and saved route");
            }
            else
            {
                check(calls == 1 && engine == chosen && File.ReadAllText(running) == chosen,
                      $"late refresh preserves user selection without restarting it ({change})");
            }
        }
        ConnectionGuard.Pinned = false;
        OpenRoute.Needed = false;
        File.Delete(running);
    }
}
