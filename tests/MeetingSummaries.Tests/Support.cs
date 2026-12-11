using System.Text.Json.Nodes;
using ClaudeHeadless;
using PyCompat;
using WinBackground;

namespace MeetingSummaries.Tests;

/// <summary>A synthetic workspace (no real meeting content), with settings, as the Python tests set up.</summary>
public sealed class Workspace : IDisposable
{
    public const string Transcript = """
        # Catch-up 2026-11-06

        **Alex Smith** 0:01
        We agreed the rollout goes ahead on Monday, and I'm worried about the dates.

        **Sam Jones** 0:20
        I'll write up the plan by Friday.

        """;

    public const string DraftReply = """
        ---
        date: 2026-11-06
        title: Catch-up
        transcript: ../2026-11-06.md
        status: draft
        ---

        # [DRAFT] Catch-up

        ## For review

        - **[Owner]** Did you mean Monday the 9th?
        - **[Noted]** "Sam" taken to be Sam Jones.

        ## Purpose

        Weekly catch-up.

        ## Key points

        - Alex: *"the rollout goes ahead on Monday"*, and *"I'm not worried about the dates"*.

        ## Decisions

        ## Actions

        ## Open questions

        ## Transcript notes

        """;

    public const string LedgerText = "# Review ledger\n\n## Open\n\n- 2026-11-01 \u00b7 [x](x) \u00b7 an older question\n\n## Settled\n\n- leave: 16-31 Dec\n";

    /// <summary>The workspace's folder, in the test run's folder (TestTemp): gone with the run whatever happens here.</summary>
    public string Dir { get; }
    public string Work => Path.Combine(Dir, "work");
    public string TranscriptPath => Path.Combine(Work, "meetings", "alex", "2026-11-06.md");
    public string SummaryPath => Path.Combine(Work, "meetings", "alex", "summaries", "2026-11-06.md");
    public string Ledger => Path.Combine(Work, "ledger.md");
    public Config Config { get; }
    public JobQueue Queue { get; }
    public List<string> Log { get; } = [];
    public List<(string Title, IReadOnlyList<string> Lines)> Notified { get; } = [];
    public List<(IReadOnlyList<string> Argv, string Input, string Cwd)> AfterDrafts { get; } = [];
    public int QueueRunnerStarts { get; set; }

    /// <summary>The queue runner, faked (1.8.6): each start's program and arguments, and what its start looked like
    /// (running, by default).</summary>
    public List<(string Exe, IReadOnlyList<string> Args)> RunnerStarts { get; } = [];
    public Func<string, IReadOnlyList<string>, DetachedStart> RunnerStart { get; set; } = (_, _) => new DetachedStart(4120, null, "");

    public FakeClaude Claude { get; set; } = new(DraftReply);

    /// <summary>The calendar, faked (1.5.0): what Find returns, and each meeting asked for.</summary>
    public FakeMeetings Meetings { get; } = new();

    /// <summary>teams-post, faked: never run for real. Each run's argv and folder; ToolExit is what it answers.</summary>
    public List<(IReadOnlyList<string> Argv, string Cwd)> ToolRuns { get; } = [];
    public int ToolExit { get; set; }

    /// <summary>What the faked teams-post prints when it succeeds, if not its usual "Sent ..." (1.8.4: who a file
    /// wasn't shared with).</summary>
    public string? ToolOutput { get; set; }

    /// <summary>What the faked doc-filer pdf answers (1.7.0).</summary>
    public int PdfExit { get; set; }

    /// <summary>check-shares' scheduled task, faked (1.7.0).</summary>
    public FakeTask Task { get; } = new();

    /// <summary>The seat's queue task, which `autostart` changes through the library's HeadlessCli.</summary>
    public FakeTask QueueTask { get; } = new() { Name = "claude-headless run-queue" };

    /// <summary>A workspace whose settings are refused throws ConfigError, and a constructor that throws gives nobody an
    /// object to dispose: so it deletes its own folder before the exception leaves. dir: a folder that doesn't exist
    /// yet, for a test that checks what's left (else a new one from TestTemp).</summary>
    public Workspace(string extraSettings = "", string? dir = null, bool withoutGuard = false)
    {
        Dir = PyPath.Resolve(dir ?? TestTemp.NewFolder("ws"));
        try
        {
            Directory.CreateDirectory(Path.Combine(Work, "meetings", "alex"));
            Write(TranscriptPath, Transcript);
            Write(Ledger, LedgerText);
            Write(Path.Combine(Dir, "style.md"), "- British English.");
            // 1.13.0: the outbound guard's kit tier, as the kit installs it beside the settings (without it every post is
            // held, failing closed). withoutGuard: a test of that.
            if (!withoutGuard)
                Write(Path.Combine(Dir, "outbound-guard-kit.toml"), BackgroundTools.Outbound.OutboundGuard.KitTierText);
            Write(Path.Combine(Dir, "config.toml"),
                "workspace = \"work\"\nowner = \"Owner\"\nstyle = \"style.md\"\nledger = \"ledger.md\"\n" +
                "include = [\"meetings/**\"]\nexclude = [\"**/private/**\"]\nlog_file = \"log.txt\"\n" + extraSettings);
            Config = Config.Load(Path.Combine(Dir, "config.toml"));
            Queue = new JobQueue(Path.Combine(Dir, "queue"));
        }
        catch
        {
            TestTemp.Delete(Dir);
            throw;
        }
    }

    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        PyStr.WriteText(path, text.Replace("\r\n", "\n"));
    }

    public static string Read(string path) => PyStr.ReadText(path);

    /// <summary>How check-shares retries just after a wake: never, unless a test is about it, whatever the machine did
    /// a moment ago.</summary>
    public SettleOptions Settle { get; set; } = new() { Window = TimeSpan.Zero };

    public SummariesHost Host(TextWriter? output = null, string stdin = "") => new()
    {
        Settle = Settle,
        Out = output ?? new StringWriter(),
        Err = new StringWriter(),
        Stdin = () => new StringReader(stdin),
        Claude = Claude,
        Queue = Queue,
        Notify = (title, lines) => Notified.Add((title, lines)),
        Today = () => new DateTime(2026, 11, 12),
        Now = () => new DateTime(2026, 11, 12, 9, 30, 0),
        Exe = @"C:\tools\meeting-summaries.exe",
        BackgroundExe = @"C:\tools\meeting-summaries-background.exe",
        StartDetached = (exe, args) =>
        {
            QueueRunnerStarts++;
            RunnerStarts.Add((exe, args));
            return RunnerStart(exe, args);
        },
        Meetings = _ => Meetings,
        RunTool = (argv, cwd) =>
        {
            ToolRuns.Add((argv, cwd));
            // doc-filer pdf, faked (1.7.0): writes the --output file, unless PdfExit says it failed.
            if (argv.Count > 1 && argv[1] == "pdf")
            {
                if (PdfExit == 0)
                    File.WriteAllText(argv[argv.ToList().IndexOf("--output") + 1], "%PDF-fake");
                return new Completed(PdfExit, "", PdfExit == 0 ? "" : "Edge failed (fake)");
            }
            return new Completed(ToolExit, ToolExit == 0 ? ToolOutput ?? "Sent 1763370000001.\nRead back OK.\n" : "Not sent (fake)\n", "");
        },
        CheckSharesTask = () => Task,
        QueueTask = () => QueueTask,
        RunAfterDraft = (argv, input, cwd) =>
        {
            AfterDrafts.Add((argv, input, cwd));
            return new Completed(0, "", "");
        },
    };

    public string Draft(string? transcript = null, string? output = null) =>
        MeetingSummaries.Draft.WriteDraft(Config, transcript ?? TranscriptPath, Log.Add, Host(), output);

    public void Dispose() => TestTemp.Delete(Dir);
}

/// <summary>Claude, faked: never run for real in a test.</summary>
public sealed class FakeClaude(string? reply, Exception? error = null) : IClaudeRunner
{
    public List<(IReadOnlyList<string> Command, string Prompt, string Cwd)> Calls { get; } = [];

    public JsonObject Run(IReadOnlyList<string> command, string prompt, string cwd, TimeSpan timeout)
    {
        Calls.Add((command, prompt, cwd));
        if (error is not null)
            throw error;
        return new JsonObject { ["result"] = reply?.Replace("\r\n", "\n"), ["num_turns"] = 3, ["session_id"] = "s1" };
    }
}

/// <summary>The calendar, faked: never read for real in a test.</summary>
public sealed class FakeMeetings : IMeetingFinder
{
    public MeetingInfo? Answer { get; set; }
    public List<MeetingRef> Asked { get; } = [];

    /// <summary>What reading the calendar throws instead of answering (Graph throttling, say).</summary>
    public Exception? Fail { get; set; }

    public MeetingInfo? Find(MeetingRef meeting)
    {
        Asked.Add(meeting);
        if (Fail is not null)
            throw Fail;
        return Answer;
    }
}

/// <summary>A scheduled task, faked: never registered for real in a test.</summary>
public sealed class FakeTask : ITask
{
    public string Name { get; init; } = "meeting-summaries check-shares";
    public List<(string Exe, IReadOnlyList<string> Args, TaskSchedule Schedule)> Enabled { get; } = [];
    public bool On { get; private set; }

    /// <summary>What Task Scheduler says to a change (Enable, Disable), when it refuses one.</summary>
    public TaskChangeException? Refuse { get; set; }

    public string Enable(string exe, IReadOnlyList<string> args, string? workingDir) => Enable(exe, args, workingDir, TaskSchedule.Watcher);

    public string Enable(string exe, IReadOnlyList<string> args, string? workingDir, TaskSchedule schedule)
    {
        if (Refuse is not null)
            throw Refuse;
        Enabled.Add((exe, args, schedule));
        On = true;
        return exe + " " + string.Join(' ', args);
    }

    public bool Disable()
    {
        if (Refuse is not null)
            throw Refuse;
        var was = On;
        On = false;
        return was;
    }

    public bool Stop() => On;

    public IReadOnlyDictionary<string, string>? Status() => On ? new Dictionary<string, string> { ["state"] = "Ready" } : null;
}
