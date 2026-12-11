using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BackgroundTools.Outbound;
using BackgroundTools.WriteDoor;
using PyCompat;
using WinBackground;

namespace MeetingSummaries;

/// <summary>What check-shares and the share commands keep between runs (1.7.0), in one JSON file beside share_state:
/// each rule's since per kind, what check-shares has dealt with (so nothing is raised twice), each shareable draft's
/// fingerprint as drafted and each preview message's as written (so a post knows whether the owner edited it first).</summary>
public sealed class ChecksState
{
    /// <summary>"rule key|kind" → the date (yyyy-MM-dd) check-shares first saw that kind switched on.</summary>
    public Dictionary<string, string> Since { get; } = new(StringComparer.Ordinal);

    /// <summary>"summary (relative)|kind" → what was done and when ("asked 2026-12-02 10:15").</summary>
    public Dictionary<string, string> Done { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A shareable version's full path → its fingerprint as drafted.</summary>
    public Dictionary<string, string> Drafts { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A preview message file's full path → its fingerprint as written.</summary>
    public Dictionary<string, string> Previews { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>check-shares, the 15-minute check (1.7.0): for each finalised summary whose [[share]] rule has "ask" or
/// "auto" for the attendee version or the shareable version, of a meeting on or after the rule's since, with nothing
/// recorded for that kind: the attendee version raised as a share/ask item with its preview ("ask") or posted
/// ("auto"); the shareable version's draft queued as a job, which raises a share/shareable-draft item, or on "auto"
/// posts it. Hard stops hold an "auto" post back as an item with the reasons. And share-stats, the posted-unedited run.</summary>
public static class ShareChecks
{
    public const string TaskName = "meeting-summaries check-shares";

    private const string LockName = "meeting-summaries-share-checks";

    private static readonly string[] Kinds = ["summary", "shareable"];

    // ---------------------------------------------------------------- the state

    /// <summary>A text's fingerprint for "was it edited": line ends and the [DRAFT] marker don't count.</summary>
    public static string Fingerprint(string text)
    {
        var normal = text.Replace("\r\n", "\n").Replace("[DRAFT] ", "").Replace("[DRAFT]", "").TrimEnd();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normal)));
    }

    public static ChecksState Load(Config config)
    {
        var state = new ChecksState();
        var path = config.Sharing.ChecksFile;
        if (path.Length == 0 || !File.Exists(path))
            return state;
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllBytes(path));
        }
        catch (JsonException error)
        {
            throw new IOException($"{path} isn't readable JSON ({error.Message}); it records what check-shares has done, so fix or move it.", error);
        }
        void Fill(string key, Dictionary<string, string> into)
        {
            foreach (var (k, v) in root?[key] as JsonObject ?? [])
                if (v is JsonValue value && value.TryGetValue<string>(out var text))
                    into[k] = text;
        }
        Fill("since", state.Since);
        Fill("done", state.Done);
        Fill("drafts", state.Drafts);
        Fill("previews", state.Previews);
        return state;
    }

    /// <summary>Changes the state under a lock between processes (the check, a queued draft, a session).</summary>
    public static void Update(Config config, Action<ChecksState> change)
    {
        var path = config.Sharing.ChecksFile;
        if (path.Length == 0)
            return;
        using var held = new NamedLock(LockName);
        held.Acquire(30);
        var state = Load(config);
        change(state);
        JsonObject Map(Dictionary<string, string> from) =>
            new(from.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value))));
        var root = new JsonObject
        {
            ["since"] = Map(state.Since),
            ["done"] = Map(state.Done),
            ["drafts"] = Map(state.Drafts),
            ["previews"] = Map(state.Previews),
        };
        AtomicFile.Write(path, new UTF8Encoding(false).GetBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n"),
            "meeting-summaries' record of what check-shares has done");
    }

    private static string SinceKey(ShareRule rule, string kind) => $"{rule.Key}|{kind}";

    /// <summary>The rule's since for a kind: its own, else when check-shares first saw it switched on.</summary>
    public static DateOnly? SinceOf(ChecksState state, ShareRule rule, string kind) =>
        rule.Since ?? (state.Since.TryGetValue(SinceKey(rule, kind), out var text)
                       && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null);

    // ---------------------------------------------------------------- check-shares

    /// <summary>One pass. No rule with "ask" or "auto" for a summary kind: nothing is read, and nothing signs in.</summary>
    public static int Check(Config config, Action<string> log, SummariesHost host)
    {
        var rules = config.Sharing.Rules.Where(r => r.Summary != ShareMode.Off || r.Shareable != ShareMode.Off).ToList();
        if (rules.Count == 0)
            return 0;
        var today = DateOnly.FromDateTime(host.Today()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var state = Load(config);
        var switchedOn = rules.SelectMany(r => Kinds.Where(k => r.Mode(k) != ShareMode.Off && r.Since is null && !state.Since.ContainsKey(SinceKey(r, k)))
            .Select(k => SinceKey(r, k))).ToList();
        if (switchedOn.Count > 0)
        {
            Update(config, s =>
            {
                foreach (var key in switchedOn)
                    s.Since.TryAdd(key, today);
            });
            state = Load(config);
            log($"check-shares: {switchedOn.Count} rule kind(s) switched on; only meetings from {today} are picked up");
        }
        var earliest = rules.SelectMany(r => Kinds.Where(k => r.Mode(k) != ShareMode.Off).Select(k => SinceOf(state, r, k))).Min() ?? DateOnly.MaxValue;
        var queued = 0;
        WriteDoor? door = null;   // 1.13.0: opened when something is to be posted or asked
        foreach (var path in Summaries(config))
        {
            // Cheap first: a summary named for a day before every since isn't read.
            var name = Paths.Name(path);
            if (name.Length >= 10 && DateOnly.TryParseExact(name[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var named)
                && named < earliest)
                continue;
            string rel;
            try
            {
                rel = config.Relative(path);
            }
            catch (ArgumentException)
            {
                continue;
            }
            if (Kinds.All(k => state.Done.ContainsKey($"{rel}|{k}")))
                continue;
            Share.SummaryInfo info;
            try
            {
                info = Share.ReadSummary(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                log($"check-shares: {rel}: can't be read ({error.Message})");
                continue;
            }
            if (Share.NotFinalised(config, info.Text).Count > 0 || info.Date is not { } date)
                continue;
            foreach (var kind in Kinds)
            {
                if (state.Done.ContainsKey($"{rel}|{kind}"))
                    continue;
                var candidates = Share.RulesFor(config, info, r => r.Mode(kind) != ShareMode.Off);
                if (candidates.Count == 0 || SinceOf(state, candidates[0], kind) is not { } since || date < since)
                    continue;
                var done = kind == "summary"
                    ? AttendeeVersion(config, info, rel, log, host, () => door ??= Gates.Door(config, host, log))
                    : ShareableVersion(config, info, rel, candidates, log, host);
                if (done is null)
                    continue;   // the calendar couldn't be read: the next pass tries again
                if (done == "queued")
                    queued++;
                Update(config, s => s.Done[$"{rel}|{kind}"] = $"{done} {host.Now().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}");
            }
        }
        if (queued > 0)
            host.StartQueueRunner(config, log);
        return 0;
    }

    /// <summary>The summaries in the workspace: every file in a folder named for summaries, outside hidden folders,
    /// team/ and me/ (personnel records, never shared) and the shareable folder (shareable and, from 1.9.0, attendee
    /// versions, mirroring the summaries' paths); OneDrive's online-only files skipped,
    /// so a pass never starts a download.</summary>
    public static IEnumerable<string> Summaries(Config config)
    {
        var shares = PyPath.Pure(config.Sharing.ShareableFolder).TrimEnd('\\');
        var pending = new Stack<string>();
        pending.Push(config.Workspace);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(folder).ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var child in children)
            {
                var name = Paths.Name(child);
                if (name.StartsWith('.') || string.Equals(PyPath.Pure(child), shares, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(folder, config.Workspace, StringComparison.OrdinalIgnoreCase) && name is "team" or "me")
                    continue;
                if (string.Equals(name, config.Summaries, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var file in Directory.EnumerateFiles(child, "*.md"))
                        if (!OnlineOnly(file))
                            yield return file;
                }
                else
                    pending.Push(child);
            }
        }
    }

    private static bool OnlineOnly(string file)
    {
        const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
        try
        {
            var attributes = File.GetAttributes(file);
            return (attributes & (RecallOnDataAccess | FileAttributes.Offline)) != 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>The attendee version: raised ("ask", or held), or posted ("auto"). Returns what was done, or null to
    /// try again next pass.</summary>
    private static string? AttendeeVersion(Config config, Share.SummaryInfo info, string rel, Action<string> log, SummariesHost host,
        Func<WriteDoor> door)
    {
        var plan = Share.PlanSummary(config, info, log, host);
        if (plan.NotOptedIn is not null)
            return "not opted in";
        if (plan.Posted is not null)
            return "posted already";
        if (plan.OneVersion)
            return "one version per chat";
        if (plan.CalendarFailed)
        {
            log($"check-shares: {rel}: the calendar couldn't be read; trying again next time");
            return null;
        }
        var rule = plan.Rule!;
        var title = $"{plan.MeetingTitle} {Share.Short(plan.Date)}";
        var extra = new JsonObject
        {
            ["mode"] = Share.Lower(rule.Summary),
            ["command"] = $"meeting-summaries share summary \"{rel}\"",
            ["message"] = plan.Message,
        };
        if (plan.Reasons.Count > 0)
        {
            Share.Raise(config, host, log, Share.AskType, rel, $"{title}: attendee version held", "summary", plan.Reasons, extra);
            return "held";
        }
        if (rule.Summary == ShareMode.Ask)
        {
            Share.WriteAttendee(config, plan, log);
            // 1.13.0: the item says up front what the outbound guard would hold.
            if (Gates.Findings(door(), Share.AttendeeMessage(plan, Actor.Auto)) is { Count: > 0 } findings)
            {
                Share.Raise(config, host, log, Share.AskType, rel, $"{title}: attendee version held", "summary", findings, extra);
                return "held";
            }
            extra["preview"] = PyStr.ReadText(plan.Message);
            Share.Raise(config, host, log, Share.AskType, rel, $"{title}: attendee version ready to post", "summary", [], extra);
            return "asked";
        }
        var (argv, edited) = Share.SummaryPost(config, plan, yes: true, log, Actor.Auto, Allowances.None);
        // 1.13.0: the pause and the outbound guard. Held, it's raised for the owner and recorded as dealt with, so it's
        // never posted by itself later; a summary finalised while paused is raised the same way, even after it ends.
        var gate = Gates.Check(door(), Share.AttendeeMessage(plan, Actor.Auto), Allowances.None, "attendee version post", host.Now(),
            Gates.ArrivedAt(info.Path));
        if (!gate.Go)
        {
            Share.Raise(config, host, log, Share.AskType, rel, $"{title}: attendee version held", "summary", gate.Reasons, extra);
            return "held";
        }
        Completed done;
        try
        {
            done = host.RunTool(argv, Paths.Parent(config.Path));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Share.Raise(config, host, log, Share.FailedType, rel, title, "summary", [$"teams-post couldn't be run, or didn't finish: {error.Message}; it may have gone"]);
            return "failed";
        }
        if (done.ExitCode == WriteDoor.ExitHeld)
        {
            Share.Raise(config, host, log, Share.AskType, rel, $"{title}: attendee version held", "summary", [Share.TeamsPostHeld], extra);
            return "held";
        }
        if (done.ExitCode != 0)
        {
            Share.Raise(config, host, log, Share.FailedType, rel, title, "summary",
                [$"teams-post exited {done.ExitCode}: {PyStr.Tail(PyStr.Strip(done.StandardError + "\n" + done.StandardOutput), 400)}"]);
            return "failed";
        }
        gate.Pass.Sent();
        Share.RecordSummary(config, info, plan, edited, "auto", host, log);
        return "posted";
    }

    /// <summary>The shareable version: its draft queued (the job raises the item, or on "auto" posts it). Returns what
    /// was done, or null to try again next pass.</summary>
    private static string? ShareableVersion(Config config, Share.SummaryInfo info, string rel, List<ShareRule> candidates, Action<string> log,
        SummariesHost host)
    {
        if (Share.SharedEntries(info.Text).Any(e => e.StartsWith("shareable ", StringComparison.Ordinal)))
            return "posted already";
        if (File.Exists(Shareable.PathFor(config, info.Path)))
            return "drafted already";
        if (candidates.Any(r => r.Organiser is not null))
        {
            var found = Share.FindMeeting(config, host, info.Meeting, log, out var failed);
            if (failed)
                return null;
            if (found is not null && !candidates.Any(r => r.OrganisedBy(found.Organiser)))
                return "not opted in";
        }
        host.Queue.Add(host.ShareableCommand(config, info.Path), config.Workspace);
        log($"check-shares: {rel}: shareable version's draft queued");
        return "queued";
    }

    // ---------------------------------------------------------------- share-stats

    /// <summary>One series and kind's posts: the run of reviewed posts made without an edit, newest first; how many
    /// posts in all, how many went by themselves ("auto"), how many before 1.7.0 (unknown); the last edit.</summary>
    public sealed record Stat(string Series, string Kind, int Run, int Posts, int Auto, int Unknown, string? LastEdit);

    public static List<Stat> Stats(Config config)
    {
        var events = Share.LoadState(config)
            .GroupBy(r => (Transcript: r.Transcript.ToLowerInvariant(), r.Kind, r.At))
            .Select(g => (Series: Share.SeriesOf(g.First().Transcript), g.Key.Kind, g.Key.At,
                Edited: g.Any(r => r.Edited == true) ? true : g.All(r => r.Edited is null) ? (bool?)null : false,
                Auto: g.Any(r => r.By == "auto")))
            .ToList();
        var stats = new List<Stat>();
        foreach (var group in events.GroupBy(e => (e.Series, e.Kind)).OrderBy(g => g.Key.Series, StringComparer.Ordinal).ThenBy(g => g.Key.Kind, StringComparer.Ordinal))
        {
            var newest = group.OrderByDescending(e => e.At, StringComparer.Ordinal).ToList();
            var run = 0;
            foreach (var e in newest)
            {
                if (e.Auto || e.Edited is null)
                    continue;
                if (e.Edited == true)
                    break;
                run++;
            }
            stats.Add(new Stat(group.Key.Series, group.Key.Kind, run, newest.Count, newest.Count(e => e.Auto), newest.Count(e => !e.Auto && e.Edited is null),
                newest.FirstOrDefault(e => e.Edited == true).At));
        }
        return stats;
    }

    public static int StatsCommand(Config config, bool json, TextWriter output)
    {
        var stats = Stats(config);
        if (json)
        {
            output.WriteLine(new JsonArray(stats.Select(s => (JsonNode?)new JsonObject
            {
                ["series"] = s.Series, ["kind"] = s.Kind, ["unedited_run"] = s.Run, ["posts"] = s.Posts, ["auto"] = s.Auto,
                ["unknown"] = s.Unknown, ["last_edit"] = s.LastEdit,
            }).ToArray()).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        if (stats.Count == 0)
        {
            output.WriteLine("Nothing posted yet.");
            return 0;
        }
        output.WriteLine("Posted without an edit, in a row (newest first), by series and kind: the evidence for \"auto\".");
        var width = Math.Max(6, stats.Max(s => s.Series.Length));
        foreach (var s in stats)
        {
            var notes = new List<string> { $"{s.Posts} post{(s.Posts == 1 ? "" : "s")}" };
            if (s.Auto > 0)
                notes.Add($"{s.Auto} by itself");
            if (s.Unknown > 0)
                notes.Add($"{s.Unknown} before 1.7.0, not counted");
            notes.Add(s.LastEdit is null ? "never edited" : $"last edit {s.LastEdit}");
            output.WriteLine($"  {s.Series.PadRight(width)}  {s.Kind,-10} {s.Run,3} in a row  ({string.Join("; ", notes)})");
        }
        return 0;
    }

    // ---------------------------------------------------------------- its scheduled task

    /// <summary>check-shares autostart on|off|status|restart: a task of its own, every 15 minutes and at logon. A change
    /// Task Scheduler refuses (busy, another copy's task) is one line and exit 1, not a stack trace.</summary>
    public static int Autostart(string action, Config config, SummariesHost host)
    {
        try
        {
            return ChangeTask(action, config, host);
        }
        catch (TaskChangeException error)
        {
            return TaskChangeException.Report(error, host.Err, $"check-shares autostart {action}");
        }
    }

    private static int ChangeTask(string action, Config config, SummariesHost host)
    {
        var task = host.CheckSharesTask();
        switch (action)
        {
            case "on":
                var line = task.Enable(host.BackgroundExe, ["--config", config.Path, "check-shares"], null, new TaskSchedule
                {
                    AtLogon = true,
                    Every = TimeSpan.FromMinutes(15),
                    AfterUnlock = TimeSpan.FromMinutes(2),
                    KeepRunning = false,
                    TimeLimit = TimeSpan.FromMinutes(30),
                });
                host.Out.WriteLine($"Autostart is on: '{task.Name}' runs every 15 minutes, at logon and 2 minutes after each unlock.");
                host.Out.WriteLine($"  {line}");
                return 0;
            case "off":
                host.Out.WriteLine(task.Disable() ? "Autostart is off." : "Autostart was already off.");
                return 0;
            case "restart":
                host.Out.WriteLine("Nothing to restart: each check is a run of its own.");
                return 0;
            default:
                var info = task.Status();
                if (info is null)
                {
                    host.Out.WriteLine("Autostart is off.");
                    return 0;
                }
                host.Out.WriteLine($"Autostart is on ('{task.Name}').");
                foreach (var key in new[] { "state", "last_run", "last_result", "next_run" })
                    host.Out.WriteLine($"  {key.Replace('_', ' '),-12} {info.GetValueOrDefault(key, "")}");
                return 0;
        }
    }
}
