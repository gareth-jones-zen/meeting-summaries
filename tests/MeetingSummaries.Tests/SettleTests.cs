using System.Text.Json.Nodes;
using WinBackground;

namespace MeetingSummaries.Tests;

/// <summary>The machine's wakes, made up: the last wake and no logon.</summary>
internal sealed class FakeWakes(Func<DateTime?> wake) : IWakeSource
{
    public DateTime? LastWakeUtc() => wake();
    public DateTime? LogonUtc() => null;
}

/// <summary>check-shares just after a wake or logon (background-tools-lib's Settle): a file another program has open,
/// the network or the sign-in is tried again quietly within the window, and notified only once it has passed.</summary>
public sealed class SettleTests : IDisposable
{
    private const string Settings = """
        summaries = "summaries"
        teams_post = ["C:\\tools\\teams-post.exe"]
        share_state = "share-state.json"

        [[share]]
        series = '^weekly-sync$'
        summary = "ask"
        why = "The team asked for it."
        """;

    private const string Finalised = """
        ---
        date: 2026-11-12
        title: Weekly sync
        transcript: ../2026-11-12.md
        status: final
        ---

        # Weekly sync

        ## Purpose

        The weekly sync.
        """;

    private readonly Workspace ws = new(Settings.Replace("\r\n", "\n"));
    private DateTime utc = new(2026, 11, 12, 9, 30, 0, DateTimeKind.Utc);
    private readonly List<TimeSpan> waits = [];

    public void Dispose() => ws.Dispose();

    private string Log => File.Exists(Path.Combine(ws.Dir, "log.txt")) ? File.ReadAllText(Path.Combine(ws.Dir, "log.txt")) : "";

    private int CheckShares(DateTime wokeUtc, Action? onWait = null)
    {
        ws.Settle = new SettleOptions
        {
            What = "check-shares",
            Window = TimeSpan.FromMinutes(5),
            Settling = new Settling(new FakeWakes(() => wokeUtc), () => utc, TimeSpan.Zero),
            Delay = (wait, _) =>
            {
                waits.Add(wait);
                utc += wait;
                onWait?.Invoke();
                return Task.CompletedTask;
            },
        };
        return Cli.Run(["--config", ws.Config.Path, "check-shares"], ws.Host());
    }

    /// <summary>check-shares' own record, held open by "another program" so it can't be read.</summary>
    private FileStream HoldChecksFile()
    {
        var checks = ws.Config.Sharing.ChecksFile;
        Directory.CreateDirectory(Path.GetDirectoryName(checks)!);
        File.WriteAllText(checks, "{}");
        return new FileStream(checks, FileMode.Open, FileAccess.Read, FileShare.None);
    }

    private void WriteSummary()
    {
        Workspace.Write(Path.Combine(ws.Work, "meetings", "weekly-sync", "2026-11-12.md"), Workspace.Transcript);
        Workspace.Write(Path.Combine(ws.Work, "meetings", "weekly-sync", "summaries", "2026-11-12.md"), Finalised);
    }

    [Fact]
    public void A_record_held_open_just_after_waking_is_tried_again_quietly_and_the_pass_goes_through()
    {
        WriteSummary();
        var held = HoldChecksFile();
        Assert.Equal(0, CheckShares(utc.AddMinutes(-1), onWait: held.Dispose));
        Assert.Equal([TimeSpan.FromSeconds(15)], waits);
        Assert.Contains("settle: held, not notified: check-shares failed", Log);
        Assert.Contains("settle: check-shares worked on try 2", Log);
        Assert.DoesNotContain("check-shares FAILED", Log);
        Assert.DoesNotContain(ws.Notified, n => n.Title == "Checking summaries to share failed");
        // The pass itself ran: the summary was looked at (its meeting isn't in this fake calendar, so it's held for you).
        Assert.Contains(ws.Notified, n => n.Title == "A meeting's attendee version needs you");
        Assert.True(File.Exists(ws.Config.Sharing.ChecksFile));
        Assert.Contains("since", JsonNode.Parse(File.ReadAllText(ws.Config.Sharing.ChecksFile))!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public void Still_held_after_the_window_is_notified_with_when_it_started_and_outside_it_at_once()
    {
        WriteSummary();
        using (HoldChecksFile())
        {
            Assert.Equal(1, CheckShares(utc.AddMinutes(-1)));
            Assert.True(utc >= new DateTime(2026, 11, 12, 9, 34, 0, DateTimeKind.Utc), "kept trying until the window had passed");
            Assert.Contains("check-shares FAILED: IOException: ", Log);
            Assert.Contains("(also failing since", Log);
            var (title, lines) = Assert.Single(ws.Notified);
            Assert.Equal("Checking summaries to share failed", title);
            Assert.Contains("(also failing since", lines[0]);

            waits.Clear();
            ws.Notified.Clear();
            Assert.Equal(1, CheckShares(utc.AddMinutes(-20)));
            Assert.Empty(waits);
            Assert.Single(ws.Notified);
        }
    }

    [Fact]
    public void Settle_minutes_out_of_range_is_a_settings_error()
    {
        var text = File.ReadAllText(Path.Combine(ws.Dir, "config.toml"));
        File.WriteAllText(Path.Combine(ws.Dir, "config.toml"), "settle_minutes = 61\n" + text);
        var error = Assert.Throws<ConfigError>(() => Config.Load(Path.Combine(ws.Dir, "config.toml")));
        Assert.Contains("settle_minutes should be a whole number of minutes from 0 to 60", error.Message);
        Settling.Window = TimeSpan.FromMinutes(Settling.DefaultMinutes);
    }
}
