// meeting-summaries-background.exe: no window, ever. What a hook (teams-transcripts' after_run, doc-filer's) and the
// autostart task run; a hook's stdin still works. The queue runner it starts is itself (SummariesHost.BackgroundExe).
using MeetingSummaries;

return Cli.Run(args, new SummariesHost { Out = TextWriter.Null, Err = TextWriter.Null });
