using System.Text.Json.Nodes;
using ClaudeHeadless;

namespace MeetingSummaries.Tests;

/// <summary>1.10.0: a meeting whose first recording was fetched as an unsuffixed x.md before a second existed, and a
/// later part that arrives after the summary was drafted: x.md is part 1; a draft is redrafted from every part, keeping
/// its shared: entries; a finalised summary is left alone and the part raised as a summary/later-part item.</summary>
public sealed class LaterPartTests : IDisposable
{
    private readonly string queueFolder = TestTemp.NewFolder("ms-review");
    private readonly Workspace ws;

    public LaterPartTests()
    {
        var queue = Path.Combine(queueFolder, "pending.json").Replace('\\', '/');
        ws = new Workspace($"\n[review]\nfile = \"{queue}\"\nsource = \"transcripts\"\nlock = \"ms-review-test-{Guid.NewGuid():N}\"\n");
        Workspace.Write(First, Workspace.Transcript);
    }

    public void Dispose()
    {
        ws.Dispose();
        TestTemp.Delete(queueFolder);
    }

    private string Folder => Path.Combine(ws.Work, "meetings", "alex");
    private string First => Path.Combine(Folder, "2026-11-07.md");
    private string PartPath(int n) => Path.Combine(Folder, $"2026-11-07-part{n}.md");
    private string Summary => Path.Combine(Folder, "summaries", "2026-11-07.md");

    private static string Reply(string transcripts, string status = "status: draft\n") =>
        Workspace.DraftReply.ReplaceLineEndings("\n").Replace("date: 2026-11-06", "date: 2026-11-07")
            .Replace("transcript: ../2026-11-06.md\nstatus: draft\n", $"transcript: {transcripts}\n{status}");

    private const string Both = "[../2026-11-07.md, ../2026-11-07-part2.md]";

    private IReadOnlyList<JsonObject> Items() => ws.Config.Review!.Open().Items("transcripts");

    [Fact]
    public void An_unsuffixed_first_recording_is_part_1_when_a_later_part_exists()
    {
        Assert.Equal([First], Draft.Parts(First));   // alone: not a split meeting
        Assert.Null(Draft.PartOf(First));
        Workspace.Write(PartPath(2), Workspace.Transcript);
        Assert.Equal([First, PartPath(2)], Draft.Parts(PartPath(2)));
        Assert.Equal([First, PartPath(2)], Draft.Parts(First));
        Assert.Equal(1, Draft.PartOf(First));
        Assert.Equal(2, Draft.PartOf(PartPath(2)));
        Assert.Equal(Summary, Draft.SummaryPath(ws.Config, First));
        Assert.Equal(Summary, Draft.SummaryPath(ws.Config, PartPath(2)));

        // part 2 with no summary yet waits for the first, which drafts from both
        Assert.Equal("waiting", ws.Draft(PartPath(2)));
        Assert.Equal(First, ws.Queue.Pending()[0].Argv[^1]);
        ws.Claude = new FakeClaude(Reply(Both));
        Assert.Equal("written", ws.Draft(First));
        Assert.Contains("Transcript: meetings/alex/2026-11-07.md, meetings/alex/2026-11-07-part2.md", ws.Claude.Calls[0].Prompt);

        // x-part1.md beside them: the numbered parts, as before, and x.md stays on its own
        Workspace.Write(PartPath(1), Workspace.Transcript);
        Assert.Equal([PartPath(1), PartPath(2)], Draft.Parts(PartPath(2)));
        Assert.Equal([First], Draft.Parts(First));
    }

    [Fact]
    public void A_draft_is_redrafted_from_every_part_when_a_later_part_arrives_and_keeps_its_shared_entries()
    {
        ws.Claude = new FakeClaude(Reply("../2026-11-07.md"));
        Assert.Equal("written", ws.Draft(First));
        Workspace.Write(Summary, Workspace.Read(Summary).ReplaceLineEndings("\n")
            .Replace("status: draft\n", "status: draft\nshared: [transcript 2026-11-07 10:00]   # posted by hand\n"));

        Workspace.Write(PartPath(2), "**Sam Jones** 0:01\nThe real meeting, restarted at three.\n");
        ws.Config.Review!.Open().Add("transcripts", "transcript", new JsonObject { ["path"] = "meetings/alex/2026-11-07-part2.md" });
        ws.Claude = new FakeClaude(Reply(Both));
        ws.Log.Clear();
        Assert.Equal("redrafted", ws.Draft(PartPath(2)));

        var prompt = Assert.Single(ws.Claude.Calls).Prompt;
        Assert.Contains("Transcript: meetings/alex/2026-11-07.md, meetings/alex/2026-11-07-part2.md", prompt);
        Assert.Contains("meetings/alex/summaries/2026-11-07.md is an earlier draft from only some of these parts", prompt);
        var text = Workspace.Read(Summary).ReplaceLineEndings("\n");
        Assert.Contains($"transcript: {Both}\n", text);
        Assert.Contains("shared: [transcript 2026-11-07 10:00]   # posted by hand\n", text);
        Assert.Equal(["transcript 2026-11-07 10:00"], Share.SharedEntries(text));
        Assert.StartsWith("meetings/alex/2026-11-07.md: redrafted from all parts: a later part arrived (2026-11-07-part2.md); "
                          + "draft written to meetings/alex/summaries/2026-11-07.md (3 turns", ws.Log[0]);
        var item = Assert.Single(Items());
        Assert.Equal("meetings/alex/summaries/2026-11-07.md", (string?)item["summary_draft"]);
        Assert.StartsWith("meetings/alex/summaries/2026-11-07.md was redrafted from all parts when this part arrived",
            (string?)item["summary_redrafted"]);

        // now it lists both parts: the next run leaves it alone
        ws.Log.Clear();
        Assert.Equal("exists", ws.Draft(PartPath(2)));
        Assert.Single(ws.Claude.Calls);
        Assert.Equal("meetings/alex/2026-11-07-part2.md: a summary already exists (meetings/alex/summaries/2026-11-07.md), not overwriting", ws.Log[0]);
    }

    [Fact]
    public void A_redraft_held_up_by_the_usage_limit_is_queued_and_the_queued_job_redrafts()
    {
        Workspace.Write(Summary, Reply("../2026-11-07.md"));
        Workspace.Write(PartPath(2), Workspace.Transcript);
        ws.Claude = new FakeClaude(null, new LimitReachedException(DateTimeOffset.UtcNow + TimeSpan.FromHours(1), "limit"));
        Assert.Equal("queued", ws.Draft(PartPath(2)));
        Assert.Equal(PartPath(2), Assert.Single(ws.Queue.Pending()).Argv[^1]);

        ws.Claude = new FakeClaude(Reply(Both));
        Assert.Equal("redrafted", ws.Draft(PartPath(2)));   // what the queued job runs
        Assert.Contains($"transcript: {Both}", Workspace.Read(Summary));
    }

    [Fact]
    public void A_finalised_summary_is_left_alone_and_the_later_part_raised_once()
    {
        var finalised = Reply("../2026-11-07.md", status: "").Replace("# [DRAFT] Catch-up", "# Catch-up");
        Workspace.Write(Summary, finalised);
        Workspace.Write(PartPath(2), Workspace.Transcript);

        Assert.Equal("finalised", ws.Draft(PartPath(2)));
        Assert.Empty(ws.Claude.Calls);
        Assert.Equal(finalised, Workspace.Read(Summary).ReplaceLineEndings("\n"));
        Assert.Empty(ws.Queue.Pending());
        var item = Assert.Single(Items());
        Assert.Equal(Draft.LaterPartType, (string?)item["type"]);
        Assert.Equal("summary/later-part", (string?)item["type"]);
        Assert.Equal("meetings/alex/2026-11-07-part2.md", (string?)item["path"]);
        Assert.Equal("meetings/alex/summaries/2026-11-07.md", (string?)item["summary"]);
        Assert.Equal("Catch-up 2026-11-07: part 2 arrived after the summary was finalised", (string?)item["title"]);
        Assert.Contains("meetings/alex/2026-11-07-part2.md: meetings/alex/summaries/2026-11-07.md is finalised and doesn't cover this part; "
                        + "not redrafted, raised for the owner (summary/later-part)", ws.Log);
        Assert.Empty(ws.Notified);

        // the queued job for x.md, or a second run, raises nothing more
        Assert.Equal("finalised", ws.Draft(First));
        Assert.Single(Items());
    }

    [Fact]
    public void With_no_review_queue_a_later_part_after_finalising_is_notified()
    {
        using var plain = new Workspace();
        var folder = Path.Combine(plain.Work, "meetings", "alex");
        Workspace.Write(Path.Combine(folder, "2026-11-07.md"), Workspace.Transcript);
        Workspace.Write(Path.Combine(folder, "2026-11-07-part2.md"), Workspace.Transcript);
        Workspace.Write(Path.Combine(folder, "summaries", "2026-11-07.md"), Reply("../2026-11-07.md", status: ""));
        Assert.Equal("finalised", plain.Draft(Path.Combine(folder, "2026-11-07-part2.md")));
        var (title, lines) = Assert.Single(plain.Notified);
        Assert.Equal("A meeting part arrived after its summary was finalised", title);
        Assert.Equal("Catch-up 2026-11-07: part 2 arrived after the summary was finalised", lines[0]);
    }

    [Fact]
    public void A_part_the_summary_already_lists_is_left_alone()
    {
        Workspace.Write(PartPath(2), Workspace.Transcript);
        Workspace.Write(Summary, Reply(Both));   // still a draft, but it covers both
        Assert.Equal("exists", ws.Draft(PartPath(2)));
        Assert.Equal("exists", ws.Draft(First));
        Assert.Empty(ws.Claude.Calls);
        Assert.Empty(Items());
        Assert.Equal(Reply(Both), Workspace.Read(Summary).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void A_split_meeting_is_checked_against_every_part()
    {
        Workspace.Write(PartPath(2), "**Sam Jones** 0:01\nWe restarted at three o'clock sharp.\n");
        var summary = Reply(Both).Replace("*\"I'm not worried about the dates\"*", "*\"We restarted at three o'clock sharp\"*");
        Workspace.Write(Summary, summary);
        var output = new StringWriter();
        Assert.Equal(0, Cli.Run(["check", Summary], ws.Host(output)));
        Assert.Contains("2 quotes, 0 to verify", output.ToString());
    }
}
