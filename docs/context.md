# Context and instruction files

Each project gets a manifest in the central workspace at
`projects/<slug>/project.yaml`. It lists the instruction files that make up the
project's context, plus any named profiles:

```yaml
context:
  global:
    - global/instructions/engineering.md
  project:
    - context/architecture.md

profiles:
  database:
    description: Audit and schema work
    context:
      - context/database.md

environment:
  ANTHROPIC_API_KEY:
    secret: anthropic/default
```

At launch the compiler assembles those into one file, ordered general to
specific: the specialists the task resolved to, then organisation policy, then
project, then the agent's own instructions, then the profile, then any handoff.
So where two sources disagree, the agent reads the narrower one last. The file
lands in a per-launch runtime directory that only you can read, and it's deleted
when the agent exits.

```mermaid
flowchart LR
    A["Specialists"] --> B["Global"] --> C["Project"] --> D["Agent"] --> E["Profile"] --> F["Handoff"] --> G["Rules"] --> H["Memory index"]
```

See what a launch would actually load, before you spend one:

```bash
loadout instructions explain --project starstats
loadout instructions explain --project starstats "why is this query slow"   --mode investigate
loadout rules budget starstats        # what loads regardless of the task
```

Specialists come first because they're the general half. The Rust specialist
says what Rust should look like; the project says how this codebase departs from
that. They're also the only part nobody writes per project. Which language,
framework and database specialists apply is worked out from the repository
itself, so a project with three hundred `.rs` files gets the Rust specialist
without anybody saying so. See [specialists.md](specialists.md), and `loadout
instructions explain --project <slug>` for what a launch would actually load,
and why.

Two limits apply to all of it. A source file over 512KB is left out and reported
rather than truncated, because half a document is worse than a clear note saying
it was skipped. And a file named twice — by the base context and a profile,
say — is included once.

The agent's own `agents/<agent>/instructions.md` is the one entry the compiler
adds itself instead of reading from the manifest, and the only one it won't
complain about missing. Most projects have none, and warning about it every
launch would just teach you to ignore the warning that matters.

Only the launching agent's instructions go in, so a Claude session is never
handed Codex's notes. The adapters differ only in delivery: Claude gets the file
as a system prompt, Codex gets an ephemeral `CODEX_HOME` seeded from the
workspace with the compiled context as its `AGENTS.md`. That home is deleted when
the session ends, except its conversations: `sessions` and `archived_sessions` in
it are links to the ones in `~/.codex`, so they're kept and can be resumed. No
agent ever writes to the workspace clone.

Your Codex sign-in is shared the same way. `auth.json` in that home is a link to
`~/.codex/auth.json`, never a copy, so a sign-in Codex refreshes during a session
is refreshed for you everywhere. If there's no such file, Loadout says so: run
`codex login` once outside Loadout. A sign-in kept in the system keychain can't
be shared, because Codex files it under the home it was made in. On Windows your
home folder and Loadout's data have to be on the same drive. The rest of
`~/.codex`, such as `config.toml`, isn't carried in.

Secret references resolve through the platform keystore during preflight and
reach the child process only. The reference is what gets committed. The value
never is, and it never reaches a log or a diagnostic report.

## Skills the project already has

The launcher ships skills of its own, and a session gets them as commands it can
invoke. `/finishup` is the first: it closes a session honestly, keeps what it
worked out, and saves it to your workspace. If another session's changes are
waiting in the same project, it asks before saving those too.

You can add your own. A skill true of everything you do goes in the workspace at
`global/agents/<agent>/skills/<name>/SKILL.md`; one that's only about a single
codebase goes at `projects/<slug>/agents/<agent>/skills/<name>/SKILL.md`. They're
not instructions — nothing inlines them, and they cost nothing until somebody
asks for one.

Shipped, then workspace, then project, with a later one of the same name
replacing the earlier — the same order the specialists and the rules resolve in,
for the same reason. Replacing, not merging: a skill you write under a shipped
one's name is yours, not a mixture of the two.

For Claude they're handed over at launch as a plugin written into the same
per-launch runtime directory the compiled context goes to, and loaded for that
session only. So they reach the session as commands you can actually invoke,
without a `SKILL.md` ever landing in your repository or in the agent's own
configuration home, where it would outlive the session and meet the next
project's.

Read access to the workspace directory isn't the same thing and never was. A
session could open the file if it already knew the path; nothing named it, and
nothing could run it.

Codex manages plugins by installing them into its own configuration and has
nothing that loads one for a single session, so skills under
`agents/codex/skills` are reported at launch as not loaded rather than passed
over in silence. Installing into somebody's Codex on their behalf is not the
launcher's business.

## The agent can answer back

The compiled context tells the agent that `loadout` is on PATH, and names the
few commands worth running from inside a session: read a specialist in full, ask
what this session was given and why, record a fact worth having next time, leave
a handoff. Before that, it was being told to change files in the workspace
without being told there was a tool for reaching them.

Anything that changes the machine or pushes to a remote is deliberately left
out, and the context says so rather than letting you guess why it's missing.

The same three read-and-remember operations come as MCP tools too, declared by
every launch — see
[the launcher's own server](commands.md#the-launchers-own-server). A session can
call those instead of shelling out and parsing what comes back.

## Instructions that scale

An instruction file that is loaded on every session is paid for on every turn,
whatever the task. Two mechanisms keep that cost proportionate.

**Rules** are Markdown files under `global/rules/` and `projects/<slug>/rules/`
carrying frontmatter that says when they apply:

```markdown
---
description: Migrations and schema work
globs: src/Data/**, **/*.sql
alwaysApply: false
---
```

A rule with `alwaysApply: true` is inlined into every compiled context. A scoped
rule is not: the context lists its name, scope and path, and the agent reads it
when the work touches those paths. A project rule overrides a workspace rule of
the same name, so a project can depart from the house style without editing it.

```bash
loadout rules budget starstats     # what every session pays for
loadout rules audit starstats      # what costs tokens invisibly
loadout rules split starstats      # scope prose to the paths it applies to
```

`loadout rules budget` reports what loads regardless of the task.
`loadout rules audit` reports the defects that cost tokens invisibly — an
instruction written in two places, a rule that declares globs *and*
`alwaysApply` (the globs are decorative; it loads always), two rules claiming
the same paths, and `@import` lines whose size appears in nobody's budget.
It also warns about wording that invites the agent to narrate, which
[Rules followed without comment](#rules-followed-without-comment) explains.

`loadout rules split` breaks an existing instruction file apart. It needs a map
saying which sections belong to which rule and what each rule's scope is —
that judgement is about the project and the tool will not guess it — so start
with `loadout rules split --write-map`, fill in the globs, then preview:

```text
$ loadout rules split --from instructions.md
instructions.md  6.4KB today

  authentik   authentik/**, **/blueprints/**   1.5KB
    from  Authentik Blueprints (version 2025.12)
    from  Auth Patterns
  networking  **/docker-compose*.yml, traefik/**  932B
  secrets     **/.env*, secrets/**             1011B

  Always loaded  3KB  was 6.4KB
  On demand      3.4KB

Every line is accounted for.
```

Content moves verbatim, never reworded, and every non-blank line in the source
must appear at least as often across the outputs or the split is refused rather
than applied. A file that has already been split cannot be split again, because
the second pass would rebuild the rules from a source whose content has already
moved out of it.


## Rules followed without comment

An agent handed rules tends to say so every time it applies one: "per your rule
I won't add a Co-Authored-By", "following the house voice". It's a sentence you
have to read past, and it tells you nothing you can act on. Loadout does three
things about it.

**Every compiled context says to follow the rules quietly.** A short section
near the top, *How to apply these instructions*, tells the agent to follow its
rules, specialists and memory without saying that it is, and to mention one
only when it stops or changes something you asked for, or when two of them
disagree. It reaches Claude Code, Codex and every team node, because they all
read the compiled context. It's an instruction to a model, so it makes the
narration rarer rather than impossible. To leave it out:

```sh
loadout config set quiet-rules false
```

**Claude Code isn't asked for attribution trailers.** Its own system prompt
tells it to end every commit with a Co-Authored-By line and every pull request
with a "Generated with" footer. If your rules say not to, the agent has two
instructions that disagree, and it tends to explain which one it picked. So
Loadout writes empty `attribution` settings (and `includeCoAuthoredBy: false`,
the key older builds read) into the settings file it hands each launch, and
the instruction is never sent. That file lives in the launch's own runtime
directory; your `~/.claude` and the project's `settings.json` aren't touched.
A project whose `settings.json` already sets either key has decided, and is
left alone. Because a launch's settings outrank your own, attribution text you
set in `~/.claude/settings.json` is overruled too, unless you turn this off:

```sh
loadout config set attribution-trailers true
```

**The audit points at wording that invites it.** "This overrides the session
default" is true, and it's also an invitation: an agent told that one
instruction beats another tends to say, every time, which one it chose and why.
`loadout rules audit` reports an `invites-narration` warning for that kind of
phrasing in rules, the core instruction files and memory topics, naming the
file and line, and `loadout doctor` counts them per project. Rewrite it as a
plain directive ("Do not add Co-Authored-By trailers") and it's followed without
comment. The audit matches a short list of phrasings rather than judging every
sentence, so it misses paraphrases.

An agent you've described in `config.yaml` as a custom agent isn't given the
compiled context, so it doesn't get the first of these, and Loadout knows no
attribution setting for it.
