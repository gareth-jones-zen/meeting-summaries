using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BackgroundTools.Outbound;
using BackgroundTools.WriteDoor;
using PyCompat;
using Tomlyn.Model;
using WinBackground;
using FM = BackgroundTools.Frontmatter.Frontmatter;

namespace MeetingSummaries;

/// <summary>How a kind of post goes (1.7.0): never; made (or filed) by itself, then posted on the owner's OK; or posted
/// by itself.</summary>
public enum ShareMode
{
    Off,
    Ask,
    Auto,
}

/// <summary>A [[share]] rule: which meetings' transcript, attendee version and shareable version are posted, and how.
/// 1.7.0: each kind is "off", "ask" or "auto" (transcript = true reads as "auto", summary = true as "ask", false as
/// "off").</summary>
public sealed record ShareRule(Regex? Series, Regex? Title, Regex? Organiser, ShareMode Transcript, ShareMode Summary, bool KeyPoints,
    string File, bool External, string Why)
{
    /// <summary>The rewritten version for people who weren't there.</summary>
    public ShareMode Shareable { get; init; } = ShareMode.Off;

    /// <summary>Where the shareable version is posted: "meeting" (its own chat), teams-post targets by name, or chat ids.
    /// Empty: made and kept, posted nowhere.</summary>
    public IReadOnlyList<string> ShareableTo { get; init; } = [Share.MeetingChat];

    /// <summary>A folder the shareable version (and its PDF) is also copied to, or null.</summary>
    public string? ShareableCopyTo { get; init; }

    /// <summary>The message posted with the shareable version ({title}, {day}), or null for the settings' default.</summary>
    public string? ShareableMessage { get; init; }

    /// <summary>The rule's since, if it gives one: only summaries of meetings on or after it are picked up by
    /// check-shares. Without it, the date check-shares first saw the kind switched on (kept in its state).</summary>
    public DateOnly? Since { get; init; }

    /// <summary>Which meetings the rule names, as text: the key its since is kept under.</summary>
    public string Key => $"series={Series}|title={Title}|organiser={Organiser}";

    /// <summary>The rule's mode for a kind: "transcript", "summary" or "shareable".</summary>
    public ShareMode Mode(string kind) => kind switch
    {
        "transcript" => Transcript,
        "summary" => Summary,
        "shareable" => Shareable,
        _ => ShareMode.Off,
    };

    /// <summary>One version per chat: where the shareable version goes to the meeting's own chat, the attendee version
    /// doesn't go there too, whatever the modes.</summary>
    public bool ShareableReplacesSummary =>
        Shareable != ShareMode.Off && ShareableTo.Any(t => string.Equals(t, Share.MeetingChat, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the rule names this meeting, before the calendar is read (the organiser is checked after).</summary>
    public bool Names(string series, string? title) =>
        (Series is null || Series.IsMatch(series)) && (Title is null || (title is not null && Title.IsMatch(title)));

    public bool OrganisedBy(Attendee? organiser) =>
        Organiser is null || (organiser is not null && (Organiser.IsMatch(organiser.Name ?? "") || Organiser.IsMatch(organiser.Email ?? "")));
}

/// <summary>The settings for posting a meeting's transcript and summary to its chat (1.5.0). With no [[share]] rule
/// nothing is posted and nothing signs in, unless the owner asks for a transcript with `share transcript` (1.6.0).</summary>
public sealed record ShareSettings
{
    public static readonly ShareSettings None = new();

    public IReadOnlyList<ShareRule> Rules { get; init; } = [];

    /// <summary>never_terms: regular expressions (case ignored) that hold back anything containing them.</summary>
    public IReadOnlyList<Regex> NeverTerms { get; init; } = [];

    /// <summary>share_name: whose assistant wrote the summary, and who checked it, in its footer.</summary>
    public string? Name { get; init; }

    /// <summary>org_domains: email domains inside the organisation; an attendee at any other is external.</summary>
    public IReadOnlyList<string> OrgDomains { get; init; } = [];

    /// <summary>teams_post: the command that posts (teams-post and its --config), run from the settings file's folder.</summary>
    public IReadOnlyList<string> TeamsPost { get; init; } = [];

    /// <summary>share_state: what was posted, by transcript (JSON).</summary>
    public string StateFile { get; init; } = "";

    /// <summary>share_folder: the message files posted (each meeting's, so teams-post can edit one later).</summary>
    public string Folder { get; init; } = "";

    /// <summary>Signing in to read the calendar (and, for a short join link, the meeting chats).</summary>
    public string? LoginHint { get; init; }
    public string Tenant { get; init; } = "organizations";
    public string? MsalCache { get; init; }
    public IReadOnlyList<string> GraphScopes { get; init; } = ["Calendars.Read", "Chat.Read"];

    /// <summary>shareable_folder (1.7.0): where shareable versions are written, mirroring each summary's path and name
    /// (default comms/shares in the workspace).</summary>
    public string ShareableFolder { get; init; } = "";

    /// <summary>shareable_message: the message posted with a shareable version, unless its rule has its own.</summary>
    public string ShareableMessage { get; init; } = Shareable.DefaultMessage;

    /// <summary>pdf: the command that makes a PDF of a markdown file (doc-filer's pdf), run from the settings file's
    /// folder with the file, --output and the PDF's path added.</summary>
    public IReadOnlyList<string> Pdf { get; init; } = [];

    /// <summary>What check-shares has dealt with, each rule's since, and drafts' and previews' fingerprints (beside
    /// share_state).</summary>
    public string ChecksFile { get; init; } = "";

    public static readonly string[] RuleKeys =
    [
        "series", "title", "organiser", "transcript", "summary", "key_points", "file", "external", "why",
        "shareable", "shareable_to", "shareable_copy_to", "shareable_message", "since",
    ];

    /// <summary>Read the sharing settings out of the raw settings. Throws ConfigError.</summary>
    internal static ShareSettings Read(TomlTable raw, string full, Func<string, string> path, Func<string, string?> env, string owner,
        string localFolder, Func<string, string> workspacePath)
    {
        string? Text(string key) => raw.TryGetValue(key, out var v) ? v as string ?? throw new ConfigError($"{full}: {key} should be text") : null;
        List<string> Strings(string key) => raw.TryGetValue(key, out var v)
            ? v is TomlArray a && a.All(x => x is string) ? a.Cast<string>().ToList() : throw new ConfigError($"{full}: {key} should be a list of text")
            : [];
        Regex Pattern(string where, string text)
        {
            try
            {
                return new Regex(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException error)
            {
                throw new ConfigError($"{full}: {where} isn't a valid regular expression ({error.Message})");
            }
        }

        var rules = new List<ShareRule>();
        if (raw.TryGetValue("share", out var s))
        {
            if (s is not TomlTableArray tables)
                throw new ConfigError($"{full}: share should be [[share]] tables: {string.Join(", ", RuleKeys)}");
            var n = 0;
            foreach (var rule in tables)
            {
                n++;
                foreach (var key in rule.Keys)
                    if (!RuleKeys.Contains(key))
                        throw new ConfigError($"{full}: [[share]] {n} has an unknown setting '{key}'");
                string? RuleText(string key) => rule.TryGetValue(key, out var v) ? v as string ?? throw new ConfigError($"{full}: [[share]] {n}: {key} should be text") : null;
                bool Flag(string key, bool fallback) => !rule.TryGetValue(key, out var v) ? fallback
                    : v is bool b ? b : throw new ConfigError($"{full}: [[share]] {n}: {key} should be true or false");
                // "off", "ask" or "auto" (1.7.0); true and false as before it: transcript = true posted by itself
                // ("auto"), summary = true on the owner's OK ("ask").
                ShareMode Mode(string key, ShareMode whenTrue) => !rule.TryGetValue(key, out var v) ? ShareMode.Off : v switch
                {
                    bool b => b ? whenTrue : ShareMode.Off,
                    string text when text.Trim().Equals("off", StringComparison.OrdinalIgnoreCase) => ShareMode.Off,
                    string text when text.Trim().Equals("ask", StringComparison.OrdinalIgnoreCase) => ShareMode.Ask,
                    string text when text.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase) => ShareMode.Auto,
                    _ => throw new ConfigError($"{full}: [[share]] {n}: {key} should be \"off\", \"ask\" or \"auto\""),
                };
                var series = RuleText("series");
                var title = RuleText("title");
                if (string.IsNullOrEmpty(series) && string.IsNullOrEmpty(title))
                    throw new ConfigError($"{full}: [[share]] {n} needs series or title (a regular expression), to say which meetings");
                var why = RuleText("why");
                if (string.IsNullOrWhiteSpace(why))
                    throw new ConfigError($"{full}: [[share]] {n} needs a why: the reason these meetings are posted");
                var file = RuleText("file") ?? "markdown";
                if (file is not ("markdown" or "docx"))
                    throw new ConfigError($"{full}: [[share]] {n}: file should be \"markdown\" or \"docx\", not \"{file}\"");
                var organiser = RuleText("organiser");
                List<string> to = [Share.MeetingChat];
                if (rule.TryGetValue("shareable_to", out var st))
                    to = st is TomlArray list && list.All(x => x is string { Length: > 0 })
                        ? list.Cast<string>().Select(x => x.Trim()).ToList()
                        : throw new ConfigError($"{full}: [[share]] {n}: shareable_to should be a list of names (\"meeting\", teams-post targets), or [] for nowhere");
                DateOnly? since = null;
                if (rule.TryGetValue("since", out var sv))
                    since = sv switch
                    {
                        Tomlyn.TomlDateTime d => DateOnly.FromDateTime(d.DateTime.DateTime),
                        DateTime d => DateOnly.FromDateTime(d),
                        DateOnly d => d,
                        string text when DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) => day,
                        _ => throw new ConfigError($"{full}: [[share]] {n}: since should be a date (2026-12-01)"),
                    };
                rules.Add(new ShareRule(
                    string.IsNullOrEmpty(series) ? null : Pattern($"[[share]] {n} series", series),
                    string.IsNullOrEmpty(title) ? null : Pattern($"[[share]] {n} title", title),
                    string.IsNullOrEmpty(organiser) ? null : Pattern($"[[share]] {n} organiser", organiser),
                    Mode("transcript", ShareMode.Auto), Mode("summary", ShareMode.Ask), Flag("key_points", false), file, Flag("external", false), why)
                {
                    Shareable = Mode("shareable", ShareMode.Ask),
                    ShareableTo = to,
                    ShareableCopyTo = RuleText("shareable_copy_to") is { Length: > 0 } copy ? path(copy) : null,
                    ShareableMessage = RuleText("shareable_message"),
                    Since = since,
                });
            }
        }
        var terms = Strings("never_terms").Select((t, i) => Pattern($"never_terms[{i}]", t)).ToList();
        var teamsPost = Strings("teams_post").Select(a => PyPath.ExpandVars(a, env)).ToList();
        if (rules.Count > 0 && teamsPost.Count == 0)
            throw new ConfigError($"{full}: [[share]] needs teams_post, the command that posts (teams-post.exe and its --config)");
        return new ShareSettings
        {
            Rules = rules,
            NeverTerms = terms,
            Name = Text("share_name") ?? owner,
            OrgDomains = Strings("org_domains").Select(d => d.Trim().TrimStart('@').ToLowerInvariant()).Where(d => d.Length > 0).ToList(),
            TeamsPost = teamsPost,
            StateFile = Text("share_state") is { Length: > 0 } state ? path(state) : Path.Combine(localFolder, "shared.json"),
            Folder = Text("share_folder") is { Length: > 0 } folder ? path(folder) : Path.Combine(localFolder, "share"),
            LoginHint = Text("login_hint"),
            Tenant = Text("tenant") ?? "organizations",
            MsalCache = Text("msal_cache") is { Length: > 0 } cache ? path(cache) : null,
            GraphScopes = raw.ContainsKey("graph_scopes") ? Strings("graph_scopes") : ["Calendars.Read", "Chat.Read"],
            ShareableFolder = workspacePath(Text("shareable_folder") is { Length: > 0 } shares ? shares : "comms/shares"),
            ShareableMessage = Text("shareable_message") is { Length: > 0 } message ? message : Shareable.DefaultMessage,
            Pdf = Strings("pdf").Select(a => PyPath.ExpandVars(a, env)).ToList(),
            ChecksFile = Text("share_state") is { Length: > 0 } stateName
                ? Path.Combine(Paths.Parent(path(stateName)), Paths.Stem(path(stateName)) + "-checks.json")
                : Path.Combine(localFolder, "share-checks.json"),
        };
    }
}

/// <summary>One post made: which transcript (relative to the workspace), what ("transcript", "summary" or "shareable"),
/// where and when. 1.7.0 adds where by name ("meeting", a target, "copy"), whether the owner edited what was made
/// before it went (null: not known, as before 1.7.0), and how it went ("auto", "ask" or "request").</summary>
public sealed record SharedRecord(string Transcript, string Kind, string Chat, string At)
{
    public string? To { get; init; }
    public bool? Edited { get; init; }
    public string? By { get; init; }

    /// <summary>Chat members a file wasn't shared with (1.8.4: teams-post leaves out an account it can't find, a
    /// leaver say): "Lee Leaver (account not found)"; null when everyone got it.</summary>
    public string? NotSharedWith { get; init; }
}

/// <summary>Posting a meeting's transcript and summary to its Teams chat, through teams-post (1.5.0).
///
/// - **Nothing is posted unless a [[share]] rule opts the meeting in, or the owner asks.** Each kind is "off", "ask" or
///   "auto" (1.7.0): the hook posts a transcript on "auto" (the rule is the owner's yes) and raises a share/ask item on
///   "ask"; check-shares does the same for finalised summaries' attendee versions (ShareChecks), and has shareable
///   versions drafted (Shareable). `share summary` and `share transcript` post on request, previewed first.
/// - **Hard stops hold a post back whatever a rule says**: a 1:1; a file under team/ or me/; a never_terms match; for a
///   summary, a data-sensitivity line keeping it out of chats, broadcasts or pre-reads, a draft, or unanswered owner
///   items; external attendees (unless external = true); no chat found; and, for a transcript, Files.ReadWrite not
///   granted (teams-post's exit 3). A post a rule would have made by itself becomes a share/ask item with the reasons.
/// - **Never twice:** each post is recorded in the state file and as a `shared:` line in the summary's frontmatter
///   (carried in when the summary is drafted later), and teams-post refuses a file twice in a chat.</summary>
public static partial class Share
{
    /// <summary>Before 1.7.0, a post a hard stop held back; now raised as AskType with its reasons.</summary>
    public const string HeldType = "share/held";
    public const string FailedType = "share/failed";

    /// <summary>1.7.0: something ready for the owner's OK (a transcript, an attendee version), or a post a rule would have
    /// made by itself but a hard stop held back (its reasons say why).</summary>
    public const string AskType = "share/ask";

    /// <summary>1.7.0: a shareable version drafted, for the owner to review (or one an "auto" rule couldn't post).</summary>
    public const string ShareableDraftType = "share/shareable-draft";

    /// <summary>In shareable_to and --to: the meeting's own chat.</summary>
    public const string MeetingChat = "meeting";

    [GeneratedRegex(@"^\*\*(?<title>.+?)-(?<date>\d{8})_(?<time>\d{6})(?<utc>UTC)?-Meeting (?:Recording|Transcript)\*\*[ \t]*$",
        RegexOptions.CultureInvariant)]
    private static partial Regex Header();

    [GeneratedRegex(@"\b(?:1[-:]2[-:]1|1:1|one[- ]to[- ]one)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OneToOneTitle();

    /// <summary>A data-sensitivity line that keeps a summary out of chats: it names chats, broadcasts or pre-reads, or
    /// (1.13.0) need-to-know, as a draft's line does when the meeting named a need-to-know term (by its alias).</summary>
    [GeneratedRegex(@"^data-sensitivity:.*(?:\b(?:chats?|broadcasts?|pre-?reads?)\b|\bneed[- ]to[- ]know\b)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex KeepOutOfChats();

    [GeneratedRegex(@"^status:[ \t]*[""']?draft\b", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DraftStatus();

    [GeneratedRegex(@"^## (?<name>.+?)[ \t]*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SectionHeading();

    /// <summary>The frontmatter's shared: line, a trailing YAML comment allowed (kept when the line is rewritten).</summary>
    [GeneratedRegex(@"^shared:[ \t]*\[(?<items>[^\]\n]*)\](?<comment>[ \t]*#[^\n]*?)?[ \t]*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SharedLine();

    /// <summary>teams-post's line for a file it uploaded and shared with all but some (0.8.0): "Uploaded x.md and shared
    /// it with 14 people; not shared with: Lee Leaver (account not found)."</summary>
    [GeneratedRegex(@"^Uploaded .+? and shared it with \d+ (?:person|people); not shared with: (?<who>.+?)\.?[ \t]*$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NotSharedLine();

    /// <summary>Between two people in teams-post's list ("Lee Leaver (account not found), Sam Jones (account not
    /// found)"): a comma after a closing bracket, so a name with a comma in it stays whole.</summary>
    [GeneratedRegex(@"(?<=\))[ \t]*,[ \t]*", RegexOptions.CultureInvariant)]
    private static partial Regex NotSharedBetween();

    /// <summary>Who teams-post said a file wasn't shared with, from its output after a post (each person once, across
    /// every file), or null when it said nothing of the kind. Square brackets become round ones, as the summary's
    /// shared: line can't hold them.</summary>
    public static string? NotSharedWith(string teamsPostOutput)
    {
        var people = NotSharedLine().Matches(teamsPostOutput.Replace("\r\n", "\n"))
            .SelectMany(m => NotSharedBetween().Split(m.Groups["who"].Value).Select(p => p.Trim()))
            .Where(p => p.Length > 0)
            .Select(p => p.Replace('[', '(').Replace(']', ')'))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return people.Count == 0 ? null : string.Join(", ", people);
    }

    /// <summary>A shared: entry that says which part of a split meeting's transcript went ("transcript part2 ...").</summary>
    [GeneratedRegex(@"^transcript[ \t]+part(?<n>\d+)(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartEntry();

    [GeneratedRegex(@"^[ \t]*- \*\*\[(?:Noted|Check)\]", RegexOptions.CultureInvariant)]
    private static partial Regex ReviewBullet();

    /// <summary>The sections an attendee version keeps, in the summary's order; Key points only if the rule says.</summary>
    public static readonly string[] AttendeeSections = ["purpose", "key points", "decisions", "actions", "open questions"];

    // ---------------------------------------------------------------- the meeting

    /// <summary>The meeting a transcript is of, from its first line (the recording's name, as Teams writes it:
    /// "**Title-20261125_143017UTC-Meeting Recording**"); null if it doesn't start that way. A time without "UTC" is
    /// local.</summary>
    public static MeetingRef? Identify(string transcriptText)
    {
        var first = PyStr.SplitLines(transcriptText).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        var match = first is null ? null : Header().Match(first);
        if (match is not { Success: true })
            return null;
        var at = DateTime.ParseExact(match.Groups["date"].Value + match.Groups["time"].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var start = match.Groups["utc"].Success
            ? new DateTimeOffset(at, TimeSpan.Zero)
            : new DateTimeOffset(at, TimeZoneInfo.Local.GetUtcOffset(at));
        return new MeetingRef(match.Groups["title"].Value.Trim(), start, DateOnly.FromDateTime(at));
    }

    /// <summary>The series a transcript belongs to: the name of the folder it's filed in.</summary>
    public static string SeriesOf(string transcript) => Paths.Name(Paths.Parent(transcript));

    private static IFormatProvider En => CultureInfo.InvariantCulture;

    internal static string Day(DateOnly date) => date.ToString("d MMM yyyy", En);

    // ---------------------------------------------------------------- hard stops

    /// <summary>Why a post must be held back, whatever the rule says (empty: it may go). text is what would be posted
    /// (the transcript, or the summary file); paths are the files involved, relative to the workspace.</summary>
    public static List<string> HardStops(Config config, ShareRule rule, IEnumerable<string> paths, string text, MeetingRef? meeting,
        MeetingInfo? found, string? summary = null, string externalHint = "the rule doesn't say external = true", bool sensitivity = true)
    {
        var reasons = new List<string>();
        var sharing = config.Sharing;
        foreach (var rel in paths)
        {
            var top = rel.Split('/')[0];
            if (top is "team" or "me")
                reasons.Add($"{rel} is under {top}/, which holds personnel records");
        }
        var title = found?.Subject ?? meeting?.Title ?? "";
        if (OneToOneTitle().IsMatch(title) || (found is not null && found.People.Count <= 2))
            reasons.Add("it's a 1:1");
        for (var i = 0; i < sharing.NeverTerms.Count; i++)
            if (sharing.NeverTerms[i].IsMatch(text) || (summary is not null && sharing.NeverTerms[i].IsMatch(summary)))
                reasons.Add($"a need-to-know term appears in it (never_terms[{i}])");
        if (summary is not null)
        {
            // Not for a shareable version (1.7.0): it was written for sharing, and reviewed or earned "auto".
            if (sensitivity && KeepOutOfChats().IsMatch(Frontmatter(summary)))
                reasons.Add("its data-sensitivity line keeps it out of chats, broadcasts or pre-reads, or names need-to-know");
            if (DraftStatus().IsMatch(Frontmatter(summary)) || summary.Contains("[DRAFT]", StringComparison.Ordinal))
                reasons.Add("it's still a draft (status: draft or [DRAFT])");
            if (summary.Contains($"**[{config.Owner}]", StringComparison.Ordinal))
                reasons.Add($"it still has [{config.Owner}] questions to answer");
        }
        if (found is null)
            reasons.Add(meeting is null
                ? "which meeting it is isn't known (the transcript doesn't start with the recording's name)"
                : $"\"{meeting.Title}\" on {Day(meeting.Date)} isn't in the calendar");
        else
        {
            if (!rule.External)
            {
                if (sharing.OrgDomains.Count == 0)
                    reasons.Add("org_domains isn't set, so external attendees can't be ruled out");
                else
                {
                    var outside = found.People.Where(p => !sharing.OrgDomains.Contains(DomainOf(p.Email))).ToList();
                    if (outside.Count > 0)
                        reasons.Add($"{outside.Count} attendee{(outside.Count == 1 ? " is" : "s are")} external ({externalHint})");
                }
            }
            if (found.ChatId is null)
                reasons.Add("the meeting's Teams chat couldn't be found");
        }
        return reasons;
    }

    private static string DomainOf(string? email) =>
        email is not null && email.LastIndexOf('@') is var at and >= 0 ? email[(at + 1)..].Trim().ToLowerInvariant() : "";

    // ---------------------------------------------------------------- the attendee version

    /// <summary>The summary as attendees get it, copied from the finalised summary and never rewritten: its Purpose,
    /// (Key points if keyPoints), Decisions, Actions and Open questions sections as they are, in its order, [Noted] and
    /// [Check] bullets left out; then the footer.</summary>
    public static string AttendeeVersion(string summary, bool keyPoints, string meeting, DateOnly date, string by)
    {
        var body = summary.Replace("\r\n", "\n");
        body = body[Frontmatter(body).Length..];
        var headings = SectionHeading().Matches(body).ToList();
        var output = new StringBuilder();
        for (var i = 0; i < headings.Count; i++)
        {
            var name = headings[i].Groups["name"].Value.Trim();
            var key = name.ToLowerInvariant();
            if (!AttendeeSections.Contains(key) || (key == "key points" && !keyPoints))
                continue;
            var from = headings[i].Index + headings[i].Length;
            var to = i + 1 < headings.Count ? headings[i + 1].Index : body.Length;
            var lines = body[from..to].Split('\n').Where(l => !ReviewBullet().IsMatch(l));
            var content = string.Join("\n", lines).Trim('\n');
            if (content.Trim().Length == 0)
                continue;
            output.Append("## ").Append(name).Append("\n\n").Append(content.TrimEnd()).Append("\n\n");
        }
        output.Append($"_Summary of {meeting}, {Day(date)}, by {by}'s assistant, checked by {by}._\n");
        return output.ToString();
    }

    // ---------------------------------------------------------------- the record: frontmatter and state

    /// <summary>The frontmatter block (with its --- lines and the newline after), or "" if there isn't one.</summary>
    public static string Frontmatter(string text)
    {
        var body = text.Replace("\r\n", "\n");
        if (!body.StartsWith("---\n", StringComparison.Ordinal))
            return "";
        var end = body.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0)
            return "";
        var close = body.IndexOf('\n', end + 4);
        return close < 0 ? body : body[..(close + 1)];
    }

    /// <summary>The shared: entries in a summary's frontmatter ("transcript 2026-11-25 10:42", ...).</summary>
    public static List<string> SharedEntries(string summary)
    {
        var front = Frontmatter(summary);
        var match = SharedLine().Match(front);
        if (!match.Success)
            return [];
        // Read as the flat subset of YAML (1.7.0: an entry with a comma or a colon in it is quoted); the old split if
        // the line doesn't read that way.
        var line = "---\n" + match.Value + "\n---\n";
        return FM.Check(line).Count == 0
            ? FM.Read(line).List("shared").Select(e => e.Trim()).Where(e => e.Length > 0).ToList()
            : match.Groups["items"].Value.Split(',').Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
    }

    /// <summary>The summary with an entry added to its frontmatter's shared: line (made if missing); unchanged if it
    /// has no frontmatter or already has the entry.</summary>
    public static string WithShared(string summary, string entry)
    {
        var text = summary.Replace("\r\n", "\n");
        var front = Frontmatter(text);
        if (front.Length == 0 || SharedEntries(text).Contains(entry))
            return text;
        var line = SharedLine().Match(front);
        var updated = line.Success
            ? front[..line.Index] + $"shared: {FM.List(SharedEntries(text).Append(entry))}{line.Groups["comment"].Value}"
              + front[(line.Index + line.Length)..]
            : front[..front.LastIndexOf("---", StringComparison.Ordinal)] + $"shared: {FM.List([entry])}\n---" + front[(front.LastIndexOf("---", StringComparison.Ordinal) + 3)..];
        return updated + text[front.Length..];
    }

    public static string Entry(string kind, DateTime at) => $"{kind} {at.ToString("yyyy-MM-dd HH:mm", En)}";

    /// <summary>What a post is called on the summary's shared: line: a part of a split meeting's transcript says which
    /// ("transcript part2"), since the parts share one summary; anything else is its kind ("transcript", "summary").</summary>
    public static string Label(string kind, string transcript) =>
        kind == "transcript" && Draft.PartNumber(transcript) is { } part ? $"transcript part{part}" : kind;

    /// <summary>Why a summary's shared: entries stop this transcript being posted on request, or null if they don't.
    /// A part is stopped only by its own part's entry, or by a plain "transcript" entry, which doesn't say which part
    /// went; any other transcript is stopped by any transcript entry. When the meeting's first part is an unsuffixed
    /// x.md (recorded before a second part existed, so posted as plain "transcript"), a plain entry is part 1's.</summary>
    private static string? SummarySaysPosted(List<string> entries, string transcript, string summaryRel)
    {
        var transcriptEntries = entries.Where(e => e.Contains("transcript", StringComparison.OrdinalIgnoreCase)).ToList();
        if (Draft.PartOf(transcript) is not { } part)
            return transcriptEntries.FirstOrDefault() is { } any
                ? $"Already posted: {summaryRel} says so in its frontmatter (shared: {any}). Not posted again."
                : null;
        int? plainIs = Draft.PartNumber(Draft.Parts(transcript)[0]) is null ? 1 : null;
        int? PartOf(string entry) => PartEntry().Match(entry) is { Success: true } m
            && int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : plainIs;
        if (transcriptEntries.FirstOrDefault(e => PartOf(e) == part) is { } same)
            return $"Already posted: {summaryRel} says so in its frontmatter (shared: {same}). Not posted again.";
        if (transcriptEntries.FirstOrDefault(e => PartOf(e) is null) is { } plain)
            return $"Not posted: {summaryRel} records a transcript post without saying which part (shared: {plain}), and this "
                   + $"is part {part} of a meeting recorded in parts. share_state is the record for each part, and has none for this one: "
                   + $"look in the meeting's chat, and if part {part} isn't there, change that entry to say which part went "
                   + "(transcript part<n> ...) and ask again.";
        return null;
    }

    public static List<SharedRecord> LoadState(Config config)
    {
        var path = config.Sharing.StateFile;
        if (!File.Exists(path))
            return [];
        try
        {
            return (JsonNode.Parse(File.ReadAllBytes(path)) as JsonArray ?? [])
                .Select(n => new SharedRecord((string?)n?["transcript"] ?? "", (string?)n?["kind"] ?? "", (string?)n?["chat"] ?? "", (string?)n?["at"] ?? "")
                {
                    To = (string?)n?["to"],
                    Edited = n?["edited"] is JsonValue e && e.TryGetValue<bool>(out var edited) ? edited : null,
                    By = (string?)n?["by"],
                    NotSharedWith = (string?)n?["not_shared_with"],
                })
                .ToList();
        }
        catch (JsonException error)
        {
            throw new IOException($"{path} isn't readable JSON ({error.Message}); it records what was posted, so fix or move it.", error);
        }
    }

    internal static void AddState(Config config, SharedRecord record)
    {
        using var held = new NamedLock("meeting-summaries-share-state");
        held.Acquire(30);
        var records = LoadState(config);
        records.Add(record);
        var array = new JsonArray(records.Select(r =>
        {
            var item = new JsonObject { ["transcript"] = r.Transcript, ["kind"] = r.Kind, ["chat"] = r.Chat, ["at"] = r.At };
            if (r.To is not null)
                item["to"] = r.To;
            if (r.Edited is { } edited)
                item["edited"] = edited;
            if (r.By is not null)
                item["by"] = r.By;
            if (r.NotSharedWith is not null)
                item["not_shared_with"] = r.NotSharedWith;
            return (JsonNode?)item;
        }).ToArray());
        var path = config.Sharing.StateFile;
        AtomicFile.Write(path, new UTF8Encoding(false).GetBytes(array.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n"),
            "meeting-summaries' record of what was posted (share_state)");
    }

    /// <summary>A record's entry on the summary's shared: line: "transcript part2 ...", "summary ...", "shareable
    /// sys-dev 2026-12-01 14:34", "shareable copy ...", with " (not shared with: ...)" after it when teams-post left
    /// someone out of a file's sharing (1.8.4).</summary>
    public static string EntryFor(SharedRecord record) => (record.Kind == "shareable"
        ? $"shareable {record.To ?? MeetingChat} {record.At}"
        : $"{Label(record.Kind, record.Transcript)} {record.At}")
        + (record.NotSharedWith is { } gone ? $" (not shared with: {gone})" : "");

    /// <summary>A summary being drafted gets the shared: entries of the transcripts already posted.</summary>
    public static string CarryInto(Config config, string summary, IEnumerable<string> relTranscripts)
    {
        if (config.Sharing.Rules.Count == 0 && !File.Exists(config.Sharing.StateFile))
            return summary;
        var wanted = relTranscripts.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var record in LoadState(config).Where(r => wanted.Contains(r.Transcript)))
            summary = WithShared(summary, EntryFor(record));
        return summary;
    }

    /// <summary>A draft written over an earlier one (a later part arrived) keeps the earlier one's shared: entries,
    /// first, and the line's trailing comment.</summary>
    public static string KeepShared(string previous, string summary)
    {
        foreach (var entry in SharedEntries(previous))
            summary = WithShared(summary, entry);
        if (SharedLine().Match(Frontmatter(previous)) is not { Success: true } old || old.Groups["comment"].Length == 0)
            return summary;
        var text = summary.Replace("\r\n", "\n");
        var front = Frontmatter(text);
        var line = SharedLine().Match(front);
        if (!line.Success || line.Groups["comment"].Length > 0)
            return summary;
        return front[..line.Index] + PyStr.RStrip(line.Value) + old.Groups["comment"].Value + front[(line.Index + line.Length)..]
               + text[front.Length..];
    }

    // ---------------------------------------------------------------- raising what needs the owner

    /// <summary>An item in the review queue (with no queue, a notification): a share/ask item (ready for the owner's
    /// OK, or held, with reasons), a share/shareable-draft or a share/failed one. Only a failure is also notified.</summary>
    internal static void Raise(Config config, SummariesHost host, Action<string> log, string type, string rel, string title, string kind,
        IReadOnlyList<string> reasons, JsonObject? extra = null)
    {
        // 1.13.0: nothing raised carries a need-to-know term (a meeting's title, a reason, a preview, a left-out bullet).
        title = Gates.Redact(config, title);
        reasons = reasons.Select(r => Gates.Redact(config, r)).ToList();
        extra = extra is null ? null : (JsonObject)Redacted(config, extra)!;
        log($"{rel}: {kind} " + (type == FailedType ? "not posted" : reasons.Count > 0 ? "held" : "raised for the owner")
            + (reasons.Count > 0 ? ": " + string.Join("; ", reasons) : ""));
        if (config.Review is { } review)
        {
            try
            {
                var fields = new JsonObject
                {
                    ["arrived"] = host.Now().ToString("yyyy-MM-ddTHH:mm:ss", En),
                    ["path"] = rel,
                    ["title"] = title,
                    ["kind"] = kind,
                    ["reasons"] = new JsonArray(reasons.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray()),
                };
                foreach (var (key, value) in extra ?? [])
                    fields[key] = value?.DeepClone();
                review.Open().Add(review.Source, type, fields);
                if (type != FailedType)
                    return;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                log($"  review queue failed: {error.Message}");
            }
        }
        var what = kind switch { "summary" => "attendee version", "shareable" => "shareable version", _ => "transcript" };
        host.Notify(type == FailedType ? $"A meeting's {what} wasn't posted" : $"A meeting's {what} needs you",
            [title, reasons.Count > 0 ? reasons[0] : "Ready for your OK", $"Log: {config.LogFile}"]);
    }

    /// <summary>A JSON value with every string in it redacted (Gates.Redact).</summary>
    internal static JsonNode? Redacted(Config config, JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Redacted(config, p.Value)))),
        JsonArray a => new JsonArray(a.Select(x => Redacted(config, x)).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var text) => JsonValue.Create(Gates.Redact(config, text)),
        _ => node?.DeepClone(),
    };

    /// <summary>A message file written for a preview, unless the owner has edited the one written last time (its
    /// fingerprint, kept in the checks state, no longer matches): then it's kept as they left it. Returns whether it
    /// was kept (edited).</summary>
    internal static bool WriteMessage(Config config, string path, string text)
    {
        var state = ShareChecks.Load(config);
        if (File.Exists(path) && state.Previews.TryGetValue(path, out var written) && ShareChecks.Fingerprint(PyStr.ReadText(path)) != written)
            return true;
        Directory.CreateDirectory(Paths.Parent(path));
        PyStr.WriteText(path, text);
        ShareChecks.Update(config, s => s.Previews[path] = ShareChecks.Fingerprint(text));
        return false;
    }

    private static string Tail(Completed done) =>
        PyStr.Tail(PyStr.Strip(done.StandardError + "\n" + done.StandardOutput), 400);

    /// <summary>A name OneDrive accepts: the characters it refuses become "-".</summary>
    public static string SafeName(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name)
            text.Append(c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(c) ? '-' : c);
        return text.ToString().Trim().TrimEnd('.');
    }

    /// <summary>A message file in share_folder: a transcript's one line, a shareable version's message, and an attendee
    /// version written before 1.9.0.</summary>
    internal static string MessageFile(Config config, string transcript, string kind) =>
        Path.Combine(config.Sharing.Folder, SafeName($"{SeriesOf(transcript)}-{Paths.Stem(transcript)}-{kind}.md"));

    /// <summary>Where a summary's attendee version is written (1.9.0): beside its shareable version, under
    /// shareable_folder mirroring the summary's path, as "&lt;summary's name&gt;-attendee.md". Null for a summary outside
    /// the workspace.</summary>
    public static string? AttendeePath(Config config, string summaryPath) =>
        Paths.RelativeTo(PyPath.Resolve(summaryPath), config.Workspace) is { } rel and not "."
            ? Path.Combine(config.Sharing.ShareableFolder, Paths.Parent(rel).Replace('/', Path.DirectorySeparatorChar),
                Paths.Stem(rel) + "-attendee.md")
            : null;

    /// <summary>Whether a file is in the workspace's shareable_folder (an attendee version from 1.9.0), not share_folder.</summary>
    private static bool InShares(Config config, string path) =>
        Paths.RelativeTo(PyPath.Resolve(path), PyPath.Pure(config.Sharing.ShareableFolder)) is { } rel and not ".";

    /// <summary>The attendee version's message file written for a preview or a post, and whether the owner edited it
    /// first. One in share_folder (written before 1.9.0) is WriteMessage's. In the workspace it's never overwritten once
    /// it differs from both what the tool wrote last (its fingerprint in the checks state) and what it would write now:
    /// it's kept as the owner left it, and counts as edited. Each write is committed alone ([git]), as drafted.</summary>
    internal static bool WriteAttendee(Config config, SummaryPlan plan, Action<string> log)
    {
        var path = plan.Message;
        if (!InShares(config, path))
            return WriteMessage(config, path, plan.Attendee);
        if (File.Exists(path))
        {
            var now = ShareChecks.Fingerprint(PyStr.ReadText(path));
            var mine = now == ShareChecks.Fingerprint(plan.Attendee)
                       || (ShareChecks.Load(config).Previews.TryGetValue(path, out var written) && now == written);
            if (!mine)
                return true;
        }
        Directory.CreateDirectory(Paths.Parent(path));
        PyStr.WriteText(path, plan.Attendee);
        ShareChecks.Update(config, s => s.Previews[path] = ShareChecks.Fingerprint(plan.Attendee));
        CommitDrafted(config, path, $"Attendee version drafted: {plan.MeetingTitle} {plan.Date.ToString("yyyy-MM-dd", En)}", log);
        return false;
    }

    /// <summary>A version just written into the workspace, committed alone as drafted ([git]; 1.9.0), so what the owner
    /// changes before it's posted shows as a diff against it. Nothing without [git] or with commit = false; a workspace
    /// that isn't a repository is the library's one log line a process. A failure is logged, never thrown.</summary>
    internal static void CommitDrafted(Config config, string path, string subject, Action<string> log)
    {
        if (config.Git is not { Commit: true } git)
            return;
        try
        {
            var settings = Paths.RelativeTo(config.Path, git.Repo) ?? Paths.Name(config.Path);
            var message = RepoCommit.Committer.Message(subject, $"Written automatically by meeting-summaries ({settings}).", git.Trailers);
            git.Open(line => log("  " + line)).Commit(message, [path], push: git.Push);   // its failures are its log lines
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log($"  git: commit failed: {error.Message}");
        }
    }

    private static IMeetingFinder? Finder(Config config, SummariesHost host, Action<string> log)
    {
        try
        {
            return host.Meetings(config);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log($"  the calendar can't be read: {error.Message}");
            return null;
        }
    }

    private static MeetingInfo? Lookup(IMeetingFinder? finder, MeetingRef? meeting, Action<string> log) =>
        Lookup(finder, meeting, log, out _);

    /// <summary>The meeting as the calendar has it, or null; failed says the calendar couldn't be read (a sign-in, a
    /// network error), as against the meeting not being in it, so an unattended check can try again later.</summary>
    internal static MeetingInfo? Lookup(IMeetingFinder? finder, MeetingRef? meeting, Action<string> log, out bool failed)
    {
        failed = false;
        if (meeting is null)
            return null;
        if (finder is null)
        {
            failed = true;
            return null;
        }
        try
        {
            return finder.Find(meeting);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log($"  the calendar couldn't be read: {error.Message}");
            failed = true;
            return null;
        }
    }

    /// <summary>The meeting as the calendar has it (made the first time it's needed); see Lookup.</summary>
    internal static MeetingInfo? FindMeeting(Config config, SummariesHost host, MeetingRef? meeting, Action<string> log, out bool failed)
    {
        failed = false;
        return meeting is null ? null : Lookup(Finder(config, host, log), meeting, log, out failed);
    }

    // ---------------------------------------------------------------- the transcript, from the hook

    /// <summary>The hook's step: each transcript just filed whose meeting a rule opts in is posted to the meeting's chat
    /// with the file attached (transcript = "auto"), or raised as a share/ask item with the preview for the owner's OK
    /// ("ask", 1.7.0). A hard stop holds an "auto" post back and raises it as a share/ask item with the reasons. No
    /// rule: nothing happens, and nothing signs in.</summary>
    public static void Transcripts(Config config, IReadOnlyList<string> files, Action<string> log, SummariesHost host)
    {
        var rules = config.Sharing.Rules.Where(r => r.Transcript != ShareMode.Off).ToList();
        if (rules.Count == 0)
            return;
        IMeetingFinder? finder = null;
        var finderMade = false;
        WriteDoor? door = null;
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
            if ($"/{rel}".Contains($"/{config.Summaries}/", StringComparison.Ordinal) || PyStr.Lower(Paths.Suffix(file)) is not (".md" or ".txt"))
                continue;
            var text = PyStr.ReadText(file);
            var meeting = Identify(text);
            var series = SeriesOf(file);
            var candidates = rules.Where(r => r.Names(series, meeting?.Title)).ToList();
            if (candidates.Count == 0)
                continue;
            if (StateRecord(config, rel) is not null)
            {
                log($"{rel}: transcript already posted");
                continue;
            }
            if (!finderMade)
            {
                finder = Finder(config, host, log);
                finderMade = true;
            }
            var found = Lookup(finder, meeting, log);
            var rule = found is null ? candidates[0] : candidates.FirstOrDefault(r => r.OrganisedBy(found.Organiser));
            if (rule is null)
                continue;   // the organiser isn't the rule's
            var check = CheckTranscript(config, file, rel, text, meeting, found, rule, host);
            var title = check.Title;
            var command = new JsonObject { ["command"] = $"meeting-summaries share transcript \"{rel}\" --yes", ["mode"] = Lower(rule.Transcript) };
            if (check.Reasons.Count > 0)
            {
                Raise(config, host, log, AskType, rel, $"{title} {Short(check.Date)}: transcript held", "transcript", check.Reasons, command);
                continue;
            }
            // 1.13.0: the pause and the outbound guard. An "ask" item is checked by the guard so it says what would
            // hold the post; an "auto" post goes through the door, and anything held there is raised the same way.
            door ??= Gates.Door(config, host, log);
            if (rule.Transcript == ShareMode.Ask)
            {
                var (_, message, _) = TranscriptPost(config, file, check, yes: false, Actor.Auto, Allowances.None);
                if (Gates.Findings(door, TranscriptMessage(check, message, Actor.Auto)) is { Count: > 0 } findings)
                {
                    Raise(config, host, log, AskType, rel, $"{title} {Short(check.Date)}: transcript held", "transcript", findings, command);
                    continue;
                }
                command["message"] = message;
                command["preview"] = PyStr.ReadText(message);
                Raise(config, host, log, AskType, rel, $"{title} {Short(check.Date)}: transcript ready to post", "transcript", [], command);
                continue;
            }

            var (argv, messageFile, edited) = TranscriptPost(config, file, check, yes: true, Actor.Auto, Allowances.None);
            var gate = Gates.Check(door, TranscriptMessage(check, messageFile, Actor.Auto), Allowances.None, "transcript post", host.Now(),
                Gates.ArrivedAt(file));
            if (!gate.Go)
            {
                Raise(config, host, log, AskType, rel, $"{title} {Short(check.Date)}: transcript held", "transcript", gate.Reasons, command);
                continue;
            }
            Completed done;
            try
            {
                done = host.RunTool(argv, Paths.Parent(config.Path));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Raise(config, host, log, FailedType, rel, title, "transcript", [$"teams-post couldn't be run: {error.Message}"]);
                continue;
            }
            if (done.ExitCode == 3)
            {
                Raise(config, host, log, AskType, rel, $"{title} {Short(check.Date)}: transcript held", "transcript",
                    ["ready to post, but attaching it needs Files.ReadWrite, which the sign-in doesn't hold yet (teams-post sign-in --files)"], command);
                continue;
            }
            if (done.ExitCode == WriteDoor.ExitHeld)
            {
                Raise(config, host, log, AskType, rel, $"{title} {Short(check.Date)}: transcript held", "transcript", [TeamsPostHeld], command);
                continue;
            }
            if (done.ExitCode != 0)
            {
                Raise(config, host, log, FailedType, rel, title, "transcript", [$"teams-post exited {done.ExitCode}: {Tail(done)}"]);
                continue;
            }
            gate.Pass.Sent();
            var gone = NotSharedWith(done.StandardOutput);
            Recorded(config, file, rel, "transcript", check.Found!.ChatId!, host.Now(), log, edited, "auto", gone);
            log($"{rel}: transcript posted to the meeting's chat ({rule.Why})" + (gone is null ? "" : $"; not shared with: {gone}"));
        }
    }

    /// <summary>Why a post teams-post refused with its exit 2 wasn't sent (1.13.0): its own pause or outbound guard held it,
    /// or it refused the arguments. Nothing was sent.</summary>
    internal const string TeamsPostHeld = "teams-post held it (exit 2, nothing sent): its own pause or outbound guard, or it refused the command; see its log";

    /// <summary>The transcript's post as the outbound guard reads it: the message, the file attached, and the attendees
    /// (the chat's members, as near as the calendar says).</summary>
    private static OutboundMessage TranscriptMessage(TranscriptCheck check, string messageFile, Actor by) => new()
    {
        Tool = Gates.Tool,
        Channel = "teams-chat",
        Destination = check.Title,
        Recipients = Gates.Recipients(check.Found),
        Body = PyStr.ReadText(messageFile),
        Attachments = [new OutboundFile { Name = AttachName(check), Path = check.Attach }],
        By = by,
    };

    /// <summary>The transcript's name as attached: "&lt;title&gt; &lt;date&gt; transcript.md".</summary>
    private static string AttachName(TranscriptCheck check) =>
        SafeName($"{check.Title} {check.Date.ToString("yyyy-MM-dd", En)} transcript{Paths.Suffix(check.Attach)}");

    /// <summary>"off", "ask" or "auto".</summary>
    internal static string Lower(ShareMode mode) => mode.ToString().ToLowerInvariant();

    /// <summary>A date as an item's title gives it: "2 Dec".</summary>
    internal static string Short(DateOnly date) => date.ToString("d MMM", En);

    /// <summary>The state file's record of this transcript's post, or null if it has none.</summary>
    private static SharedRecord? StateRecord(Config config, string rel) =>
        LoadState(config).FirstOrDefault(r => r.Kind == "transcript" && string.Equals(r.Transcript, rel, StringComparison.OrdinalIgnoreCase));

    /// <summary>A transcript checked for posting: its meeting's title and date, the rule that applies, the meeting as the
    /// calendar has it, the file to attach, and why it must be held back (empty: it may go).</summary>
    private sealed record TranscriptCheck(string Title, DateOnly Date, ShareRule Rule, MeetingInfo? Found, string Attach, List<string> Reasons);

    /// <summary>The hard stops for a transcript under a rule, and the file it attaches (a .docx beside it if the rule
    /// says file = "docx"). Shared by the hook and `share transcript`.</summary>
    private static TranscriptCheck CheckTranscript(Config config, string file, string rel, string text, MeetingRef? meeting,
        MeetingInfo? found, ShareRule rule, SummariesHost host, string externalHint = "the rule doesn't say external = true")
    {
        var title = found?.Subject ?? meeting?.Title ?? Paths.Stem(file);
        var date = meeting?.Date ?? DateOnly.FromDateTime(host.Now());
        var reasons = HardStops(config, rule, [rel], text, meeting, found, externalHint: externalHint);
        var attach = file;
        if (rule.File == "docx")
        {
            attach = Path.Combine(Paths.Parent(file), Paths.Stem(file) + ".docx");
            if (!File.Exists(attach))
                reasons.Add("the rule says file = \"docx\", but there's no .docx beside the transcript");
        }
        return new TranscriptCheck(title, date, rule, found, attach, reasons);
    }

    /// <summary>Writes the transcript's one-line message to share_folder (kept as it is if the owner edited the one an
    /// "ask" item showed them) and returns teams-post's command line for the post (the file attached; --yes sends it),
    /// the message file, and whether the owner edited it. Only for a check with no reasons.</summary>
    private static (List<string> Argv, string Message, bool Edited) TranscriptPost(Config config, string file, TranscriptCheck check, bool yes,
        Actor by, Allowances allow)
    {
        var message = MessageFile(config, file, "transcript");
        var edited = WriteMessage(config, message, $"Transcript of {check.Title}, {Day(check.Date)}: speech-to-text, so names and terms may be wrong\n");
        List<string> argv = [.. config.Sharing.TeamsPost, "post", "--chat", check.Found!.ChatId!, message, "--attach", check.Attach, "--name", AttachName(check)];
        if (yes)
            argv.Add("--yes");
        if (check.Rule.External)
            argv.Add("--external");
        argv.AddRange(Gates.TeamsPostFlags(by, allow, yes));
        return (argv, message, edited);
    }

    /// <summary>Records a post: in the state file, and in the summary's frontmatter if the summary exists. Returns the
    /// summary it was recorded in, or null if there's none yet (a draft written later carries it in).</summary>
    private static string? Recorded(Config config, string transcript, string rel, string kind, string chat, DateTime at, Action<string> log,
        bool edited, string by, string? notSharedWith = null)
    {
        var stamp = at.ToString("yyyy-MM-dd HH:mm", En);
        var record = new SharedRecord(rel, kind, chat, stamp) { To = MeetingChat, Edited = edited, By = by, NotSharedWith = notSharedWith };
        AddState(config, record);
        var summary = Draft.SummaryPath(config, transcript);
        if (!File.Exists(summary))
            return null;
        var text = PyStr.ReadText(summary);
        var entry = EntryFor(record);
        var updated = WithShared(text, entry);
        if (updated != text.Replace("\r\n", "\n"))
        {
            PyStr.WriteText(summary, updated);
            log($"  recorded in {config.Relative(summary)}: shared: {entry}");
        }
        return summary;
    }

    // ---------------------------------------------------------------- the transcript, on request

    /// <summary>share transcript: posts one transcript to its meeting's chat because the owner asked, whether or not a
    /// [[share]] rule opts the meeting in. A rule that names the meeting gives its settings (file, external), and
    /// transcript = "off" is no bar, since the command is the request; with none, the transcript is attached as filed
    /// and external attendees hold it back. --external allows them. The same checks, message and record as the hook's;
    /// a hold is said here, not raised. 0: previewed or posted; 1: held back, already posted, or (after --yes) a post
    /// that may have gone; 2: settings or arguments; teams-post's own code otherwise.</summary>
    public static int TranscriptOnRequest(Config config, string transcriptPath, bool yes, bool external, Action<string> log, SummariesHost host,
        Allowances? allow = null)
    {
        allow ??= Allowances.None;
        var output = host.Out;
        var file = PyPath.Resolve(transcriptPath);
        if (!File.Exists(file))
        {
            host.Err.WriteLine($"meeting-summaries: no transcript at {file}");
            return 2;
        }
        string rel;
        try
        {
            rel = config.Relative(file);
        }
        catch (ArgumentException)
        {
            host.Err.WriteLine($"meeting-summaries: {file} isn't in the workspace ({config.Workspace})");
            return 2;
        }
        if ($"/{rel}".Contains($"/{config.Summaries}/", StringComparison.Ordinal) || PyStr.Lower(Paths.Suffix(file)) is not (".md" or ".txt"))
        {
            host.Err.WriteLine($"meeting-summaries: {rel} isn't a transcript (a .md or .txt outside {config.Summaries}/)");
            return 2;
        }
        if (config.Sharing.TeamsPost.Count == 0)
        {
            host.Err.WriteLine($"{config.Path}: share transcript needs teams_post, the command that posts (teams-post.exe and its --config)");
            return 2;
        }

        // Never twice: the state file, or a summary whose shared: line says so (a post made by hand is recorded only there).
        // A meeting recorded in parts has one summary, so its entries say which part went.
        if (StateRecord(config, rel) is { } record)
        {
            output.WriteLine($"Already posted: share_state records the transcript posted to its meeting's chat at {record.At}. Not posted again.");
            return 1;
        }
        var summary = Draft.SummaryPath(config, file);
        if (File.Exists(summary) && SummarySaysPosted(SharedEntries(PyStr.ReadText(summary)), file, config.Relative(summary)) is { } posted)
        {
            output.WriteLine(posted);
            return 1;
        }

        var text = PyStr.ReadText(file);
        var meeting = Identify(text);
        var series = SeriesOf(file);
        var named = config.Sharing.Rules.Where(r => r.Names(series, meeting?.Title)).ToList();
        void Said(string line)
        {
            log(line);
            host.Err.WriteLine(line.Trim());
        }
        var found = meeting is null ? null : Lookup(Finder(config, host, Said), meeting, Said);
        var matched = found is null ? named.FirstOrDefault() : named.FirstOrDefault(r => r.OrganisedBy(found.Organiser));
        var rule = matched ?? new ShareRule(null, null, null, Transcript: ShareMode.Auto, Summary: ShareMode.Off, KeyPoints: false, File: "markdown",
            External: false, Why: "posted on request");
        if (external)
            rule = rule with { External = true };

        var check = CheckTranscript(config, file, rel, text, meeting, found, rule, host,
            matched is null ? "--external allows them" : "the rule doesn't say external = true; --external allows them");
        if (check.Reasons.Count > 0)
        {
            output.WriteLine($"Held back, not posted ({rel}):");
            foreach (var reason in check.Reasons)
                output.WriteLine($"  - {reason}");
            log($"{rel}: transcript on request held: {string.Join("; ", check.Reasons)}");
            return 1;
        }

        output.WriteLine(matched is null
            ? $"On request: no [[share]] rule names this meeting, so the transcript goes as filed{(external ? ", external attendees allowed (--external)" : "")}."
            : $"On request, with the [[share]] rule that names this meeting: {matched.Why}");
        if (matched is { Transcript: ShareMode.Off })
            output.WriteLine("Note: that rule says transcript = \"off\", so the hook wouldn't post it; it goes because you asked.");
        var (argv, message, edited) = TranscriptPost(config, file, check, yes, Actor.Hand, allow);
        output.WriteLine($"The message is {message}{(edited ? ", as you edited it" : "")}; the file attached is {check.Attach}.");
        // 1.13.0: the pause (a soft one lets a post you run by hand through) and the outbound guard.
        var gate = Gates.Check(Gates.Door(config, host, log), TranscriptMessage(check, message, Actor.Hand), allow, "transcript post", host.Now());
        gate.Pass.Say(output);
        if (!gate.Go)
        {
            output.WriteLine($"Held back, not posted ({rel}): nothing sent.");
            return gate.ExitCode;
        }
        output.WriteLine();
        Completed done;
        try
        {
            done = host.RunTool(argv, Paths.Parent(config.Path));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            output.WriteLine($"teams-post couldn't be run, or didn't finish: {error.Message}");
            if (yes)
                output.WriteLine("If it started, the post may have gone: look in the meeting's chat before anything else. Not retried, and not recorded.");
            log($"{rel}: transcript on request: teams-post failed: {error.Message}");
            return 1;
        }
        output.Write(done.StandardOutput);
        if (done.StandardError.Length > 0)
            host.Err.Write(done.StandardError);
        if (done.ExitCode == 3)
        {
            output.WriteLine("Held back, not posted: attaching it needs Files.ReadWrite, which the sign-in doesn't hold yet (teams-post sign-in --files). Nothing was uploaded or sent.");
            log($"{rel}: transcript on request held: no Files.ReadWrite");
            return 1;
        }
        if (done.ExitCode == WriteDoor.ExitHeld)
        {
            output.WriteLine("teams-post held it: nothing sent.");
            log($"{rel}: transcript on request: {TeamsPostHeld}");
            return done.ExitCode;
        }
        if (done.ExitCode != 0)
        {
            if (yes)
            {
                gate.Pass.Sent();   // it may have gone: an override is recorded
                output.WriteLine($"teams-post exited {done.ExitCode}: the post may have gone. Look in the meeting's chat before anything else; it isn't retried, and isn't recorded.");
                log($"{rel}: transcript on request: teams-post exited {done.ExitCode}: {Tail(done)}");
            }
            return done.ExitCode;
        }
        if (!yes)
        {
            output.WriteLine("Previewed: nothing sent. With --yes it's posted and recorded.");
            return 0;
        }
        gate.Pass.Sent();

        var now = host.Now();
        var gone = NotSharedWith(done.StandardOutput);
        var entry = EntryFor(new SharedRecord(rel, "transcript", "", now.ToString("yyyy-MM-dd HH:mm", En)) { NotSharedWith = gone });
        var recordedIn = Recorded(config, file, rel, "transcript", check.Found!.ChatId!, now, log, edited,
            matched is { Transcript: ShareMode.Ask } ? "ask" : "request", gone);
        output.WriteLine(recordedIn is null
            ? $"Recorded in share_state ({entry}); the summary, when it's drafted, carries it in."
            : $"Recorded in share_state and in {config.Relative(recordedIn)}: shared: {entry}");
        if (gone is not null)
            output.WriteLine($"Not shared with: {gone}. teams-post left them out of the file's sharing; they can't open it.");
        log($"{rel}: transcript posted to the meeting's chat on request ({rule.Why})" + (gone is null ? "" : $"; not shared with: {gone}"));
        return 0;
    }

    // ---------------------------------------------------------------- a summary, and the meeting it's of

    /// <summary>A summary as read for sharing: its text (LF), its transcripts (resolved), the first (or where it would
    /// be), the series, the meeting (from the transcript's first line, else the frontmatter's title and date), and the
    /// frontmatter's title.</summary>
    internal sealed record SummaryInfo(string Path, string Text, List<string> Transcripts, string Transcript, string Series, MeetingRef? Meeting,
        string? FrontTitle, DateOnly? FrontDate)
    {
        public string? Title => Meeting?.Title ?? FrontTitle;

        /// <summary>The meeting's date: the recording's, the frontmatter's, or a date at the start of the file name.</summary>
        public DateOnly? Date => Meeting?.Date ?? FrontDate
            ?? (Paths.Name(Path).Length >= 10 && DateOnly.TryParseExact(Paths.Name(Path)[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var named) ? named : null);
    }

    /// <summary>A frontmatter field's value, quotes taken off (null if missing).</summary>
    internal static string? Field(string front, string key) =>
        Regex.Match(front, $@"^{Regex.Escape(key)}:[ \t]*(.+?)[ \t]*$", RegexOptions.Multiline) is { Success: true } m
            ? m.Groups[1].Value.Trim().Trim('"', '\'')
            : null;

    /// <summary>The transcripts a summary's frontmatter names in its transcript: field, resolved beside the summary.</summary>
    internal static List<string> TranscriptsOf(string summaryPath, string front) =>
        (Field(front, "transcript") ?? "").Trim('[', ']').Split(',').Select(t => t.Trim().Trim('"', '\''))
            .Where(t => t.Length > 0).Select(t => PyPath.Resolve(Path.Combine(Paths.Parent(summaryPath), t))).ToList();

    /// <summary>Whether a summary's frontmatter says it's still a draft (status: draft).</summary>
    internal static bool IsDraft(string summary) => DraftStatus().IsMatch(Frontmatter(summary));

    internal static SummaryInfo ReadSummary(string summaryPath)
    {
        var summary = PyStr.ReadText(summaryPath).Replace("\r\n", "\n");
        var front = Frontmatter(summary);
        var transcripts = TranscriptsOf(summaryPath, front);
        var transcript = transcripts.FirstOrDefault()
                         ?? Path.Combine(Paths.Parent(Paths.Parent(summaryPath)), Paths.Name(summaryPath));
        var meeting = File.Exists(transcript) ? Identify(PyStr.ReadText(transcript)) : null;
        var frontTitle = Field(front, "title");
        DateOnly? frontDate = DateOnly.TryParseExact(Field(front, "date"), "yyyy-MM-dd", En, DateTimeStyles.None, out var d) ? d : null;
        if (meeting is null && frontTitle is not null && frontDate is { } day)
            meeting = new MeetingRef(frontTitle, null, day);
        return new SummaryInfo(summaryPath, summary, transcripts, transcript, SeriesOf(transcript), meeting, frontTitle, frontDate);
    }

    /// <summary>The rules that name a summary's meeting (by its series, and the recording's or the frontmatter's title).</summary>
    internal static List<ShareRule> RulesFor(Config config, SummaryInfo info, Func<ShareRule, bool> where) =>
        config.Sharing.Rules.Where(r => where(r) && (r.Names(info.Series, info.Title) || r.Names(info.Series, info.FrontTitle))).ToList();

    /// <summary>Why a summary isn't finalised (empty: it is): still a draft, or owner questions left.</summary>
    internal static List<string> NotFinalised(Config config, string summary)
    {
        var reasons = new List<string>();
        if (DraftStatus().IsMatch(Frontmatter(summary)) || summary.Contains("[DRAFT]", StringComparison.Ordinal))
            reasons.Add("it's still a draft (status: draft or [DRAFT])");
        if (summary.Contains($"**[{config.Owner}]", StringComparison.Ordinal))
            reasons.Add($"it still has [{config.Owner}] questions to answer");
        return reasons;
    }

    /// <summary>The workspace-relative path a summary's records are kept under: its first transcript, else itself.</summary>
    internal static string RecordKey(Config config, SummaryInfo info) =>
        info.Transcripts.Count > 0 && File.Exists(info.Transcripts[0]) ? config.Relative(info.Transcripts[0]) : config.Relative(info.Path);

    // ---------------------------------------------------------------- the attendee version

    /// <summary>What posting a summary's attendee version would do: the rule (null: not opted in, NotOptedIn says why),
    /// the meeting, the version and its message file, and why it must be held back. Posted: the shared: entry, if it's
    /// already gone. OneVersion: the rule sends the shareable version to the meeting's chat instead. CalendarFailed: the
    /// calendar couldn't be read, so an unattended check tries again later.</summary>
    internal sealed record SummaryPlan(ShareRule? Rule, string? NotOptedIn, string? Posted, bool OneVersion, MeetingInfo? Found,
        string MeetingTitle, DateOnly Date, string Attendee, string Message, List<string> Reasons, bool CalendarFailed);

    internal static SummaryPlan PlanSummary(Config config, SummaryInfo info, Action<string> log, SummariesHost host)
    {
        var title = info.Title;
        var candidates = RulesFor(config, info, r => r.Summary != ShareMode.Off);
        var notOptedIn = $"Not opted in: no [[share]] rule with summary = \"ask\" or \"auto\" matches \"{title ?? Paths.Stem(info.Path)}\" (series {info.Series}). Nothing to post.";
        // 1.9.0: the attendee version is written into the workspace (AttendeePath). One written to share_folder before
        // then (posted, or raised and not posted yet) stays the message file, so teams-post edit and an edit made there
        // still work. A held version isn't written into the workspace: its item names share_folder, as before.
        var legacy = MessageFile(config, info.Transcript, "summary");
        var drafted = AttendeePath(config, info.Path);
        var message = drafted is null || (!File.Exists(drafted) && File.Exists(legacy)) ? legacy : drafted;
        var date = info.Date ?? DateOnly.FromDateTime(host.Today());
        SummaryPlan Plan(ShareRule? rule = null, string? why = null, string? posted = null, bool one = false, MeetingInfo? found = null,
            string attendee = "", List<string>? reasons = null, bool failed = false) =>
            new(rule, why, posted, one, found, found?.Subject ?? title ?? Paths.Stem(info.Path), date, attendee, message, reasons ?? [], failed);
        if (candidates.Count == 0)
            return Plan(why: notOptedIn);
        if (SharedEntries(info.Text).FirstOrDefault(e => e.StartsWith("summary ", StringComparison.Ordinal)) is { } posted)
            return Plan(candidates[0], posted: posted);
        var found = FindMeeting(config, host, info.Meeting, log, out var failed);
        var rule = found is null ? candidates[0] : candidates.FirstOrDefault(r => r.OrganisedBy(found.Organiser));
        if (rule is null)
            return Plan(why: notOptedIn + " (the rule's organiser isn't this meeting's)", found: found);
        if (rule.ShareableReplacesSummary)
            return Plan(rule, one: true, found: found);
        var rels = info.Transcripts.Where(File.Exists).Select(config.Relative).Append(config.Relative(info.Path)).ToList();
        var attendee = AttendeeVersion(info.Text, rule.KeyPoints, found?.Subject ?? title ?? Paths.Stem(info.Path), date, config.Sharing.Name ?? config.Owner);
        var reasons = HardStops(config, rule, rels, attendee, info.Meeting, found, info.Text);
        var plan = Plan(rule, found: found, attendee: attendee, reasons: reasons, failed: failed);
        return reasons.Count > 0 && drafted is not null && !File.Exists(drafted) ? plan with { Message = legacy } : plan;
    }

    /// <summary>teams-post's command line for an attendee version (its message file written first, unless the owner
    /// edited the one they were shown), and whether it was edited.</summary>
    internal static (List<string> Argv, bool Edited) SummaryPost(Config config, SummaryPlan plan, bool yes, Action<string> log, Actor by, Allowances allow)
    {
        var edited = WriteAttendee(config, plan, log);
        List<string> argv = [.. config.Sharing.TeamsPost, "post", "--chat", plan.Found!.ChatId!, plan.Message];
        if (yes)
            argv.Add("--yes");
        argv.AddRange(Gates.TeamsPostFlags(by, allow, yes));
        return (argv, edited);
    }

    /// <summary>The attendee version's post as the outbound guard reads it: the message file (as the owner left it) to
    /// the attendees. Not the summary as a source: the version is copied from it, not it.</summary>
    internal static OutboundMessage AttendeeMessage(SummaryPlan plan, Actor by) => new()
    {
        Tool = Gates.Tool,
        Channel = "teams-chat",
        Destination = plan.MeetingTitle,
        Recipients = Gates.Recipients(plan.Found),
        Body = PyStr.ReadText(plan.Message),
        By = by,
    };

    /// <summary>Records an attendee version posted: in the state file and the summary's shared: line. Returns the entry.</summary>
    internal static string RecordSummary(Config config, SummaryInfo info, SummaryPlan plan, bool edited, string by, SummariesHost host, Action<string> log)
    {
        var stamp = host.Now().ToString("yyyy-MM-dd HH:mm", En);
        AddState(config, new SharedRecord(RecordKey(config, info), "summary", plan.Found!.ChatId!, stamp) { To = MeetingChat, Edited = edited, By = by });
        var current = PyStr.ReadText(info.Path).Replace("\r\n", "\n");
        var updated = WithShared(CarryInto(config, current, info.Transcripts.Where(File.Exists).Select(config.Relative)), $"summary {stamp}");
        PyStr.WriteText(info.Path, updated);
        log($"{config.Relative(info.Path)}: summary posted to the meeting's chat ({plan.Rule!.Why})");
        return $"summary {stamp}";
    }

    /// <summary>share summary: the finalised summary's attendee version, previewed (teams-post without --yes) or, with
    /// yes, posted to the meeting's chat and recorded. 0: previewed, posted, not opted in, or one version per chat (it
    /// says which); 1: held back, already posted, or teams-post refused; teams-post's own code otherwise.</summary>
    public static int Summary(Config config, string summaryPath, bool yes, Action<string> log, SummariesHost host, Allowances? allow = null)
    {
        allow ??= Allowances.None;
        var output = host.Out;
        summaryPath = PyPath.Resolve(summaryPath);
        if (!File.Exists(summaryPath))
        {
            host.Err.WriteLine($"meeting-summaries: no summary at {summaryPath}");
            return 2;
        }
        var info = ReadSummary(summaryPath);
        var plan = PlanSummary(config, info, log, host);
        if (plan.NotOptedIn is { } why)
        {
            output.WriteLine(why);
            return 0;
        }
        if (plan.Posted is { } posted)
        {
            output.WriteLine($"Already posted ({posted}). To correct it, edit {plan.Message} and run: teams-post edit \"{plan.Message}\"");
            return 1;
        }
        if (plan.OneVersion)
        {
            output.WriteLine("One version per chat: the rule posts the shareable version to the meeting's chat, so the attendee version "
                             + "doesn't go there too. Nothing to post (share shareable posts the shareable version).");
            return 0;
        }
        var rule = plan.Rule!;
        if (plan.Reasons.Count > 0)
        {
            output.WriteLine($"Held back, not posted ({config.Relative(summaryPath)}):");
            foreach (var reason in plan.Reasons)
                output.WriteLine($"  - {reason}");
            log($"{config.Relative(summaryPath)}: summary held: {string.Join("; ", plan.Reasons)}");
            return 1;
        }

        var (argv, edited) = SummaryPost(config, plan, yes, log, Actor.Hand, allow);
        output.WriteLine($"Opted in: {rule.Why}");
        output.WriteLine($"The attendee version is {plan.Message}{(edited ? ", as you edited it" : "")}.");
        // 1.13.0: the pause (a soft one lets a post you run by hand through) and the outbound guard.
        var gate = Gates.Check(Gates.Door(config, host, log), AttendeeMessage(plan, Actor.Hand), allow, "attendee version post", host.Now());
        gate.Pass.Say(output);
        if (!gate.Go)
        {
            output.WriteLine($"Held back, not posted ({config.Relative(summaryPath)}): nothing sent.");
            return gate.ExitCode;
        }
        output.WriteLine();
        var done = host.RunTool(argv, Paths.Parent(config.Path));
        output.Write(done.StandardOutput);
        if (done.StandardError.Length > 0)
            host.Err.Write(done.StandardError);
        if (done.ExitCode == WriteDoor.ExitHeld)
            output.WriteLine("teams-post held it: nothing sent.");
        else if (yes && done.ExitCode != 0 && done.ExitCode != 3)
            gate.Pass.Sent();   // it may have gone: an override is recorded
        if (done.ExitCode != 0 || !yes)
            return done.ExitCode;
        gate.Pass.Sent();

        var entry = RecordSummary(config, info, plan, edited, "ask", host, log);
        output.WriteLine($"Recorded in {config.Relative(summaryPath)}: shared: {entry}");
        return 0;
    }
}
