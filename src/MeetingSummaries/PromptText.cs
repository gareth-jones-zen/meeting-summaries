namespace MeetingSummaries;

// First generated from meeting-summaries 0.2.0's prompt.py (CORE and LEDGER); since 1.11.0 the shape defers to the
// template and house rules, and Actions carry the action test. Placeholders are filled in one pass, as str.format
// does, in Prompt.Build.
internal static class PromptText
{
    public const string Core = """
        Write a summary of this meeting from its transcript, as a draft for {owner} to review.

        Transcript: {paths}

        Read the whole transcript, in several Read calls if it's long; never summarise from part of it.
        {previous}{template}{context}Read anything else in this folder you need to make sense of what's said, but stay with what was said in this meeting.

        The shape:
        - Frontmatter: date, title (as in the transcript's first line, without any recording suffix), attendees,
          topics (lowercase keywords that searches will hit), duration, transcript: ../{name}, and status: draft.
        - Then "# [DRAFT] <title>", then a "## For review" section, then the headings the template and the house rules
          give; with neither: Purpose, Key points (with ### subheadings by topic), Decisions, Actions, Open
          questions, Transcript notes.
        - "## For review" is short bullets. It covers anything you deliberately left out and why, names or terms you
          couldn't resolve, and any statement whose speaker you're unsure of. If there's nothing, say so.
          Start every bullet with a label, and put all the [{owner}] bullets first:
          - **[{owner}]** for what only {owner} can answer: what they meant where their own words are garbled, their
            own plans or commitments, and calls that are theirs to make. Ask it as a question they can answer in a
            word or a line.
          - **[Noted]** for everything else: a reading you chose and recorded, a name you inferred, what you left out,
            an unresolved name nobody in the meeting could settle. The reviewer accepts these unless they look wrong,
            so don't dress a guess up as a question.
          A script adds a [Check] bullet on the quotes afterwards; don't write one yourself.
        {ledger}- Keep the numbers, and the names of systems, vendors and people. Record disagreements and who held which
          position. Quote short verbatim phrases in italics where they carry the point; a quotation must be the
          speaker's words, never a paraphrase in quotation marks.
        - An action is something a person in the meeting said they would do, or accepted when asked, in this meeting:
          name its owner and cite the timestamp. Not an action: an update on work already under way, a hope, a plan
          mentioned in passing, a diary fact, a lesson learnt, "we should" or "someone needs to" with no taker, an ask
          nobody accepted, or anything for someone who wasn't there. Keep the speaker's hedge, and give a date only if
          one was spoken.
        - Transcript notes list speech-to-text manglings and their likely correct form.
        - Plain English, short sentences, bold for the point of each bullet.
        {style}
        Output only the finished markdown file, starting with the opening "---" of the frontmatter. No preamble,
        no code fences, no commentary after it.
        """;

    public const string Ledger = """
        - Before writing any [{owner}] question, read {ledger}. Its Settled answers are {owner}'s own, so use them
          as fact and never ask them again. A question already under Open has been put to them: don't repeat it as
          [{owner}], but say in a [Noted] bullet that it's open in the ledger.

        """;
}
