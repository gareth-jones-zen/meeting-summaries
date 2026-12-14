# meeting-summaries

A draft summary of each meeting transcript, written by Claude Code for you to review: purpose,
key points, decisions, actions and open questions, with every quote checked against the
transcript, and the few questions only you can answer put first.

It pairs with [teams-transcripts](https://github.com/gareth-jones-zen/teams-transcripts): that
gets each transcript onto your disk when a meeting ends, and this turns it into something you
can search six months later.

```
meeting-summaries draft "Meetings/Alex catch-up 2026-11-06.md"
  Meetings/Alex catch-up 2026-11-06.md: draft written to Meetings/summaries/Alex catch-up 2026-11-06.md (14 turns)
```

## Install

Windows (x64). **Needs Claude Code installed and signed in** (`claude` on the PATH), on a plan that allows your
meetings' content; nothing else.

1. Download `meeting-summaries-<version>-win-x64.zip` from [Releases](https://github.com/gareth-jones-zen/meeting-summaries/releases).
2. Unzip it to a folder that will stay put, such as `%LOCALAPPDATA%\Programs\meeting-summaries`, and add that folder to your `PATH` (or run it from there).
3. Then:

```
meeting-summaries config         # create the settings file and say where it is
meeting-summaries autostart on   # only without claude-headless: drafts held up by Claude's usage limit carry on by themselves
```

`autostart on` registers the seat's queue task, `claude-headless run-queue`, so it's **only needed when claude-headless
isn't installed**. The right-hand kit installs claude-headless, whose own `autostart on` registers that task, so for a
kit user it's already on: run here, it says "Autostart is already on: 'claude-headless run-queue' runs the whole
queue, from ..." and exits 0 (any queue runner works every tool's jobs), and `autostart off` says to turn it off in
claude-headless instead.

It holds two programs: `meeting-summaries.exe`, for a console, and `meeting-summaries-background.exe`, the same
program with no window, for hooks and the scheduled task. It runs Claude Code headless, copes with the usage limit
by queueing drafts until it resets, and notifies you only when something needs you.

**To draft every new transcript automatically**, point teams-transcripts' `after_run` at the hook:

```toml
after_run = ["meeting-summaries", "hook"]
```

## Sharing settings with other tools: `base`

Several tools built on the shared library can keep their common settings in one file, named at the top of each
tool's settings with `base = "base-config.toml"` (relative to the settings file). Then:

- **the base's `[paths]` are variables for this tool's paths**: `ROOT = "%LOCALAPPDATA%/tools"` there lets this file
  say `log_file = "%ROOT%/meeting-summaries.log"`. They're looked up before the environment;
- **its other settings that this tool knows and doesn't set itself are used** (such as `model` or `owner`). This
  file's own value always wins. A base's `login_hint`, `tenant` and `msal_cache` are used to read the calendar when
  `[[share]]` rules post to meetings' chats (1.5.0; with no rule it signs in to nothing); `time_zone` is left out;
- **a `[review]` or `[git]` in the base applies only if this file has that section too** (even empty), and its keys
  fill in the ones this file leaves out: a shared queue `file` and `lock`, with `source` set here; a shared `repo`,
  `push` and `trailers`.

The loader is background-tools-lib's `PyCompat.BaseSettings`. A missing or unreadable base is a settings error.

## Settings

`%APPDATA%\meeting-summaries\config.toml` by default (`--config` or `MEETING_SUMMARIES_CONFIG`).

```toml
base = "base-config.toml"            # optional: settings shared with other tools
workspace = "~/Documents/Meetings"   # where your transcripts are; Claude reads here, and only reads
owner = "Alex"                       # the label on the questions only you can answer
model = "opus"
template = "templates/summary.md"    # optional: your summary's shape
style = "summary-style.md"           # optional: your house rules (beside this file; in tiers, see below)
context = ["people.md"]              # optional: files that say who people are
ledger = "review-ledger.md"          # optional: see below
include = ["**"]                     # which transcripts the hook drafts
exclude = ["**/one-to-ones/**"]      # and which it never does
after_draft = ["powershell", "-File", "x.ps1"]   # optional: run after each draft, with a JSON report on stdin
settle_minutes = 5                   # optional (1.8.0; usually from the base): check-shares' quiet retries after a wake
pause_file = "%EA_LOCAL%/pause.json" # optional (1.13.0; usually from the base): the pause every post checks first
journal_file = "%EA_LOCAL%/journal.jsonl"   # optional (1.13.0; usually from the base): where an override by hand is recorded

[review]                             # optional: note each draft in a review queue (see below)
file = "%LOCALAPPDATA%/my-tools/review.json"
source = "transcripts"

[git]                                # optional (1.9.0): commit each version drafted to share (see "Kept and committed")
repo = "."                           # the repository's top (relative to this file); push = true, trailers, commit = false
```

**`style` is where your own rules go**: what stays out of a summary (health, family, small talk),
how to spell people's names, which labels you use. They're added to the tool's own rules and win
where they differ. **The headings come from `template` and `style`** (since 1.11.0): the tool's own list
(Purpose, Key points, Decisions, Actions, Open questions, Transcript notes) is used only when neither gives one.

**`style` and `share_style` come in tiers.** Beside `summary-style.md` the tool also reads `summary-style.kit.md` (a
kit's base, replaced when the kit updates) and any `summary-style.<org>.md` (an organisation's layer, such as
`summary-style.acme.md`), in that order, then your own `summary-style.md` last; `share_style` the same. Your file may be
missing when a base exists; a name with no file and no tier at all is a settings error. **With one file, the prompt
carries it exactly as written.** With more than one, they go in the same place, introduced as coming in tiers, lowest
precedence first, each under a fixed heading (`## The kit's base rules`, `## The organisation's rules`, then `## The
owner's rules: where they differ from anything above, these win. ...`), so yours win over the base's and the
organisation's, and all of them over the tool's own. Copies beside a file (`.new`, `.local`, `.old`, `.bak`,
`.pre-tiers`, `summary-style.md.new`) are never tiers. The reader is background-tools-lib's `Tiers`; `share_style` is
read each time a shareable version is drafted, so a tier added later is picked up without a restart.

## What a draft looks like, and why

```
---
date: 2026-11-06
title: Alex catch-up
attendees: [...]
topics: [rollout, budget]
transcript: ../Alex catch-up 2026-11-06.md
status: draft
---

# [DRAFT] Alex catch-up

## For review
- **[Alex]** Did you mean Monday the 9th?
- **[Check] 1 of 23 quotes to verify against the transcript.** ...
- **[Noted]** "Sam" taken to be Sam Jones.

## Purpose / Key points / Decisions / Actions / Open questions / Transcript notes
```

These came from reviewing the first hundred or so drafts:

- **"For review" is labelled, so you answer only what needs you.** In a batch of 13 drafts there
  were about 100 review items, and only 8 needed the owner. **[owner]** questions come first;
  **[Noted]** items are readings the draft chose, accepted unless they look wrong.
- **An action is a commitment** (1.11.0): something a person in the meeting said they would do, or
  accepted when asked, in that meeting, with its owner and timestamp. A review of one owner's posted
  summaries found only about a third of their actions were: updates, hopes, plans in passing, diary
  facts, lessons, "we should" with no taker, unaccepted asks and asks of people who weren't there had
  become actions. Those aren't actions; the speaker's hedge is kept, and a date given only if one was
  spoken. Your `style` can say where the rest goes.
- **Earlier summaries are context, not a model** (1.11.0). The draft reads the two most recent in
  the meeting's folder for who's who and what's under way, never for format: reading them "for format"
  made old habits copy themselves forward after the rules changed.
- **Every quote is checked against the transcript** (`meeting-summaries check` runs the same check
  on any summary). About 750 quotes in that batch; 4 didn't say what the transcript says. One had an
  added "not", which reads fine and inverts the meaning, so **a negation the transcript doesn't have
  is always flagged.**
- **Questions are asked once.** With a `ledger` (a markdown file with `## Open` and `## Settled`
  headings), each draft's questions go under Open, and drafts treat your Settled answers as fact.
  A test draft once asked for a leave date given an hour earlier.
- **Instructions dictated to your assistant are put to you first.** If you say "Claude, add an item to
  my one-to-one with Sam…" in a meeting, you'll assume it was picked up. Speech-to-text mangles both the
  name (Clark, Cloud, Clyde) and the verb ("Claude had a note", "Claude, I did items in my one to one"),
  so the sweep is deliberately wide: the name plus an action word or a destination (one-to-one, inbox,
  notes, prep, waiting, chase). Every candidate line goes in a **[owner] Dictated instructions?** bullet for you to judge.
  Set `dictation` to the names you use and their manglings, or `[]` to turn it off;
  `meeting-summaries dictation <transcript>` runs it alone.
- **Claude only reads.** It runs headless in your workspace with Read, Grep and Glob, and no
  connectors; the tool writes the file. **A finalised summary is never overwritten**, and a draft
  only when a later part of its meeting arrives (below).
- **A meeting split across recordings is one meeting:** `x-part1.md` and `x-part2.md` get one
  summary, `summaries/x.md`, from every part. **An unsuffixed `x.md` is part 1** when `x-part2.md`
  (or later) is beside it and `x-part1.md` isn't: a first recording fetched before a second
  existed (a short false start, say, then the real meeting recorded separately).
- **A part that arrives after its meeting's summary was drafted** (one the summary's `transcript:`
  field doesn't list) is handled by the summary's state:
  - **still a draft** (`status: draft`): redrafted from every part, replacing the draft. Its
    `shared:` entries (and the line's comment) are kept, and posts recorded in `share_state` are
    carried in as for any draft. The log says `redrafted from all parts: a later part arrived
    (x-part2.md)`, and the new part's review-queue item gets `summary_redrafted` as well as
    `summary_draft`. A redraft held up by the usage limit is queued and redrafts when it runs.
  - **finalised**: left alone. The part is raised as a **`summary/later-part`** item (below);
    nothing is drafted.
  - A summary that already lists the part is left alone.
- **The usage limit doesn't lose drafts.** They're queued with the reset time and notified once;
  the queue task (claude-headless's `autostart on`, or this tool's when claude-headless isn't installed)
  works through the queue every 15 minutes, and so does the hook whenever a new transcript arrives.

## Review queue: `[review]`

If something else (a transcript tool's hook, say) puts each new transcript in a **review queue**, with its path,
`[review]` notes each draft against it: once a draft is written, every item under `source` whose `path` is one of the
draft's transcripts (relative to the workspace, with forward slashes) gets `summary_draft`, the draft's path. So
whatever reads the queue at the start of your day can say which transcripts have a draft waiting. It's
[background-tools-lib](https://github.com/gareth-jones-zen/background-tools-lib)'s `ReviewQueue` (one JSON file, written
under a lock between processes and replaced atomically), so the tools share the file.

- A transcript with no item is no error, and nothing is added. A draft written with `--out` isn't noted.
- **A redraft** (a later part arrived while the summary was a draft) also gives the new part's item
  `summary_redrafted`, a line saying the summary was redrafted from all parts and the earlier draft replaced.

### A part after the summary was finalised: `summary/later-part`

When a part of a meeting arrives after its summary was finalised, the summary isn't touched and nothing is drafted.
Instead an item of type `summary/later-part` is added under `source`, once per part and summary:

| Field | |
|---|---|
| `path` | the new part (`meetings/weekly-sync/2026-12-08-part2.md`) |
| `summary` | the finalised summary (`meetings/weekly-sync/summaries/2026-12-08.md`) |
| `title` | "Weekly sync 2026-12-08: part 2 arrived after the summary was finalised" (the summary's `title:` and `date:`) |
| `arrived` | when it was raised |

**What to do with it:** read the new part. If it adds nothing (a false start, a few minutes after the end), close
the item. If it holds the meeting, or more of it, either add what it says to the summary by hand and list the part in
its `transcript:` field, or put `status: draft` back in the summary's frontmatter and run
`meeting-summaries draft <the new part>`: it's redrafted from every part, keeping its `shared:` line, for you to
finalise again (anything you changed by hand in it is replaced, so note it first). With no `[review]`, it's a
notification instead.

### The hook can raise the items itself (1.4.0)

The hook can also be what puts each new transcript in the queue, so nothing else needs to. Point doc-filer's (or any
tool's) after-run report at it, and say which files to raise:

```toml
raise_transcripts = ["meetings/*.md", "team/*.md"]   # raised as "transcript" items: swept for dictation, and whether a draft is wanted
hook_drafts = true                                    # false: raise them, but queue no drafts

[[raise]]                                             # these instead, as items of their own (first match wins)
match = "*/performance-reviews/????-??-review-form.md"
type = "review-paperwork"
[[raise]]
match = "*/performance-reviews/????-??-review-transcript*.md"
type = "review-transcript"
sweep = true                                          # swept for dictation too
note = "If the review goes on in another session, refresh its prep from this part first."
```

Each item has `arrived`, `path` (relative to the workspace), `summary_needed` (the hook drafts it), `dictation`
(`[{line, text}]`, the candidate lines) and `title`, plus `note` from its rule. Globs are fnmatch's: `*` matches
across folders. The hook is meant for a report of what's new or changed (doc-filer reports a file only when its
content changed); given the same file twice, it raises it twice. Raising needs `[review]`.
- It happens before `after_draft`; the two are independent. If the queue can't be written, the log says why and the
  draft is kept. The log has only a count.

## Posting a meeting's transcript and summary to its chat: `[[share]]` (1.5.0)

Attendees who aren't a meeting's organiser can't download its transcript, and what most of them want is what was
agreed and who's doing what. So an opted-in meeting gets two posts in its own Teams chat, each independent of the
other, through [teams-post](https://github.com/gareth-jones-zen/teams-post) (0.5.0 or later):

| | Transcript | Summary |
|---|---|---|
| **When** | As soon as the hook is given it (minutes after the meeting) | When you run `share summary` on the finalised summary |
| **What** | The transcript file, attached, with one line: "Transcript of *meeting*, *date*: speech-to-text, so names and terms may be wrong" | The attendee version: Purpose, Decisions, Actions and Open questions (Key points only if the rule says), copied from the summary, never rewritten, so any other section (a "Raised, not committed" or "After the meeting" for your own tracking) stays out, and a gist for the room belongs in Purpose; then "Summary of *meeting*, *date*, by *share_name*'s assistant, checked by *share_name*." |
| **Who says yes** | The rule: it posts without asking | You, each time: a preview, then `--yes` |

**Nothing is posted unless a rule opts the meeting in, or you ask** (`share transcript`, below). With no `[[share]]`
rule and no ask, nothing happens, and nothing signs in.

```toml
teams_post = ['%LOCALAPPDATA%/Programs/teams-post/teams-post.exe', '--config', 'teams-post.toml']   # run from this file's folder
never_terms = ['\bproject\s+x\b']     # regular expressions (case ignored): anything containing one is never posted (superseded by the outbound guard's terms, below)
org_domains = ["example.com"]         # an attendee at any other domain is external; also the outbound guard's inside
share_name = "Alex"                   # the summary's footer (default: owner)
share_state = "..."                   # optional: what was posted (default %LOCALAPPDATA%\meeting-summaries\shared.json)
share_folder = "..."                  # optional: transcripts' and shareable versions' messages (default %LOCALAPPDATA%\meeting-summaries\share)
graph_scopes = ["Calendars.Read", "Chat.Read"]   # what the calendar is read with (the defaults); a base gives the sign-in

[[share]]
series = '^weekly-sync$'              # the folder the transcript is filed in; or title = '...' (the meeting's title); or both
organiser = 'alex'                    # optional: the organiser's name or email must match too
transcript = true                     # post the transcript when the hook is given it (1.7.0: "off", "ask" or "auto", below)
summary = true                        # `share summary` may post the summary
key_points = false                    # the attendee version includes Key points (default false)
file = "markdown"                     # the transcript as filed; or "docx", a .docx of the same name beside it
external = false                      # a meeting with anyone outside org_domains is held back unless true
why = "The team asked for a record of the weekly sync."   # required
```

The first rule that names the meeting (and its organiser, if it says) applies. A rule can name any meeting, yours or
someone else's: if someone else organises it, say so in its `why`, since a posted copy goes round who they let download
the transcript.

**Which meeting, and its chat.** The transcript's first line is the recording's name as Teams writes it
(`**Weekly sync-20261112_090017UTC-Meeting Recording**`): the title and when the recording started. The calendar event
with that subject (letters and digits compared, as Teams drops some punctuation) whose time contains that start gives
the organiser, the attendees (rooms left out) and the join link, whose "meetup-join" form carries the chat's id; a short
`teams.microsoft.com/meet/...` link is matched against your meeting chats' join links instead. It only reads: Graph
`GET /me/calendarView` (**Calendars.Read**) and, for a short link, `GET /me/chats` (**Chat.Read**), delegated, on the
sign-in the settings (or the base) name. The post itself is teams-post's: **ChatMessage.Send**, **Chat.Read**,
**User.Read**, and **Files.ReadWrite** for the transcript's attachment.

### Hard stops

Whatever a rule says, a post is held back when:

- **it's a 1:1**: two people in the calendar event, or a title such as "1-2-1", "1:1" or "one to one";
- **the transcript or summary is under `team/` or `me/`** (where the right-hand kit keeps personnel records);
- **a `never_terms` pattern matches** the transcript, or the summary or its attendee version;
- for the summary: **its `data-sensitivity:` line keeps it out of chats, broadcasts or pre-reads, or names
  `need-to-know`** (as a draft's does when the meeting named a need-to-know term), it's **still a draft** (`status:
  draft` or `[DRAFT]`), or it **still has `[owner]` questions**;
- **someone invited is external** (an email outside `org_domains`, or `org_domains` not set), unless `external = true`;
- **the meeting isn't in the calendar**, or **its chat can't be found**;
- for the transcript: **teams-post can't attach it** because the sign-in doesn't hold Files.ReadWrite (its exit 3).

Then the write door's own two checks, the pause and the outbound guard (below), on what's about to go.

A transcript the hook holds is raised as a **`share/ask`** item with its reasons (1.7.0; **`share/held`** before it) in `[review]`'s queue (`path`, `title`, `kind`, `reasons`); with
no queue, a notification. A never_terms match is named by its index, never by the term. If teams-post fails for any
other reason, it's a **`share/failed`** item and a notification. A held summary is said there and then.

### The record: never twice

- **Each post is recorded** in `share_state` (transcript, kind, chat, time), and **as a `shared:` line in the summary's
  frontmatter**: `shared: [transcript 2026-11-12 09:42, summary 2026-11-12 16:05]`. A transcript posted before its
  summary exists is carried into the draft when it's written. **A meeting recorded in parts** (`x-part1.md`,
  `x-part2.md`) has one summary, so its entries say which part went: `transcript part2 2026-11-12 10:15` (1.6.1). An
  unsuffixed first part (`x.md` beside `x-part2.md`) was posted as plain `transcript <time>`, so on such a meeting a
  plain entry is part 1's. A trailing comment on the line (`]   # posted by hand`) is allowed and kept.
- **Someone a file couldn't be shared with is said and recorded** (1.8.4). teams-post (0.8.0) leaves a chat member
  whose account wasn't found (a leaver) out of an attachment's sharing and says "not shared with: Lee Leaver (account
  not found)"; meeting-summaries passes that on for a transcript (the hook's post and `share transcript`) and a
  shareable version: in its output and log, in `share_state` (`not_shared_with`), and on the `shared:` entry, as
  `transcript 2026-11-12 09:42 (not shared with: Lee Leaver (account not found))`.
- **A transcript is posted once**: the state says it was. **A summary is posted once**: its frontmatter says it was,
  and `share summary` says how to correct it instead (`teams-post edit` on its message file: the attendee version in
  `shareable_folder`, or in `share_folder` for one posted before 1.9.0).
  teams-post also refuses a file twice in a chat.

```
meeting-summaries share summary meetings/weekly-sync/summaries/2026-11-12.md          # checks, then teams-post's preview
meeting-summaries share summary meetings/weekly-sync/summaries/2026-11-12.md --yes    # posts it, and records it
```

Exit codes: 0 previewed, posted, or not opted in (it says "Not opted in"); 1 held back by a hard stop, already posted,
or teams-post refused; 2 settings or arguments, or held at the write door (paused, or the outbound guard): nothing sent;
otherwise teams-post's own. teams-post runs from this settings file's folder with its
input closed, so it never opens a browser to sign in.

### A transcript on request: `share transcript` (1.6.0)

`share transcript <transcript>` posts one transcript to its meeting's chat because you ask, whether or not a rule opts
the meeting in, and however long ago it was filed. **The command is the yes**, so:

- **a rule that names the meeting gives its settings** (`file`, `external`); one with `transcript = false` doesn't stop
  it, and the preview says so;
- **with no rule**, the transcript goes as filed (`file = "markdown"`) and external attendees hold it back;
  **`--external`** allows them (and shares the file with them).

Everything else is the hook's: the meeting and its chat found the same way, **the same hard stops** (team/ or me/, a
1:1, never_terms, external attendees, not in the calendar, no chat, no Files.ReadWrite), the same one-line message and
attachment name, the same record. **It's never posted twice:** it refuses if `share_state` records the transcript
posted, or if its summary's `shared:` line has a transcript entry (which is how a post made by hand can be recorded),
and says which. **For a part, only that part's entry stops it** (`transcript part2 ...`); a plain `transcript <time>`
entry on a split meeting's summary doesn't say which part went, so it refuses and says so: `share_state` is the record
per part, so look in the chat, and if the part isn't there, make the entry say which part went. Where the first part
is an unsuffixed `x.md`, a plain entry is that part's: it stops `x.md` and not `x-part2.md`. It needs `teams_post`,
even with no rule.

```
meeting-summaries share transcript meetings/ad-hoc/2026-11-27.md          # checks, then teams-post's preview
meeting-summaries share transcript meetings/ad-hoc/2026-11-27.md --yes    # posts it, and records it
```

```
On request: no [[share]] rule names this meeting, so the transcript goes as filed.
The message is <share_folder>/ad-hoc-2026-11-27-transcript.md; the file attached is <workspace>/meetings/ad-hoc/2026-11-27.md.

<teams-post's preview: the chat, its members, who the file is shared with, the message>
Previewed: nothing sent. With --yes it's posted and recorded.
```

With `--yes`, teams-post's report is followed by `Recorded in share_state and in <summary>: shared: transcript <time>`
(or, with no summary yet, that the draft will carry it in). **A hold is said there and then** (`Held back, not
posted`, a line per reason), with nothing raised in the queue and no notification. **If teams-post fails after
`--yes`, the post may have gone**: it says so, and nothing is retried or recorded, so look in the chat first.

Exit codes: 0 previewed or posted; 1 held back by a hard stop, already posted, or teams-post refused or failed (after
`--yes`, the post may have gone); 2 settings or arguments, or held at the write door: nothing sent; otherwise
teams-post's own.

## Off, ask or auto; the 15-minute check; shareable versions (1.7.0)

Each kind of post a `[[share]]` rule makes is now set to one of three modes:

| | `"off"` (the default) | `"ask"` | `"auto"` |
|---|---|---|---|
| **`transcript`** | never by itself | the hook raises a `share/ask` item with the preview; posted on your OK | posted as it's filed (as 1.5.0) |
| **`summary`** (the attendee version) | never | raised as a `share/ask` item with the preview once the summary is finalised | posted once it's finalised |
| **`shareable`** (rewritten for people who weren't there) | never | drafted once the summary is finalised, raised as a `share/shareable-draft` item for review | drafted, then posted if the checks pass |

**Settings from before 1.7.0 read as they did:** `transcript = true` is `"auto"`, `summary = true` is `"ask"`, `false`
is `"off"`. Nothing changes until you change a value.

```toml
pdf = ['%LOCALAPPDATA%/Programs/doc-filer/doc-filer.exe', 'pdf']   # markdown to PDF, for the shareable version's PDF
share_style = "share-style.md"         # your rules for what a shareable version keeps and leaves out (beside this file; in tiers, as style)
shareable_folder = "comms/shares"      # where shareable and attendee versions go, mirroring each summary's path (the default)
shareable_message = "Hi all, a summary of {title} ({day}), with a TL;DR at the top; PDF and Markdown attached."   # the default

[[share]]
series = '^weekly-sync$'
transcript = "auto"
summary = "ask"
shareable = "ask"
shareable_to = ["meeting", "leadership"]   # "meeting" = its own chat; other names = teams-post targets; [] = make it, post it nowhere
shareable_copy_to = "%SOMEWHERE%/meetings" # optional: also copied here (a folder another store reads), on the same OK
shareable_message = "..."                  # optional: this rule's own message
since = 2026-12-01                         # optional: only meetings on or after this date are picked up
why = "..."
```

**One version per chat.** Where a rule sends the shareable version to the meeting's own chat, the attendee version
doesn't go there too, whatever the modes: `share summary` says so, and the check doesn't raise it.

### The 15-minute check: `check-shares`

`meeting-summaries check-shares` looks at every summary (files in a `summaries` folder; not under `team/`, `me/`, a
hidden folder or `shareable_folder`; OneDrive's online-only files left alone, so it never starts a download) that is
**finalised** (no `status: draft`, no `[DRAFT]`, no owner questions), **of a meeting on or after the rule's `since`**,
with nothing recorded for that kind, however it was finalised (a session, by hand). For each:

- **the attendee version:** `"ask"` raises a `share/ask` item with `preview`, `message` (the file it will post: edit it
  there and the post goes as you left it) and `command`; `"auto"` posts it and records it;
- **the shareable version:** its draft is queued as a job on the seat's queue (`shareable <summary> --raise`), so the
  usage limit only delays it; the item comes when it's drafted.

**`since`:** a rule's own, or, without one, the day the check first saw that kind switched on (kept in the check's
state), so switching a rule on doesn't raise every past meeting. The meeting's date is the recording's, else the
summary's `date:`, else the date its file name starts with.

**A hard stop on an `"auto"` post** (any of the ones below) **becomes a `share/ask` item with the reasons**, never a
silent skip; the transcript the hook holds back is raised the same way (it was `share/held` before 1.7.0). If the
calendar can't be read, the summary is tried again on the next pass. Each summary and kind is dealt with once (the
state file, `share_state` with `-checks` added, records what was done).

It runs from a task of its own, every 15 minutes, at logon and two minutes after an unlock:

```
meeting-summaries check-shares autostart on     # task "meeting-summaries check-shares" (off, status)
```

When Task Scheduler refuses the change (busy, or the task belongs to another copy), it says why on one line, adding
"Run `check-shares autostart on` again in a minute." where trying again may help, and exits 1 (1.8.2; before, a stack
trace). The same goes for `autostart`.

With no rule set to `"ask"` or `"auto"` for a summary kind, it reads nothing and signs in to nothing.

**Just after a wake or logon (1.8.0), a pass that fails on a file another program has open, the network or the
sign-in is tried again quietly** (background-tools-lib's Settle): after 15 seconds, then every 30, until it works or
`settle_minutes` (top level, usually from the base file; 0 to 60, default 5, 0 off) have passed. Each held try is one
log line (`settle: held, not notified: ...`); only a failure still there afterwards is notified ("Checking summaries to
share failed"), with when it started ("also failing since 08:44, just after waking"). At any other time a failure is
notified at once, as before. Graph throttling (a 429, or a 503 with a Retry-After; every tool runs at once on a wake)
never gets that far (1.8.3): the calendar is only read, and a read that fails leaves the summary for the next pass,
unnotified. From 1.8.5 at most three Outlook requests are in flight at once across all the tools
(background-tools-lib's cap; Exchange allows about four per app per mailbox): the calendar view waits for a slot,
held for the call alone (a wait over 5 seconds is logged; after 2 minutes the call goes ahead anyway); the chats
aren't capped. Its record and `share_state` are replaced with a retry if another program has them open
for a moment, and a replace that still fails names the file.

### Drafting the shareable version: `shareable`

```
meeting-summaries shareable meetings/ad-hoc/summaries/2026-11-30-MCP.md            # now, on request
meeting-summaries shareable meetings/ad-hoc/summaries/2026-11-30-MCP.md --raise    # what the check queues
```

- **From the finalised summary** (refused while it's a draft or has owner questions, or under `team/` or `me/`), with
  `share_style`, `context` and the ledger's Settled answers; the transcript only to check quotes. Claude only reads, as
  for a summary.
- **Written to `shareable_folder` + the summary's path**: `# [DRAFT] <title>`, an italic line (the date, who was there
  with their roles), `## TL;DR` (about 100 words, keeping the summary's hedges and saying whose view a view is),
  `## Key points` (6 to 8 one-line bullets, the last "Next"), then `## In more detail` ("Where we landed", "Next steps"
  from the summary's Actions, "Open questions"). No frontmatter, owner questions, transcript notes, or "Raised, not
  committed" and "After the meeting" sections (the owner's own tracking; 1.11.0). **Never overwritten**: move it aside to draft again. With `[git]`, committed as drafted (1.9.0, below).
- **What it left out and why** (with the rule applied), the quote check, any `never_terms` match and what the outbound
  guard would hold go in the output and the item (`left_out`, `check`, `to`, `copy_to`, `command`), **never in the
  file**, with any need-to-know term redacted to its alias.
- **On `"auto"`**, a draft whose quotes all match and with no need-to-know term has `[DRAFT]` taken off and is posted;
  otherwise it's raised with the reasons.

### Posting it: `share shareable`

```
meeting-summaries share shareable <file>...                     # checks, makes the PDF, teams-post's preview per chat
meeting-summaries share shareable <file>... --yes               # posts, copies and records
    --to NAME          a chat instead of the rule's: "meeting", a teams-post target, or a chat id; again for more
    --message FILE     the message, instead of shareable_message
    --copy-to DIR      copy it there too, instead of shareable_copy_to
    --external         allow a meeting with external attendees (as share transcript's)
    --allow-term ALIAS, --allow ID   with --yes: post despite one outbound guard finding (see "The pause and the outbound guard")
```

- **Needs** [teams-post](https://github.com/gareth-jones-zen/teams-post) **0.6.0 or later** (several files a post) and doc-filer's `pdf` (the `pdf` setting).
- **Refused while `[DRAFT]` is in it**: take it off when you approve it.
- **The PDF** is made beside it with `pdf` (`<pdf command> <file> --output <file>.pdf`). If it can't be made, nothing is
  posted: the pair goes together or not at all.
- **One teams-post call per chat**: the message, then the PDF and the Markdown attached as `<Title> - summary.pdf` and
  `<Title> - summary.md`. A target's chat comes from teams-post's own settings (`[target.<name>] chat`, from the
  `--config` in `teams_post`). **A chat that can't be found is held with the reason; the others go.** A teams-post
  failure after `--yes` may have gone: it's said, and not retried or recorded.
- **Several summaries in one post** (up to five: ten files): `share shareable a.md b.md --to leadership`, one message
  naming them all. "meeting" needs one file a post.
- **Hard stops**: a 1:1, `team/` or `me/`, a `never_terms` match in it or its summary, external attendees (unless the
  rule or `--external` allows them), the summary not finalised, the meeting not in the calendar. **The summary's
  `data-sensitivity:` line doesn't stop it**: it was written to be shared, and reviewed (or earned `"auto"`).
- **Then the write door, for every chat and the copy before anything goes**: held for any of them, nothing is posted or
  copied (exit 2). The PDF goes to teams-post with `--source <the markdown>`, so its guard reads the text the PDF was
  made from.
- **Recorded per chat and copy**, in `share_state` and the summary's `shared:` line:
  `shared: [transcript 2026-12-01 10:02, shareable meeting 2026-12-01 14:34, shareable leadership 2026-12-01 14:34, shareable copy 2026-12-01 14:34]`.
  **Never twice to the same chat**: a rerun posts only the missing ones.
- With `shareable_to = []` and no copy, it says the version is kept and posted nowhere.

### Kept and committed: the versions in the workspace (1.9.0)

Every version drafted for a chat, apart from a transcript's one line, is kept in the workspace, so you have a copy and
your edits can be read back:

- **The attendee version** is written to `shareable_folder` beside the summary's shareable version, named for the
  summary with `-attendee` added: `comms/shares/meetings/weekly-sync/summaries/2026-11-12-attendee.md`. That file is
  the message: the `share/ask` item's `message`, what `share summary` previews and posts (as you left it), and what
  `teams-post edit` corrects later. **It's never overwritten once it differs from what the tool wrote**: kept as you
  left it, and counted as edited. Unedited, it's rewritten if the summary changes before it's posted.
- **A version a hard stop holds isn't written there** (that folder means fit to share): its item names `share_folder`,
  as before.
- **With `[git]`, each attendee version and shareable draft is committed alone as it's written** ("Attendee version
  drafted: Weekly sync 2026-11-12", "Shareable version drafted: ..."; "Written automatically by meeting-summaries" and
  your trailers; pushed with `push = true`), so what you change before posting is the diff against that commit.
  Nothing else is swept in; posting commits nothing (the summary's `shared:` line is left for you). Without `[git]`,
  with `commit = false`, or in a folder that isn't a repository's top, nothing is committed. A repository a sync
  client (OneDrive) has rolled back is refused too (1.13.1, background-tools-lib's `SyncRollback`): the version is
  written but not committed, and the log says "git: not committing: ..."; repair it first (`right-hand repair-git`
  where the kit is installed).
- **Attendee versions from before 1.9.0** stay in `share_folder`: one already posted is still never posted again (the
  summary's `shared:` line says so) and is corrected there with `teams-post edit`; one raised and not posted yet is
  posted from there, as you left it.
- `check-shares` never takes these files for summaries: `shareable_folder` is left out of its search.

### Is it ready for "auto"? `share-stats`

Each post records whether you changed what was made before it went: for a shareable version, the file at drafting
against the file posted (the `[DRAFT]` marker doesn't count); for an attendee version or a transcript, whether you
edited the message the preview wrote. `share-stats` gives, per series and kind, the run of posts made without an edit
(newest first), with the last edit; posts that went by themselves and posts from before 1.7.0 aren't counted.

```
meeting-summaries share-stats [--json]
Posted without an edit, in a row (newest first), by series and kind: the evidence for "auto".
  weekly-sync  summary      4 in a row  (6 posts; last edit 2026-11-19 16:05)
```

**No rule moves to `"auto"` by itself**: that's your change, with the count as the evidence.

### The draft's header

A summary draft's frontmatter is repaired before it's written ([background-tools-lib](https://github.com/gareth-jones-zen/background-tools-lib)'s
`Frontmatter`): a line YAML can't read (a `: ` in a value, say) is quoted and the log says which; anything it can't fix
is put to the reviewer as a `[Noted]` bullet. The `shared:` line is written the same way, so an entry with a comma or
a colon in it is quoted.

## The pause and the outbound guard (1.13.0)

**Every post goes through one write door first**, right before teams-post is run (and before a shareable version is
copied to `shareable_copy_to`), after the hard stops: background-tools-lib's `WriteDoor`, which reads **the pause**,
then runs **the outbound guard** on the exact message and files about to go. Drafting, raising items, the review queue,
commits and the calendar reads carry on whatever either says.

| Post | Who | Paused (soft) | Paused hard, or the pause file won't read | The guard finds something |
|---|---|---|---|---|
| The hook's transcript post (`transcript = "auto"`) | unattended | held: a `share/ask` item with the reason, and the door's `pause/held` count | held, the same | held: a `share/ask` item naming each finding by alias or id |
| check-shares' attendee version (`summary = "auto"`) | unattended | the same; recorded as dealt with | the same | the same |
| A shareable version's post and copy on `"auto"` (`shareable ... --raise`) | unattended | held: its `share/shareable-draft` item says why | the same | the same |
| `share transcript`, `share summary`, `share shareable` | by hand | goes, saying "this goes because you ran it by hand" | refused: exit 2, nothing sent (`right-hand resume` first) | refused: exit 2, each finding masked with the flag that overrides it |

- **Held, raised, not replayed.** An unattended post the door holds becomes an item for you, never a silent skip, and
  check-shares records it as dealt with, so nothing is posted by itself when the pause ends: post it by hand from the
  item's `command`. **Something that arrived while paused is raised, never posted by itself, even after the pause has
  ended**: a transcript filed (its file's time) or a summary finalised (the summary's file time) inside a pause window
  (the pause file keeps 90 days of them).
- **"ask" items are checked by the guard as they're raised**, so an item says up front what would hold the post
  (`outbound guard: need-to-know code name A (body line 3)`) instead of offering a preview that can't go.
- **Overrides are by hand, per post, with `--yes`**: `--allow-term "code name A"` (a need-to-know term, by its alias)
  and `--allow <id>` (`secret-1`, `personnel-2`, `draft`, `unread:pack.pdf`, ...), each repeatable, on any of the three
  `share` commands. Each one is a journal line (`what = "override"`, `by = "hand"`, the finding's label, a SHA-256 of
  what was sent) and a log line. They're passed on to teams-post, which checks again. Settings can't hold one, and an
  unattended post never gets one.
- **What it reads:** the message as it will go (the attendee version's file as you left it; the transcript's one line;
  the shareable version's message), the transcript attached, the shareable version's PDF through its markdown, and the
  attendees' addresses for the guard's profile (inside `org_domains`: internal; anyone else, or a teams-post target
  whose members aren't known here: external).
- **teams-post is told who's posting**: an unattended post adds `--by auto` (so teams-post's own door holds it too); a
  post by hand passes your `--allow-term` and `--allow` on. teams-post's exit 2 (it held the post, nothing sent) is a
  `share/ask` item, not a `share/failed` one. **This needs a teams-post that takes `--by`, `--allow-term`, `--allow` and
  `--source`** (the version on the same write door).

**Settings.** `pause_file` (top level, usually from the base: `%EA_LOCAL%\pause.json`, which `right-hand pause`
writes; not set: never paused); `journal_file` (top level, usually from the base; not set: overrides are only logged);
`org_domains` (above). **The guard's tiers are read from the settings file's folder**: `outbound-guard-kit.toml` (the
kit's, required: without it every post is held; the right-hand kit puts it there, and outside the kit it's
background-tools-lib's `src/Outbound/outbound-guard-kit.toml`), any `outbound-guard-<org>.toml` (an organisation's layer), then
`outbound-guard.toml` (your own terms, aliases, heard forms and extra markers). A tier that's there but won't read holds
every post and stops drafting, saying which file, never what's in it.

**The drafting prompts get the need-to-know terms.** Both the summary's and the shareable version's prompt end their
rules with a short block from the guard's tiers: each term, how transcripts mis-hear it (`heard`), and its alias
(never its `patterns`), then one line for the use. A summary's draft writes `data-sensitivity: need-to-know (code name
A)`, by alias, when the meeting names one (and that line holds the attendee version), and flags a possible new
mis-hearing as a **[Noted]** bullet for you to add to `outbound-guard.toml`; a shareable version never writes them and
names what it left out by alias. With no terms there's no block, and the prompts are exactly as before.

**Nothing the tool prints, logs or raises carries a term**: the console, the log, review items, notifications and the
error lines that quote Claude's reply have each term (and heard form, and pattern match) replaced by `[alias]`. The
summary draft itself is your record and keeps the words; the prompt sent to Claude has them, as it must.

**`never_terms` is still read** as an extra hard stop beside the guard, for this release; move them into
`outbound-guard.toml` as terms with aliases.

```
meeting-summaries capabilities      # pause, outbound-guard: one a line, for right-hand pause status
```

## The queue

Drafts wait in one queue per Claude seat (`%LOCALAPPDATA%\claude-headless\queue.json`), because every tool that
runs Claude headless shares the same usage limit. `meeting-summaries run-queue` works through it now (every tool's
jobs, not only drafts); `autostart on` registers a task, `claude-headless run-queue`, that does it every 15 minutes,
unless claude-headless (or another queue runner) already has, when it says autostart is already on.

**The hook and `check-shares` start a runner as they queue (1.8.6: `meeting-summaries-background --config <these
settings> run-queue`), and return in about 2 seconds.** Until 1.8.6 the runner was started with `Process.Start`, so
it inherited the hook's output pipes. Whatever ran the hook and read its output to the end waited for the whole queue:
on 7 Dec 2026 doc-filer waited 4-5 minutes for a draft before it ran meeting-preps' hook, so that prep update waited
too. It's now started with background-tools-lib's `Shell.StartDetached`, which gives it none of the hook's handles.
It's watched for 2 seconds, and the log says how it went: `queue runner started (pid 4120)`, or, if it failed at once,
`the queue runner exited 2 at start: <what it said>; the queue waits for claude-headless's next run (up to 15 min)`. A
runner that can't be started at all is logged the same way. The hook still succeeds, and the draft stays queued.

## Building

It's .NET 11, published as Native AOT. It needs [background-tools-lib](https://github.com/gareth-jones-zen/background-tools-lib)
checked out beside this repository (or set the `BackgroundToolsLib` property to a checkout elsewhere), then:

```
dotnet test -c Release
dotnet publish src/MeetingSummaries.Console -c Release -r win-x64 -o out
dotnet publish src/MeetingSummaries.Background -c Release -r win-x64 -o out
```

Native AOT needs the Visual Studio C++ build tools. The tests use synthetic transcripts only and never run Claude.
A tag `v*` builds and publishes a release.
