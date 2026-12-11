using System.Text.Json;
using System.Text.Json.Nodes;
using BackgroundTools.Outbound;
using ClaudeHeadless;
using PyCompat;
using WinBackground;

namespace MeetingSummaries;

/// <summary>meeting-summaries: a draft summary of each meeting transcript, written by Claude Code for you to review.
///
///     meeting-summaries config                 create the settings file (if missing) and say where it is
///     meeting-summaries draft &lt;transcript&gt;     draft one, into summaries/ beside it (--out to write elsewhere)
///     meeting-summaries hook                   for an after-run report: raise each new transcript (1.4.0) and queue a draft of each new
///                                              transcript, then start working through the queue
///     meeting-summaries check &lt;summary&gt;...     check a summary's quotes against its transcript
///     meeting-summaries dictation &lt;transcript&gt;...   lines that may be instructions dictated to an assistant
///     meeting-summaries autostart on           work through queued drafts every 15 minutes (off, status)
///     meeting-summaries run-queue              work through queued drafts now (what the hook and the task run)
///     meeting-summaries share summary &lt;summary&gt; [--yes]   preview (or post) a finalised summary's attendee version
///                                              to its meeting's chat, if a [[share]] rule opts the meeting in (1.5.0)
///     meeting-summaries share transcript &lt;transcript&gt; [--yes] [--external]   preview (or post) a transcript to its
///                                              meeting's chat on request, rule or not (1.6.0)
///     meeting-summaries check-shares           the 15-minute check: finalised summaries' posts and shareable versions (1.7.0)
///     meeting-summaries shareable &lt;summary&gt;    draft a summary's shareable version (1.7.0)
///     meeting-summaries share shareable &lt;file&gt;... [--to NAME]... [--yes]   post shareable versions (1.7.0)
///     meeting-summaries share-stats            the posted-unedited run, by series and kind (1.7.0)
///     meeting-summaries capabilities           what it honours: pause, outbound-guard (1.13.0)</summary>
public static class Cli
{
    /// <summary>From the build (Directory.Build.props, or the release's -p:Version from its tag).</summary>
    public static readonly string Version = System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(Cli).Assembly)?.InformationalVersion ?? "unknown";

    public const string Usage = """
        usage: meeting-summaries [-h] [--version] [--config CONFIG] {config,draft,hook,check,dictation,autostart,run-queue,share,check-shares,shareable,share-stats,capabilities} ...

        meeting-summaries: a draft summary of each meeting transcript, written by Claude Code for you to review.

            meeting-summaries config                 create the settings file (if missing) and say where it is
            meeting-summaries draft <transcript>     draft one, into summaries/ beside it (--out to write elsewhere)
            meeting-summaries hook                   for an after-run report: post opted-in transcripts to their
                                                     meeting's chat, raise each new transcript, queue a draft of
                                                     each, then start working through the queue
            meeting-summaries check <summary>...     check a summary's quotes against its transcript
            meeting-summaries dictation <transcript>...   lines that may be instructions dictated to an assistant
            meeting-summaries autostart on           work through queued drafts every 15 minutes (off, status)
            meeting-summaries run-queue              work through queued drafts now
            meeting-summaries share summary <summary> [--yes]
                                                     preview (or, with --yes, post) a finalised summary's attendee
                                                     version to its meeting's chat, if a [[share]] rule opts it in
            meeting-summaries share transcript <transcript> [--yes] [--external]
                                                     preview (or, with --yes, post) a transcript to its meeting's
                                                     chat because you ask, rule or not; --external allows
                                                     attendees outside org_domains
            meeting-summaries share shareable <file>... [--to NAME]... [--message FILE] [--copy-to DIR] [--external] [--yes]
                                                     preview (or post) shareable versions with their PDF and
                                                     Markdown, one post per chat (the rule's shareable_to, or --to)
                --allow-term ALIAS, --allow ID       with --yes, on any share: post despite one outbound guard
                                                     finding, by hand and on the record (each repeatable)
            meeting-summaries shareable <summary> [--raise]
                                                     draft a finalised summary's shareable version now; --raise
                                                     raises it for review (or, on "auto", posts it)
            meeting-summaries check-shares           finalised summaries whose [[share]] rule says "ask" or "auto":
                                                     raise, post, or have the shareable version drafted
            meeting-summaries check-shares autostart on   run it every 15 minutes (off, status)
            meeting-summaries share-stats [--json]   posts made without an edit, in a row, by series and kind
            meeting-summaries capabilities           what it honours, one a line: pause, outbound-guard
        """;

    private static int Bad(SummariesHost host, string message)
    {
        host.Err.WriteLine("usage: meeting-summaries [-h] [--version] [--config CONFIG] {config,draft,hook,check,dictation,autostart,run-queue,share,check-shares,shareable,share-stats,capabilities} ...");
        host.Err.WriteLine($"meeting-summaries: error: {message}");
        return 2;
    }

    public static int Run(IReadOnlyList<string> args, SummariesHost host)
    {
        try
        {
            return RunCommand(args, host);
        }
        finally
        {
            host.FlushRedacted();
        }
    }

    /// <summary>1.13.0: from here on, the run's log, console and notifications have the need-to-know terms redacted to
    /// their aliases (the outbound guard's tiers beside the settings); returns the log to use.</summary>
    private static Action<string> Redacting(Config config, SummariesHost host, Action<string> log)
    {
        host.Redacting(text => Gates.Redact(config, text));
        return line => log(Gates.Redact(config, line));
    }

    private static int RunCommand(IReadOnlyList<string> args, SummariesHost host)
    {
        string? configPath = null;
        var i = 0;
        for (; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                host.Out.WriteLine(Usage);
                return 0;
            }
            if (arg == "--version")
            {
                host.Out.WriteLine(Version);
                return 0;
            }
            if (arg == "--config")
            {
                if (i + 1 >= args.Count)
                    return Bad(host, "argument --config: expected one argument");
                configPath = args[++i];
            }
            else if (arg.StartsWith("--config=", StringComparison.Ordinal))
                configPath = arg["--config=".Length..];
            else
                break;
        }
        if (i >= args.Count)
            return Bad(host, "the following arguments are required: command");
        var command = args[i];
        var rest = args.Skip(i + 1).ToList();
        switch (command)
        {
            case "capabilities":
                return rest.Count > 0 ? Bad(host, $"unrecognized arguments: {string.Join(' ', rest)}") : Gates.Capabilities(host.Out);
            case "config":
                if (rest.Count > 0)
                    return Bad(host, $"unrecognized arguments: {string.Join(' ', rest)}");
                host.Out.WriteLine(configPath ?? Config.CreateDefault(host.Env));
                return 0;
            case "check":
                return rest.Count == 0 ? Bad(host, "the following arguments are required: summaries") : CheckCommand(rest, host);
            case "dictation":
                return rest.Count == 0 ? Bad(host, "the following arguments are required: transcripts") : DictationCommand(rest, configPath, host);
            case "autostart":
                // The queue belongs to the seat, so it's claude-headless's task.
                if (rest.Count == 1 && rest[0] == "restart")
                {
                    host.Out.WriteLine("Nothing to restart: the queue's task starts a fresh run each time.");
                    return 0;
                }
                if (rest.Count != 1 || rest[0] is not ("on" or "off" or "status"))
                    return Bad(host, "argument action: invalid choice (choose from 'on', 'off', 'status')");
                return HeadlessCli.Run(["autostart", rest[0]], host.Headless());
            case "run-queue":
                return rest.Count > 0 ? Bad(host, $"unrecognized arguments: {string.Join(' ', rest)}") : HeadlessCli.Run(["run-queue"], host.Headless());
            case "share":
                return ShareCommand(rest, configPath, host);
            case "check-shares":
            case "shareable":
            case "share-stats":
                return SharingCommand(command, rest, configPath, host);
            case "hook":
            case "draft":
                break;
            default:
                return Bad(host, $"argument command: invalid choice: '{command}' (choose from 'config', 'draft', 'hook', 'check', 'dictation', 'autostart', 'run-queue', 'share', 'check-shares', 'shareable', 'share-stats', 'capabilities')");
        }

        string? transcriptArg = null, outArg = null;
        for (var k = 0; k < rest.Count; k++)
        {
            if (command == "draft" && rest[k] == "--out" && k + 1 < rest.Count)
                outArg = rest[++k];
            else if (command == "draft" && rest[k].StartsWith("--out=", StringComparison.Ordinal))
                outArg = rest[k]["--out=".Length..];
            else if (command == "draft" && transcriptArg is null && !rest[k].StartsWith('-'))
                transcriptArg = rest[k];
            else
                return Bad(host, $"unrecognized arguments: {string.Join(' ', rest.Skip(k))}");
        }
        if (command == "draft" && transcriptArg is null)
            return Bad(host, "the following arguments are required: transcript");

        Config config;
        try
        {
            config = Config.Load(configPath, host.Env);
        }
        catch (ConfigError error)
        {
            host.Err.WriteLine(error.Message);
            return 2;
        }
        var log = Redacting(config, host, Logger.Create(config.LogFile, host.LogEcho, stampEcho: false));

        if (command == "hook")
            return Hook(config, log, host);
        var transcript = PyPath.Resolve(transcriptArg!);
        if (!File.Exists(transcript) && !Directory.Exists(transcript))
        {
            log($"no such transcript: {transcript}");
            return 2;
        }
        try
        {
            var status = Draft.WriteDraft(config, transcript, log, host, outArg is null ? null : PyPath.Resolve(outArg));
            return status == "limit" ? 1 : 0;
        }
        catch (Exception error)
        {
            log($"{Paths.Name(transcript)}: FAILED: {error.Message}");
            host.Notify("Summary draft failed", [Paths.Name(transcript), $"Log: {config.LogFile}"]);
            return 1;
        }
    }

    /// <summary>stdin: teams-transcripts' after_run report (a list of results with "path"), doc-filer's
    /// ({"written": [...]}), or a plain list of paths, one per line.</summary>
    private static int Hook(Config config, Action<string> log, SummariesHost host)
    {
        var raw = host.Stdin().ReadToEnd();
        JsonNode? data;
        try
        {
            data = PyStr.Strip(raw).Length > 0 ? PyJson.Parse(raw) : new JsonArray();
        }
        catch (JsonException)
        {
            data = new JsonArray(PyStr.SplitLines(raw).Select(PyStr.Strip).Where(l => l.Length > 0).Select(l => (JsonNode?)JsonValue.Create(l)).ToArray());
        }
        var items = data is JsonObject o ? o["written"] as JsonArray ?? [] : data as JsonArray ?? [];
        var paths = items.Select(item => item is JsonObject d
                ? FirstTruthy(d["path"], d["file"]) ?? ""
                : Py.Str(item))
            .Select(p => p.Length == 0 ? "." : p);
        var given = paths.Where(p => File.Exists(p) || Directory.Exists(p)).Select(PyPath.Resolve).ToList();
        try
        {
            Share.Transcripts(config, given, log, host);   // 1.5.0: only with [[share]] rules; never stops the rest
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log($"sharing transcripts failed: {error.Message}");
            host.Notify("Posting a transcript failed", [error.Message, $"Log: {config.LogFile}"]);
        }
        Raise(config, given, log, host);
        var wanted = config.HookDrafts ? given.Where(config.Wanted).ToList() : [];
        foreach (var transcript in wanted)
        {
            host.Queue.Add(host.DraftCommand(config, transcript), config.Workspace);
            log($"queued a draft: {config.Relative(transcript)}");
        }
        if (wanted.Count > 0 || host.Queue.Pending().Count > 0)
            host.StartQueueRunner(config, log);   // in the background, so the hook returns in seconds; a second runner just exits
        return 0;
    }

    /// <summary>1.4.0: each file the hook is given that the settings say to raise becomes an item in the review queue
    /// for the next session: a [[raise]] rule's type, or a "transcript" (raise_transcripts), swept for lines dictated
    /// to the assistant and saying whether a summary is wanted. The hook is given only what's new or changed
    /// (doc-filer reports a file only when its content changed), so each is raised once.</summary>
    private static void Raise(Config config, IReadOnlyList<string> files, Action<string> log, SummariesHost host)
    {
        if (config.Review is not { } review || (config.Raise.Count == 0 && config.RaiseTranscripts.Count == 0))
            return;
        var queue = review.Open();
        var arrived = host.Now().ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var file in files.Where(File.Exists))
        {
            string rel;
            try
            {
                rel = config.Relative(file);
            }
            catch (ArgumentException)
            {
                continue;
            }
            var rule = config.Raise.FirstOrDefault(r => Paths.FnMatch(rel, r.Match));
            var transcript = rule is null && config.RaiseTranscripts.Any(g => Paths.FnMatch(rel, g))
                             && !$"/{rel}".Contains($"/{config.Summaries}/", StringComparison.Ordinal);
            if (rule is null && !transcript)
                continue;
            var found = rule is null || rule.Sweep ? Dictation.Find(PyStr.ReadText(file), config.Dictation) : [];
            var dictation = new JsonArray(found.Select(f => (JsonNode)new JsonObject { ["line"] = int.Parse(f.Line, System.Globalization.CultureInfo.InvariantCulture), ["text"] = f.Text }).ToArray());
            var fields = new JsonObject
            {
                ["arrived"] = arrived, ["path"] = rel, ["summary_needed"] = rule is null && config.Wanted(file), ["dictation"] = dictation,
                ["title"] = rel,
            };
            if (rule?.Note is { } note)
                fields["note"] = note;
            queue.Add(review.Source, rule?.Type ?? "transcript", fields);
            log($"raised {rel}" + (rule is not null ? $" ({rule.Type})" : "") + (found.Count > 0 ? $", {found.Count} dictation candidate(s)" : ""));
        }
    }

    private const string ShareUsage =
        "usage: meeting-summaries share summary <summary> [--yes] | share transcript <transcript> [--yes] [--external]"
        + " | share shareable <file>... [--to NAME]... [--message FILE] [--copy-to DIR] [--external] [--yes]"
        + "; with --yes, --allow-term ALIAS and --allow ID (each repeatable)";

    /// <summary>Takes --allow-term ALIAS and --allow ID (each repeatable; 1.13.0) out of the arguments: the owner's
    /// overrides of the outbound guard's findings, for this post only. Null (and why) when one has no value.</summary>
    private static Allowances? TakeAllowances(List<string> rest, out string? problem)
    {
        List<string> terms = [], ids = [];
        problem = null;
        for (var k = 0; k < rest.Count;)
        {
            var arg = rest[k];
            var (into, flag) = arg == "--allow-term" || arg.StartsWith("--allow-term=", StringComparison.Ordinal) ? (terms, "--allow-term")
                : arg == "--allow" || arg.StartsWith("--allow=", StringComparison.Ordinal) ? (ids, "--allow")
                : (null, "");
            if (into is null)
            {
                k++;
                continue;
            }
            string? value;
            if (arg.Length > flag.Length)
            {
                value = arg[(flag.Length + 1)..];
                rest.RemoveAt(k);
            }
            else
            {
                value = k + 1 < rest.Count ? rest[k + 1] : null;
                rest.RemoveRange(k, value is null ? 1 : 2);
            }
            if (string.IsNullOrWhiteSpace(value))
            {
                problem = $"argument {flag}: expected {(flag == "--allow" ? "a finding's id (secret-1, draft, ...)" : "a need-to-know term's alias")}";
                return null;
            }
            into.Add(value);
        }
        return Allowances.From(terms, ids);
    }

    /// <summary>share summary &lt;summary&gt; [--yes]; share transcript &lt;transcript&gt; [--yes] [--external] (1.6.0);
    /// share shareable &lt;file&gt;... (1.7.0).</summary>
    private static int ShareCommand(List<string> rest, string? configPath, SummariesHost host)
    {
        if (rest.Count > 0 && rest[0] == "shareable")
            return ShareShareable(rest.Skip(1).ToList(), configPath, host);
        if (TakeAllowances(rest, out var problem) is not { } allow)
            return Bad(host, problem!);
        var yes = rest.Remove("--yes");
        if (!allow.IsEmpty && !yes)
            return Bad(host, "--allow-term and --allow go with --yes: preview first, then post with the override");
        var external = rest.Remove("--external");
        if (rest.Count != 2 || rest[0] is not ("summary" or "transcript") || rest[1].StartsWith('-') || (external && rest[0] == "summary"))
            return Bad(host, ShareUsage);
        Config config;
        try
        {
            config = Config.Load(configPath, host.Env);
        }
        catch (ConfigError error)
        {
            host.Err.WriteLine(error.Message);
            return 2;
        }
        var log = Redacting(config, host, Logger.Create(config.LogFile, null, stampEcho: false));
        return rest[0] == "transcript"
            ? Share.TranscriptOnRequest(config, rest[1], yes, external, log, host, allow)
            : Share.Summary(config, rest[1], yes, log, host, allow);
    }

    private static int ShareShareable(List<string> rest, string? configPath, SummariesHost host)
    {
        if (TakeAllowances(rest, out var problem) is not { } allow)
            return Bad(host, problem!);
        var files = new List<string>();
        var to = new List<string>();
        string? message = null, copyTo = null;
        bool yes = false, external = false;
        for (var k = 0; k < rest.Count; k++)
        {
            var arg = rest[k];
            string? Value() => k + 1 < rest.Count ? rest[++k] : null;
            switch (arg)
            {
                case "--yes":
                    yes = true;
                    break;
                case "--external":
                    external = true;
                    break;
                case "--to":
                    if (Value() is not { Length: > 0 } name)
                        return Bad(host, "argument --to: expected a name (\"meeting\", a teams-post target, or a chat id)");
                    to.Add(name);
                    break;
                case "--message":
                    message = Value();
                    if (message is null)
                        return Bad(host, "argument --message: expected a file");
                    break;
                case "--copy-to":
                    copyTo = Value();
                    if (copyTo is null)
                        return Bad(host, "argument --copy-to: expected a folder");
                    break;
                default:
                    if (arg.StartsWith('-'))
                        return Bad(host, ShareUsage);
                    files.Add(arg);
                    break;
            }
        }
        if (files.Count == 0)
            return Bad(host, ShareUsage);
        if (!allow.IsEmpty && !yes)
            return Bad(host, "--allow-term and --allow go with --yes: preview first, then post with the override");
        if (LoadFor(configPath, host) is not { } config)
            return 2;
        var log = Redacting(config, host, Logger.Create(config.LogFile, null, stampEcho: false));
        try
        {
            return Shareable.Post(config, files, to, message is null ? null : PyPath.Resolve(message), copyTo, external, yes, log, host, allow);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            host.Err.WriteLine($"meeting-summaries: {error.Message}");
            return 1;
        }
    }

    private static Config? LoadFor(string? configPath, SummariesHost host)
    {
        try
        {
            return Config.Load(configPath, host.Env);
        }
        catch (ConfigError error)
        {
            host.Err.WriteLine(error.Message);
            return null;
        }
    }

    /// <summary>check-shares [autostart on|off|status|restart]; shareable &lt;summary&gt; [--raise]; share-stats [--json] (1.7.0).</summary>
    private static int SharingCommand(string command, List<string> rest, string? configPath, SummariesHost host)
    {
        if (command == "check-shares")
        {
            var autostart = rest.Count == 2 && rest[0] == "autostart" && rest[1] is "on" or "off" or "status" or "restart";
            if (!autostart && rest.Count != 0)
                return Bad(host, "usage: meeting-summaries check-shares [autostart on|off|status]");
            if (LoadFor(configPath, host) is not { } c)
                return 2;
            if (autostart)
                return ShareChecks.Autostart(rest[1], c, host);
            var log = Redacting(c, host, Logger.Create(c.LogFile, host.LogEcho, stampEcho: false));
            try
            {
                // A pass just after a wake or logon that fails on a file lock, the network or the sign-in is tried
                // again quietly (after 15 s, then every 30 s) until settle_minutes have passed; only then notified.
                return Settle.Run(() => ShareChecks.Check(c, log, host), log, host.Settle);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                log($"check-shares FAILED: {FailureText.Line(error)}{Settle.Note(error)}");
                host.Notify("Checking summaries to share failed", [error.Message + Settle.Note(error), $"Log: {c.LogFile}"]);
                return 1;
            }
        }
        if (command == "share-stats")
        {
            if (!(rest.Count == 0 || (rest.Count == 1 && rest[0] == "--json")))
                return Bad(host, "usage: meeting-summaries share-stats [--json]");
            return LoadFor(configPath, host) is { } c ? ShareChecks.StatsCommand(c, rest.Count == 1, host.Out) : 2;
        }
        var raise = rest.Remove("--raise");
        if (rest.Count != 1 || rest[0].StartsWith('-'))
            return Bad(host, "usage: meeting-summaries shareable <summary> [--raise]");
        if (LoadFor(configPath, host) is not { } config)
            return 2;
        var draftLog = Redacting(config, host, Logger.Create(config.LogFile, host.LogEcho, stampEcho: false));
        try
        {
            return Shareable.Draft(config, rest[0], raise, draftLog, host);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            draftLog($"{Paths.Name(rest[0])}: shareable version FAILED: {error.Message}");
            host.Notify("Shareable version failed", [Paths.Name(rest[0]), $"Log: {config.LogFile}"]);
            return 1;
        }
    }

    private static string? FirstTruthy(params JsonNode?[] values) =>
        values.FirstOrDefault(Py.Truthy) is { } v ? Py.Str(v) : null;

    private static int CheckCommand(List<string> paths, SummariesHost host)
    {
        var worst = 0;
        foreach (var given in paths)
        {
            var path = PyPath.Pure(given);
            try
            {
                var summary = PyStr.ReadText(path);
                var (count, doubtful) = QuoteCheck.Check(summary, QuoteCheck.TranscriptsFor(path, summary));
                host.Out.WriteLine($"{path}: {count} quotes, {doubtful.Count} to verify");
                foreach (var d in doubtful)
                {
                    host.Out.WriteLine($"  \"{d.Quote}\" ({d.Why})");
                    host.Out.WriteLine($"      transcript: {d.Found}");
                }
                worst = Math.Max(worst, doubtful.Count);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Text.DecoderFallbackException)
            {
                // Python stops here with a traceback; this says why, and stops too.
                host.Out.Flush();
                host.Err.WriteLine($"meeting-summaries: {path}: {error.Message}");
                return 1;
            }
        }
        return worst > 0 ? 1 : 0;
    }

    private static int DictationCommand(List<string> paths, string? configPath, SummariesHost host)
    {
        IReadOnlyList<string>? names;
        try
        {
            names = Config.Load(configPath, host.Env).Dictation;
        }
        catch (ConfigError)
        {
            names = null;
        }
        foreach (var given in paths)
        {
            var path = PyPath.Pure(given);
            List<Dictation.Found> found;
            try
            {
                found = Dictation.Find(PyStr.ReadText(path), names);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                host.Out.Flush();
                host.Err.WriteLine($"meeting-summaries: {path}: {error.Message}");
                return 1;
            }
            host.Out.WriteLine($"{path}: {found.Count} candidate(s)");
            foreach (var f in found)
                host.Out.WriteLine($"  {f.Line}: {f.Text}");
        }
        return 0;
    }
}
