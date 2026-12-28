using System.Collections.Concurrent;
using System.Text.Json;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;

namespace HubV4Tests;

internal static class ConcurrencyTests
{
    public static void Run()
    {
        ConcurrentCas();
        ConcurrentPatchesSameItem();
        ConcurrentEventFlood();
        ConcurrentReadsWhileWriting();
    }

    private static void ConcurrentCas()
    {
        using var fx = new Fixture();
        using var barrier = new Barrier(2);
        DeploymentPutRequest request = Vectors.Put(
            "race", 1, 0, "race.provider", new object[] { Vectors.SliderRow("g") });
        var results = new DeploymentRecord?[2];
        var errors = new HubApiException?[2];
        Task[] tasks = Enumerable.Range(0, 2).Select(i => Task.Run(() =>
        {
            try
            {
                barrier.SignalAndWait();
                results[i] = fx.Manager.Deploy(request);
            }
            catch (HubApiException ex)
            {
                errors[i] = ex;
            }
        })).ToArray();
        Task.WaitAll(tasks);
        T.Equal(results.Count(r => r is not null), 1, "exactly one concurrent first deploy succeeds");
        T.Equal(errors.Count(e => e is not null), 1, "exactly one concurrent first deploy conflicts");
        HubApiException conflict = errors.First(e => e is not null)!;
        T.Equal(conflict.Code, "revision_conflict", "concurrent deploy conflict code");
        T.Equal(conflict.Extra["currentRevision"], 1L, "concurrent deploy conflict currentRevision 1");
        T.Equal(fx.Manager.ListActive().Count, 1, "concurrent CAS leaves one active deployment");
        T.Equal(fx.Manager.Get("race")!.Revision, 1L, "concurrent CAS current revision 1");
        T.Equal(fx.Runtime.SnapshotSeq, 1L, "concurrent CAS bumps runtime seq once");
        T.Equal(new DeploymentStore(fx.StateDir).Load().Slots.Count(slot => slot.DeploymentId == "race"), 1,
            "concurrent CAS persisted exactly once");

        using var barrier2 = new Barrier(4);
        var upResults = new DeploymentRecord?[4];
        var upErrors = new HubApiException?[4];
        Task[] upTasks = Enumerable.Range(0, 4).Select(i => Task.Run(() =>
        {
            DeploymentPutRequest upgrade = Vectors.Put(
                "race", 2, 1, "race.provider", new object[] { Vectors.SliderRow("g2") }, "Title " + i, 100);
            try
            {
                barrier2.SignalAndWait();
                upResults[i] = fx.Manager.Deploy(upgrade);
            }
            catch (HubApiException ex)
            {
                upErrors[i] = ex;
            }
        })).ToArray();
        Task.WaitAll(upTasks);
        T.Equal(upResults.Count(r => r is not null), 1, "exactly one concurrent upgrade wins");
        T.Equal(upErrors.Count(e => e?.Code == "revision_conflict" &&
                                    e.Extra.TryGetValue("currentRevision", out object? revision) &&
                                    revision is long value && value == 2L), 3,
            "three concurrent upgrades conflict at currentRevision 2");
        T.Equal(fx.Manager.Get("race", 1)!.Revision, 1L, "old revision retained after upgrade race");
        T.Equal(fx.Manager.Get("race")!.Revision, 2L, "current revision is 2 after upgrade race");
        T.Equal(fx.Runtime.SnapshotSeq, 2L, "two successful deploys bump seq twice");
        DeploymentSlotState slot = new DeploymentStore(fx.StateDir).Load().Slots.Single();
        T.Equal(slot.CurrentRevision, 2L, "upgrade race persisted current rev2");
        T.Equal(slot.Revisions.Count, 2, "upgrade race persisted two revisions");
        T.Equal(slot.Revisions[1].Blueprint.Provider.Title,
            fx.Manager.Get("race")!.Blueprint.Provider.Title, "persisted winner title matches memory");
    }

    private static void ConcurrentPatchesSameItem()
    {
        using var fx = new Fixture(leaseTtl: 1000.0, start: 100.0);
        fx.Deploy("dep", "fan.provider", 1, 0, new object[] { Vectors.SliderWithState("sws") });
        fx.Register("fan.provider");
        fx.SetNow(100.0);
        const int count = 16;
        using var barrier = new Barrier(count);
        var responses = new HubHttpResponse?[count];
        Task[] tasks = Enumerable.Range(0, count).Select(i => Task.Run(() =>
        {
            long rev = 2 + i;
            double value = 40 + (i % 8) * 5;
            Dictionary<string, object?> item = Vectors.Item(
                "duty", "main", "v4.slider", rev, Vectors.SliderProps(value));
            barrier.SignalAndWait();
            responses[i] = fx.Patch("fan.provider", "sws", item);
        })).ToArray();
        Task.WaitAll(tasks);

        int accepted = 0;
        int stale = 0;
        int other = 0;
        foreach (HubHttpResponse? response in responses)
        {
            if (response is null)
            {
                other++;
                continue;
            }
            JsonElement doc = T.Json(response);
            string result = doc.TryGetProperty("result", out JsonElement resultElement)
                ? resultElement.GetString() ?? ""
                : "";
            if (response.StatusCode == 200 && result == "accepted" && J.B(doc, "applied"))
                accepted++;
            else if (response.StatusCode == 409 && result == "stale")
                stale++;
            else
                other++;
        }
        T.Equal(other, 0, "concurrent patches yield only accepted or stale results");
        T.Check(accepted >= 1 && accepted <= count, "at least one concurrent patch applied");
        T.Equal(accepted + stale, count, "accepted and stale account for every concurrent patch");
        JsonElement duty = Fixture.ItemIn(fx.Snap(), "sws", "duty");
        T.Equal(J.I(duty, "stateRev"), (long)(count + 1), "final stateRev is highest concurrent revision");
        double expectedValue = 40 + ((count - 1) % 8) * 5;
        T.Equal(J.D(J.O(duty, "props"), "value"), expectedValue, "final value belongs to highest revision");
        T.Equal(J.S(duty, "kind"), "v4.slider", "kind unchanged under concurrent patches");
    }

    private static void ConcurrentEventFlood()
    {
        using var fx = new Fixture(leaseTtl: 1000.0, start: 100.0);
        fx.Deploy("dep", "fan.provider", 1, 0, new object[] { Vectors.ActionTile("tile") });
        fx.Register("fan.provider");
        fx.SetNow(100.0);
        const int workers = 4;
        const int perWorker = 300;
        using var barrier = new Barrier(workers);
        var statuses = new ConcurrentBag<(int Status, string OpId)>();
        Task[] tasks = Enumerable.Range(0, workers).Select(worker => Task.Run(() =>
        {
            barrier.SignalAndWait();
            for (int i = 0; i < perWorker; i++)
            {
                string opId = $"c{worker}:{i}";
                HubHttpResponse response = fx.Ingress(
                    "fan.provider", Vectors.Click("tile", "action", opId));
                statuses.Add((response.StatusCode, opId));
            }
        })).ToArray();
        Task.WaitAll(tasks);
        T.Equal(statuses.Count, workers * perWorker, "all concurrent event responses captured");
        T.Equal(statuses.Count(entry => entry.Status == 200), 1024,
            "concurrent flood fills queue with exactly 1024 accepted events");
        T.Equal(statuses.Count(entry => entry.Status == 429), workers * perWorker - 1024,
            "remaining concurrent events receive event_queue_full");
        T.Equal(statuses.Count(entry => entry.Status != 200 && entry.Status != 429), 0,
            "no unexpected statuses under event concurrency");
        T.Equal(fx.Runtime.SnapshotSeq, 2L, "click flood does not bump snapshot seq");

        JsonElement[] events = J.A(T.Json(fx.Poll("fan.provider")), "events");
        T.Equal(events.Length, 1024, "all concurrently accepted events are queued");
        T.Equal(events.Select(e => J.S(J.O(e, "event"), "opId")).Distinct().Count(), 1024,
            "no duplicate accepted opIds");
        T.Equal(events.Select(e => J.I(e, "seq")).Distinct().Count(), 1024, "all event seqs unique");
        T.Equal(events.Select(e => J.I(e, "seq")).Min(), 1L, "event seqs start at 1");
        T.Equal(events.Select(e => J.I(e, "seq")).Max(), 1024L, "event seqs end at 1024");

        (int Status, string OpId) rejected = statuses.First(entry => entry.Status == 429);
        HubHttpResponse retry = fx.Ingress("fan.provider", Vectors.Click("tile", "action", rejected.OpId));
        T.Equal(retry.StatusCode, 200, "concurrently rejected opId reusable after drain");
    }

    private static void ConcurrentReadsWhileWriting()
    {
        using var fx = new Fixture(leaseTtl: 1000.0, start: 100.0);
        fx.Deploy("dep", "fan.provider", 1, 0, new object[] { Vectors.SliderWithState("sws") });
        fx.Register("fan.provider");
        fx.SetNow(100.0);
        int readFailures = 0;
        int readOk = 0;
        using var cts = new CancellationTokenSource();
        Task[] readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    HubHttpResponse response = fx.Runtime.GetSnapshot(null);
                    if (response.StatusCode != 200)
                    {
                        Interlocked.Increment(ref readFailures);
                        continue;
                    }
                    using JsonDocument document = JsonDocument.Parse(response.Body);
                    JsonElement root = document.RootElement;
                    if (root.GetProperty("schemaVersion").GetInt32() != 4 ||
                        !root.TryGetProperty("providers", out JsonElement ignoredProviders) ||
                        !root.TryGetProperty("seq", out JsonElement ignoredSeq))
                    {
                        Interlocked.Increment(ref readFailures);
                        continue;
                    }
                    HubHttpResponse filtered = fx.Runtime.GetSnapshot("fan.provider");
                    if (filtered.StatusCode != 200)
                        Interlocked.Increment(ref readFailures);
                    Interlocked.Increment(ref readOk);
                }
                catch
                {
                    Interlocked.Increment(ref readFailures);
                }
            }
        })).ToArray();
        Task statuses = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    if (fx.Runtime.GetProviderStatuses().Count != 1)
                        Interlocked.Increment(ref readFailures);
                }
                catch
                {
                    Interlocked.Increment(ref readFailures);
                }
            }
        });

        int writeFailures = 0;
        for (int i = 0; i < 60; i++)
        {
            long rev = 2 + i;
            double value = 40 + (i % 12) * 5;
            HubHttpResponse response = fx.Patch("fan.provider", "sws",
                Vectors.Item("duty", "main", "v4.slider", rev, Vectors.SliderProps(value)));
            if (response.StatusCode != 200)
                writeFailures++;
        }
        cts.Cancel();
        Task.WaitAll(readers.Append(statuses).ToArray(), TimeSpan.FromSeconds(10));
        T.Equal(writeFailures, 0, "writer patches all accepted amid concurrent reads");
        T.Equal(readFailures, 0, "concurrent snapshot/status reads never failed or saw invalid JSON");
        T.Check(readOk > 0, "concurrent readers performed work");
        T.Equal(J.I(Fixture.ItemIn(fx.Snap(), "sws", "duty"), "stateRev"), 61L,
            "final stateRev after concurrent reads and writes");
    }
}
