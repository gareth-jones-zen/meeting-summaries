using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeHeadless;
using PyCompat;

namespace MeetingSummaries;

/// <summary>Drafting one meeting's summary.
///
/// - **The model only reads.** Claude Code runs headless in the workspace with Read, Grep and Glob, and no
///   connectors; this writes the file.
/// - **A split meeting is one meeting.** `x-part1.md`, `x-part2.md` get one summary, `summaries/x.md`, from every
///   part; a later part's draft waits for the first. An unsuffixed `x.md` beside `x-part2.md` is part 1.
/// - **A finalised summary is never overwritten.** A draft is replaced only when a part its `transcript:` field
///   doesn't list arrives: redrafted from every part, keeping its `shared:` entries. A part that arrives after the
///   summary was finalised is raised as a summary/later-part item instead.
/// - **Every quote is checked against the transcript** (QuoteCheck), and the result goes at the top of "For
///   review", so the reviewer checks only the quotes that need it.
/// - **Lines that may be instructions dictated to an assistant** ("Claude, add an item...") are put to the owner at
///   the top of "For review" (Dictation): a person judges every one.
/// - **Questions for the owner go in the ledger**, if there is one, so the next draft doesn't ask them again.
/// - **At the usage limit the draft is queued** (ClaudeHeadless) and notified once per limit.</summary>
public static partial class Draft
{
    [GeneratedRegex(@"^(?<base>.+)-part(?<n>\d+)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Part();

    [GeneratedRegex(@"^## For review[ \t]*\n", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ReviewHeading();

    [GeneratedRegex(@"^## For review[ \t]*\n\n?", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ReviewHeadingAndGap();

    [GeneratedRegex(@"^- \*\*\[Noted\]|^## ", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex AfterQuestions();

    [GeneratedRegex(@"^## For review[ \t]*\n(.*?)(?=^## )", RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex ReviewSection();

    // Python's \s (PyCompat's whitespace class: .NET's, plus U+001C to U+001F).
    private const string S = "[" + PyStr.SpaceClass + "]";

    private static readonly Regex Fences = new(@"^```(?:markdown|md)?" + S + @"*\n|\n```" + S + "*$", RegexOptions.CultureInvariant);

    /// <summary>Every part of a split meeting, in order (just the transcript if it isn't one). An unsuffixed `x.md` is
    /// part 1 when `x-part2.md` (or later) is beside it and `x-part1.md` isn't: the first recording, fetched before a
    /// second existed.</summary>
    public static List<string> Parts(string transcript)
    {
        var match = Part().Match(Paths.Stem(transcript));
        var stem = match.Success ? match.Groups["base"].Value : Paths.Stem(transcript);
        var folder = Paths.Parent(transcript);
        var suffix = Paths.Suffix(transcript);
        var found = Numbered(folder, stem, suffix);
        if (found.Count == 0 || found.Any(p => PartNumber(p) == 1))
            return match.Success && found.Count > 0 ? found : [transcript];
        var first = PyPath.Pure(Path.Combine(folder, stem + suffix));
        return File.Exists(first) ? [first, .. found] : match.Success ? found : [transcript];
    }

    /// <summary>The x-partN files of a meeting in a folder, in order.</summary>
    private static List<string> Numbered(string folder, string stem, string suffix)
    {
        var prefix = stem + "-part";
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder)
                .Where(p => Paths.Name(p).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            && Paths.Name(p).EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                            && Paths.Name(p).Length >= prefix.Length + suffix.Length)
                .Select(p => (Path: PyPath.Pure(p), Match: Part().Match(Paths.Stem(p))))
                .Where(p => p.Match.Success)
                .OrderBy(p => Paths.Name(p.Path), StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => int.Parse(p.Match.Groups["n"].Value, CultureInfo.InvariantCulture))
                .Select(p => p.Path)
                .ToList()
            : [];
    }

    /// <summary>Which part of its meeting a transcript is: x-part2.md 2; an unsuffixed x.md 1 when it's the first of
    /// several parts (Parts); otherwise null.</summary>
    public static int? PartOf(string transcript) =>
        PartNumber(transcript) ?? (Parts(transcript).Count > 1 ? 1 : null);

    /// <summary>Which part of a split meeting a transcript is (x-part2.md: 2), or null if it isn't one.</summary>
    public static int? PartNumber(string transcript) =>
        Part().Match(Paths.Stem(transcript)) is { Success: true } match
            && int.TryParse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;

    /// <summary>Where a transcript's summary goes: summaries/ beside it, named for the meeting (without -partN).</summary>
    public static string SummaryPath(Config config, string transcript)
    {
        var match = Part().Match(Paths.Stem(transcript));
        var name = match.Success ? match.Groups["base"].Value + ".md" : Paths.Stem(transcript) + ".md";
        return Path.Combine(Paths.Parent(transcript), config.Summaries, name);
    }

    /// <summary>The draft with the quote check's [Check] bullet after the owner's questions in "For review".</summary>
    public static string WithQuoteCheck(string text, IReadOnlyList<string> transcripts)
    {
        string bullet;
        try
        {
            var source = string.Join("\n", transcripts.Select(PyStr.ReadText));
            var (count, doubtful) = QuoteCheck.Check(text, source);
            if (doubtful.Count == 0)
                bullet = $"- **[Check] Quotes:** all {count} match the transcript.\n";
            else
            {
                var lines = new List<string>
                {
                    $"- **[Check] {doubtful.Count} of {count} quotes to verify against the transcript.** " +
                    "Fix the wording, or take the quotation marks off a paraphrase:",
                };
                lines.AddRange(doubtful.Select(d => $"  - *\"{d.Quote}\"*: {d.Why}. The transcript has *{d.Found}*."));
                bullet = string.Join("\n", lines) + "\n";
            }
        }
        catch (Exception error)
        {
            bullet = $"- **[Check] Quotes weren't checked:** the quote check failed ({error.Message}).\n";
        }
        var heading = ReviewHeading().Match(text);
        if (!heading.Success)
            return ReplaceFirst(text, "\n## Purpose", $"\n## For review\n\n{bullet}\n## Purpose");
        var end = heading.Index + heading.Length;
        var after = AfterQuestions().Match(text[end..]);
        var at = after.Success ? end + after.Index : text.Length;
        if (text[at..].StartsWith("## ", StringComparison.Ordinal))
            at = text[..at].TrimEnd('\n').Length + 1;
        return text[..at] + bullet + text[at..];
    }

    /// <summary>(the draft with a dictation bullet first in "For review", the candidates).</summary>
    public static (string Text, List<Dictation.Found> Found) WithDictation(string text, IReadOnlyList<string> transcripts, Config config)
    {
        var names = config.Dictation ?? Dictation.Names;
        var found = transcripts.SelectMany(p => Dictation.Find(PyStr.ReadText(p), names)
                .Select(f => transcripts.Count > 1 ? f with { Line = $"{Paths.Name(p)}:{f.Line}" } : f))
            .ToList();
        var bullet = Dictation.Bullet(found, config.Owner, names);
        if (bullet.Length == 0)
            return (text, found);
        var heading = ReviewHeadingAndGap().Match(text);
        if (!heading.Success)
            return (ReplaceFirst(text, "\n## Purpose", $"\n## For review\n\n{bullet}\n## Purpose"), found);
        var end = heading.Index + heading.Length;
        return (text[..end] + bullet + text[end..], found);
    }

    /// <summary>The owner's questions in "For review".</summary>
    public static List<string> Questions(string text, string owner)
    {
        var section = ReviewSection().Match(text);
        var label = $"- **[{owner}]**";
        return (section.Success ? PyStr.SplitLines(section.Groups[1].Value) : [])
            .Where(line => line.StartsWith(label, StringComparison.Ordinal))
            .Select(line => PyStr.Strip(line[label.Length..]))
            .ToList();
    }

    /// <summary>The draft's owner questions under Open in the ledger (it must have a "## Settled" heading after
    /// Open). Returns how many were added.</summary>
    public static int AddToLedger(Config config, string text, string summary, DateTime today)
    {
        var asked = Questions(text, config.Owner);
        if (asked.Count == 0 || config.Ledger is null || !File.Exists(config.Ledger))
            return 0;
        var ledger = PyStr.ReadText(config.Ledger);
        var cut = ledger.IndexOf("\n## Settled", StringComparison.Ordinal);
        if (cut < 0)
            return 0;
        var rel = Paths.RelativeTo(summary, Paths.Parent(config.Ledger)) ?? config.Relative(summary);
        var name = $"{Paths.Name(Paths.Parent(Paths.Parent(summary)))} {Paths.Stem(summary)}";
        var date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var lines = string.Concat(asked.Where(q => !ledger.Contains(q, StringComparison.Ordinal))
            .Select(q => $"- {date} · [{name}]({rel}) · {q}\n"));
        if (lines.Length == 0)
            return 0;
        var head = ledger[..cut];
        var tail = ledger[(cut + "\n## Settled".Length)..];
        PyStr.WriteText(config.Ledger, head.TrimEnd('\n') + "\n\n" + lines + "\n## Settled" + tail);
        return lines.Count(c => c == '\n');
    }

    /// <summary>The draft with its header repaired (background-tools-lib's Frontmatter): each line that doesn't read
    /// quoted, as (the text, the keys quoted, the problems left as "line N: what").</summary>
    public static (string Text, List<string> Quoted, List<string> Left) RepairHeader(string text)
    {
        var repair = BackgroundTools.Frontmatter.Frontmatter.Repair(text);
        return (repair.Text,
            repair.Fixed.Select(p => p.Key ?? $"line {p.Line}").ToList(),
            repair.Left.Select(p => $"line {p.Line}: {p.What}").ToList());
    }

    /// <summary>The draft with a [Noted] bullet at the end of "For review" (made before Purpose if there's none).</summary>
    public static string WithNoted(string text, string bullet)
    {
        var heading = ReviewHeading().Match(text);
        if (!heading.Success)
            return ReplaceFirst(text, "\n## Purpose", $"\n## For review\n\n{bullet}\n## Purpose");
        var end = heading.Index + heading.Length;
        var next = text.IndexOf("\n## ", end, StringComparison.Ordinal);
        if (next < 0)
            return text.TrimEnd('\n') + "\n" + bullet;
        return text[..next].TrimEnd('\n') + "\n" + bullet + text[next..];
    }

    private static string ReplaceFirst(string text, string old, string replacement)
    {
        var at = text.IndexOf(old, StringComparison.Ordinal);
        return at < 0 ? text : text[..at] + replacement + text[(at + old.Length)..];
    }

    /// <summary>[review]: each of the transcripts' items in the review queue (under the settings' source, with that
    /// path) gets summary_draft, the draft's path. An item that isn't there is no error; nothing it does stops the
    /// draft, and the log has only a count. redrafted: the parts whose arrival replaced an earlier draft (a later part);
    /// their items also get summary_redrafted, saying so.</summary>
    public static void Review(Config config, IReadOnlyList<string> transcripts, string summary, Action<string> log,
        IReadOnlyCollection<string>? redrafted = null)
    {
        if (config.Review is not { } review)
            return;
        try
        {
            var queue = review.Open();
            var noted = transcripts.Sum(path =>
            {
                var fields = new JsonObject { ["summary_draft"] = summary };
                if (redrafted?.Contains(path, StringComparer.OrdinalIgnoreCase) == true)
                    fields["summary_redrafted"] = $"{summary} was redrafted from all parts when this part arrived: the earlier "
                                                  + "draft, from the parts before it, was replaced.";
                return queue.Update(review.Source, new JsonObject { ["path"] = path }, fields);
            });
            log($"  review: the draft noted against {noted} item(s) under {review.Source}");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log($"  review queue failed: {error.Message}");
        }
    }

    /// <summary>The review-queue type for a later part that arrived after its meeting's summary was finalised.</summary>
    public const string LaterPartType = "summary/later-part";

    /// <summary>Draft and write. Returns "written", "redrafted" (a later part arrived and the draft was replaced),
    /// "exists", "finalised" (a later part arrived after the summary was finalised: raised, not drafted), "waiting" (a
    /// later part), "queued" or "limit" (usage limit). out: write there instead, for comparing and testing: no ledger,
    /// no after_draft, never queued.</summary>
    public static string WriteDraft(Config config, string transcript, Action<string> log, SummariesHost host, string? output = null)
    {
        transcript = PyPath.Resolve(transcript);
        var every = Parts(transcript);
        var target = output ?? SummaryPath(config, transcript);
        // A meeting in parts whose summary exists: a part its transcript: field doesn't list arrived after it was
        // drafted. A draft is redrafted from every part; a finalised summary is never touched, and the part is raised.
        string? earlier = null;
        List<string> later = [];
        if (output is null && File.Exists(target))
        {
            var existing = PyStr.ReadText(target);
            if (every.Count > 1)
            {
                var covered = Share.TranscriptsOf(target, Share.Frontmatter(existing));
                later = every.Where(p => !covered.Any(c => PyPath.Same(c, p))).ToList();
            }
            if (later.Count == 0)
            {
                log($"{config.Relative(transcript)}: a summary already exists ({config.Relative(target)}), not overwriting");
                return "exists";
            }
            if (!Share.IsDraft(existing))
            {
                foreach (var part in later)
                    RaiseLaterPart(config, part, target, existing, log, host);
                return "finalised";
            }
            earlier = existing;
        }
        if (earlier is null && output is null && !string.Equals(every[0], transcript, StringComparison.OrdinalIgnoreCase) && File.Exists(every[0]))
        {
            host.Queue.Add(host.DraftCommand(config, every[0]), config.Workspace);
            log($"{config.Relative(transcript)}: part of a split meeting; drafted with {Paths.Name(every[0])}");
            return "waiting";
        }
        var rel = every.Select(config.Relative).ToList();
        var folder = Paths.Parent(SummaryPath(config, transcript));
        var previous = Directory.Exists(folder) || File.Exists(folder) ? config.Relative(folder) + "/" : null;
        // 1.13.0: the owner's need-to-know terms, after the house rules, so the draft's data-sensitivity line can name
        // their aliases; tiers that won't read stop the draft (ConfigError).
        var prompt = Prompt.Build(config, rel, previous, Gates.PromptBlock(config, BackgroundTools.Outbound.PromptUse.Summary));
        if (earlier is not null)
            prompt += $"\n\n{config.Relative(target)} is an earlier draft from only some of these parts, and this draft replaces "
                      + "it: draft from the transcripts, not from it.";
        string[] command = ["-p", "--output-format", "json", "--model", config.Model,
            "--tools", "Read,Grep,Glob", "--strict-mcp-config", "--permission-mode", "dontAsk"];
        JsonObject result;
        try
        {
            result = host.Claude.Run(command, prompt, config.Workspace, TimeSpan.FromMinutes(config.TimeoutMinutes));
        }
        catch (LimitReachedException limit)
        {
            var at = limit.Reset.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (output is not null)
            {
                log($"{rel[0]}: Claude's usage limit, resets {at}");
                return "limit";
            }
            if (host.Queue.Retry(host.DraftCommand(config, transcript), config.Workspace, limit.Reset))
                host.Notify("Claude usage limit reached", [$"Summary drafts will carry on after {at}."]);
            log($"{rel[0]}: Claude's usage limit; queued for after {PyTime.Day(limit.Reset)} {at}");
            return "queued";
        }
        var reply = result["result"] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? value.GetValue<string>()
            : throw new ClaudeRunException("the reply had no text result");
        var text = Fences.Replace(PyStr.Strip(reply), "");
        var start = text.IndexOf("---", StringComparison.Ordinal);
        if (start < 0 || !text.Contains("# [DRAFT]", StringComparison.Ordinal))
            throw new ClaudeRunException("the reply wasn't a draft summary: " + PyStr.Head(text, 200));
        // 1.7.0: a header line Claude wrote that YAML can't read (a ': ' in a value) is quoted before it's written;
        // what can't be fixed is put to the reviewer.
        var (repairedText, quoted, left) = RepairHeader(PyStr.RStrip(text[start..]) + "\n");
        if (quoted.Count > 0)
            log($"{rel[0]}: frontmatter line(s) quoted: {string.Join(", ", quoted)}");
        text = WithQuoteCheck(repairedText, every);
        (text, var dictated) = WithDictation(text, every, config);
        if (left.Count > 0)
            text = WithNoted(text, "- **[Noted]** The frontmatter doesn't read as YAML and wasn't repaired: "
                                   + string.Join("; ", left) + ". Fix it by hand.\n");
        if (earlier is not null)
        {
            // Finalised while Claude was drafting: left alone, as any finalised summary is.
            if (File.Exists(target) && PyStr.ReadText(target) is var now && now != earlier && !Share.IsDraft(now))
            {
                foreach (var part in later)
                    RaiseLaterPart(config, part, target, now, log, host);
                return "finalised";
            }
            text = Share.KeepShared(earlier, text);   // what the draft it replaces recorded as posted
        }
        if (output is null)
            text = Share.CarryInto(config, text, rel);   // a transcript already posted to the meeting's chat (1.5.0)
        Directory.CreateDirectory(Paths.Parent(target));
        PyStr.WriteText(target, text);
        var added = output is not null ? 0 : AddToLedger(config, text, target, host.Today());
        var redrafted = earlier is not null
            ? $"redrafted from all parts: a later part arrived ({string.Join(", ", later.Select(Paths.Name))}); "
            : "";
        log($"{rel[0]}: {redrafted}draft written to {(output is not null ? PyPath.Pure(target) : config.Relative(target))} ({Py.Str(result["num_turns"])} turns"
            + (added > 0 ? $"; {added} question(s) added to the ledger" : "") + ")");
        if (output is null)
            Review(config, rel, config.Relative(target), log, later.Select(config.Relative).ToList());
        if (config.AfterDraft.Count > 0 && output is null)
        {
            var report = new JsonObject
            {
                ["transcript"] = rel[0],
                ["transcripts"] = new JsonArray(rel.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray()),
                ["summary"] = config.Relative(target),
                ["questions"] = new JsonArray(Questions(text, config.Owner).Select(q => (JsonNode?)JsonValue.Create(q)).ToArray()),
                ["session"] = result["session_id"]?.DeepClone(),
                ["dictation"] = new JsonArray(dictated.Select(d => (JsonNode?)new JsonObject
                {
                    ["line"] = d.IsNumber ? PyJson.Int(long.Parse(d.Line, CultureInfo.InvariantCulture)) : JsonValue.Create(d.Line),
                    ["text"] = d.Text,
                }).ToArray()),
            };
            try
            {
                var done = host.RunAfterDraft(config.AfterDraft, PyJson.Dump(report), Paths.Parent(config.Path));
                if (done.ExitCode != 0)
                    log($"  after_draft exited {done.ExitCode}: {PyStr.Tail(done.StandardError.Length > 0 ? done.StandardError : done.StandardOutput, 300)}");
            }
            catch (Exception error)
            {
                log($"  after_draft failed: {error.Message}");
            }
        }
        return earlier is not null ? "redrafted" : "written";
    }

    /// <summary>A part that arrived after its meeting's summary was finalised: a summary/later-part item in [review]'s
    /// queue (path: the part; summary), once per part and summary; with no queue, a notification. Nothing is drafted.</summary>
    private static void RaiseLaterPart(Config config, string part, string summary, string text, Action<string> log, SummariesHost host)
    {
        var partRel = config.Relative(part);
        var summaryRel = config.Relative(summary);
        var front = Share.Frontmatter(text);
        var meeting = Share.Field(front, "title") ?? Paths.Name(Paths.Parent(Paths.Parent(summary)));
        var date = Share.Field(front, "date") ?? Paths.Stem(summary);
        var title = $"{meeting} {date}: part {PartOf(part) ?? 1} arrived after the summary was finalised";
        log($"{partRel}: {summaryRel} is finalised and doesn't cover this part; not redrafted, raised for the owner ({LaterPartType})");
        if (config.Review is not { } review)
        {
            host.Notify("A meeting part arrived after its summary was finalised", [title, $"Log: {config.LogFile}"]);
            return;
        }
        try
        {
            var queue = review.Open();
            if (queue.Items(review.Source).Any(i => (string?)i["type"] == LaterPartType && (string?)i["path"] == partRel
                                                    && (string?)i["summary"] == summaryRel))
                return;
            queue.Add(review.Source, LaterPartType, new JsonObject
            {
                ["arrived"] = host.Now().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                ["path"] = partRel,
                ["summary"] = summaryRel,
                ["title"] = title,
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log($"  review queue failed: {error.Message}");
            host.Notify("A meeting part arrived after its summary was finalised", [title, $"Log: {config.LogFile}"]);
        }
    }
}
