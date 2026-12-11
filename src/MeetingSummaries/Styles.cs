using BackgroundTools.Tiers;
using PyCompat;

namespace MeetingSummaries;

/// <summary>The style files (style, share_style) in their tiers, with background-tools-lib's Tiers (1.12.0):
/// <c>X.kit.md</c> (a kit's base), any <c>X.&lt;org&gt;.md</c> (an organisation's layer), then <c>X.md</c> (the owner's,
/// which wins). The owner's file may be missing when another tier exists; a name with no tier at all is a settings
/// error. Each tier is read as the tool always read the owner's file, so one tier alone gives exactly the text it did
/// before tiers.</summary>
public static class Styles
{
    /// <summary>The tiers of a style file, read, in reading order; null when neither it nor any tier of it exists.</summary>
    public static IReadOnlyList<Tier>? Find(string path)
    {
        var found = Tiers.Find(path);
        return found.Count == 0 ? null : found.Select(t => new Tier(t.Who, t.Path, PyStr.ReadText(t.Path))).ToList();
    }

    /// <summary>The tiers as one text: one tier's text unchanged; more than one under Tiers' headings (Tiers.Compose).</summary>
    public static string Text(IReadOnlyList<Tier> tiers) => Tiers.Compose(tiers);

    /// <summary>The style block for a prompt. lead is the line that introduces it ("House rules"),
    /// owned is how one tier is introduced when it is all there is (as before tiers). One tier: "\n{owned}. Where they
    /// differ from the above, they win:\n\n{text}\n", as before tiers. More than one: the same lead, saying the tiers
    /// come lowest precedence first, then Tiers' headings, whose owner's heading says the owner's win.</summary>
    public static string Block(string owned, string lead, string text, bool tiered)
    {
        var body = PyStr.Strip(text);
        return tiered
            ? $"\n{lead}, in tiers, lowest precedence first. Where they differ from the above, they win; within them, the later wins:\n\n{body}\n"
            : $"\n{owned}. Where they differ from the above, they win:\n\n{body}\n";
    }
}
