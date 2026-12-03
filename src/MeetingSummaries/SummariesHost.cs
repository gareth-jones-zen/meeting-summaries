using System.Diagnostics;
using System.Text;
using ClaudeHeadless;
using M365Graph;
using WinBackground;

namespace MeetingSummaries;

/// <summary>Everything the tool touches outside itself, so tests and parity checks can give it fakes: where it
/// writes, Claude, the seat's queue, notifications, the date, and the programs it starts.</summary>
public sealed class SummariesHost
{
    public TextWriter Out { get; init; } = Console.Out;
    public TextWriter Err { get; init; } = Console.Error;

    /// <summary>Where log lines are echoed, as typed (the console exe: stdout; the background exe: nowhere).</summary>
    public TextWriter? LogEcho { get; init; }

    public Func<TextReader> Stdin { get; init; } = () => Console.In;
    public Func<string, string?> Env { get; init; } = Environment.GetEnvironmentVariable;

    private IClaudeRunner? claude;

    /// <summary>Claude Code, headless. Created on first use, so a fake can be given instead.</summary>
    public IClaudeRunner Claude
    {
        get => claude ??= new ClaudeRunner(Queue);
        init => claude = value;
    }

    public JobQueue Queue { get; init; } = JobQueue.Default;
    public Action<string, IReadOnlyList<string>> Notify { get; init; } = Toast.Notify;
    public Func<DateTime> Today { get; init; } = () => DateTime.Today;
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;

    /// <summary>How check-shares retries just after a wake or logon (background-tools-lib's Settle); the machine's own
    /// wakes by default.</summary>
    public SettleOptions Settle { get; init; } = new() { What = "check-shares" };

    /// <summary>meeting-summaries.exe, the console program: what a queued draft runs (with no window).</summary>
    public string Exe { get; init; } = Path.Combine(AppContext.BaseDirectory, "meeting-summaries.exe");

    /// <summary>meeting-summaries-background.exe, the windowless twin: what the hook starts to work through the
    /// queue, and what the autostart task runs.</summary>
    public string BackgroundExe { get; init; } = Path.Combine(AppContext.BaseDirectory, "meeting-summaries-background.exe");

    /// <summary>The command line that drafts a transcript later, from the queue.</summary>
    public IReadOnlyList<string> DraftCommand(Config config, string transcript) =>
        [Exe, "--config", config.Path, "draft", transcript];

    /// <summary>The command line that drafts a summary's shareable version later, from the queue, and raises it (1.7.0).</summary>
    public IReadOnlyList<string> ShareableCommand(Config config, string summary) =>
        [Exe, "--config", config.Path, "shareable", summary, "--raise"];

    /// <summary>check-shares' own scheduled task (1.7.0).</summary>
    public Func<ITask> CheckSharesTask { get; init; } = () => new ScheduledTask(ShareChecks.TaskName,
        "meeting-summaries: every 15 minutes, finalised summaries whose [[share]] rule asks for a post, a preview or a shareable version");

    /// <summary>Starts the queue runner in the background and returns at once (a second runner just exits).</summary>
    public Action StartQueueRunner { get; init; } = () => { };

    /// <summary>The calendar, for finding a meeting and its chat (1.5.0, [[share]] only). Made when first needed.</summary>
    public Func<Config, IMeetingFinder> Meetings { get; init; } = CalendarFor;

    /// <summary>Runs another tool (teams-post) from a folder, with no window and no one to answer it (stdin closed,
    /// so it never opens a browser to sign in), and returns what it said.</summary>
    public Func<IReadOnlyList<string>, string, Completed> RunTool { get; init; } = (argv, cwd) => Run(argv, "", cwd, TimeSpan.FromMinutes(5));

    /// <summary>The real calendar: Microsoft Graph, signed in as the settings say (the shared sign-in cache).</summary>
    public static IMeetingFinder CalendarFor(Config config)
    {
        var sharing = config.Sharing;
        var graph = new GraphClient(new GraphClientOptions
        {
            CachePath = sharing.MsalCache ?? Graph.DefaultCachePath,
            Tenant = sharing.Tenant,
            LoginHint = sharing.LoginHint,
            Scopes = sharing.GraphScopes,
            SignInHint = "Sign in at a console with a tool that shares this sign-in, with these permissions: " + string.Join(", ", sharing.GraphScopes),
            Log = Logger.Create(config.LogFile),
        });
        return new GraphMeetingFinder(graph, sharing.GraphScopes);
    }

    /// <summary>Runs after_draft with the report on stdin.</summary>
    public Func<IReadOnlyList<string>, string, string, Completed> RunAfterDraft { get; init; } =
        (argv, input, cwd) => Run(argv, input, cwd, TimeSpan.FromMinutes(5));

    /// <summary>The settings for claude-headless's own commands (run-queue, autostart), passed through.</summary>
    public HeadlessHost Headless() => new()
    {
        Out = Out,
        Err = Err,
        LogEcho = LogEcho,
        Queue = Queue,
        BackgroundCommand = () => (BackgroundExe, []),
        Task = QueueTask,
    };

    /// <summary>The seat's queue task ('claude-headless run-queue'), which `autostart` changes; a fake in tests.</summary>
    public Func<ITask> QueueTask { get; init; } = () => new ScheduledTask(HeadlessCli.TaskName, HeadlessCli.TaskDescription);

    /// <summary>The real queue runner: the windowless twin's run-queue, detached.</summary>
    public static Action Detached(string backgroundExe) => () =>
    {
        var info = new ProcessStartInfo(backgroundExe) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("run-queue");
        using var _ = Process.Start(info);
    };

    private static Completed Run(IReadOnlyList<string> argv, string input, string cwd, TimeSpan timeout)
    {
        var info = new ProcessStartInfo(argv[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in argv.Skip(1))
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Couldn't start {argv[0]}.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Command {string.Join(' ', argv)} timed out after {timeout.TotalSeconds:0} seconds");
        }
        process.WaitForExit();
        return new Completed(process.ExitCode, output.Result.Replace("\r\n", "\n"), error.Result.Replace("\r\n", "\n"));
    }
}
