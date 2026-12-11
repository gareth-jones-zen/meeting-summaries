using System.Text.Json.Nodes;
using WinBackground;

namespace MeetingSummaries.Tests;

/// <summary>1.13.0: the pause and the outbound guard at every post, the need-to-know block in both drafting prompts, and
/// redaction of what the tool prints, logs and raises. A made-up need-to-know term ("Bluebell", heard as "blue bell",
/// alias "code name A") and made-up meetings; Claude, teams-post, doc-filer and the calendar faked.</summary>
public sealed class GatesTests : IDisposable
{
    private const string Chat = "19:meeting_weeklysync000000000000@thread.v2";
    private const string Term = "Bluebell";

    private static readonly string Settings = """
        teams_post = ["C:/tools/teams-post.exe", "--config", "teams-post.toml"]
        pdf = ["C:/tools/doc-filer.exe", "pdf"]
        org_domains = ["example.com"]
        share_name = "Alex"
        share_state = "shared.json"
        share_folder = "share"
        pause_file = "pause.json"
        journal_file = "journal.jsonl"

        [review]
        file = "pending.json"
        source = "transcripts"

        """.Replace("\r\n", "\n");

    private static readonly string OwnerTier = """
        [[term]]
        alias = "code name A"
        term = "Bluebell"
        heard = ["blue bell"]
        patterns = ['\bkes-\d{3}\b']
        why = "Need-to-know (made up, for the tests)"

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
        data-sensitivity: Nothing personal.
        ---

        # Weekly sync

        ## Purpose

        The weekly sync: the rollout plan.

        ## Decisions

        - The rollout goes ahead on Monday.

        ## Actions

        - **Sam Jones**: write up the plan, by Friday.

        """.Replace("\r\n", "\n");

    private static readonly string Shareable = """
        # The rollout: on track for Monday

        *12 November 2026. Alex Smith, Sam Jones, Pat Lee.*

        ## TL;DR

        The rollout goes ahead on Monday.

        """.Replace("\r\n", "\n");

    private readonly List<Workspace> made = [];

    public void Dispose()
    {
        foreach (var w in made)
            w.Dispose();
    }

    private Workspace Make(string rule, bool ownerTier = true, bool kitTier = true)
    {
        var ws = new Workspace(Settings + rule.Replace("\r\n", "\n"), withoutGuard: !kitTier);
        made.Add(ws);
        if (ownerTier)
            Workspace.Write(Path.Combine(ws.Dir, "outbound-guard.toml"), OwnerTier);
        Workspace.Write(Path.Combine(ws.Dir, "teams-post.toml"), "");
        Workspace.Write(Transcript(ws), TranscriptText);
        ws.Meetings.Answer = new MeetingInfo("Weekly sync", new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 12, 9, 30, 0, TimeSpan.Zero), new Attendee("Alex Smith", "alex.smith@example.com"),
            [new Attendee("Sam Jones", "sam.jones@example.com"), new Attendee("Pat Lee", "pat.lee@example.com")], Chat);
        return ws;
    }

    private static string Rule(string modes) => $"""
        [[share]]
        series = '^weekly-sync$'
        {modes}
        why = "The team asked for it."

        """;

    private static string Transcript(Workspace ws) => Path.Combine(ws.Work, "meetings", "weekly-sync", "2026-11-12.md");
    private static string Summary(Workspace ws) => Path.Combine(ws.Work, "meetings", "weekly-sync", "summaries", "2026-11-12.md");
    private static string ShareablePath(Workspace ws) => Path.Combine(ws.Work, "comms", "shares", "meetings", "weekly-sync", "summaries", "2026-11-12.md");
    private static string PauseFilePath(Workspace ws) => Path.Combine(ws.Dir, "pause.json");

    /// <summary>The tests' clock is 12 Nov 2026 09:30, local time.</summary>
    private static DateTimeOffset At(int hour, int minute = 0) => new(new DateTime(2026, 11, 12, hour, minute, 0));

    private static void PauseAll(Workspace ws, bool hard = false) =>
        PauseFile.Pause(PauseFilePath(ws), tools: null, At(8), reason: "trying it out", hard: hard);

    private static (int Code, string Output) Run(Workspace ws, params string[] args)
    {
        var output = new StringWriter();
        var code = Cli.Run(["--config", ws.Config.Path, .. args], ws.Host(output));
        return (code, output.ToString());
    }

    private static int Hook(Workspace ws) => Cli.Run(["--config", ws.Config.Path, "hook"], ws.Host(stdin: Transcript(ws)));

    private static List<JsonNode> Items(Workspace ws, string type)
    {
        var path = Path.Combine(ws.Dir, "pending.json");
        return File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path))!["items"]!.AsArray().Where(i => (string?)i!["type"] == type).Select(i => i!).ToList()
            : [];
    }

    private static List<string> Reasons(JsonNode item) => item["reasons"]!.AsArray().Select(r => (string)r!).ToList();

    private static List<IReadOnlyList<string>> Posts(Workspace ws) => ws.ToolRuns.Where(r => r.Argv[0].EndsWith("teams-post.exe", StringComparison.Ordinal))
        .Select(r => r.Argv).ToList();

    private static string FileText(Workspace ws, string name) =>
        File.Exists(Path.Combine(ws.Dir, name)) ? File.ReadAllText(Path.Combine(ws.Dir, name)) : "";

    /// <summary>Everything the tool wrote for people to read: its log, the review queue, the journal and the notifications.</summary>
    private static string Written(Workspace ws) =>
        FileText(ws, "log.txt") + FileText(ws, "pending.json") + FileText(ws, "journal.jsonl")
        + string.Join("\n", ws.Notified.Select(n => n.Title + "\n" + string.Join("\n", n.Lines)));

    private static void NoTerm(string text)
    {
        Assert.DoesNotContain(Term, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("blue bell", text, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- the pause

    [Fact]
    public void Paused_the_hooks_transcript_post_is_held_and_raised_and_counted()
    {
        var ws = Make(Rule("transcript = \"auto\""), ownerTier: false);
        PauseAll(ws);
        Assert.Equal(0, Hook(ws));
        Assert.Empty(Posts(ws));
        var item = Assert.Single(Items(ws, Share.AskType));
        Assert.Equal("Weekly sync 12 Nov: transcript held", (string?)item["title"]);
        Assert.Contains(Reasons(item), r => r.StartsWith("paused (all) since", StringComparison.Ordinal) && r.Contains("trying it out", StringComparison.Ordinal));
        var held = Assert.Single(Items(ws, "held"));   // the door's pause/held, one per tool
        Assert.Equal(("pause", "meeting-summaries", 1), ((string?)held["source"], (string?)held["tool"], (int?)held["counts"]!["transcript post"]));
        Assert.Empty(Share.LoadState(ws.Config));
    }

    [Fact]
    public void A_transcript_that_arrived_while_paused_is_raised_not_posted_after_the_pause_ends()
    {
        var ws = Make(Rule("transcript = \"auto\""), ownerTier: false);
        PauseAll(ws);
        PauseFile.Resume(PauseFilePath(ws), tools: null, At(9, 15));
        File.SetLastWriteTime(Transcript(ws), new DateTime(2026, 11, 12, 9, 0, 0));   // filed while paused
        Assert.Equal(0, Hook(ws));
        Assert.Empty(Posts(ws));
        var reason = Assert.Single(Reasons(Assert.Single(Items(ws, Share.AskType))));
        Assert.StartsWith("it arrived while meeting-summaries was paused (12 Nov 08:00 to 12 Nov 09:15)", reason);

        var after = Make(Rule("transcript = \"auto\""), ownerTier: false);
        PauseAll(after);
        PauseFile.Resume(PauseFilePath(after), tools: null, At(9, 15));
        File.SetLastWriteTime(Transcript(after), new DateTime(2026, 11, 12, 9, 20, 0));   // filed after it ended
        Assert.Equal(0, Hook(after));
        Assert.Single(Posts(after));
    }

    [Fact]
    public void By_hand_a_soft_pause_lets_the_post_through_and_a_hard_one_refuses_it()
    {
        var soft = Make(Rule("summary = \"ask\""), ownerTier: false);
        Workspace.Write(Summary(soft), Finalised);
        PauseAll(soft);
        var (code, output) = Run(soft, "share", "summary", Summary(soft), "--yes");
        Assert.Equal(0, code);
        Assert.Contains("this goes because you ran it by hand", output);
        Assert.Single(Posts(soft));
        Assert.DoesNotContain("--by", Posts(soft)[0]);

        var hard = Make(Rule("summary = \"ask\""), ownerTier: false);
        Workspace.Write(Summary(hard), Finalised);
        PauseAll(hard, hard: true);
        (code, output) = Run(hard, "share", "summary", Summary(hard), "--yes");
        Assert.Equal(2, code);
        Assert.Contains("`right-hand resume` first", output);
        Assert.Contains("Held back, not posted", output);
        Assert.Empty(Posts(hard));
        Assert.Empty(Share.SharedEntries(Workspace.Read(Summary(hard))));
        Assert.Empty(Items(hard, "held"));   // by hand, the person is there: nothing raised
    }

    [Fact]
    public void Check_shares_holds_an_auto_post_while_paused_and_never_posts_it_by_itself_later()
    {
        var ws = Make(Rule("summary = \"auto\""), ownerTier: false);
        Workspace.Write(Summary(ws), Finalised);
        PauseAll(ws);
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Empty(Posts(ws));
        var item = Assert.Single(Items(ws, Share.AskType));
        Assert.Equal("Weekly sync 12 Nov: attendee version held", (string?)item["title"]);
        Assert.Single(Items(ws, "held"));

        PauseFile.Resume(PauseFilePath(ws), tools: null, At(9, 20));
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Empty(Posts(ws));   // dealt with: raised, not replayed
        Assert.Single(Items(ws, Share.AskType));
    }

    [Fact]
    public void A_pause_on_another_tool_doesnt_hold_this_one()
    {
        var ws = Make(Rule("summary = \"auto\""), ownerTier: false);
        Workspace.Write(Summary(ws), Finalised);
        PauseFile.Pause(PauseFilePath(ws), tools: ["mail-triage"], At(8));
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Single(Posts(ws));
    }

    [Fact]
    public void A_pause_file_that_wont_read_holds_every_post_even_by_hand()
    {
        var ws = Make(Rule("summary = \"ask\""), ownerTier: false);
        Workspace.Write(Summary(ws), Finalised);
        Workspace.Write(PauseFilePath(ws), "not json");
        var (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(2, code);
        Assert.Contains("The pause file", output);
        Assert.Empty(Posts(ws));
    }

    // ---------------------------------------------------------------- the outbound guard

    [Fact]
    public void A_need_to_know_term_holds_a_post_by_hand_until_overridden_and_the_override_is_recorded()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Finalised.Replace("The rollout goes ahead", "The Bluebell rollout goes ahead"));

        var (code, output) = Run(ws, "share", "summary", Summary(ws));
        Assert.Equal(2, code);
        Assert.Contains("--allow-term \"code name A\"", output);
        Assert.Contains("Held back, not posted", output);
        NoTerm(output);
        Assert.Empty(Posts(ws));

        (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes", "--allow-term", "code name A");
        Assert.Equal(0, code);
        var post = Assert.Single(Posts(ws));
        Assert.Equal(["--yes", "--allow-term", "code name A"], post.TakeLast(3));   // passed on: teams-post checks again
        var journal = FileText(ws, "journal.jsonl");
        Assert.Contains("\"what\":\"override\"", journal.Replace(" ", ""));
        Assert.Contains("code name A", journal);
        NoTerm(output);
        NoTerm(Written(ws));
    }

    [Fact]
    public void Overrides_go_with_yes_only()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Finalised);
        Assert.Equal(2, Run(ws, "share", "summary", Summary(ws), "--allow-term", "code name A").Code);
        Assert.Equal(2, Run(ws, "share", "shareable", ShareablePath(ws), "--allow", "draft").Code);
        Assert.Equal(2, Run(ws, "share", "transcript", Transcript(ws), "--yes", "--allow").Code);
        Assert.Empty(ws.ToolRuns);
    }

    [Fact]
    public void An_unattended_post_with_a_term_becomes_an_item_naming_the_alias_only()
    {
        var ws = Make(Rule("summary = \"auto\""));
        Workspace.Write(Summary(ws), Finalised.Replace("The rollout goes ahead", "The blue bell rollout goes ahead"));
        Assert.Equal(0, Run(ws, "check-shares").Code);
        Assert.Empty(Posts(ws));
        var item = Assert.Single(Items(ws, Share.AskType));
        Assert.Contains(Reasons(item), r => r.StartsWith("outbound guard: need-to-know code name A (body line", StringComparison.Ordinal));
        NoTerm(Written(ws));
    }

    [Fact]
    public void An_ask_item_says_up_front_what_the_guard_would_hold()
    {
        var ws = Make(Rule("transcript = \"ask\""));
        Workspace.Write(Transcript(ws), TranscriptText.Replace("the rollout?", "the Bluebell rollout?"));
        Assert.Equal(0, Hook(ws));
        Assert.Empty(Posts(ws));
        var item = Assert.Single(Items(ws, Share.AskType));
        Assert.Equal("Weekly sync 12 Nov: transcript held", (string?)item["title"]);
        Assert.Contains(Reasons(item), r => r.Contains("need-to-know code name A", StringComparison.Ordinal));
        Assert.Null(item["preview"]);
        NoTerm(Written(ws));
    }

    [Fact]
    public void A_data_sensitivity_line_naming_need_to_know_holds_the_attendee_version()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Summary(ws), Finalised.Replace("data-sensitivity: Nothing personal.", "data-sensitivity: need-to-know (code name A)"));
        var (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(1, code);
        Assert.Contains("names need-to-know", output);
        Assert.Empty(Posts(ws));
    }

    [Fact]
    public void A_shareable_version_held_for_any_chat_posts_nothing_and_an_override_lets_it_go()
    {
        var ws = Make(Rule("shareable = \"ask\"\nshareable_to = [\"meeting\"]"));
        Workspace.Write(Summary(ws), Finalised);
        Workspace.Write(ShareablePath(ws), Shareable.Replace("The rollout goes ahead", "The Bluebell rollout goes ahead"));
        var (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes");
        Assert.Equal(2, code);
        Assert.Contains("nothing posted or copied", output);
        Assert.Empty(Posts(ws));
        NoTerm(output);

        (code, output) = Run(ws, "share", "shareable", ShareablePath(ws), "--yes", "--allow-term=code name A");
        Assert.Equal(0, code);
        var post = Assert.Single(Posts(ws));
        Assert.Contains("--source", post);
        Assert.Equal(["--yes", "--allow-term", "code name A"], post.TakeLast(3));
        NoTerm(output);
    }

    [Fact]
    public void Teams_posts_own_hold_is_an_item_not_a_failure()
    {
        var ws = Make(Rule("transcript = \"auto\""), ownerTier: false);
        ws.ToolExit = 2;
        Assert.Equal(0, Hook(ws));
        Assert.Contains(Share.TeamsPostHeld, Reasons(Assert.Single(Items(ws, Share.AskType))));
        Assert.Empty(Items(ws, Share.FailedType));
        Assert.Empty(ws.Notified);
    }

    [Fact]
    public void Guard_tiers_that_wont_read_stop_the_draft_and_hold_every_post()
    {
        var ws = Make(Rule("summary = \"ask\""));
        Workspace.Write(Path.Combine(ws.Dir, "outbound-guard.toml"), "[[term]]\nalias = \n");
        Workspace.Write(Summary(ws), Finalised);
        Assert.Equal(1, Run(ws, "draft", ws.TranscriptPath).Code);
        Assert.Empty(ws.Claude.Calls);
        Assert.Contains("outbound-guard.toml", FileText(ws, "log.txt"));

        var (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(2, code);
        Assert.Contains("can't read outbound-guard.toml", output);
        Assert.Empty(Posts(ws));
    }

    [Fact]
    public void Without_the_kits_guard_tier_every_post_is_held_but_drafting_goes_on()
    {
        var ws = Make(Rule("summary = \"ask\""), ownerTier: false, kitTier: false);
        Workspace.Write(Summary(ws), Finalised);
        var (code, output) = Run(ws, "share", "summary", Summary(ws), "--yes");
        Assert.Equal(2, code);
        Assert.Contains("outbound-guard-kit.toml", output);
        Assert.Empty(Posts(ws));

        Assert.Equal(0, Run(ws, "draft", ws.TranscriptPath).Code);
        Assert.DoesNotContain("Need-to-know terms", Assert.Single(ws.Claude.Calls).Prompt);
    }

    // ---------------------------------------------------------------- prompts and redaction

    [Fact]
    public void The_drafting_prompts_carry_the_terms_and_heard_forms_after_the_house_rules_but_never_the_patterns()
    {
        var ws = Make(Rule("shareable = \"ask\""));
        Assert.Equal(0, Run(ws, "draft", ws.TranscriptPath).Code);
        var prompt = Assert.Single(ws.Claude.Calls).Prompt;
        Assert.Contains("**Need-to-know terms.**", prompt);
        Assert.Contains("code name A: *Bluebell* (also heard as *blue bell*)", prompt);
        Assert.Contains("data-sensitivity: need-to-know (<alias>)", prompt);
        Assert.DoesNotContain("kes-", prompt);
        Assert.True(prompt.IndexOf("- British English.", StringComparison.Ordinal) < prompt.IndexOf("**Need-to-know terms.**", StringComparison.Ordinal));
        Assert.True(prompt.IndexOf("**Need-to-know terms.**", StringComparison.Ordinal) < prompt.IndexOf("Output only", StringComparison.Ordinal));

        Workspace.Write(Summary(ws), Finalised);
        ws.Claude = new FakeClaude(Shareable.Replace("# The", "# [DRAFT] The") + "===LEFT OUT===\n- Nothing.\n");
        Assert.Equal(0, Run(ws, "shareable", Summary(ws)).Code);
        prompt = Assert.Single(ws.Claude.Calls).Prompt;
        Assert.Contains("code name A: *Bluebell*", prompt);
        Assert.Contains("Never write these words", prompt);
        Assert.DoesNotContain("kes-", prompt);
    }

    [Fact]
    public void Nothing_the_tool_prints_logs_or_raises_carries_a_term_though_the_model_is_given_it()
    {
        var ws = Make(Rule("shareable = \"ask\""));
        Workspace.Write(Summary(ws), Finalised);
        ws.Claude = new FakeClaude(Shareable.Replace("# The", "# [DRAFT] The").Replace("on Monday.", "on Monday, with Bluebell.")
                                   + "===LEFT OUT===\n- The Bluebell budget (need-to-know).\n");
        var (code, output) = Run(ws, "shareable", Summary(ws), "--raise");
        Assert.Equal(0, code);
        Assert.Contains(Term, Assert.Single(ws.Claude.Calls).Prompt);   // the model has to see it
        Assert.Contains("[code name A] budget", output);
        NoTerm(output);
        var item = Assert.Single(Items(ws, Share.ShareableDraftType));
        Assert.Contains("[code name A]", item["left_out"]!.ToJsonString());
        Assert.Contains(Reasons(item), r => r.Contains("need-to-know code name A", StringComparison.Ordinal));
        NoTerm(Written(ws));

        var failed = Make(Rule("shareable = \"ask\""));
        failed.Claude = new FakeClaude("Bluebell is all I can say about this meeting.");
        Assert.Equal(1, Run(failed, "draft", failed.TranscriptPath).Code);
        Assert.Contains("[code name A] is all I can say", FileText(failed, "log.txt"));
        NoTerm(Written(failed));
    }

    [Fact]
    public void Capabilities_names_the_pause_and_the_guard()
    {
        var output = new StringWriter();
        Assert.Equal(0, Cli.Run(["capabilities"], new SummariesHost { Out = output, Err = new StringWriter() }));
        Assert.Equal("pause\noutbound-guard\n", output.ToString().Replace("\r\n", "\n"));
    }

    [Fact]
    public void The_console_is_redacted_whole_lines_at_a_time()
    {
        var inner = new StringWriter();
        var writer = new RedactingWriter(inner, line => line.Replace(Term, "[code name A]", StringComparison.Ordinal));
        writer.Write("the Blue");
        writer.Write("bell plan\nand ");
        writer.Write("Bluebell");
        writer.Flush();
        Assert.Equal("the [code name A] plan\nand [code name A]", inner.ToString());
    }
}
