using System.Globalization;
using System.Text;
using ActivityJournal;
using BackgroundTools.Outbound;
using BackgroundTools.WriteDoor;
using WinBackground;

namespace MeetingSummaries;

/// <summary>The pause and the outbound guard (1.13.0), background-tools-lib's WriteDoor, Pause and Outbound.
///
/// - **Every post this tool makes goes through the door first**, after the hard stops and right before teams-post is
///   run with --yes (and before a shareable version is copied to shareable_copy_to): the pause gate (pause_file), then
///   the outbound guard on the exact message and files (the guard's tiers beside the settings file). A post the hook,
///   check-shares or a "auto" rule would make by itself is <see cref="Actor.Auto"/>; one the owner runs with --yes is
///   <see cref="Actor.Hand"/>, which a soft pause lets through and --allow-term / --allow can override, on the record.
/// - **An unattended post that's held becomes a share/ask item with the reasons** (the door raises pause/held too, one
///   per tool, for a pause), never a silent skip; check-shares records it as dealt with, so nothing held is posted by
///   itself when the pause ends. **Something that arrived while paused is raised, never posted by itself**, even after
///   the pause has ended.
/// - **The drafting prompts get the need-to-know terms** (PromptBlock), and **what the tool prints, logs and raises is
///   redacted to the terms' aliases** (Redact), so no term reaches a console, a log, a review item or a notification.</summary>
public static class Gates
{
    /// <summary>The tool's name at the door and in the pause file.</summary>
    public const string Tool = "meeting-summaries";

    /// <summary>The guard's tiers read for prompts and redaction: the guard, or null when there are no tiers at all;
    /// Problem when they're there but don't read (the message names the file, never what's in it).</summary>
    internal sealed record GuardLoad(OutboundGuard? Guard, string? Problem);

    internal static GuardLoad Load(string configFolder)
    {
        var tiers = GuardTiers.Find(configFolder);
        if (!tiers.Any(t => File.Exists(t.Path)))
            return new GuardLoad(null, null);
        try
        {
            return new GuardLoad(OutboundGuard.Load(tiers), null);
        }
        catch (OutboundGuardException error)
        {
            return new GuardLoad(null, error.Message);
        }
    }

    /// <summary>The need-to-know block for a drafting prompt (the terms, how transcripts mis-hear them, their aliases,
    /// and the use's line); empty with no terms, or no tiers at all. Tiers that are there but don't read stop the draft,
    /// as a style file that won't read does: ConfigError.</summary>
    public static string PromptBlock(Config config, PromptUse use)
    {
        var load = config.Guarding;
        if (load.Problem is { } problem)
            throw new ConfigError($"{config.Path}: {problem} (so the draft can't be given the need-to-know terms)");
        return load.Guard?.PromptBlock(use) ?? "";
    }

    /// <summary>Each need-to-know term (and heard form, and pattern match) in the text becomes [alias]. Unchanged with
    /// no terms; also unchanged when the tiers don't read, since drafting and posting stop then and what's left to
    /// print is the tool's own words.</summary>
    public static string Redact(Config config, string? text) =>
        config.Guarding.Guard is { } guard ? guard.Redact(text) : text ?? "";

    /// <summary>The door, opened once per run that may post. Never throws: a guard that won't read holds every post.</summary>
    public static WriteDoor Door(Config config, SummariesHost host, Action<string> log) => WriteDoor.Open(new DoorOptions
    {
        Tool = Tool,
        PauseFile = config.PauseFile,
        GuardFolder = config.Folder,
        Guard = new GuardOptions { OrgDomains = config.Sharing.OrgDomains, OwnerFolder = config.Workspace },
        Journal = config.JournalFile is { } journal ? new Journal(journal) : null,
        Queue = config.Review?.Open(),
        Log = log,
        RaiseOutboundHeld = false,   // a held post is this tool's own share/ask item, with the reasons
        Clock = () => new DateTimeOffset(host.Now()),
    });

    /// <summary>One post at the door: whether it may go, the door's answer (for its lines and Sent()), and, when held,
    /// why, in words safe for a log, a review item and a notification.</summary>
    internal sealed record Gate(bool Go, DoorPass Pass, List<string> Reasons)
    {
        /// <summary>2, the door's "nothing sent", when held.</summary>
        public int ExitCode => Go ? 0 : WriteDoor.ExitHeld;
    }

    /// <summary>The door's check of one post. arrived: when what triggers an unattended post came in (a transcript
    /// filed, a summary finalised): if a pause covered that moment, it's raised, never posted by itself.</summary>
    internal static Gate Check(WriteDoor door, OutboundMessage message, Allowances allow, string what, DateTime now, DateTime? arrived = null)
    {
        var given = message.By == Actor.Hand ? allow : Allowances.None;
        var pass = door.Check(message, given, what);
        if (!pass.Go)
            return new Gate(false, pass, Reasons(door, pass, now, given));
        if (message.By == Actor.Auto && arrived is { } at && door.ArrivedWhilePaused(new DateTimeOffset(at)) is { } window)
            return new Gate(false, pass, [$"it arrived while {Tool} was paused ({Window(window)}): raised for you, never posted by itself"]);
        return new Gate(true, pass, []);
    }

    /// <summary>The outbound guard alone (no pause: nothing is being posted yet) on what an item asks the owner to post:
    /// what would hold it, as safe labels, so the item says so up front.</summary>
    internal static List<string> Findings(WriteDoor door, OutboundMessage message)
    {
        if (door.GuardProblem is { } problem)
            return [problem];
        if (door.Guard is not { } guard)
            return [];
        try
        {
            return guard.Check(message).Open().Select(f => $"outbound guard: {f.Label}").ToList();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return [$"the outbound guard failed ({error.GetType().Name})"];
        }
    }

    private static List<string> Reasons(WriteDoor door, DoorPass pass, DateTime now, Allowances allow) => pass.Reason switch
    {
        HoldReason.Paused => [$"{pass.Gate.Describe(new DateTimeOffset(now)) ?? "paused"}: held, not posted"],
        HoldReason.PauseUnreadable => [$"the pause file {pass.Gate.Problem}: nothing is posted until it reads (`right-hand resume` rewrites it)"],
        HoldReason.GuardUnreadable => [door.GuardProblem ?? "the outbound guard failed: nothing is posted until it runs"],
        HoldReason.Findings => pass.Verdict!.Open(allow).Select(f => $"outbound guard: {f.Label}").ToList(),
        _ => ["held at the write door"],
    };

    /// <summary>"16 Dec 17:30 to 4 Jan 09:00"; "since 16 Dec 17:30" while it's still in force.</summary>
    private static string Window(PauseWindow window)
    {
        static string At(DateTimeOffset at) => at.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
        return window.To is { } to ? $"{At(window.From)} to {At(to)}" : $"since {At(window.From)}";
    }

    /// <summary>When a file arrived, for "arrived while paused": its last write.</summary>
    internal static DateTime? ArrivedAt(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTime(path) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>teams-post's own flags for a post through it: --by auto for an unattended one (its own door then holds
    /// it under a soft pause too), and the owner's overrides, passed on with --yes only.</summary>
    internal static IEnumerable<string> TeamsPostFlags(Actor by, Allowances allow, bool yes)
    {
        if (by == Actor.Auto)
        {
            yield return "--by";
            yield return "auto";
            yield break;
        }
        if (!yes)
            yield break;
        foreach (var term in allow.Terms)
        {
            yield return "--allow-term";
            yield return term;
        }
        foreach (var id in allow.Ids)
        {
            yield return "--allow";
            yield return id;
        }
    }

    /// <summary>The attendees' addresses: the chat's members, as near as the calendar says, for the guard's profile.</summary>
    internal static List<string> Recipients(MeetingInfo? found) =>
        found?.People.Select(p => p.Email ?? "").ToList() ?? [];

    /// <summary>What `capabilities` prints: one per line.</summary>
    public static int Capabilities(TextWriter output)
    {
        foreach (var capability in WriteDoor.Capabilities)
            output.WriteLine(capability);
        return 0;
    }
}

/// <summary>A console that redacts each line before it's written (Gates.Redact): whole lines, so a term written in two
/// pieces is still caught. Flush writes what's left of a line.</summary>
internal sealed class RedactingWriter(TextWriter inner, Func<string, string> redact) : TextWriter
{
    private readonly StringBuilder line = new();

    public override Encoding Encoding => inner.Encoding;

    public override void Write(char value)
    {
        line.Append(value);
        if (value == '\n')
            Emit();
    }

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;
        var start = 0;
        int at;
        while ((at = value.IndexOf('\n', start)) >= 0)
        {
            line.Append(value, start, at - start + 1);
            Emit();
            start = at + 1;
        }
        line.Append(value, start, value.Length - start);
    }

    public override void Flush()
    {
        if (line.Length > 0)
            Emit();
        inner.Flush();
    }

    private void Emit()
    {
        inner.Write(redact(line.ToString()));
        line.Clear();
    }

    public override string ToString() => inner.ToString() ?? "";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Flush();
        base.Dispose(disposing);
    }
}
