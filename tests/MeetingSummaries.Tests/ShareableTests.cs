using System.Text.Json.Nodes;
using PyCompat;
using WinBackground;

namespace MeetingSummaries.Tests;

/// <summary>1.7.0: the three modes, check-shares, the shareable version (drafted, posted with its PDF and Markdown,
/// copied), one version per chat, the posted-unedited count. Made-up meetings; Claude, teams-post, doc-filer and the
/// calendar faked.</summary>
public sealed class ShareableTests : IDisposable
{
    private const string Chat = "19:meeting_weeklysync000000000000@thread.v2";
    private const string TeamChat = "19:leadershipteam00000000000000@thread.v2";

    private static readonly string Settings = """
        teams_post = ["C:/tools/teams-post.exe", "--config", "teams-post.toml"]
        pdf = ["C:/tools/doc-filer.exe", "pdf"]
        never_terms = ['\bbluebird\b']
        org_domains = ["example.com"]
        share_name = "Alex"
        share_state = "shared.json"
        share_folder = "share"
        share_style = "style.md"

        [review]
        file = "pending.json"
        source = "transcripts"

        """.Replace("\r\n", "\n");

    private static readonly string TranscriptText = """
        **Weekly sync-20261112_090000UTC-Meeting Recording**

        **Alex Smith** 0:01
        Morning all, shall we start with the rollout?

        **Sam Jones** 0:20
        I'll write up the plan by Friday.

        """.Replace("\r\n", "\n");

    private static readonly string Finalised = """
        ---
        date: 2026-11-12
        title: Weekly sync
        attendees: [Alex Smith, Sam Jones, Pat Lee]
        transcript: ../2026-11-12.md
        data-sensitivity: Commercial. Keep it out of chats.
        ---

        # Weekly sync

        ## Purpose

        The weekly sync: the rollout plan.

        ## Key points

        - **The rollout is on track.** Alex: *"shall we start with the rollout?"*

        ## Decisions

        - The rollout goes ahead on Monday.

        ## Actions

        - **Sam Jones**: write up the plan, by Friday.

        ## Open questions

        - Who signs off the comms?

        ## Transcript notes

        - Nothing.

        """.Replace("\r\n", "\n");

    private static readonly string Reply = """
        # [DRAFT] The rollout: on track for Monday

        *12 November 2026. Alex Smith (Lead), Sam Jones, Pat Lee.*

        ## TL;DR

        The rollout goes ahead on Monday; Sam writes up the plan by Friday.

        ## Key points

        - **On track:** Alex opened with *"shall we start with the rollout?"*
        - **Next:** Sam writes up the plan.

        ## In more detail

        ### Next steps

        - Sam Jones: the plan, by Friday.

        ===LEFT OUT===
        - Pat's remark about the weekend (small talk).
        """.Replace("\r\n", "\n");

    private readonly List<Workspace> made = [];

    public void Dispose()
    {
        foreach (var w in made)
            w.Dispose();
    }

    private Workspace Make(string rule)
    {
        var ws = new Workspace(Settings + rule.Replace("\r\n", "\n"));
        made.Add(ws);
        Workspace.Write(Path.Combine(ws.Dir, "teams-post.toml"), $"[target.leadership]\nchat = \"{TeamChat}\"\n");
        Workspace.Write(Transcript(ws), TranscriptText);
        ws.Meetings.Answer = Meeting();
        ws.Claude = new FakeClaude(Reply);
        return ws;
    }

    private static string Transcript(Workspace ws) => Path.Combine(ws.Work, "meetings", "weekly-sync", "2026-11-12.md");
    private static string Summary(Workspace ws) => Path.Combine(ws.Work, "meetings", "weekly-sync", "summaries", "2026-11-12.md");
    private static string ShareablePath(Workspace ws) => Path.Combine(ws.Work, "comms", "shares", "meetings", "weekly-sync", "summaries", "2026-11-12.md");

    private static MeetingInfo Meeting(string? chat = Chat, params string[] others) =>
        new("Weekly sync", new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 12, 9, 30, 0, TimeSpan.Zero),
            new Attendee("Alex Smith", "alex.smith@example.com"),
            others.Length > 0 ? others.Select(e => new Attendee(e, e)).ToList()
                : [new Attendee("Sam Jones", "sam.jones@example.com"), new Attendee("Pat Lee", "pat.lee@example.com")],
            chat);

    private static string Rule(string modes) => $"""
        [[share]]
        series = '^weekly-sync$'
        {modes}
        why = "The team asked for it."

        """;

    private static (int Code, string Output) Run(Workspace ws, params string[] args)
    {
        var output = new StringWriter();
        var code = Cli.Run(["--config", ws.Config.Path, .. args], ws.Host(output));
        return (code, output.ToString());
    }

    private static List<JsonNode> Items(Workspace ws, string type)
    {
        var path = Path.Combine(ws.Dir, "pending.json");
        return File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path))!["items"]!.AsArray().Where(i => (string?)i!["type"] == type).Select(i => i!).ToList()
            : [];
    }

    private static List<IReadOnlyList<string>> Posts(Workspace ws) => ws.ToolRuns.Where(r => r.Argv[0].EndsWith("teams-post.exe", StringComparison.Ordinal))
        .Select(r => r.Argv).ToList();

    // ---------------------------------------------------------------- settings

    [Fact]
    public void True_and_false_read_as_they_did_and_the_three_modes_as_written()
    {
        var old = Make(Rule("transcript = true\nsummary = true"));
        var rule = Assert.Single(old.Config.Sharing.Rules);
        Assert.Equal((ShareMode.Auto, ShareMode.Ask, ShareMode.Off), (rule.Transcript, rule.Summary, rule.Shareable));
        Assert.Equal(["meeting"], rule.ShareableTo);

        var off = Make(Rule("transcript = false\nsummary = false"));
        Assert.Equal((ShareMode.Off, ShareMode.Off), (off.Config.Sharing.Rules[0].Transcript, off.Config.Sharing.Rules[0].Summary));

        var modes = Make(Rule("transcript = \"ask\"\nsummary = \"auto\"\nshareable = \"ask\"\nshareable_to = []\nsince = 2026-12-01\nshareable_message = \"Hi {title}\""));
        rule = modes.Config.Sharing.Rules[0];
        Assert.Equal((ShareMode.Ask, ShareMode.Auto, ShareMode.Ask), (rule.Transcript, rule.Summary, rule.Shareable));
        Assert.Empty(rule.ShareableTo);
        Assert.Equal(new DateOnly(2026, 12, 1), rule.Since);
        Assert.Equal("Hi {title}", rule.ShareableMessage);
        Assert.Equal(Path.Combine(modes.Work, "comms", "shares"), modes.Config.Sharing.ShareableFolder);
    }

    [Theory]
    [InlineData("summary = \"sometimes\"", "summary should be \"off\", \"ask\" or \"auto\"")]
    [InlineData("shareable = 3", "shareable should be \"off\", \"ask\" or \"auto\"")]
    [InlineData("shareable_to = \"meeting\"", "shareable_to should be a list")]
    [InlineData("since = \"soon\"", "since should be a date")]
    public void Bad_modes_are_settings_errors(string line, string expected)
    {
        using var ws = new Workspace(Settings);
        Workspace.Write(ws.Config.Path, Workspace.Read(ws.Config.Path) + Rule(line));
        var error = Assert.Throws<ConfigError>(() => Config.Load(ws.Config.Path));
        Assert.Contains(expected, error.Message);
    }

    // ---------------------------------------------------------------- the transcript on "ask"

    [Fact]
    public void A_transcript_on_ask_is_raised_with_its_preview_and_not_posted()
    {
        var ws = Make(Rule("transcript = \"ask\""));
        Assert.Equal(0, Cli.Run(["--config", ws.Config.Path, "hook"], ws.Host(stdin: Transcript(ws))));
        Assert.Empty(Posts(ws));
        var item = Assert.Single(Items(ws, Share.AskType));
        Assert.Equal("Weekly sync 12 Nov: transcript ready to post", (string?)item["title"]);
        Assert.Equal("Transcript of Weekly sync, 12 Nov 2026: speech-to-text, so names and terms may be wrong\n", (string?)item["preview"]);
        Assert.Equal("meeting-summaries share transcript \"meetings/weekly-sync/2026-11-12.md\" --yes", (string?)item["command"]);
        Assert.Empty((JsonArray)item["reasons"]!);

        // The owner edits the message; on request it goes as they left it, and the record says so.
        var message = (string)item["message"]!;
        File.WriteAllText(message, "The transcript, as promised.\n");
        var (code, _) = Run(ws, "share", "transcript", Transcript(ws), "--yes");
        Assert.Equal(0, code);
        Assert.Equal("The transcript, as promised.\n", File.ReadAllText(message));
        var record = Assert.Single(Share.LoadState(ws.Config));
        Assert.Equal((true, "ask"), (record.Edited, record.By));
    }

    // ---------------------------------------------------------------- check-shares: the attendee version

    [Fact]
    public void Check_shares_raises_an_attendee_version_on_ask_once_with_its_preview()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Finalised.Replace("data-sensitivity: Commercial. Keep it out of chats.\n", ""));
        Assert.Equal(0, Run(ws, "check-shares").Code);
        var item = Assert.Single(Items(ws, Share.AskType));
        Assert.Equal(("summary", "Weekly sync 12 Nov: attendee version ready to post"), ((string?)item["kind"], (string?)item["title"]));
        Assert.StartsWith("## Purpose", (string)item["preview"]!);
        Assert.Equal("meeting-summaries share summary \"meetings/weekly-sync/summaries/2026-11-12.md\"", (string?)item["command"]);
        Assert.Empty(Posts(ws));

        // Never twice: the next pass raises nothing more.
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Single(Items(ws, Share.AskType));
    }

    [Fact]
    public void Drafts_and_meetings_before_since_are_not_picked_up()
    {
        var ws = Make(Rule("summary = \"ask\"\nsince = 2026-11-13"));
        Workspace.Write(Summary(ws), Finalised);
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Empty(Items(ws, Share.AskType));

        var draft = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(draft), Finalised.Replace("# Weekly sync", "# [DRAFT] Weekly sync"));
        Assert.Equal(0, Run(draft, "check-shares").Code);
        Assert.Empty(Items(draft, Share.AskType));
    }

    [Fact]
    public void A_rule_switched_on_records_today_as_its_since()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Finalised);
        Workspace.Write(Transcript(ws), TranscriptText.Replace("20261112_", "20261111_"));
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Empty(Items(ws, Share.AskType));   // the meeting is the day before the rule was first seen on
        var state = ShareChecks.Load(ws.Config);
        Assert.Equal("2026-11-12", Assert.Single(state.Since).Value);
    }

    [Fact]
    public void Check_shares_posts_an_attendee_version_on_auto_and_records_it()
    {
        var ws = Make(Rule("summary = \"auto\""));
        Workspace.Write(Summary(ws), Finalised.Replace("data-sensitivity: Commercial. Keep it out of chats.\n", ""));
        Assert.Equal(0, Run(ws, "check-shares").Code);
        var post = Assert.Single(Posts(ws));
        Assert.Equal(["post", "--chat", Chat], post.Skip(3).Take(3));
        Assert.Equal(["--yes", "--by", "auto"], post.TakeLast(3));   // 1.13.0: teams-post holds it too under a soft pause
        Assert.Equal(["summary 2026-11-12 09:30"], Share.SharedEntries(Workspace.Read(Summary(ws))));
        var record = Assert.Single(Share.LoadState(ws.Config));
        Assert.Equal(("summary", false, "auto"), (record.Kind, record.Edited, record.By));
    }

    [Fact]
    public void A_hard_stop_on_auto_becomes_an_ask_item_with_the_reason()
    {
        var ws = Make(Rule("summary = \"auto\""));
        Workspace.Write(Summary(ws), Finalised);   // its data-sensitivity line keeps it out of chats
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Empty(Posts(ws));
        var item = Assert.Single(Items(ws, Share.AskType));
        Assert.Equal("Weekly sync 12 Nov: attendee version held", (string?)item["title"]);
        Assert.Contains("its data-sensitivity line keeps it out of chats, broadcasts or pre-reads, or names need-to-know",
            item["reasons"]!.AsArray().Select(r => (string)r!));
    }

    [Fact]
    public void An_unreadable_calendar_is_tried_again_next_pass()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Finalised);
        var output = new StringWriter();
        var host = new SummariesHost
        {
            Out = output, Err = new StringWriter(), Queue = ws.Queue, Today = () => new DateTime(2026, 11, 12), Now = () => new DateTime(2026, 11, 12, 9, 30, 0),
            Meetings = _ => throw new InvalidOperationException("signed out"), Notify = (_, _) => { }, CheckSharesTask = () => ws.Task,
            Settle = ws.Settle, StartDetached = (_, _) => throw new InvalidOperationException("no runner is started here"),
        };
        Assert.Equal(0, Cli.Run(["--config", ws.Config.Path, "check-shares"], host));
        Assert.Empty(Items(ws, Share.AskType));
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Single(Items(ws, Share.AskType));
    }

    [Fact]
    public void Graph_throttling_the_calendar_just_after_a_wake_is_left_for_the_next_pass_and_not_notified()
    {
        // 1.8.3: every tool runs at once on a wake and Graph throttles the burst (3 Dec 2026). The calendar is only read
        // here, and a read that fails is tried again next pass, so a 429 never reaches Settle or a notification.
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Finalised);
        var utc = new DateTime(2026, 11, 12, 9, 30, 0, DateTimeKind.Utc);
        var waits = 0;
        ws.Settle = new SettleOptions
        {
            What = "check-shares",
            Window = TimeSpan.FromMinutes(5),
            Settling = new Settling(new FakeWakes(() => utc.AddSeconds(-30)), () => utc, TimeSpan.Zero),
            Delay = (_, _) =>
            {
                waits++;
                return Task.CompletedTask;
            },
        };
        ws.Meetings.Fail = new M365Graph.GraphRequestException(System.Net.HttpStatusCode.TooManyRequests, "GET", "/me/calendarView",
            "{\"error\":{\"code\":\"ApplicationThrottled\"}}");
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.NotEmpty(ws.Meetings.Asked);
        Assert.Empty(Items(ws, Share.AskType));
        Assert.Empty(ws.Notified);
        Assert.Equal(0, waits);
        ws.Meetings.Fail = null;
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Single(Items(ws, Share.AskType));
        Assert.Empty(ws.Notified);
    }

    // ---------------------------------------------------------------- one version per chat

    [Fact]
    public void Where_the_shareable_version_goes_to_the_meeting_chat_the_attendee_version_doesnt()
    {
        var ws = Make(Rule("summary = \"auto\"\nshareable = \"ask\""));
        Workspace.Write(Summary(ws), Finalised);
        var (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(0, code);
        Assert.Contains("One version per chat", output);
        Assert.Empty(Posts(ws));

        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Empty(Items(ws, Share.AskType));
        var job = Assert.Single(ws.Queue.Pending());
        Assert.Equal([@"C:\tools\meeting-summaries.exe", "--config", ws.Config.Path, "shareable", Summary(ws), "--raise"], job.Argv);
        Assert.Equal(1, ws.QueueRunnerStarts);
    }

    [Fact]
    public void Another_chat_for_the_shareable_version_leaves_the_attendee_version_alone()
    {
        var ws = Make(Rule("summary = \"ask\"\nshareable = \"ask\"\nshareable_to = [\"leadership\"]"));
        Workspace.Write(Summary(ws), Finalised);
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Single(Items(ws, Share.AskType));
        Assert.Single(ws.Queue.Pending());
    }

    // ---------------------------------------------------------------- drafting the shareable version

    [Fact]
    public void A_shareable_version_is_drafted_from_the_finalised_summary_with_what_it_left_out_kept_out_of_the_file()
    {
        var ws = Make(Rule("shareable = \"ask\"\nshareable_to = [\"leadership\"]"));
        Workspace.Write(Summary(ws), Finalised);
        var (code, output) = Run(ws, "shareable", Summary(ws), "--raise");
        Assert.Equal(0, code);
        var text = Workspace.Read(ShareablePath(ws));
        Assert.StartsWith("# [DRAFT] The rollout: on track for Monday\n", text);
        Assert.DoesNotContain("LEFT OUT", text);
        Assert.DoesNotContain("weekend", text);
        Assert.Contains("Pat's remark about the weekend (small talk)", output);
        Assert.Contains("Quotes: all 1 match the transcript.", output);

        var (_, prompt, _) = Assert.Single(ws.Claude.Calls);
        Assert.Contains("Summary: meetings/weekly-sync/summaries/2026-11-12.md", prompt);
        Assert.Contains("Transcript: meetings/weekly-sync/2026-11-12.md. Only to check", prompt);
        Assert.Contains("The owner's rules for what's shared. Where they differ from the above, they win:\n\n- British English.", prompt);
        Assert.Contains("Keep the summary's\n  hedges, and say whose view a view is.", prompt);
        Assert.Contains("\"### Next steps\" (the summary's\n  Actions, each with its owner)", prompt);
        Assert.Contains("A \"Raised, not committed\" or \"After the meeting\" section", prompt);

        var item = Assert.Single(Items(ws, Share.ShareableDraftType));
        Assert.Equal("comms/shares/meetings/weekly-sync/summaries/2026-11-12.md", (string?)item["path"]);
        Assert.Equal(["Pat's remark about the weekend (small talk)."], item["left_out"]!.AsArray().Select(x => (string)x!));
        Assert.Equal(["leadership"], item["to"]!.AsArray().Select(x => (string)x!));
        Assert.Empty(Posts(ws));

        // Never overwritten.
        Assert.Equal(0, Run(ws, "shareable", Summary(ws)).Code);
        Assert.Single(ws.Claude.Calls);
    }

    [Fact]
    public void A_summary_still_a_draft_isnt_rewritten()
    {
        var ws = Make(Rule("shareable = \"ask\""));
        Workspace.Write(Summary(ws), Finalised.Replace("## Purpose", "## For review\n\n- **[Owner]** Monday the 16th?\n\n## Purpose"));
        var (code, output) = Run(ws, "shareable", Summary(ws));
        Assert.Equal(1, code);
        Assert.Contains("it still has [Owner] questions to answer", output);
        Assert.Empty(ws.Claude.Calls);
    }

    [Fact]
    public void On_auto_a_clean_draft_is_posted_by_itself()
    {
        var ws = Make(Rule("shareable = \"auto\"\nshareable_to = [\"leadership\"]"));
        Workspace.Write(Summary(ws), Finalised);
        Assert.Equal(0, Run(ws, "shareable", Summary(ws), "--raise").Code);
        Assert.StartsWith("# The rollout", Workspace.Read(ShareablePath(ws)));
        var post = Assert.Single(Posts(ws));
        Assert.Equal(TeamChat, post[5]);
        Assert.Empty(Items(ws, Share.ShareableDraftType));
        var record = Assert.Single(Share.LoadState(ws.Config));
        Assert.Equal(("shareable", "leadership", false, "auto"), (record.Kind, record.To, record.Edited, record.By));
    }

    [Fact]
    public void On_auto_a_quote_to_verify_holds_it_for_review()
    {
        var ws = Make(Rule("shareable = \"auto\"\nshareable_to = [\"leadership\"]"));
        ws.Claude = new FakeClaude(Reply.Replace("shall we start with the rollout?", "we are not starting the rollout yet"));
        Workspace.Write(Summary(ws), Finalised);
        Assert.Equal(0, Run(ws, "shareable", Summary(ws), "--raise").Code);
        Assert.Empty(Posts(ws));
        var item = Assert.Single(Items(ws, Share.ShareableDraftType));
        Assert.Contains("quotes to verify before it goes", item["reasons"]!.AsArray().Select(r => (string)r!));
        Assert.StartsWith("# [DRAFT]", Workspace.Read(ShareablePath(ws)));
    }

    // ---------------------------------------------------------------- posting the shareable version

    private static Workspace Drafted(ShareableTests t, string rule)
    {
        var ws = t.Make(rule);
        Workspace.Write(Summary(ws), Finalised);
        Assert.Equal(0, Run(ws, "shareable", Summary(ws)).Code);
        return ws;
    }

    private static void Approve(Workspace ws) =>
        File.WriteAllText(ShareablePath(ws), Workspace.Read(ShareablePath(ws)).Replace("# [DRAFT] ", "# "));

    [Fact]
    public void A_draft_isnt_posted()
    {
        var ws = Drafted(this, Rule("shareable = \"ask\"\nshareable_to = [\"leadership\"]"));
        var (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes");
        Assert.Equal(1, code);
        Assert.Contains("is still a draft", output);
        Assert.Empty(Posts(ws));
    }

    [Fact]
    public void Approved_it_goes_to_each_chat_with_its_PDF_and_Markdown_once_and_is_recorded_per_chat()
    {
        var ws = Drafted(this, Rule("shareable = \"ask\"\nshareable_to = [\"meeting\", \"leadership\"]"));
        Approve(ws);

        var (code, output) = Run(ws, "share", "shareable", ShareablePath(ws));
        Assert.Equal(0, code);
        Assert.Contains("Previewed: nothing sent", output);
        Assert.Equal(2, Posts(ws).Count);
        Assert.True(File.Exists(Path.ChangeExtension(ShareablePath(ws), ".pdf")));

        (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes");
        Assert.Equal(0, code);
        var posts = Posts(ws).Skip(2).ToList();
        Assert.Equal([Chat, TeamChat], posts.Select(p => p[5]));
        var post = posts[1];
        var message = post[6];
        Assert.Equal("Hi all, a summary of The rollout: on track for Monday (12 Nov 2026), with a TL;DR at the top; PDF and Markdown attached.\n",
            Workspace.Read(message));
        Assert.Equal(["--attach", Path.ChangeExtension(ShareablePath(ws), ".pdf"), "--name", "The rollout- on track for Monday - summary.pdf",
            "--source", ShareablePath(ws),   // 1.13.0: what teams-post's guard reads in the PDF's place
            "--attach", ShareablePath(ws), "--name", "The rollout- on track for Monday - summary.md", "--yes"], post.Skip(7));
        Assert.Equal(["shareable meeting 2026-11-12 09:30", "shareable leadership 2026-11-12 09:30"], Share.SharedEntries(Workspace.Read(Summary(ws))));
        Assert.Equal([false, false], Share.LoadState(ws.Config).Select(r => r.Edited));

        // never twice
        (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes");
        Assert.Equal(0, code);
        Assert.Contains("Already posted to meeting", output);
        Assert.Contains("Already posted to leadership", output);
        Assert.Equal(4, Posts(ws).Count);
    }

    [Fact]
    public void Someone_teams_post_couldnt_share_the_files_with_is_said_and_recorded_per_chat()
    {
        // 1.8.4: teams-post 0.8.0 leaves out a chat member whose account wasn't found, and says so per file.
        var ws = Drafted(this, Rule("shareable = \"ask\"\nshareable_to = [\"leadership\"]"));
        Approve(ws);
        ws.ToolOutput = "Uploaded x - summary.pdf and shared it with 4 people; not shared with: Lee Leaver (account not found).\n"
                        + "Uploaded x - summary.md and shared it with 4 people; not shared with: Lee Leaver (account not found).\nSent 1.\n";
        var (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes");
        Assert.Equal(0, code);
        Assert.Contains("Recorded: shareable leadership 2026-11-12 09:30 (not shared with: Lee Leaver (account not found))", output);
        Assert.Contains("Not shared with: Lee Leaver (account not found). teams-post left them out of the files' sharing", output);
        Assert.Equal(["shareable leadership 2026-11-12 09:30 (not shared with: Lee Leaver (account not found))"],
            Share.SharedEntries(Workspace.Read(Summary(ws))));
        Assert.Equal("Lee Leaver (account not found)", Assert.Single(Share.LoadState(ws.Config)).NotSharedWith);
        Assert.Contains("shareable to leadership: not shared with: Lee Leaver (account not found)", File.ReadAllText(Path.Combine(ws.Dir, "log.txt")));

        // never twice
        Assert.Contains("Already posted to leadership", Run(ws, "share", "shareable", ShareablePath(ws), "--yes").Output);
    }

    [Fact]
    public void An_edit_before_posting_is_recorded_and_breaks_the_run()
    {
        var ws = Drafted(this, Rule("shareable = \"ask\"\nshareable_to = [\"leadership\"]"));
        File.WriteAllText(ShareablePath(ws), Workspace.Read(ShareablePath(ws)).Replace("# [DRAFT] ", "# ").Replace("on track", "on course"));
        Assert.Equal(0, Run(ws, "share", "shareable", ShareablePath(ws), "--yes").Code);
        Assert.Equal(true, Assert.Single(Share.LoadState(ws.Config)).Edited);
        var stat = Assert.Single(ShareChecks.Stats(ws.Config));
        Assert.Equal(("weekly-sync", "shareable", 0, "2026-11-12 09:30"), (stat.Series, stat.Kind, stat.Run, stat.LastEdit));
    }

    [Fact]
    public void A_chat_that_cant_be_found_is_held_and_the_others_go()
    {
        var ws = Drafted(this, Rule("shareable = \"ask\"\nshareable_to = [\"nowhere\", \"leadership\"]"));
        Approve(ws);
        var (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes");
        Assert.Equal(1, code);
        Assert.Contains("Held back, not posted to nowhere: no teams-post target named \"nowhere\"", output);
        Assert.Equal(TeamChat, Assert.Single(Posts(ws))[5]);
        Assert.Equal(["shareable leadership 2026-11-12 09:30"], Share.SharedEntries(Workspace.Read(Summary(ws))));
    }

    [Fact]
    public void No_PDF_means_nothing_posted()
    {
        var ws = Drafted(this, Rule("shareable = \"ask\"\nshareable_to = [\"leadership\"]"));
        Approve(ws);
        ws.PdfExit = 1;
        var (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes");
        Assert.Equal(1, code);
        Assert.Contains("the PDF of comms/shares/meetings/weekly-sync/summaries/2026-11-12.md couldn't be made", output);
        Assert.Empty(Posts(ws));
    }

    [Fact]
    public void The_summarys_sensitivity_line_doesnt_stop_it_but_a_need_to_know_term_does()
    {
        var ws = Drafted(this, Rule("shareable = \"ask\"\nshareable_to = [\"leadership\"]"));
        Approve(ws);
        File.AppendAllText(ShareablePath(ws), "\nBluebird is next.\n");
        var (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes");
        Assert.Equal(1, code);
        Assert.Contains("a need-to-know term appears in it (never_terms[0])", output);
        Assert.DoesNotContain("data-sensitivity", output);
        Assert.Empty(Posts(ws));
    }

    [Fact]
    public void On_request_to_any_chat_with_a_message_and_a_copy()
    {
        var ws = Drafted(this, Rule("summary = \"ask\""));   // no shareable rule: on request
        Approve(ws);
        var message = Path.Combine(ws.Dir, "message.md");
        File.WriteAllText(message, "For the SMT.\n");
        var copy = Path.Combine(ws.Dir, "brain");
        var (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--to", "leadership", "--message", message, "--copy-to", copy, "--yes");
        Assert.Equal(0, code);
        Assert.Equal("For the SMT.\n", Workspace.Read(Assert.Single(Posts(ws))[6]));
        Assert.True(File.Exists(Path.Combine(copy, "meetings", "weekly-sync", "summaries", "2026-11-12.md")));
        Assert.True(File.Exists(Path.Combine(copy, "meetings", "weekly-sync", "summaries", "2026-11-12.pdf")));
        Assert.Equal(["shareable leadership 2026-11-12 09:30", "shareable copy 2026-11-12 09:30"], Share.SharedEntries(Workspace.Read(Summary(ws))));
        Assert.Contains("Copied to", output);
    }

    [Fact]
    public void On_request_with_no_rule_and_no_chat_it_asks_where()
    {
        var ws = Drafted(this, Rule("summary = \"ask\""));
        Approve(ws);
        Assert.Equal(2, Run(ws, "share", "shareable", ShareablePath(ws)).Code);
    }

    [Fact]
    public void Several_in_one_post_and_not_to_a_meeting_chat()
    {
        var ws = Drafted(this, Rule("shareable = \"ask\"\nshareable_to = [\"leadership\"]"));
        Approve(ws);
        var other = Path.Combine(ws.Work, "meetings", "weekly-sync", "summaries", "2026-11-13.md");
        Workspace.Write(other, Finalised.Replace("2026-11-12", "2026-11-13"));
        var otherShare = Path.Combine(ws.Work, "comms", "shares", "meetings", "weekly-sync", "summaries", "2026-11-13.md");
        Workspace.Write(otherShare, "# Thursday's sync\n\nText.\n");

        Assert.Equal(2, Run(ws, "share", "shareable", ShareablePath(ws), otherShare, "--to", "meeting").Code);
        var (code, _) = Run(ws, "share", "shareable", ShareablePath(ws), otherShare, "--yes");
        Assert.Equal(0, code);
        var post = Assert.Single(Posts(ws));
        Assert.Equal(4, post.Count(a => a == "--attach"));
        Assert.StartsWith("Hi all, summaries of The rollout: on track for Monday (12 Nov 2026); Thursday's sync (13 Nov 2026)", File.ReadAllText(post[6]));
        Assert.Equal(["shareable leadership 2026-11-12 09:30"], Share.SharedEntries(Workspace.Read(other)));
    }

    [Fact]
    public void Kept_and_posted_nowhere_with_an_empty_list()
    {
        var ws = Drafted(this, Rule("shareable = \"ask\"\nshareable_to = []"));
        Approve(ws);
        var (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes");
        Assert.Equal(0, code);
        Assert.Contains("posted nowhere", output);
        Assert.Empty(Posts(ws));
    }

    // ---------------------------------------------------------------- the attendee version's edit, and the count

    [Fact]
    public void An_edited_attendee_preview_goes_as_edited_and_share_stats_counts_the_run()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Finalised.Replace("data-sensitivity: Commercial. Keep it out of chats.\n", ""));
        Assert.Equal(0, Run(ws, "check-shares").Code);
        var message = (string)Assert.Single(Items(ws, Share.AskType))["message"]!;
        File.AppendAllText(message, "\nThanks all.\n");
        var (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(0, code);
        Assert.Contains("as you edited it", output);
        Assert.EndsWith("Thanks all.\n", File.ReadAllText(message));
        Assert.Equal(true, Assert.Single(Share.LoadState(ws.Config)).Edited);

        (code, output) = Run(ws, "share-stats");
        Assert.Equal(0, code);
        Assert.Contains("weekly-sync  summary      0 in a row  (1 post; last edit 2026-11-12 09:30)", output);
        (_, output) = Run(ws, "share-stats", "--json");
        Assert.Equal(0, (int)JsonNode.Parse(output)![0]!["unedited_run"]!);
    }

    [Fact]
    public void Share_stats_skips_posts_from_before_and_by_themselves()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Share.AddState(ws.Config, new SharedRecord("meetings/weekly-sync/2026-11-01.md", "summary", Chat, "2026-11-01 10:00"));
        Share.AddState(ws.Config, new SharedRecord("meetings/weekly-sync/2026-11-05.md", "summary", Chat, "2026-11-05 10:00") { Edited = true, By = "ask" });
        Share.AddState(ws.Config, new SharedRecord("meetings/weekly-sync/2026-11-08.md", "summary", Chat, "2026-11-08 10:00") { Edited = false, By = "ask" });
        Share.AddState(ws.Config, new SharedRecord("meetings/weekly-sync/2026-11-09.md", "summary", Chat, "2026-11-09 10:00") { Edited = false, By = "auto" });
        Share.AddState(ws.Config, new SharedRecord("meetings/weekly-sync/2026-11-10.md", "summary", Chat, "2026-11-10 10:00") { Edited = false, By = "ask" });
        var stat = Assert.Single(ShareChecks.Stats(ws.Config));
        Assert.Equal((2, 5, 1, 1, "2026-11-05 10:00"), (stat.Run, stat.Posts, stat.Auto, stat.Unknown, stat.LastEdit));
    }

    // ---------------------------------------------------------------- its task

    [Fact]
    public void Check_shares_has_a_task_of_its_own_every_15_minutes()
    {
        var ws = Make(Rule("summary = \"ask\""));
        var (code, output) = Run(ws, "check-shares", "autostart", "on");
        Assert.Equal(0, code);
        var (exe, args, schedule) = Assert.Single(ws.Task.Enabled);
        Assert.Equal(@"C:\tools\meeting-summaries-background.exe", exe);
        Assert.Equal(["--config", ws.Config.Path, "check-shares"], args);
        Assert.Equal(TimeSpan.FromMinutes(15), schedule.Every);
        Assert.Contains("every 15 minutes", output);
        Assert.Contains("Autostart is on", Run(ws, "check-shares", "autostart", "status").Output);
        Assert.Equal(0, Run(ws, "autostart", "restart").Code);
    }

    private static (int Code, string Out, string Err) RunBoth(Workspace ws, params string[] args)
    {
        var host = ws.Host();
        var code = Cli.Run(["--config", ws.Config.Path, .. args], host);
        return (code, host.Out.ToString()!.Replace("\r\n", "\n"), host.Err.ToString()!.Replace("\r\n", "\n"));
    }

    [Fact]
    public void A_refused_check_shares_autostart_is_one_line_and_exit_1()
    {
        var ws = Make(Rule("summary = \"ask\""));
        ws.Task.Refuse = new TaskChangeException("Task Scheduler refused the change: access is denied", retry: true);
        var (code, output, err) = RunBoth(ws, "check-shares", "autostart", "on");
        Assert.Equal(1, code);
        Assert.Equal("", output);
        Assert.Equal("Task Scheduler refused the change: access is denied. Run `check-shares autostart on` again in a minute.\n", err);
        var off = RunBoth(ws, "check-shares", "autostart", "off");
        Assert.Equal((1, "Task Scheduler refused the change: access is denied. Run `check-shares autostart off` again in a minute.\n"),
            (off.Code, off.Err));
    }

    [Fact]
    public void Autostart_on_when_another_queue_runner_has_the_queue_task_is_already_on()
    {
        var ws = Make(Rule("summary = \"ask\""));
        const string other = @"C:\Users\x\AppData\Local\Programs\claude-headless\claude-headless-background.exe";
        ws.QueueTask.Refuse = new TaskOwnedElsewhereException("claude-headless run-queue", @"\right-hand\x\", other,
            $"The task 'claude-headless run-queue' runs {other}, not this copy.", "run-queue");
        var (code, output, err) = RunBoth(ws, "autostart", "on");
        Assert.Equal(0, code);
        Assert.Equal($"Autostart is already on: 'claude-headless run-queue' runs the whole queue, from {other}.\n", output);
        Assert.Equal("", err);
        var off = RunBoth(ws, "autostart", "off");
        Assert.Equal(1, off.Code);
        Assert.Contains("turn it off there (`claude-headless autostart off`)", off.Err);
    }

    [Fact]
    public void Another_refusal_of_the_queue_task_is_one_line_and_exit_1()
    {
        var ws = Make(Rule("summary = \"ask\""));
        ws.QueueTask.Refuse = new TaskChangeException("Task Scheduler is busy", retry: true);
        var (code, _, err) = RunBoth(ws, "autostart", "on");
        Assert.Equal(1, code);
        Assert.Equal("Task Scheduler is busy. Run `autostart on` again in a minute.\n", err);
    }

    [Fact]
    public void With_no_rule_check_shares_reads_nothing()
    {
        var ws = Make(Rule("transcript = true"));
        Workspace.Write(Summary(ws), Finalised);
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Empty(ws.Meetings.Asked);
        Assert.False(File.Exists(ws.Config.Sharing.ChecksFile));
    }

    // ---------------------------------------------------------------- 1.9.0: the attendee version in the workspace, committed as drafted

    private static string Clean => Finalised.Replace("data-sensitivity: Commercial. Keep it out of chats.\n", "");

    private static string AttendeePath(Workspace ws) =>
        Path.Combine(ws.Work, "comms", "shares", "meetings", "weekly-sync", "summaries", "2026-11-12-attendee.md");

    private static string LegacyPath(Workspace ws) => Path.Combine(ws.Dir, "share", "weekly-sync-2026-11-12-summary.md");

    /// <summary>git, run for real in the test's workspace; its output, after checking it worked.</summary>
    private static string Git(Workspace ws, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = ws.Work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var git = System.Diagnostics.Process.Start(start)!;
        var output = git.StandardOutput.ReadToEndAsync();
        var error = git.StandardError.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, $"git {string.Join(' ', args)}: {error}");
        return output.Result.Replace("\r\n", "\n");
    }

    /// <summary>A workspace that is a git repository with everything in it committed, and [git] in the settings.</summary>
    private Workspace MakeRepo(string rule, string git = "repo = \"work\"\ntrailers = [\"Co-Authored-By: Test <test@example.com>\"]\n")
    {
        var ws = Make(rule + "\n[git]\n" + git);
        Git(ws, "init", "-q", "-b", "main");
        Git(ws, "config", "user.name", "Test");
        Git(ws, "config", "user.email", "test@example.com");
        Git(ws, "config", "commit.gpgsign", "false");
        Git(ws, "add", "-A");
        Git(ws, "commit", "-q", "-m", "Start");
        return ws;
    }

    [Fact]
    public void The_attendee_version_is_written_into_the_workspace_beside_the_shareable_one_and_the_item_points_there()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Clean);
        Assert.Equal(0, Run(ws, "check-shares").Code);
        var item = Assert.Single(Items(ws, Share.AskType));
        Assert.Equal(AttendeePath(ws), (string?)item["message"]);
        var written = Workspace.Read(AttendeePath(ws));
        Assert.Equal(Share.AttendeeVersion(Clean, false, "Weekly sync", new DateOnly(2026, 11, 12), "Alex"), written);
        Assert.Equal(written, (string?)item["preview"]);
        Assert.False(File.Exists(LegacyPath(ws)));
        Assert.Equal(Path.Combine(ws.Work, "comms", "shares", "meetings", "weekly-sync", "summaries"), Path.GetDirectoryName(Shareable.PathFor(ws.Config, Summary(ws))));

        // It isn't taken for a summary: shareable_folder is left out of the check.
        Assert.DoesNotContain(AttendeePath(ws), ShareChecks.Summaries(ws.Config));
        Assert.Equal([Summary(ws)], ShareChecks.Summaries(ws.Config));

        // Posted from there, as it is, and not counted as edited.
        Assert.Equal(0, Run(ws, "share", "summary", Summary(ws), "--yes").Code);
        Assert.Equal(AttendeePath(ws), Assert.Single(Posts(ws))[6]);
        Assert.Equal(written, Workspace.Read(AttendeePath(ws)));
        Assert.Equal(false, Assert.Single(Share.LoadState(ws.Config)).Edited);

        // Corrected later from the same file.
        var (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(1, code);
        Assert.Contains($"teams-post edit \"{AttendeePath(ws)}\"", output);
    }

    [Fact]
    public void On_auto_the_attendee_version_posted_is_the_one_in_the_workspace()
    {
        var ws = Make(Rule("summary = \"auto\""));
        Workspace.Write(Summary(ws), Clean);
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Equal(AttendeePath(ws), Assert.Single(Posts(ws))[6]);
        Assert.StartsWith("## Purpose", Workspace.Read(AttendeePath(ws)));
    }

    [Fact]
    public void A_held_attendee_version_isnt_written_into_the_workspace()
    {
        var ws = Make(Rule("summary = \"auto\""));
        Workspace.Write(Summary(ws), Finalised);   // its data-sensitivity line keeps it out of chats
        Assert.Equal(0, Run(ws, "check-shares").Code);
        var item = Assert.Single(Items(ws, Share.AskType));
        Assert.Equal("Weekly sync 12 Nov: attendee version held", (string?)item["title"]);
        Assert.Equal(LegacyPath(ws), (string?)item["message"]);
        Assert.False(File.Exists(AttendeePath(ws)));
        Assert.False(File.Exists(LegacyPath(ws)));

        var (code, _) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(1, code);
        Assert.False(File.Exists(AttendeePath(ws)));
        Assert.False(Directory.Exists(Path.Combine(ws.Work, "comms")));
    }

    [Fact]
    public void An_edited_attendee_version_is_never_overwritten_and_an_unedited_one_follows_the_summary()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Clean);
        Assert.Equal(0, Run(ws, "check-shares").Code);

        // Unedited, it follows a change to the summary.
        Workspace.Write(Summary(ws), Clean.Replace("- Who signs off the comms?", "- Who signs off the comms, and when?"));
        Assert.Equal(0, Run(ws, "share", "summary", Summary(ws)).Code);
        Assert.Contains("and when?", Workspace.Read(AttendeePath(ws)));

        // Edited, it's kept as the owner left it, whatever the summary says, and posted as edited.
        File.AppendAllText(AttendeePath(ws), "\nThanks all.\n");
        var edited = Workspace.Read(AttendeePath(ws));
        Workspace.Write(Summary(ws), Clean.Replace("- Who signs off the comms?", "- Who signs off?"));
        var (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(0, code);
        Assert.Contains("as you edited it", output);
        Assert.Equal(edited, Workspace.Read(AttendeePath(ws)));
        Assert.Equal(true, Assert.Single(Share.LoadState(ws.Config)).Edited);
    }

    [Fact]
    public void An_attendee_file_the_tool_didnt_write_isnt_overwritten()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Clean);
        Workspace.Write(AttendeePath(ws), "Written by hand.\n");
        var (code, output) = Run(ws, "share", "summary", Summary(ws));
        Assert.Equal(0, code);
        Assert.Contains("as you edited it", output);
        Assert.Equal("Written by hand.\n", Workspace.Read(AttendeePath(ws)));
    }

    [Fact]
    public void Each_version_is_committed_alone_as_drafted_so_the_owners_edit_is_a_diff()
    {
        var ws = MakeRepo(Rule("summary = \"ask\"\nshareable = \"ask\"\nshareable_to = [\"leadership\"]"));
        Workspace.Write(Summary(ws), Clean);   // the summary itself is left for the session to commit
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Single(Items(ws, Share.AskType));

        Assert.Equal("Attendee version drafted: Weekly sync 2026-11-12\n", Git(ws, "log", "-1", "--format=%s"));
        Assert.Equal("Written automatically by meeting-summaries (config.toml).\n\nCo-Authored-By: Test <test@example.com>",
            Git(ws, "log", "-1", "--format=%b").TrimEnd());
        Assert.Equal("comms/shares/meetings/weekly-sync/summaries/2026-11-12-attendee.md\n", Git(ws, "show", "--name-only", "--format=", "HEAD"));
        Assert.Contains("?? meetings/", Git(ws, "status", "--porcelain"));

        // The shareable version's draft, the same.
        Assert.Equal(0, Run(ws, "shareable", Summary(ws), "--raise").Code);
        Assert.Equal("Shareable version drafted: Weekly sync 2026-11-12\n", Git(ws, "log", "-1", "--format=%s"));
        Assert.Equal("comms/shares/meetings/weekly-sync/summaries/2026-11-12.md\n", Git(ws, "show", "--name-only", "--format=", "HEAD"));

        // The owner's edit is the diff against the draft.
        File.AppendAllText(AttendeePath(ws), "\nThanks all.\n");
        Assert.Contains("+Thanks all.", Git(ws, "diff", "--", "comms/shares/meetings/weekly-sync/summaries/2026-11-12-attendee.md"));

        // Kept as edited, nothing committed over it.
        var head = Git(ws, "rev-parse", "HEAD");
        Assert.Equal(0, Run(ws, "share", "summary", Summary(ws), "--yes").Code);
        Assert.Equal(head, Git(ws, "rev-parse", "HEAD"));
    }

    [Fact]
    public void Nothing_is_committed_with_commit_false_or_outside_a_repository()
    {
        var off = MakeRepo(Rule("summary = \"ask\""), git: "repo = \"work\"\ncommit = false\n");
        Workspace.Write(Summary(off), Clean);
        Assert.Equal(0, Run(off, "check-shares").Code);
        Assert.True(File.Exists(AttendeePath(off)));
        Assert.Equal("Start\n", Git(off, "log", "-1", "--format=%s"));

        var plain = Make(Rule("summary = \"ask\"") + "\n[git]\nrepo = \"work\"\n");
        Workspace.Write(Summary(plain), Clean);
        Assert.Equal(0, Run(plain, "check-shares").Code);
        Assert.True(File.Exists(AttendeePath(plain)));
        Assert.Single(Items(plain, Share.AskType));
        Assert.Contains(plain.Log.Concat(File.ReadAllLines(plain.Config.LogFile)), l => l.Contains("git: not committing", StringComparison.Ordinal));
    }

    [Fact]
    public void An_attendee_version_posted_from_share_folder_before_1_9_0_isnt_posted_again_and_is_corrected_there()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Clean.Replace("transcript: ../2026-11-12.md\n", "transcript: ../2026-11-12.md\nshared: [summary 2026-11-10 16:05]\n"));
        Workspace.Write(LegacyPath(ws), "## Purpose\n\nAs posted.\n");
        Share.AddState(ws.Config, new SharedRecord("meetings/weekly-sync/2026-11-12.md", "summary", Chat, "2026-11-10 16:05") { To = "meeting", Edited = false, By = "ask" });

        var (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(1, code);
        Assert.Contains("Already posted (summary 2026-11-10 16:05)", output);
        Assert.Contains($"teams-post edit \"{LegacyPath(ws)}\"", output);
        Assert.Empty(Posts(ws));
        Assert.False(File.Exists(AttendeePath(ws)));

        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Empty(Items(ws, Share.AskType));
        Assert.Empty(Posts(ws));
        Assert.False(File.Exists(AttendeePath(ws)));
    }

    [Fact]
    public void An_attendee_version_raised_before_1_9_0_and_not_posted_goes_from_share_folder_as_edited()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Clean);
        var plan = Share.PlanSummary(ws.Config, Share.ReadSummary(Summary(ws)), ws.Log.Add, ws.Host());
        Share.WriteMessage(ws.Config, LegacyPath(ws), plan.Attendee);   // as 1.8 wrote it
        File.AppendAllText(LegacyPath(ws), "\nThanks all.\n");

        var (code, _) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(0, code);
        Assert.Equal(LegacyPath(ws), Assert.Single(Posts(ws))[6]);
        Assert.EndsWith("Thanks all.\n", Workspace.Read(LegacyPath(ws)));
        Assert.False(File.Exists(AttendeePath(ws)));
        Assert.Equal(true, Assert.Single(Share.LoadState(ws.Config)).Edited);
    }
}
