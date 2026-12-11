using BackgroundTools.Tiers;

namespace MeetingSummaries.Tests;

/// <summary>1.12.0: style and share_style in their tiers (X.kit.md, any X.&lt;org&gt;.md, X.md), with background-tools-lib's
/// Tiers. One tier reads exactly as before tiers (the goldens are 1.11.0's prompts); more than one is composed under
/// Tiers' headings inside the existing wrapper. Made-up rules only.</summary>
public sealed class TiersTests : IDisposable
{
    private const string Summary = "meetings/alex/summaries/2026-11-06.md";
    private const string Transcript = "meetings/alex/2026-11-06.md";

    // The texts the goldens were captured with, from 1.11.0.
    private const string StyleText = "\n- British English.\n- **No em dashes.** Commas instead.  \n\n";
    private const string ShareText = "# Share style\n\n- Leave out names of people who weren't there.\n";

    private readonly Workspace ws = new();

    public void Dispose() => ws.Dispose();

    private string Style(string name = "style.md") => Path.Combine(ws.Dir, name);

    private Config Load(bool share = true)
    {
        if (share)
            File.AppendAllText(Path.Combine(ws.Dir, "config.toml"), "share_style = \"share-style.md\"\n");
        return Config.Load(Path.Combine(ws.Dir, "config.toml"));
    }

    private static string Golden(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", name)).Replace("\r\n", "\n");

    private static string SummaryPrompt(Config config) => Prompt.Build(config, [Transcript], "meetings/alex/summaries/");

    private static string SharePrompt(Config config) => Shareable.Prompt(config, Summary, [Transcript]);

    [Fact]
    public void One_owner_tier_gives_exactly_the_prompts_it_did_before_tiers()
    {
        Workspace.Write(Style(), StyleText);
        Workspace.Write(Style("share-style.md"), ShareText);
        var config = Load();
        Assert.False(config.StyleTiered);
        Assert.Equal(Golden("summary-prompt-one-tier.txt"), SummaryPrompt(config));
        Assert.Equal(Golden("share-prompt-one-tier.txt"), SharePrompt(config));
    }

    [Fact]
    public void A_base_alone_stands_in_for_a_missing_owner_file_exactly_as_the_owner_file_would()
    {
        Workspace.Write(Style("style.kit.md"), StyleText);
        File.Delete(Style());
        Workspace.Write(Style("share-style.kit.md"), ShareText);
        var config = Load();
        Assert.False(config.StyleTiered);
        Assert.Equal(Golden("summary-prompt-one-tier.txt"), SummaryPrompt(config));
        Assert.Equal(Golden("share-prompt-one-tier.txt"), SharePrompt(config));
    }

    [Fact]
    public void No_tier_at_all_is_still_a_settings_error()
    {
        File.Delete(Style());
        Assert.Contains("style in ", Assert.Throws<ConfigError>(() => Load(share: false)).Message);
        Assert.Contains("names a file that isn't there", Assert.Throws<ConfigError>(() => Load(share: false)).Message);

        Workspace.Write(Style(), "- British English.");
        var error = Assert.Throws<ConfigError>(() => Load());
        Assert.Contains("share_style in ", error.Message);
        Assert.Contains("names a file that isn't there", error.Message);

        // A copy an update leaves beside the file is never a tier.
        File.Delete(Style());
        Workspace.Write(Style("style.md.new"), "- Not a tier.");
        Workspace.Write(Style("style.local.md"), "- Not a tier either.");
        Assert.Throws<ConfigError>(() => Load(share: false));
    }

    [Fact]
    public void Each_setting_finds_its_tiers_and_composes_them_kit_then_organisation_then_owner()
    {
        Workspace.Write(Style("style.kit.md"), "- Kit: plain English.\r\n");
        Workspace.Write(Style("style.zeta.md"), "- Zeta: the second layer.");
        Workspace.Write(Style("style.acme.md"), "- Acme: our product names.");
        Workspace.Write(Style(), "- Owner: no em dashes.");
        Workspace.Write(Style("share-style.kit.md"), "- Kit: TL;DR first.");
        Workspace.Write(Style("share-style.md"), "- Owner: never name the code names.");
        var config = Load();
        Assert.True(config.StyleTiered);

        var prompt = SummaryPrompt(config);
        var block = Between(prompt, "- Plain English, short sentences, bold for the point of each bullet.\n", "Output only");
        Assert.Equal(
            "\nHouse rules, in tiers, lowest precedence first. Where they differ from the above, they win; within them, the later wins:\n\n" +
            $"{Tiers.KitHeading}\n\n- Kit: plain English.\n\n" +
            $"{Tiers.LayerHeading}\n\n- Acme: our product names.\n\n" +
            $"{Tiers.LayerHeading}\n\n- Zeta: the second layer.\n\n" +
            $"{Tiers.OwnerHeading}\n\n- Owner: no em dashes.\n\n",
            block);
        Assert.DoesNotContain("House rules. Where they differ", prompt);   // framed once, not twice
        Assert.DoesNotContain("\r", prompt);

        var share = SharePrompt(config);
        Assert.Contains(
            "\nThe rules for what's shared, in tiers, lowest precedence first. Where they differ from the above, they win; within them, the later wins:\n\n" +
            $"{Tiers.KitHeading}\n\n- Kit: TL;DR first.\n\n{Tiers.OwnerHeading}\n\n- Owner: never name the code names.\n\nOutput only",
            share);
        Assert.DoesNotContain("The owner's rules for what's shared. Where", share);
    }

    [Fact]
    public void Share_style_is_read_in_its_tiers_when_the_shareable_version_is_drafted()
    {
        Workspace.Write(Style("share-style.md"), "- Owner: first.");
        var config = Load();
        Assert.Contains("The owner's rules for what's shared. Where they differ from the above, they win:\n\n- Owner: first.\n", SharePrompt(config));
        Workspace.Write(Style("share-style.kit.md"), "- Kit: added since.");
        var share = SharePrompt(config);
        Assert.True(share.IndexOf("- Kit: added since.", StringComparison.Ordinal) < share.IndexOf("- Owner: first.", StringComparison.Ordinal));
        Assert.Contains(Tiers.OwnerHeading, share);
    }

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"no {start}");
        from += start.Length;
        var to = text.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(to >= 0, $"no {end}");
        return text[from..to];
    }
}
