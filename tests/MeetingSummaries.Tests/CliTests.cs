using WinBackground;

namespace MeetingSummaries.Tests;

public class CliTests : IDisposable
{
    private readonly Workspace ws = new();

    public void Dispose() => ws.Dispose();

    private (int Code, string Out, string Err) Run(string stdin, params string[] args)
    {
        var output = new StringWriter();
        var host = ws.Host(output, stdin);
        var code = Cli.Run(args, host);
        return (code, output.ToString().Replace("\r\n", "\n"), host.Err.ToString()!);
    }

    [Fact]
    public void The_hook_queues_wanted_transcripts_from_any_report_shape()
    {
        var privateFile = Path.Combine(ws.Work, "meetings", "private", "b.md");
        Workspace.Write(privateFile, "x");
        var t = ws.TranscriptPath.Replace(@"\", @"\\");
        string[] reports =
        [
            $"[{{\"status\": \"written\", \"path\": \"{t}\"}}, {{\"path\": \"{privateFile.Replace(@"\", @"\\")}\"}}]",
            $"{{\"written\": [\"{t}\"]}}",
            ws.TranscriptPath + "\n\n" + privateFile + "\n",
            $"[{{\"file\": \"{t}\"}}, {{\"path\": \"\"}}, \"{t}\"]",
        ];
        foreach (var report in reports)
            Assert.Equal(0, Run(report, "--config", ws.Config.Path, "hook").Code);
        Assert.Equal(4, ws.QueueRunnerStarts);
        var job = Assert.Single(ws.Queue.Pending());
        Assert.Equal([@"C:\tools\meeting-summaries.exe", "--config", ws.Config.Path, "draft", ws.TranscriptPath], job.Argv);
        Assert.Equal(ws.Config.Workspace, job.Cwd);
    }

    [Fact]
    public void The_hook_with_nothing_new_and_nothing_queued_starts_nothing()
    {
        Assert.Equal(0, Run("", "--config", ws.Config.Path, "hook").Code);
        Assert.Equal(0, ws.QueueRunnerStarts);
    }

    [Fact]
    public void The_hook_starts_the_runner_detached_with_the_settings_and_logs_its_start()
    {
        // 1.8.6: started with Shell.StartDetached (it inherits none of the hook's handles, so doc-filer isn't held up for
        // the whole draft), with --config, and the start said in the log.
        Assert.Equal(0, Run(ws.TranscriptPath, "--config", ws.Config.Path, "hook").Code);
        var (exe, args) = Assert.Single(ws.RunnerStarts);
        Assert.Equal(@"C:\tools\meeting-summaries-background.exe", exe);
        Assert.Equal(["--config", ws.Config.Path, "run-queue"], args);
        var log = File.ReadAllText(ws.Config.LogFile);
        var queued = log.IndexOf("  queued a draft: meetings/alex/2026-11-06.md\r\n", StringComparison.Ordinal);
        var started = log.IndexOf("  queue runner started (pid 4120)\r\n", StringComparison.Ordinal);
        Assert.True(queued >= 0 && started > queued, log);
    }

    [Fact]
    public void A_runner_that_fails_at_start_is_logged_with_what_it_said_and_the_draft_stays_queued()
    {
        ws.RunnerStart = (_, _) => new DetachedStart(4120, 2, "usage: meeting-summaries ...\nmeeting-summaries: error: unrecognized arguments: x\n");
        Assert.Equal(0, Run(ws.TranscriptPath, "--config", ws.Config.Path, "hook").Code);
        Assert.Contains("  the queue runner exited 2 at start: usage: meeting-summaries ... | meeting-summaries: error: unrecognized arguments: x; "
                        + "the queue waits for claude-headless's next run (up to 15 min)\r\n", File.ReadAllText(ws.Config.LogFile));
        Assert.Single(ws.Queue.Pending());
    }

    [Fact]
    public void A_runner_that_cannot_be_started_is_logged_and_the_hook_still_succeeds()
    {
        ws.RunnerStart = (_, _) => throw new System.ComponentModel.Win32Exception(2);
        Assert.Equal(0, Run(ws.TranscriptPath, "--config", ws.Config.Path, "hook").Code);
        Assert.Contains("  couldn't start the queue runner ([WinError 2] The system cannot find the file specified): "
                        + "the queue waits for claude-headless's next run (up to 15 min)\r\n", File.ReadAllText(ws.Config.LogFile));
        Assert.Single(ws.Queue.Pending());
    }

    [Fact]
    public void The_runners_command_line_with_the_settings_runs_the_queue()
    {
        Assert.Equal(0, Run(ws.TranscriptPath, "--config", ws.Config.Path, "hook").Code);
        ws.Queue.Take();   // the draft itself isn't run here
        var (code, output, _) = Run("", [.. ws.RunnerStarts[0].Args]);
        Assert.Equal(0, code);
        Assert.Equal("0 job(s) run; 0 still queued.\n", output);
    }

    [Fact]
    public void Draft_from_the_command_line()
    {
        var (code, output, _) = Run("", "--config", ws.Config.Path, "draft", ws.TranscriptPath);
        Assert.Equal(0, code);
        Assert.True(File.Exists(ws.SummaryPath));
        Assert.Equal("", output);   // the test host doesn't echo the log
        Assert.Contains("draft written to meetings/alex/summaries/2026-11-06.md", File.ReadAllText(Path.Combine(ws.Dir, "log.txt")));
        Assert.Equal(2, Run("", "--config", ws.Config.Path, "draft", Path.Combine(ws.Dir, "missing.md")).Code);
    }

    [Fact]
    public void A_failed_draft_is_logged_and_notified()
    {
        ws.Claude = new FakeClaude("not a draft");
        Assert.Equal(1, Run("", "--config", ws.Config.Path, "draft", ws.TranscriptPath).Code);
        Assert.Equal("Summary draft failed", Assert.Single(ws.Notified).Title);
        Assert.Contains("2026-11-06.md: FAILED: the reply wasn't a draft summary: not a draft", File.ReadAllText(Path.Combine(ws.Dir, "log.txt")));
    }

    [Fact]
    public void Check_prints_each_quote_to_verify()
    {
        var summary = Path.Combine(ws.Work, "meetings", "alex", "summaries", "2026-11-06.md");
        Workspace.Write(summary, Workspace.DraftReply);
        var (code, output, _) = Run("", "check", summary);
        Assert.Equal(1, code);
        Assert.Equal($"{summary}: 2 quotes, 1 to verify\n  \"I'm not worried about the dates\" (it has a negation the transcript doesn't)\n" +
                     "      transcript: im worried about the dates\n", output);
        Workspace.Write(summary, "no field here");
        Assert.Equal(1, Run("", "check", summary).Code);
    }

    [Fact]
    public void Dictation_lists_candidates_with_line_numbers()
    {
        Workspace.Write(ws.TranscriptPath, "**Clark** 0:01\nClaude, please add a note to my inbox.\n");
        var (code, output, _) = Run("", "--config", ws.Config.Path, "dictation", ws.TranscriptPath);
        Assert.Equal(0, code);
        Assert.Equal($"{ws.TranscriptPath}: 1 candidate(s)\n  2: Claude, please add a note to my inbox.\n", output);
        // No settings file: the default names.
        Assert.Equal(0, Run("", "--config", Path.Combine(ws.Dir, "none.toml"), "dictation", ws.TranscriptPath).Code);
    }

    [Fact]
    public void Config_says_where_the_settings_are()
    {
        Assert.Equal((0, "x.toml\n", ""), Run("", "--config", "x.toml", "config"));
    }

    [Fact]
    public void Bad_arguments_exit_2()
    {
        Assert.Equal(2, Run("").Code);
        Assert.Equal(2, Run("", "nonsense").Code);
        Assert.Equal(2, Run("", "draft").Code);
        Assert.Equal(2, Run("", "autostart", "sideways").Code);
        Assert.Equal(2, Run("", "--config").Code);
        Assert.Equal(2, Run("", "--config", Path.Combine(ws.Dir, "none.toml"), "hook").Code);
        Assert.Equal((0, Cli.Version + "\n", ""), Run("", "--version"));   // the build's version
        Assert.NotEqual("unknown", Cli.Version);
    }

    [Fact]
    public void Run_queue_works_the_seats_queue()
    {
        ws.Queue.Add(["cmd.exe", "/c", "exit 0"], ws.Dir);
        var (code, output, _) = Run("", "run-queue");
        Assert.Equal(0, code);
        Assert.EndsWith("1 job(s) run; 0 still queued.\n", output);
    }
}
