using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.Json;
using Harbor.Models;

internal static class DownloadChecks
{
    private static JsonObject Snapshot(int index) => new()
    {
        ["id"] = index.ToString(), ["name"] = $"下載-{index}.zip", ["status"] = "running",
        ["createdAt"] = "2026-10-08T00:00:00Z", ["protocol"] = "http", ["uploading"] = false,
        ["meta"] = new JsonObject
        {
            ["req"] = new JsonObject { ["url"] = $"https://example.com/下載-{index}.zip", ["extra"] = new JsonObject { ["header"] = new JsonObject { ["Referer"] = "https://example.com/" } } },
            ["opts"] = new JsonObject { ["path"] = "C:/Downloads", ["name"] = "", ["extra"] = new JsonObject { ["connections"] = 8 } },
            ["res"] = new JsonObject { ["size"] = 10000000L, ["files"] = new JsonArray(new JsonObject { ["name"] = $"下載-{index}.zip", ["size"] = 10000000L }) }
        },
        ["progress"] = new JsonObject { ["downloaded"] = 1000000L, ["speed"] = 200000L, ["uploaded"] = 0L, ["uploadSpeed"] = 0L }
    };

    public static void Run()
    {
        var statistics = JsonSerializer.Deserialize("""
            {"snapshot":{"connections":[{"downloaded":512,"total":1024,"completed":false,"failed":false,"retryTimes":2}]},
             "runtime":{"activePeers":3,"peers":[{"address":"127.0.0.1:1234","client":"fixture","downloadSpeed":64,"completion":0.5}]}}
            """, StatisticsJsonContext.Default.TaskStatistics)!;
        if (statistics.Snapshot!.Connections[0].Downloaded != 512 || statistics.Snapshot.Connections[0].RetryTimes != 2 ||
            statistics.Runtime!.Peers[0].DownloadSpeed != 64 || statistics.Runtime.ActivePeers != 3)
            throw new Exception("Gopeed stats snapshot/runtime contract changed");

        var lane = new ConnectionProgress();
        var now = Stopwatch.GetTimestamp();
        // A faster lane can exceed the average connection quota through work stealing.
        lane.UpdateHttp(new(384, 256, false, false, 0), 0, now, true, 1024);
        if (lane.Percent != 37.5 || lane.IsIndeterminate || lane.TransferText != Harbor.Localization.Strings.Format("Progress.ConnectionShare", $"{37.5:0.0}%"))
            throw new Exception("Connection contribution must use the whole file rather than the average lane quota");
        lane.UpdateHttp(new(384, 128, true, false, 0), 0, now, false, 1024);
        if (lane.Percent != 37.5 || lane.SpeedText != Harbor.Localization.Strings.Get("Status.Completed"))
            throw new Exception("Completed connections must retain their contribution instead of displaying 100%");
        lane.UpdateHttp(new(384, 256, false, false, 0), 0, now, true, 0);
        if (lane.Percent != 0 || !lane.IsIndeterminate || lane.TransferText != DownloadItem.FormatBytes(384))
            throw new Exception("Unknown file size must show transferred bytes without inventing a percentage");
        Console.WriteLine("Connection checks passed: uneven work stealing, completed contribution and unknown file size.");

        var original = Snapshot(1);
        var item = new DownloadItem(original);
        var notified = new HashSet<string?>();
        item.PropertyChanged += (_, e) => notified.Add(e.PropertyName);
        if (item.Update(original.DeepClone().AsObject()) != DownloadChanges.None || notified.Count != 0)
            throw new Exception("An unchanged snapshot must preserve the row and avoid binding updates");

        var progress = original.DeepClone().AsObject(); progress["progress"]!["downloaded"] = 2000000L;
        if (item.Update(progress) != DownloadChanges.Progress || !notified.Contains(nameof(item.Percent)) || notified.Contains("") || item.Percent != 20)
            throw new Exception("Progress must update live metrics without resetting metadata bindings");

        notified.Clear();
        var faster = progress.DeepClone().AsObject(); faster["progress"]!["speed"] = 400000L;
        if (item.Update(faster) != DownloadChanges.Progress || !notified.Contains(nameof(item.SpeedText)) || notified.Contains(nameof(item.Percent)) || item.Speed != 400000)
            throw new Exception("A speed tick must refresh speed metrics only");
        progress = faster;

        var renamed = progress.DeepClone().AsObject(); renamed["name"] = "改名.zip";
        if ((item.Update(renamed) & DownloadChanges.Content) == 0 || item.Name != "改名.zip")
            throw new Exception("A name change must invalidate search and sort results");

        if (item.CompletedAt is not null || item.CompletedText.Length != 0 || item.CompletedTooltip is not null)
            throw new Exception("An unfinished task must not show a completion time");
        var seeding = renamed.DeepClone().AsObject(); seeding["status"] = "done"; seeding["uploading"] = true;
        seeding["updatedAt"] = "2026-10-08T01:00:00Z"; seeding["doneAt"] = "2026-10-08T02:00:00Z";
        if ((item.Update(seeding) & DownloadChanges.Content) == 0 || !item.CanPause || item.Percent != 100)
            throw new Exception("Completed torrents must still expose active seeding controls");
        if (item.CompletedAt != DateTimeOffset.Parse("2026-10-08T02:00:00Z") || item.CompletedText != DownloadItem.FormatMoment(item.CompletedAt.Value.LocalDateTime, DateTime.Now) || item.CompletedTooltip is null)
            throw new Exception("A completed task must show when the engine recorded it done");
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var moment = new DateTime(2026, 3, 5, 15, 8, 0);
            foreach (var (name, today, thisYear, lastYear) in new[] { ("en-US", "3:08 PM", "3/5 3:08 PM", "3/5/2026 3:08 PM"), ("zh-TW", "下午3:08", "3/5 下午3:08", "2026/3/5 下午3:08"), ("zh-CN", "15:08", "3/5 15:08", "2026/3/5 15:08") })
            {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(name);
                if (DownloadItem.FormatMoment(moment, moment.AddHours(1)) != today || DownloadItem.FormatMoment(moment, moment.AddDays(40)) != thisYear || DownloadItem.FormatMoment(moment, moment.AddYears(1)) != lastYear)
                    throw new Exception($"Completion times must drop only the parts the current date implies ({name})");
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
        var legacy = seeding.DeepClone().AsObject(); legacy["doneAt"] = null;
        if (new DownloadItem(legacy).CompletedAt != DateTimeOffset.Parse("2026-10-08T01:00:00Z"))
            throw new Exception("A task finished before doneAt existed must fall back to its last state change");
        var uploaded = seeding.DeepClone().AsObject(); uploaded["progress"]!["uploaded"] = 3L * 1024 * 1024; uploaded["progress"]!["uploadSpeed"] = 500000L;
        item.Update(uploaded);
        if (!item.IsSeeding || item.RowSpeedText != "↑ " + DownloadItem.FormatBytes(3L * 1024 * 1024) || item.SpeedText != "—")
            throw new Exception("A seeding task must show only its total upload");
        var failedSeed = uploaded.DeepClone().AsObject(); failedSeed["status"] = "error";
        item.Update(failedSeed);
        if (item.IsSeeding || item.RowSpeedText.Length != 0)
            throw new Exception("A failed torrent must not show as seeding");
        item.Update(seeding);

        var extracting = seeding.DeepClone().AsObject(); extracting["progress"]!["extractStatus"] = "extracting";
        if ((item.Update(extracting) & DownloadChanges.Content) == 0 || !item.IsProcessing)
            throw new Exception("Extraction must keep the task active after download completion");
        Console.WriteLine("Download checks passed: stable snapshots, progress notifications, rename, completion time, seeding and extraction transitions.");
    }

    public static void Benchmark()
    {
        const int count = 1000, rounds = 30;
        var before = Enumerable.Range(0, count).Select(Snapshot).ToArray();
        var after = before.Select(x => x.DeepClone().AsObject()).ToArray();
        var items = before.Select(x => new DownloadItem(x)).ToArray();
        Action legacy = () => { for (var i = 0; i < count; i++) _ = before[i].ToJsonString() == after[i].ToJsonString(); };
        Action current = () => { for (var i = 0; i < count; i++) _ = items[i].Update(after[i]); };
        Measure("JSON string comparison", legacy, rounds);
        Measure("Task snapshot update", current, rounds);

        // A running row: each binding rereads its own property when notified.
        var ticks = Enumerable.Range(0, rounds + 3).Select(round => before.Select(x =>
        {
            var next = x.DeepClone().AsObject();
            next["progress"]!["downloaded"] = 1000000L + round * 1000L;
            return next;
        }).ToArray()).ToArray();
        foreach (var item in items)
            item.PropertyChanged += (sender, e) =>
            {
                var row = (DownloadItem)sender!;
                _ = e.PropertyName switch
                {
                    nameof(row.Percent) => row.Percent.ToString(),
                    nameof(row.TransferSizeText) => row.TransferSizeText,
                    nameof(row.RowProgressText) => row.RowProgressText,
                    nameof(row.SpeedText) => row.SpeedText,
                    nameof(row.SubText) => row.SubText,
                    "" or null => row.SubText + row.PrimaryActionLabel + row.CanAct,
                    _ => ""
                };
            };
        var tick = 0;
        Action progress = () => { var next = ticks[tick++]; for (var i = 0; i < count; i++) _ = items[i].Update(next[i]); };
        Measure("Progress tick with row bindings", progress, rounds);
        Action sort = () => _ = items.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Name).Count(x => x.Status == "running");
        Measure("Sort and filter", sort, rounds);
    }

    private static void Measure(string label, Action action, int rounds)
    {
        for (var i = 0; i < 3; i++) action();
        GC.Collect(); GC.WaitForPendingFinalizers();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < rounds; i++) action();
        watch.Stop(); allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Console.WriteLine($"{label}: 1000 tasks x {rounds} snapshots; {watch.Elapsed.TotalMilliseconds:F1} ms, {allocated / 1048576.0:F2} MiB allocated");
    }
}
