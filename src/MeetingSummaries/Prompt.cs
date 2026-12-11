using System.Text.RegularExpressions;
using PyCompat;

namespace MeetingSummaries;

/// <summary>The drafting prompt: the tool's own rules, then the settings' house rules, which win where they differ.
/// The Python version's prompt until 1.11.0, which made earlier summaries context only, deferred the headings to the
/// template and house rules, and added the action test. The house rules come in tiers since 1.12.0 (Styles).</summary>
public static partial class Prompt
{
    [GeneratedRegex(@"\{(\w+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    // str.format with named fields, in one pass, so a value containing "{owner}" is left alone.
    private static string Format(string template, IReadOnlyDictionary<string, string> values) =>
        Placeholder().Replace(template.Replace("\r\n", "\n"), m => values[m.Groups[1].Value]);

    /// <summary>The prompt for a meeting: transcripts relative to the workspace (posix), and the folder of earlier
    /// summaries (relative, ending "/"), if there is one. needToKnow (1.13.0): the outbound guard's block of the
    /// owner's need-to-know terms (Gates.PromptBlock), after the house rules; empty with none.</summary>
    public static string Build(Config config, IReadOnlyList<string> transcripts, string? previousFolder, string needToKnow = "")
    {
        var names = transcripts.Select(p => p[(p.LastIndexOf('/') + 1)..]).ToList();
        var text = Format(PromptText.Core, new Dictionary<string, string>
        {
            ["owner"] = config.Owner,
            ["paths"] = string.Join(", ", transcripts),
            // Python formats a list here for a split meeting: "['x-part1.md', 'x-part2.md']".
            ["name"] = names.Count == 1 ? names[0] : "[" + string.Join(", ", names.Select(Py.ReprString)) + "]",
            ["previous"] = previousFolder is not null
                ? $"Also read the two most recent summaries in {previousFolder}, if any, for context (who's who, what's under way), not for format: they may predate the current template and house rules.\n"
                : "",
            ["template"] = config.TemplateFile is { } template
                ? $"Follow the template {config.Relative(template)} for the summary's shape.\n"
                : "",
            ["context"] = config.Context.Count > 0 ? $"Also read, for who people are: {string.Join(", ", config.Context)}.\n" : "",
            ["ledger"] = config.Ledger is { } ledger
                ? Format(PromptText.Ledger, new Dictionary<string, string> { ["owner"] = config.Owner, ["ledger"] = config.Relative(ledger) })
                : "",
            ["style"] = (config.Style.Length > 0 ? Styles.Block("House rules", "House rules", config.Style, config.StyleTiered) : "")
                        + (needToKnow.Length > 0 ? "\n" + needToKnow : ""),
        });
        if (transcripts.Count > 1)
            text += "\n\nThis meeting was split across recordings. Read every part; write one summary for the whole " +
                    "meeting, with transcript: [" + string.Join(", ", names.Select(n => $"../{n}")) + "] in the frontmatter.";
        return text;
    }
}
