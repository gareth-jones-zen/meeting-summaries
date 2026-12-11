using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BackgroundTools.Outbound;
using BackgroundTools.WriteDoor;
using ClaudeHeadless;
using PyCompat;
using Tomlyn.Model;
using WinBackground;

namespace MeetingSummaries;

/// <summary>The shareable version of a meeting's summary (1.7.0): rewritten by Claude from the finalised summary for
/// people who weren't there (a TL;DR, key points, then the detail), with the owner's rules (share_style), checked
/// (quotes against the transcript, never_terms), then posted with its PDF and Markdown attached to the chats named,
/// or copied to a folder another store reads.
///
/// - **Drafted from the finalised summary**, never a draft one; the transcript only to check quotes. It's written to
///   shareable_folder, mirroring the summary's path and name, as "# [DRAFT] ...": no frontmatter, no owner questions.
///   **What it left out and why** goes in the review item and the output, never the file.
/// - **Posted only once [DRAFT] is off** (the owner's approval; on "auto", the tool's once the checks pass), one
///   teams-post call per chat, each with the PDF and the Markdown under friendly names, never twice to the same chat;
///   recorded per chat and copy in share_state and the summary's shared: line. **A summary's data-sensitivity line
///   doesn't stop it**: the version was written for sharing, and reviewed (or earned "auto").</summary>
public static partial class Shareable
{
    public const string DefaultMessage = "Hi all, a summary of {title} ({day}), with a TL;DR at the top; PDF and Markdown attached.";

    /// <summary>For several summaries in one post, with no --message.</summary>
    public const string SeveralMessage = "Hi all, summaries of {title}, each with a TL;DR at the top; PDF and Markdown attached.";

    /// <summary>The line in Claude's reply after the file, before what it left out.</summary>
    public const string LeftOutMarker = "===LEFT OUT===";

    /// <summary>teams-post takes up to 10 files a post: a PDF and a Markdown each.</summary>
    public const int MaxSummaries = 5;

    [GeneratedRegex(@"^#[ \t]+(?<title>.+?)[ \t]*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Heading();

    [GeneratedRegex(@"\{(title|day)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    private static readonly Regex Fences = new(@"^```(?:markdown|md)?[ \t]*\n|\n```[ \t]*$", RegexOptions.CultureInvariant);

    private static IFormatProvider En => CultureInfo.InvariantCulture;

    // ---------------------------------------------------------------- where it lives

    /// <summary>Where a summary's shareable version goes: shareable_folder, then the summary's path in the workspace.</summary>
    public static string PathFor(Config config, string summaryPath) =>
        Path.Combine(config.Sharing.ShareableFolder, config.Relative(summaryPath).Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The summary a shareable version was made from (its path under shareable_folder, in the workspace), or
    /// null if the file isn't under shareable_folder.</summary>
    public static string? SummaryFor(Config config, string shareablePath) =>
        Paths.RelativeTo(PyPath.Resolve(shareablePath), PyPath.Pure(config.Sharing.ShareableFolder)) is { } rel and not "."
            ? Path.Combine(config.Workspace, rel.Replace('/', Path.DirectorySeparatorChar))
            : null;

    /// <summary>A shareable version's title: its first "# " heading, [DRAFT] taken off.</summary>
    public static string TitleOf(string text, string fallback) =>
        Heading().Match(text) is { Success: true } m ? m.Groups["title"].Value.Replace("[DRAFT]", "").Trim() : fallback;

    // ---------------------------------------------------------------- drafting

    private const string PromptText = """
        Rewrite this meeting's finalised summary for people who weren't there, as a draft for {owner} to review before
        it's shared.

        Summary: {summary}
        {transcript}{context}{ledger}
        Read the whole summary. Use only what it says: add nothing from the transcript or anywhere else.

        The shape:
        - "# [DRAFT] <title>": a short title saying what the meeting was about, for someone who wasn't there.
        - Then an italic line: the date (as "30 November 2026") and who was there, each with their role where the
          summary or the files above give it.
        - "## TL;DR": about 100 words: what it was about, where it landed, and what happens next. Keep the summary's
          hedges, and say whose view a view is.
        - "## Key points": 6 to 8 bullets of one line each, each starting with a bold phrase; the last starts
          "**Next:**".
        - "## In more detail": the key points tidied, under ### subheadings by topic; then "### Where we landed" when
          there were working positions or decisions (say plainly if there were none), "### Next steps" (the summary's
          Actions, each with its owner) and "### Open questions".
        - No frontmatter, no "For review", no transcript notes, no questions for {owner}, and nothing personal (health,
          family, small talk). A "Raised, not committed" or "After the meeting" section is {owner}'s own tracking:
          leave it out.
        - Plain English, short sentences, bold for the point of each bullet. Keep the numbers and the names of systems,
          vendors and people. A quotation must be the speaker's words, in italics; never a paraphrase in quotation marks.
        {style}
        Output only the finished markdown, starting with "# [DRAFT]". Then a line "===LEFT OUT===", then a bullet for
        each thing you deliberately left out or softened and why, naming the rule you applied ("- Nothing." if
        nothing). No preamble, no code fences, no commentary.
        """;

    /// <summary>The drafting prompt: the tool's shape, then the owner's share_style, which wins where they differ, then
    /// (1.13.0) the outbound guard's block of the owner's need-to-know terms: never to be written in a shareable version,
    /// and named by alias in what it left out. Tiers that won't read stop the draft (ConfigError).</summary>
    public static string Prompt(Config config, string summaryRel, IReadOnlyList<string> transcriptRels)
    {
        var values = new Dictionary<string, string>
        {
            ["owner"] = config.Owner,
            ["summary"] = summaryRel,
            ["transcript"] = transcriptRels.Count > 0
                ? $"Transcript: {string.Join(", ", transcriptRels)}. Only to check a quotation's exact words; take everything else from the summary.\n"
                : "",
            ["context"] = config.Context.Count > 0 ? $"Also read, for who people are and their roles: {string.Join(", ", config.Context)}.\n" : "",
            ["ledger"] = config.Ledger is { } ledger ? $"The Settled answers in {config.Relative(ledger)} are {config.Owner}'s own: treat them as fact.\n" : "",
            ["style"] = (config.ShareStyle is { } style ? ShareStyleBlock(style) : "")
                        + (Gates.PromptBlock(config, PromptUse.Shareable) is { Length: > 0 } block ? "\n" + block : ""),
        };
        return Regex.Replace(PromptText.Replace("\r\n", "\n"), @"\{(\w+)\}", m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
    }

    /// <summary>share_style in its tiers (1.12.0), introduced: one tier exactly as before tiers; more than one composed
    /// under Tiers' headings. None at all (removed since the settings were read) is FileNotFoundException, as before.</summary>
    private static string ShareStyleBlock(string path)
    {
        var tiers = Styles.Find(path) ?? throw new FileNotFoundException($"share_style names a file that isn't there: {path}", path);
        return Styles.Block("The owner's rules for what's shared", "The rules for what's shared", Styles.Text(tiers), tiers.Count > 1);
    }

    /// <summary>Claude's reply as (the file, what it left out). The file starts at its "# " heading (any frontmatter or
    /// preamble dropped), with [DRAFT] in the heading. Throws ClaudeRunException for a reply with no heading.</summary>
    public static (string Text, List<string> LeftOut) ParseReply(string reply)
    {
        var text = Fences.Replace(PyStr.Strip(reply.Replace("\r\n", "\n")), "");
        var leftOut = new List<string>();
        var cut = text.IndexOf(LeftOutMarker, StringComparison.Ordinal);
        if (cut >= 0)
        {
            leftOut = PyStr.SplitLines(text[(cut + LeftOutMarker.Length)..]).Select(l => l.Trim()).Where(l => l.Length > 0)
                .Select(l => l.TrimStart('-', '*', ' ').Trim()).Where(l => l.Length > 0 && !l.Equals("Nothing.", StringComparison.OrdinalIgnoreCase)
                                                                     && !l.Equals("Nothing", StringComparison.OrdinalIgnoreCase)).ToList();
            text = text[..cut];
        }
        var heading = Heading().Match(text);
        if (!heading.Success)
            throw new ClaudeRunException("the reply wasn't a shareable version (no \"# \" heading): " + PyStr.Head(text, 200));
        text = text[heading.Index..].TrimEnd() + "\n";
        if (!text.StartsWith("# [DRAFT]", StringComparison.Ordinal))
            text = "# [DRAFT] " + text[2..].TrimStart();
        return (text, leftOut);
    }

    /// <summary>The quotes to verify, as lines for the item and the output (empty: all match, or none to check).</summary>
    public static List<string> QuoteDoubts(string text, string summaryPath, string summary, out string said)
    {
        try
        {
            var (count, doubtful) = QuoteCheck.Check(text, QuoteCheck.TranscriptsFor(summaryPath, summary));
            said = doubtful.Count == 0 ? $"Quotes: all {count} match the transcript." : $"Quotes: {doubtful.Count} of {count} to verify against the transcript.";
            return doubtful.Select(d => $"\"{d.Quote}\": {d.Why}. The transcript has: {d.Found}").ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or DecoderFallbackException)
        {
            said = $"Quotes weren't checked: {error.Message}.";
            return [];
        }
    }

    /// <summary>shareable &lt;summary&gt; [--raise]: drafts a finalised summary's shareable version now. --raise (what
    /// check-shares queues): then raise it for review as a share/shareable-draft item, or, on "auto", take [DRAFT] off and
    /// post it if the checks pass (if not, the item says why). At the usage limit it's queued (with --raise, so the item
    /// comes when it's drafted). 0: drafted, queued or already there; 1: refused (not finalised, personnel) or failed;
    /// 2: arguments.</summary>
    public static int Draft(Config config, string summaryArg, bool raise, Action<string> log, SummariesHost host)
    {
        var output = host.Out;
        var summaryPath = PyPath.Resolve(summaryArg);
        if (!File.Exists(summaryPath))
        {
            host.Err.WriteLine($"meeting-summaries: no summary at {summaryPath}");
            return 2;
        }
        string rel;
        try
        {
            rel = config.Relative(summaryPath);
        }
        catch (ArgumentException)
        {
            host.Err.WriteLine($"meeting-summaries: {summaryPath} isn't in the workspace ({config.Workspace})");
            return 2;
        }
        var info = Share.ReadSummary(summaryPath);
        var refused = Share.NotFinalised(config, info.Text);
        if (rel.Split('/')[0] is "team" or "me")
            refused.Add($"{rel} is under {rel.Split('/')[0]}/, which holds personnel records");
        if (refused.Count > 0)
        {
            output.WriteLine($"Not drafted ({rel}):");
            foreach (var reason in refused)
                output.WriteLine($"  - {reason}");
            log($"{rel}: shareable version not drafted: {string.Join("; ", refused)}");
            return 1;
        }
        var target = PathFor(config, summaryPath);
        if (File.Exists(target))
        {
            output.WriteLine($"Already drafted: {config.Relative(target)} (it's never overwritten; move it aside to draft it again).");
            return 0;
        }

        var transcripts = info.Transcripts.Where(File.Exists).Select(config.Relative).ToList();
        string[] command = ["-p", "--output-format", "json", "--model", config.Model,
            "--tools", "Read,Grep,Glob", "--strict-mcp-config", "--permission-mode", "dontAsk"];
        JsonObject result;
        try
        {
            result = host.Claude.Run(command, Prompt(config, rel, transcripts), config.Workspace, TimeSpan.FromMinutes(config.TimeoutMinutes));
        }
        catch (LimitReachedException limit)
        {
            var at = limit.Reset.ToString("HH:mm", En);
            if (host.Queue.Retry(host.ShareableCommand(config, summaryPath), config.Workspace, limit.Reset))
                host.Notify("Claude usage limit reached", [$"Shareable versions will carry on after {at}."]);
            output.WriteLine($"Claude's usage limit: queued for after {at}; it comes as a share/shareable-draft item when it's drafted.");
            log($"{rel}: shareable version: Claude's usage limit; queued for after {PyTime.Day(limit.Reset)} {at}");
            return 0;
        }
        var reply = result["result"] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? value.GetValue<string>()
            : throw new ClaudeRunException("the reply had no text result");
        var (text, leftOut) = ParseReply(reply);
        var doubts = QuoteDoubts(text, summaryPath, info.Text, out var checkSaid);
        var terms = config.Sharing.NeverTerms.Select((t, i) => (t, i)).Where(x => x.t.IsMatch(text))
            .Select(x => $"a need-to-know term appears in it (never_terms[{x.i}])").ToList();
        // 1.13.0: the outbound guard on the version as it would go ([DRAFT] off), to anyone: what it would hold.
        terms.AddRange(Gates.Findings(Gates.Door(config, host, log), new OutboundMessage
        {
            Tool = Gates.Tool, Channel = "teams-chat", Body = ReplaceFirst(text, "# [DRAFT] ", "# "), By = Actor.Auto,
        }));
        Directory.CreateDirectory(Paths.Parent(target));
        PyStr.WriteText(target, text);
        ShareChecks.Update(config, s => s.Drafts[target] = ShareChecks.Fingerprint(text));
        Share.CommitDrafted(config, target, $"Shareable version drafted: {info.Title ?? TitleOf(text, Paths.Stem(summaryPath))}"
                                            + (info.Date is { } drafted ? $" {drafted.ToString("yyyy-MM-dd", En)}" : ""), log);
        var targetRel = config.Relative(target);
        log($"{rel}: shareable version drafted: {targetRel} ({Py.Str(result["num_turns"])} turns; {leftOut.Count} left out; {doubts.Count} quote(s) to verify)");

        var title = TitleOf(text, info.Title ?? Paths.Stem(summaryPath));
        output.WriteLine($"Drafted: {targetRel}");
        output.WriteLine(leftOut.Count == 0 ? "Left out: nothing." : "Left out, and why:");
        foreach (var line in leftOut)
            output.WriteLine($"  - {line}");
        output.WriteLine(checkSaid);
        foreach (var line in doubts)
            output.WriteLine($"  - {line}");
        foreach (var line in terms)
            output.WriteLine($"  - Held: {line}");
        if (!raise)
        {
            output.WriteLine($"Review it, take [DRAFT] off its title, then: meeting-summaries share shareable \"{targetRel}\" [--to <name>]");
            return 0;
        }

        var rule = Share.RulesFor(config, info, r => r.Shareable != ShareMode.Off).FirstOrDefault();
        var held = doubts.Count > 0 ? ["quotes to verify before it goes"] : new List<string>();
        held.AddRange(terms);
        if (rule is { Shareable: ShareMode.Auto } && held.Count == 0)
        {
            PyStr.WriteText(target, ReplaceFirst(text, "# [DRAFT] ", "# "));
            var (code, problems) = PostAll(config, [target], [], null, null, false, true, "auto", log, host, TextWriter.Null, Allowances.None);
            if (code == 0)
                return 0;
            held.AddRange(problems.Count > 0 ? problems : [$"share shareable exited {code}"]);
        }
        var extra = new JsonObject
        {
            ["summary"] = rel,
            ["mode"] = Share.Lower(rule?.Shareable ?? ShareMode.Ask),
            ["left_out"] = new JsonArray(leftOut.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
            ["check"] = new JsonArray(doubts.Prepend(checkSaid).Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
            ["to"] = new JsonArray((rule?.ShareableTo ?? []).Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
            ["command"] = $"meeting-summaries share shareable \"{targetRel}\"",
        };
        if (rule?.ShareableCopyTo is { } copy)
            extra["copy_to"] = copy;
        var day = info.Date is { } d ? $" {Share.Short(d)}" : "";
        Share.Raise(config, host, log, Share.ShareableDraftType, targetRel,
            $"{info.Title ?? title}{day}: shareable version {(held.Count > 0 && rule is { Shareable: ShareMode.Auto } ? "held" : "drafted for review")}",
            "shareable", held, extra);
        return 0;
    }

    private static string ReplaceFirst(string text, string old, string replacement)
    {
        var at = text.IndexOf(old, StringComparison.Ordinal);
        return at < 0 ? text : text[..at] + replacement + text[(at + old.Length)..];
    }

    // ---------------------------------------------------------------- posting

    /// <summary>A teams-post target's chat id, from teams-post's settings (the --config in teams_post, relative to this
    /// settings file's folder, with its base), or null.</summary>
    public static string? TargetChat(Config config, string name)
    {
        var argv = config.Sharing.TeamsPost;
        string? file = null;
        for (var i = 0; i < argv.Count; i++)
        {
            if (argv[i] == "--config" && i + 1 < argv.Count)
                file = argv[i + 1];
            else if (argv[i].StartsWith("--config=", StringComparison.Ordinal))
                file = argv[i]["--config=".Length..];
        }
        Func<string, string?> env = Environment.GetEnvironmentVariable;
        file ??= env("TEAMS_POST_CONFIG") is { Length: > 0 } e ? e : Path.Combine(env("APPDATA") ?? "", "teams-post", "config.toml");
        var full = PyPath.Resolve(PyPath.IsAbsolute(file) ? file : Path.Combine(Paths.Parent(config.Path), file));
        if (!File.Exists(full))
            return null;
        try
        {
            var raw = BaseSettings.Read(PyStr.ReadText(full), full, env, ["target"]).Raw;
            return raw.TryGetValue("target", out var t) && t is TomlTable targets && targets.TryGetValue(name, out var tt) && tt is TomlTable target
                   && target.TryGetValue("chat", out var chat) && chat is string { Length: > 0 } id
                ? id
                : null;
        }
        catch (Exception error) when (error is FormatException or IOException or Tomlyn.TomlException)
        {
            return null;
        }
    }

    /// <summary>One shareable version to post: its file, PDF, summary, title and meeting.</summary>
    private sealed record Piece(string File, string Rel, string Pdf, Share.SummaryInfo Info, string Title, DateOnly Date, ShareRule? Rule,
        MeetingInfo? Found, string Key);

    /// <summary>share shareable &lt;file&gt;... [--to NAME]... [--message FILE] [--copy-to DIR] [--external] [--yes]:
    /// previews (or posts) shareable versions, with their PDFs and Markdown, to each chat (the rule's shareable_to, or
    /// --to), one post per chat, and copies them (shareable_copy_to, or --copy-to). Returns the exit code: 0 previewed
    /// or posted; 1 held, refused or failed (something may have gone; it says what); 2 settings or arguments.</summary>
    public static int Post(Config config, IReadOnlyList<string> files, IReadOnlyList<string> to, string? messageFile, string? copyTo, bool external,
        bool yes, Action<string> log, SummariesHost host, Allowances? allow = null) =>
        PostAll(config, files, to, messageFile, copyTo, external, yes, "ask", log, host, host.Out, allow ?? Allowances.None).Code;

    /// <summary>A post (or the copy) as the outbound guard reads it: the message, and each version's PDF (read through
    /// its markdown, the file it was made from) and markdown. Recipients null: not known, so checked as external.</summary>
    private static OutboundMessage Outgoing(IReadOnlyList<Piece> pieces, string? message, string destination, IReadOnlyList<string>? recipients,
        Actor by) => new()
    {
        Tool = Gates.Tool,
        Channel = "teams-chat",
        Destination = destination,
        Recipients = recipients,
        Body = message,
        Attachments = pieces.SelectMany(p => new[]
        {
            new OutboundFile { Name = Share.SafeName($"{p.Title} - summary.pdf"), Path = p.Pdf, Source = p.File },
            new OutboundFile { Name = Share.SafeName($"{p.Title} - summary.md"), Path = p.File },
        }).ToList(),
        By = by,
    };

    private static (int Code, List<string> Problems) PostAll(Config config, IReadOnlyList<string> files, IReadOnlyList<string> to, string? messageFile,
        string? copyTo, bool external, bool yes, string by, Action<string> log, SummariesHost host, TextWriter output, Allowances allow)
    {
        var problems = new List<string>();
        (int, List<string>) Fail(int code, string line)
        {
            if (code == 2)
                host.Err.WriteLine($"meeting-summaries: {line}");
            else
                output.WriteLine(line);
            problems.Add(line);
            return (code, problems);
        }
        if (files.Count == 0)
            return Fail(2, "share shareable needs at least one file");
        if (files.Count > MaxSummaries)
            return Fail(2, $"share shareable takes up to {MaxSummaries} files in one post (a PDF and the Markdown each: teams-post's limit of 10)");
        if (config.Sharing.TeamsPost.Count == 0)
            return Fail(2, $"{config.Path}: share shareable needs teams_post, the command that posts (teams-post.exe and its --config)");
        if (config.Sharing.Pdf.Count == 0)
            return Fail(2, $"{config.Path}: share shareable needs pdf, the command that makes the PDF (doc-filer.exe and pdf)");

        // Each file: the shareable version (or its summary's path, taken to mean its shareable version), not a draft.
        var pieces = new List<Piece>();
        foreach (var given in files)
        {
            var file = PyPath.Resolve(given);
            if (SummaryFor(config, file) is null && File.Exists(file))
                file = PathFor(config, file);
            if (!File.Exists(file))
                return Fail(2, $"no shareable version at {file} (shareable versions are under {config.Sharing.ShareableFolder})");
            var summary = SummaryFor(config, file)!;
            if (!File.Exists(summary))
                return Fail(2, $"{file}: no summary at {summary} (a shareable version mirrors its summary's path and name)");
            var text = PyStr.ReadText(file);
            if (text.Contains("[DRAFT]", StringComparison.Ordinal))
                return Fail(1, $"Not posted: {config.Relative(file)} is still a draft. Take [DRAFT] off its title once it's approved.");
            var info = Share.ReadSummary(summary);
            var found = Share.FindMeeting(config, host, info.Meeting, log, out _);
            var named = Share.RulesFor(config, info, r => r.Shareable != ShareMode.Off);
            var rule = found is null ? named.FirstOrDefault() : named.FirstOrDefault(r => r.OrganisedBy(found.Organiser));
            pieces.Add(new Piece(file, config.Relative(file), Path.ChangeExtension(file, ".pdf"), info, TitleOf(text, info.Title ?? Paths.Stem(file)),
                info.Date ?? DateOnly.FromDateTime(host.Today()), rule, found, Share.RecordKey(config, info)));
        }

        // Where: --to, else the rule's (the same for every file).
        var chats = to.Count > 0 ? to.ToList() : pieces[0].Rule?.ShareableTo.ToList() ?? [];
        var copy = copyTo is not null ? PyPath.Resolve(copyTo) : pieces[0].Rule?.ShareableCopyTo;
        if (to.Count == 0 && pieces.Skip(1).Any(p => !(p.Rule?.ShareableTo ?? []).SequenceEqual(chats, StringComparer.OrdinalIgnoreCase)))
            return Fail(2, "these files' rules post to different chats: say where with --to");
        if (copyTo is null && pieces.Skip(1).Any(p => p.Rule?.ShareableCopyTo != copy))
            return Fail(2, "these files' rules copy to different folders: say where with --copy-to");
        if (pieces.Count > 1 && chats.Any(c => c.Equals(Share.MeetingChat, StringComparison.OrdinalIgnoreCase)))
            return Fail(2, "\"meeting\" (each meeting's own chat) needs one file a post: post them one at a time");
        if (chats.Count == 0 && copy is null)
        {
            if (pieces.All(p => p.Rule is not null))
            {
                output.WriteLine("Nothing to post: the rule's shareable_to is [] (made and kept, posted nowhere). --to names a chat.");
                return (0, problems);
            }
            return Fail(2, "no [[share]] rule with shareable on names this meeting: say where with --to (a teams-post target, or \"meeting\")");
        }

        // Hard stops, whatever the chat: personnel paths, a 1:1, need-to-know terms, external attendees, the summary
        // not finalised, the meeting not in the calendar. The summary's data-sensitivity line isn't one.
        foreach (var p in pieces)
        {
            var rule = (p.Rule ?? new ShareRule(null, null, null, ShareMode.Off, ShareMode.Off, false, "markdown", false, "posted on request"))
                with { External = external || (p.Rule?.External ?? false) };
            var reasons = Share.HardStops(config, rule, [config.Relative(p.Info.Path), p.Rel], PyStr.ReadText(p.File), p.Info.Meeting, p.Found, p.Info.Text,
                    p.Rule is null ? "--external allows them" : "the rule doesn't say external = true; --external allows them", sensitivity: false)
                .Where(r => r != "the meeting's Teams chat couldn't be found").ToList();
            if (reasons.Count > 0)
            {
                output.WriteLine($"Held back, not posted ({p.Rel}):");
                foreach (var reason in reasons)
                    output.WriteLine($"  - {reason}");
                problems.AddRange(reasons);
                log($"{p.Rel}: shareable version held: {string.Join("; ", reasons)}");
                return (1, problems);
            }
        }

        // The PDFs: the pair goes together or not at all.
        foreach (var p in pieces)
        {
            Completed made;
            try
            {
                made = host.RunTool([.. config.Sharing.Pdf, p.File, "--output", p.Pdf], Paths.Parent(config.Path));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return Fail(1, $"Not posted: the PDF of {p.Rel} couldn't be made ({error.Message}).");
            }
            if (made.ExitCode != 0 || !File.Exists(p.Pdf))
                return Fail(1, $"Not posted: the PDF of {p.Rel} couldn't be made (exit {made.ExitCode}: "
                               + $"{PyStr.Tail(PyStr.Strip(made.StandardError + "\n" + made.StandardOutput), 300)}).");
        }

        var state = ShareChecks.Load(config);
        bool? Edited(Piece p) => state.Drafts.TryGetValue(p.File, out var drafted) ? ShareChecks.Fingerprint(PyStr.ReadText(p.File)) != drafted : null;
        var message = MessageText(config, pieces, messageFile);
        if (message is null)
            return Fail(2, $"no message file at {messageFile}");
        var rules = pieces.Select(p => p.Rule).ToList();
        var allowExternal = external || rules.Any(r => r?.External == true);
        var stamp = host.Now().ToString("yyyy-MM-dd HH:mm", En);
        var posted = 0;

        // 1.13.0: the pause and the outbound guard, for every chat and the copy, before anything goes: held anywhere,
        // nothing is posted or copied (exit 2). By hand, a soft pause lets it through and --allow-term / --allow
        // override a finding; unattended ("auto"), a summary finalised while paused is raised, never posted by itself.
        var actor = by == "auto" ? Actor.Auto : Actor.Hand;
        var door = Gates.Door(config, host, log);
        var arrived = actor == Actor.Auto ? pieces.Select(p => Gates.ArrivedAt(p.Info.Path)).Max() : null;
        var sends = new List<(string Name, string Chat, string MessagePath, Gates.Gate Gate)>();
        foreach (var name in chats)
        {
            if (Already(config, pieces, name) is { } already)
            {
                output.WriteLine($"Already posted to {name} ({already}). Not posted again.");
                continue;
            }
            var meetingChat = name.Equals(Share.MeetingChat, StringComparison.OrdinalIgnoreCase);
            var chat = meetingChat ? pieces[0].Found?.ChatId
                : name.StartsWith("19:", StringComparison.Ordinal) ? name
                : TargetChat(config, name);
            if (chat is null)
            {
                var why = meetingChat
                    ? "the meeting's Teams chat couldn't be found"
                    : $"no teams-post target named \"{name}\" (a [target.{name}] with its chat in teams-post's settings)";
                output.WriteLine($"Held back, not posted to {name}: {why}.");
                problems.Add($"{name}: {why}");
                continue;
            }
            var messagePath = Path.Combine(config.Sharing.Folder,
                Share.SafeName($"{Share.SeriesOf(pieces[0].Info.Transcript)}-{Paths.Stem(pieces[0].File)}-shareable-{name.Replace(':', '-')}.md"));
            Directory.CreateDirectory(Paths.Parent(messagePath));
            PyStr.WriteText(messagePath, message);
            // The meeting's own chat is its attendees; a target's members aren't known here, so it's checked as external
            // (teams-post checks again with the chat's members).
            var send = Outgoing(pieces, message, name, meetingChat ? Gates.Recipients(pieces[0].Found) : null, actor);
            sends.Add((name, chat, messagePath, Gates.Check(door, send, allow, "shareable post", host.Now(), arrived)));
        }
        var copies = copy is null ? []
            : pieces.Where(p => !Share.SharedEntries(PyStr.ReadText(p.Info.Path)).Any(e => e.StartsWith("shareable copy ", StringComparison.Ordinal))).ToList();
        Gates.Gate? copyGate = copies.Count > 0
            ? Gates.Check(door, Outgoing(copies, null, copy!, null, actor) with { Channel = "copy" }, allow, "shareable copy", host.Now(), arrived)
            : null;
        var held = sends.Select(s => s.Gate).Append(copyGate).OfType<Gates.Gate>().Where(g => !g.Go).ToList();
        if (held.Count > 0)
        {
            foreach (var gate in held.DistinctBy(g => string.Join("\n", g.Pass.Lines)))
                gate.Pass.Say(output);
            foreach (var reason in held.SelectMany(g => g.Reasons).Distinct(StringComparer.Ordinal))
                problems.Add(reason);
            output.WriteLine("Held back at the write door: nothing posted or copied.");
            return (WriteDoor.ExitHeld, problems);
        }

        foreach (var (name, chat, messagePath, gate) in sends)
        {
            List<string> argv = [.. config.Sharing.TeamsPost, "post", "--chat", chat, messagePath];
            foreach (var p in pieces)
                argv.AddRange(["--attach", p.Pdf, "--name", Share.SafeName($"{p.Title} - summary.pdf"), "--source", p.File,
                    "--attach", p.File, "--name", Share.SafeName($"{p.Title} - summary.md")]);
            if (allowExternal)
                argv.Add("--external");
            if (yes)
                argv.Add("--yes");
            argv.AddRange(Gates.TeamsPostFlags(actor, allow, yes));
            output.WriteLine($"To {name}:");
            gate.Pass.Say(output);
            Completed done;
            try
            {
                done = host.RunTool(argv, Paths.Parent(config.Path));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                output.WriteLine($"teams-post couldn't be run, or didn't finish: {error.Message}");
                if (yes)
                {
                    gate.Pass.Sent();   // it may have gone: an override is recorded
                    output.WriteLine($"If it started, the post to {name} may have gone: look in the chat before anything else. Not retried, and not recorded.");
                }
                problems.Add($"{name}: teams-post failed ({error.Message}); it may have gone");
                continue;
            }
            output.Write(done.StandardOutput);
            if (done.StandardError.Length > 0)
                host.Err.Write(done.StandardError);
            if (done.ExitCode == 3)
            {
                output.WriteLine($"Held back, not posted to {name}: attaching needs Files.ReadWrite, which the sign-in doesn't hold yet (teams-post sign-in --files).");
                problems.Add($"{name}: attaching needs Files.ReadWrite (teams-post sign-in --files)");
                continue;
            }
            if (done.ExitCode == WriteDoor.ExitHeld)
            {
                output.WriteLine($"Held back, not posted to {name}: teams-post held it (nothing sent).");
                problems.Add($"{name}: {Share.TeamsPostHeld}");
                continue;
            }
            if (done.ExitCode != 0)
            {
                if (yes)
                {
                    gate.Pass.Sent();
                    output.WriteLine($"teams-post exited {done.ExitCode}: the post to {name} may have gone. Look in the chat before anything else; it isn't retried, and isn't recorded.");
                }
                problems.Add($"{name}: teams-post exited {done.ExitCode}");
                continue;
            }
            if (!yes)
                continue;
            gate.Pass.Sent();
            var gone = Share.NotSharedWith(done.StandardOutput);
            foreach (var p in pieces)
                Record(config, p, new SharedRecord(p.Key, "shareable", chat, stamp) { To = name, Edited = Edited(p), By = by, NotSharedWith = gone }, log);
            posted++;
            output.WriteLine($"Recorded: shareable {name} {stamp}" + (gone is null ? "" : $" (not shared with: {gone})"));
            if (gone is not null)
            {
                output.WriteLine($"Not shared with: {gone}. teams-post left them out of the files' sharing; they can't open them.");
                log($"shareable to {name}: not shared with: {gone}");
            }
        }

        if (copy is not null)
        {
            copyGate?.Pass.Say(output);
            var copied = false;
            foreach (var p in pieces)
            {
                if (Share.SharedEntries(PyStr.ReadText(p.Info.Path)).FirstOrDefault(e => e.StartsWith("shareable copy ", StringComparison.Ordinal)) is { } done)
                {
                    output.WriteLine($"Already copied ({done}).");
                    continue;
                }
                var rel = Paths.RelativeTo(p.File, PyPath.Pure(config.Sharing.ShareableFolder))!.Replace('/', Path.DirectorySeparatorChar);
                var into = Path.Combine(copy, rel);
                if (!yes)
                {
                    output.WriteLine($"Would copy {p.Rel} and its PDF to {into}.");
                    continue;
                }
                try
                {
                    Directory.CreateDirectory(Paths.Parent(into));
                    File.Copy(p.File, into, overwrite: true);
                    File.Copy(p.Pdf, Path.ChangeExtension(into, ".pdf"), overwrite: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    output.WriteLine($"Not copied to {into}: {error.Message}");
                    problems.Add($"copy: {error.Message}");
                    continue;
                }
                copied = true;
                Record(config, p, new SharedRecord(p.Key, "shareable", "", stamp) { To = "copy", Edited = Edited(p), By = by }, log);
                output.WriteLine($"Copied to {into}; recorded: shareable copy {stamp}");
            }
            if (copied)
                copyGate?.Pass.Sent();
        }
        if (!yes)
            output.WriteLine("Previewed: nothing sent or copied. With --yes it's posted, copied and recorded.");
        else
            log($"{string.Join(", ", pieces.Select(p => p.Rel))}: shareable version posted to {posted} chat(s){(copy is not null ? " and copied" : "")} ({by})");
        return (problems.Count > 0 ? 1 : 0, problems);
    }

    /// <summary>The message: --message's file, else the rule's or the settings' shareable_message ({title}, {day}); for
    /// several summaries, one line naming them all. Null if --message names a file that isn't there.</summary>
    private static string? MessageText(Config config, List<Piece> pieces, string? messageFile)
    {
        if (messageFile is not null)
            return File.Exists(messageFile) ? PyStr.ReadText(messageFile) : null;
        string Fill(string template, string title, string day) =>
            Placeholder().Replace(template, m => m.Groups[1].Value == "title" ? title : day).TrimEnd() + "\n";
        if (pieces.Count == 1)
            return Fill(pieces[0].Rule?.ShareableMessage ?? config.Sharing.ShareableMessage, pieces[0].Title, Share.Day(pieces[0].Date));
        return Fill(SeveralMessage, string.Join("; ", pieces.Select(p => $"{p.Title} ({Share.Day(p.Date)})")), "");
    }

    /// <summary>Whether any of the pieces has gone to this chat already (the summary's shared: line, or share_state).</summary>
    private static string? Already(Config config, List<Piece> pieces, string name)
    {
        var records = Share.LoadState(config);
        foreach (var p in pieces)
        {
            if (Share.SharedEntries(PyStr.ReadText(p.Info.Path)).FirstOrDefault(e => e.StartsWith($"shareable {name} ", StringComparison.OrdinalIgnoreCase)) is { } entry)
                return entry;
            if (records.FirstOrDefault(r => r.Kind == "shareable" && string.Equals(r.Transcript, p.Key, StringComparison.OrdinalIgnoreCase)
                                            && string.Equals(r.To, name, StringComparison.OrdinalIgnoreCase)) is { } record)
                return $"share_state, {record.At}";
        }
        return null;
    }

    private static void Record(Config config, Piece p, SharedRecord record, Action<string> log)
    {
        Share.AddState(config, record);
        var text = PyStr.ReadText(p.Info.Path);
        var entry = Share.EntryFor(record);
        var updated = Share.WithShared(text, entry);
        if (updated != text.Replace("\r\n", "\n"))
        {
            PyStr.WriteText(p.Info.Path, updated);
            log($"  recorded in {config.Relative(p.Info.Path)}: shared: {entry}");
        }
    }
}
