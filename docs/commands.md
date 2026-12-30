# Commands

| Command | Purpose |
|---|---|
| `loadout` | Full-screen launcher, or first-run setup |
| `loadout setup` | Configure the launcher on this machine |
| `loadout start` | Make your first project, step by step, with an agent to help plan and build it |
| `loadout <project>` | Launch the project's default agent |
| `loadout here` | Launch the agent for the current repository |
| `loadout launch <project>` | Launch an agent against a project, which is what naming one on its own does |
| `loadout doctor` | Platform, Git, workspace, secret and agent diagnostics |
| `loadout status` | Summary of workspace, projects and agents |
| `loadout events` | What needed you over the last month and what you did about it, with the filters Studio's Events page uses; `--mark-read` marks what it shows as read |
| `loadout project add\|list\|show\|remove\|discover\|open` | Manage project registration. A directory with no repository yet is registered, and discovered, as one still to be set up |
| `loadout project new <name>` | Create a project, optionally from an existing one as a template |
| `loadout project clone\|relocate <project>` | Get a registered project onto this machine |
| `loadout project survey [--adopt]` | Find agent state no project accounts for, and take on what it can |
| `loadout project capabilities <project>` | What a project already has and lacks: CI, a release workflow, deployment environments and protection on its default branch, with the stacks found in it. Each check is present, delegated (a workflow that only calls a shared one), manual-release (releases published by hand), gap, unknown or no-permission, with the one line of evidence behind it. Only a gap is something it has seen missing: anything it couldn't look at is unknown, never a gap. It shows the profile last kept and how old it is, without asking GitHub; `--refresh` builds it again, asking GitHub with `gh auth token` or `GITHUB_TOKEN`, and keeps it in the workspace. On a project with no CI it also lists done-when that only CI could meet. `--not-needed <check>` says the project will do without one and `--needed <check>` undoes it; `--tick <task>` ticks the step only a person can do on a prerequisite; `--renew <task>` rewrites one to the current template and stacks. [Capabilities and offers](capabilities.md) has the rules |
| `loadout project link [project]` | Record inside a repository which project it belongs to |
| `loadout project context [key] [on\|off]` | Show or change what the project carries into every session: its open tasks, its code map |
| `loadout project onboard [project] [--skip]` | Onboard a project now in an agent session you watch, or record that it is skipped |
| `loadout project proposal [project] [--apply\|--discard]` | Show the settings change a session proposed, then apply or discard it |
| `loadout code [project]` | Open a project in the editor, under the profile its agent uses |
| `loadout config list\|get\|set\|edit` | Read and write launcher settings, and say where they live |
| `loadout workspace status\|sync\|save\|open` | Manage the central workspace clone |
| `loadout desktop` | Install the Start Menu or `.desktop` entry |
| `loadout update` | Check the release source and install a newer build |
| `loadout about [--json] [--refresh]` | Show the installed version, what it can do, where each part is explained, and the releases around it |
| `loadout secret set\|test\|remove` | Manage credentials in the OS keystore |
| `loadout mcp list\|add\|remove` | Manage the MCP servers a project loads, and see what clashes |
| `loadout mcp serve` | Serve the launcher's own tools to an agent. Started by the agent, not by you. `--read-only` serves only the tools that read, which is all the Ask agent is given |
| `loadout mcp daemon enable\|disable\|show` | Let MCP clients on this machine use Loadout's tools through the daemon, stop them, or say what they get |
| `loadout repo check` | Check a repository for tracked AI tooling files |
| `loadout drift [project]` | Show where projects have drifted from their recorded configuration |
| `loadout drift --fix` | Put right the drift the launcher can fix itself |
| `loadout doctor --fix` | Put right the findings the doctor can fix itself |
| `loadout doctor --bundle [path]` | Write the findings to one file to send somebody, screened first |
| `loadout docs audit [project]` | Report where the documentation has come adrift from the repository, and warn where it breaks your learned voice |
| `loadout docs find <name>` | Say where a type or member is declared, from an index kept in step with the repository |
| `loadout docs refresh <file>` | Bring the symbol index up to date for the files named, after an edit; `--hook` is the form an after-edit hook runs, `--dialect generic` for one that is not Claude's |
| `loadout docs ci` | Write a CI workflow that regenerates the documents. A starting point, not a fixture |
| `loadout docs export` | Write a reference, technical guide, user-guide scaffold or machine index |
| `loadout protect --refresh-hook [project]` | Install that hook in the project's Claude settings, or `--remove` it |
| `loadout protect` | Install a pre-commit hook, or `--global` Git excludes |
| `loadout migrate` | Move existing AI tooling files into the workspace |
| `loadout project worktrees <project>` | List a project's working trees |
| `loadout handoff <project>` | Create, show or list cross-agent handoffs |
| `loadout profile list <project>` | Show a project's context profiles |
| `loadout rules list\|budget\|audit <project>` | Inspect the instruction rules and what they cost |
| `loadout rules split <project>` | Break an oversized instruction file into scoped rules |
| `loadout memory list\|write\|audit\|reindex <project>` | Record and check durable project facts |
| `loadout memory import <project>` | Bring in memory an agent recorded outside the workspace |
| `loadout memory audit --clean <project>` | Remove empty topics, exact repeats and dead index lines |
| `loadout memory review [project]` | Walk the topics nobody has revisited, and keep or expire each |
| `loadout memory find <query>` | Find the topics that answer a question, rather than reading the index |
| `loadout memory write --separate` | Start a new topic even though existing ones cover similar ground |
| `loadout memory write --scope user|machine` | Record a fact true of your work, or of this computer only |
| `loadout memory compress <project>` | Move durable facts out of always-loaded instructions into memory. A heading whose name is already a topic merges into it, keeping that topic's description, kind and everything it held, and a fact it already holds is not written twice. `--apply` backs up the file and the topics first |
| `loadout memory delete <topic> [project]` | Delete a topic after backing it up. Topics that link to it are named and left as they are; `--dry-run` shows both |
| `loadout memory replace <topic> --file <path> --expect <version>` | Replace a topic's whole text, as Studio's memory page saves it. `--expect` takes the version `loadout memory show` gave you, and it refuses with exit code 12 if the topic changed since |
| `loadout sessions` | List recent agent sessions across every agent, newest first |
| `loadout launches [project]` | What this machine launched, and what each launch was given |
| `loadout resume [session]` | Reopen a previous session, with a picker when none is named |
| `loadout instructions list\|show\|explain` | Read the specialists, and see which ones a task would load |
| `loadout instructions explain --against-mode\|--against-task` | Show only what changes between two ways of asking |
| `loadout instructions audit\|validate` | Check a project against what its specialists ask for, or check the library itself |
| `loadout instructions new <id>` | Draft a specialist or skill in the workspace, or in one project |
| `loadout style list\|show\|use` | See your coding styles, which are in force for a project, and choose the named one it uses |
| `loadout instructions explain --style <name>` | See what a task would load under a different named style |
| `loadout voice show\|check\|mark` | See the writing rules in your voice profile, check a doc or commit message against every guide's rules, and mark what you wrote by hand |
| `loadout voice learn [--guide] [--dry-run] [--pull-requests] [--transcripts]` | Learn writing rules from the sources a guide lists, such as your squash merges, marked writing or what you typed to Claude Code, then accept, edit or reject each one, and score them against writing held back |
| `loadout voice runs` | Past learn runs: how each ended, how its cap was set, what it cost and how its rules scored |
| `loadout voice render [--force]` | Render your voice into the style specialist your sessions load. A learn run does this itself |
| `loadout voice guide list\|show\|draft` | See the guides voices are learned against, and draft a new one with an agent, saved only once you have reviewed it |
| `loadout voice time show\|set\|unset` | How dates are written and estimates given on each surface. Set, not learned; your setting wins on chat and interfaces, the codebase's elsewhere |
| `loadout instructions export <specialist>` | Copy a built-in specialist into the workspace so it can be edited |
| `loadout instructions stats` | Say which specialists launches actually reached, and which none did |
| `loadout instructions probe [specialist]` | Say how often sessions did what a specialist asks for, week by week |
| `loadout usage [--days|--by|--project]` | What the agents have spent, by project, day, model or agent |
| `loadout usage --format markdown\|csv` | The same report written to send somebody, or to open in a spreadsheet |
| `loadout telemetry serve\|status` | Receive, locally, what launched agents report about their own usage |
| `loadout statusline install\|uninstall\|show` | Put the project, branch and context spent in the agent's status line |
| `loadout backup list\|restore` | Undo an operation that changed files |
| `loadout completion <shell>` | Emit a completion script |
| `loadout commands` | List everything the launcher can do, grouped by what it is for |
| `loadout list` | List registered projects |
| `loadout running` | The sessions running now, and how long each has been quiet |
| `loadout session list` | The sessions the daemon hosts for Studio, with the ids the next two take |
| `loadout session rename <session> <name>` | Rename one, as renaming its tab in Studio does. `--reset` gives it back the name it was launched as |
| `loadout session end <session>` | End one, as Studio's End session does. It stays listed, ended. Asks first unless `--yes` |
| `loadout find <query>` | Search tasks, ideas, sessions, team runs and projects at once, grouped, each with the command that shows it. Takes the [list query](#filtering-and-sorting-a-list): `kind:task state:open login` searches only open tasks. A query starting with a minus goes as `--query=` |
| `loadout ask <request>` | Ask in plain words: what you spent over a period ("how much did I spend last tuesday"), which open tasks are easy or need work first, or what to queue and start. Loadout answers from its own records without an agent. Spend is a list-rate estimate: the tokens every session and team run recorded, priced at Anthropic's published API rates, which is not what a subscription charges. A request that would start something comes back as a plan to read, with each task's reasons and the cap it would run under, and nothing starts. A request it can't place gets the closest ones it can, written out to ask as they stand, and a rough cost for asking the agent instead |
| `loadout ask --use-agent <request>` | Ask the configured agent instead, because you chose to. It gets Loadout's tools that read and nothing else, and answers in words or with a request Loadout then runs as its own, so anything it proposes is a plan you approve. The answer says what the agent's turn cost, kept apart from any plan's cap. `--resume <session>` carries its conversation on from an earlier answer |
| `loadout task list\|show\|declare\|remove` | Record what is being worked on, and check it against the repository. `--global` is the list for what belongs to no project yet |
| `loadout task declare <id> <state> --title <line> --detail <text>` | A title is one line of 72 characters at most, so a list stays readable; the full description goes in `--detail`. A longer title is shortened at a word, the whole of it is kept at the start of the detail, and you're told so |
| `loadout task declare <id> <state> --done-when <condition>` | What must be true for the task to be finished, repeated for each. Together they replace what it had, and `--no-done-when` clears them. A team run for the task is held to them |
| `loadout task propose-done-when <id>` | An agent proposes two to five done-when from the task's title, detail and accepted plan. Recorded only with `--accept`, or a yes when it asks |
| `loadout task list --missing` | Only open and blocked tasks without a done-when. Each is marked `missing`, or `proposal waiting` when a backfill pass has proposed one for you to confirm. `task show` prints the proposal with the `task declare` that records it, and recording it, or any done-when of your own, throws the proposal away |
| `loadout backfill contract` | Fill in what open ideas and tasks lack under the current contract, on the project you are in, or `--all-projects` for every list. An idea's plan gets the missing fields as a new revision, marked gap-filled until you accept it. An open or blocked task gets a proposed done-when, held until you record it. Ideas still being questioned, or with answers or a request their plan hasn't taken in, are left for their next refine. `--dry-run` lists every gap and every skip with its reason, and counts the agent calls a real pass would make; `--limit <count>` caps a pass. A record that failed says why, and the next pass tries it again |
| `loadout task show <id>` | One task in full: its detail, note, and every change of state with who said so and when, and the idea it was accepted from, if it was, with the revision of its list. Lists leave the detail out |
| `loadout task list` with follow-ups | Each addition an accepted idea left for later is a follow-up of the task the idea became. The list puts it under that task, and the task says how many are open. `--json` gives each task a `parent` and a `followUps` count, and `task show` lists a task's follow-ups or names a follow-up's parent |
| `loadout task declare <id> <state> --type <type>` | What the work is about: `new-project`, `feature`, `bug-fix`, `ci-cd`, `release`, `docs` or `maintenance`. Your choice stays until you change it, and no guess replaces it. Leave it out and a new task's type is guessed from its words and where you captured it: an idea on the workspace-wide list with nothing telling in it is taken for a new project. `task list` and `task show` say which types were guessed |
| `loadout task declare <id> <state> --source <source>` | Where the work was put off: `run:<run id>`, `idea:<idea id>` or `transcript:<session id>`. It's recorded once, so a later declare that leaves it out keeps it and one naming a different source is refused. A deferral with a source is how `team follow-ups`, `idea later` and the deferral sweep know the work already has a task |
| `loadout task shorten` | Shorten titles written before the 72-character limit, keeping each one whole in its detail and noting it in the history. `--every-list` covers every project and the workspace-wide list; `--dry-run` names what it would change |
| `loadout task offers <id>` | What the project lacks before a task or idea, from the kept profile and reaching no network: each gap, whether a template can fill it, the stacks it could be written for, and any check that could not be looked at. `--accept <check>` builds the profile afresh, makes one frozen prerequisite task from Loadout's template for `ci`, `release` or `environments`, and makes the work require it; `--stack` and `--env-name` choose what it is written for. See [Capabilities and offers](capabilities.md) |
| `loadout task requires <id> [<task>...]` | Say this task must wait for others, by id on the same list, `project/id`, or `global/id` for the workspace-wide list; `--remove` takes them off. With none named, it lists both ends: what this task requires and whether each is done, and what requires it. A link that would make a loop, even through other projects, is refused and the loop named. Team queues hold the task until each requirement is done, and dropping or removing a task others require says which will keep waiting. `task declare --requires` makes the same link as it records a task |
| `loadout task label <id> <label>...` | Put your own labels on a task or idea, beside its type, or take them off with `--remove`. Labels are the workspace's, so the same one can sort work on every project, and nothing acts on them: they're for you and for `--filter label:<word>` |
| `loadout task labels list\|rename\|remove` | Every label in the workspace with how many carry it; rename one, or take it off, everywhere at once. Both say how many tasks and ideas that is and ask first, unless `--yes`; `--dry-run` only counts |
| `loadout task classify` | Give a type to every task and idea recorded before there were types, guessed from its words and noted in its history. Each is kept as a guess, so refining an idea can still change it. `--every-list` covers every project and the workspace-wide list; `--dry-run` lists what each would get and writes nothing. Each item also names the gaps its type would meet on its project, such as a release with no CI, from the project's kept capabilities or its files; nothing is made for them |
| `loadout task list --filter <query> --sort <fields>` | Keep and order the list with the same query syntax Studio uses, described under [Filtering and sorting a list](#filtering-and-sorting-a-list) |
| `loadout task list --every-list` | Every project's tasks and the workspace-wide list's, as one list, each row naming its project. Narrow it with `--filter project:<slug>`, or `project:global` for the workspace-wide list |
| `loadout task list --limit <count> --page <number>` | Read a long list a page at a time. `--json` says how many there are in all and how many pages. On a terminal each row is cut to fit its width; output going to a file or a program is left whole |
| `loadout task move <id> --to <project>` | Move a task put on the wrong project, or `--to-global` to the workspace-wide list. It keeps its id, state and note, and an accepted plan goes with it. The list it left shows where it went, and `task list` on the new one says where it came from |
| `loadout task apply <file>` | Make several changes at once from a JSON array, or `-` for standard input. Each list is changed all or nothing, and every change says whether it was made. Described under [Changing several tasks at once](#changing-several-tasks-at-once) |
| `loadout idea move <id> --to <project>` | The same for an idea, with its questions, answers and plan. Not while a round on it is running |
| `loadout idea add\|list\|show\|remove` | Drop an idea in, on a project or the workspace-wide list, to be fleshed out later. `idea add --to <id>` adds more of your own words to one already there, kept as you wrote them with your name and the time, and the next refine reads what was added |
| `loadout idea add --to <id> --refine\|--no-refine` | Whether a round starts once your note is saved. Give neither and what happens depends on whether you are at the keyboard: in a terminal you are asked "Refine now?", Yes by default; from a script, a pipe or `--non-interactive` no round starts, because a script should never spend money it did not ask to, and the command prints the `loadout idea refine <id>` to run. If the round fails your note is still saved, and it says so, so you don't add it twice. While questions are open it reminds you how many are still unanswered, and no round starts even with `--refine`, because one would be refused until they are answered: your note is saved, the command succeeds, and it gives you the `loadout idea answer` to run instead. For the same reason a terminal doesn't ask "Refine now?" then |
| `loadout idea note remove <id> <N>` | Take back a note you added, by its number as `idea show` lists it, `2` or `N2`. Only while no round has read it, since a note a round has read is part of what the plan was made from, and not while a round on the idea is running. A removed note's number is never given to another, so two screens open at once can't remove the wrong one |
| `loadout idea show <id> --full` | Every option's detail, pros and cons, as Studio shows them. Without it you see the chosen option's detail only, and a line saying `--full` has more when it does |
| `loadout idea list --limit <count> --page <number>` | Read a long idea list a page at a time, as `task list` does. `--json` says how many there are in all |
| `loadout idea list --missing` | Only ideas whose plan lacks something the current contract asks for, marked `missing`. `loadout backfill contract` fills them in |
| `loadout idea apply <file>` | Several answers, choices and verdicts at once from a JSON array, each idea's all or nothing. Described under [Ideas the same way](#ideas-the-same-way) |
| `loadout idea refine <id>` | Have an agent take an idea one round further: ask its questions, propose a plan with options for each layer, or revise it. It asks the agent and model the last round that came back used, unless you give `--agent` or `--model`, and says which before it starts. One round per idea at a time on this machine |
| `loadout idea dismiss <id>` | Clear the "last round failed" marker on an idea you have stopped refining, without paying for another round. Answers and the plan stay |
| `loadout idea type <id> <type>` | Choose what an idea is about: `new-project`, `feature`, `bug-fix`, `ci-cd`, `release`, `docs` or `maintenance`. Until you do, each refine round may revise the type it was guessed as when you dropped it in; once you choose, no round changes it, though the agent can still say it disagrees. `agent` hands the choice back, and the guess stands until the next round `--release-links` also stops it waiting for prerequisites the new type does not need |
| `loadout idea answer\|choose\|keep\|drop\|improve` | Answer the agent's questions, pick an option for a layer, keep or drop a piece, or ask for one to be reworked. An answer or request that starts with a dash goes as `--answer=` or `--request=`. Each question says what it's about, such as `Relates to L2 Storage` with a line of context, so you can answer it days later without rereading the history. If that thing has since changed or gone, a note removed or a layer reworked in a later revision, the question is marked possibly outdated, with why, here, in Studio and in the accepted plan, and the next round is told the answer may need revisiting. Answering again, even with the same answer, clears the marker |
| `loadout idea level <id> <level>` | Set how hard the agent questions one idea's request: `as-asked`, `balanced` or `challenge`. `default` makes it follow this machine's `idea-objectivity` again, which is `balanced` unless you change it. The change applies from the next round; the plan there now says which level it was made at, and the next refine round looks at it again. Security concerns are raised at every level. See [How hard refinement questions you](idea-objectivity.md) |
| `loadout idea later <id> <addition>...` | Leave additions out of the plan but keep them wanted: accepting the idea makes each its own task on the same project, with the idea as its source. Additions only, since a layer is part of the design. Studio has a Later button on each addition, and the terminal Ideas window has `l` |
| `loadout idea accept <id>` | Write the plan out and turn the idea into a task on its project, or on a new one with `--new-project`. Each addition marked later becomes a task beside it; a dropped one makes nothing A `new-project` idea accepted with `--new-project` also gets a prerequisite for CI, release and environments; `--skip-setup <check>` leaves one out and remembers it as not needed |
| `loadout idea accept <id> --yes` | Accept even though a concern you kept argues for a different option from the one you chose. At a terminal you are asked instead; from a script without `--yes` accept is refused, and nothing is written. Studio and the dashboard ask with their own dialog, then send `--yes` |
| `loadout idea accept <id> --done-when <condition>` | Accepting confirms the done-when the plan proposed, and the task carries them. Give `--done-when` (repeated) to replace them, or `--no-done-when` for none. A team queue takes only a task that has some |
| `loadout idea plan <id>` | Print the plan as Markdown. Before the idea is accepted it is exactly what `idea accept` would write, and `--done-when` or `--no-done-when` show it with the done-when you mean to confirm. After, it is the file accepting wrote, as it is now, wherever the idea has since moved. It fails when that file has gone, and says on standard error when it has been edited. `--json` adds a `hash` that `idea accept --plan-hash` can be held to, so what you read is what is written. Studio's Accept shows this before anything is written |
| `loadout idea dump add <file\|->` | Drop in notes kept elsewhere, from a file, standard input or `--text`, and have an agent split them into separate ideas and tasks, each carrying its own words from the notes |
| `loadout idea dump list\|show\|split\|apply` | See the notes dropped in, split one again, and record the pieces you want, all or `--only 1,3` |
| `loadout tools search\|show\|submit\|used` | The tools this machine shares between every team: find one before building it, send in a candidate, idea, bug or lesson, and say how a use went |
| `loadout tools audit\|verify\|promote\|deprecate\|retire` | Look after the catalogue: what happened to it, whether its files still match, and a tool's way in and out |
| `loadout tools health [name]` | How each active tool is doing beyond passing its cases: how long they took, how often recent uses failed or were worked around, how big it has grown, and whether anyone still uses it |
| `loadout tools trust <name@version> [--revoke]` | Agree that one version's script may run on this machine, as it is now |
| `loadout tools verify <draft> --agree` | Answer a held verify yourself: it shows the script and the cases it would run, asks, and runs them if you say yes. Only at a terminal, so an agent cannot say yes for you |
| `loadout team list\|show\|run` | Run a team of agents against a project: a lead that briefs workers and reports to you |
| `loadout team new\|edit\|remove` | Write a team of your own, open its file, or move it to the bin |
| `loadout team set <team> <field> <value>` | Change one thing about a team you wrote, such as `budget`, `allow-on-request` or `nodes.reviewer.model`. A list is given whole. Checked before it is written, and `--dry-run` writes nothing |
| `loadout team unset <team> <field>` | Take one thing out of a team you wrote, so it goes back to its default |
| `loadout team node add <team> <node> --role <role>` | Add a node to a team you wrote. The lead may ask for it, or another node with `--briefed-by` |
| `loadout team node remove <team> <node>` | Take a node out of a team you wrote, and out of what the others may ask for |
| `loadout team restore <team>` | Put a team back from the bin where it was, the copy removed most recently. Refused while a team of that name exists |
| `loadout team run <team> "<goal>" --done-when` | Say what the run is judged on, one per use. The lead must report a verdict and evidence for every one |
| `loadout team run <team> "<goal>" --no-project-done-when` | Hold this run to none of the project's standing done-when (`teams: done_when:` in its `project.yaml`), or leave out one with `--drop-project-done-when`. The journal records what was left out |
| `loadout team run <team> "<goal>" --task <id>` | Start a run for a task on the project's list. Refused, exit 13, when a run is already going on that task or one blocked on it is waiting for you, naming that run and the command to follow it or deal with it; `--follows` that blocked run is how you carry on from it |
| `loadout team run <team> "<goal>" --task <id> --despite-requires` | Start a run for a task that requires one not yet done. Without it you're asked first, naming what it waits for, and with nobody there to ask it refuses; `loadout config set requires-guard off` stops holding such tasks at all |
| `loadout team run <team> "<goal>" --run-id <id>` | Give the run its id, as `yyyyMMdd-HHmm-xxxx`, instead of having one made. The daemon passes it so the page that started the run can link to it at once; an id that names an existing run is refused with exit code 2 |
| `loadout team run <team> "<goal>" --task <id>` on an idea's task | The run takes the task's open follow-ups too. Their titles are added to the goal, their done-when to the run's, and each one moves with the task. A finished task with open follow-ups can still have a run, which is then for the follow-ups alone |
| `loadout team run <team> "<goal>" --usd` | What this run may spend in all, over the team's own budget: a figure, or `none` for no cap |
| `loadout team capabilities` | The machinery a team's declarations can ask for, and what each one needs |
| `loadout team runs\|status\|log` | What the runs did: where each node got to, and everything one wrote down |
| `loadout team status [<run>] [--since <time>]` | Without a run, one line for each live run: what it is doing, its round, how long it has gone and what it has cost. With a run, its current round's story; add `--verbose` for the full record, or `--since` with an ISO 8601 or local time, such as `14:30`, for its story from then on; `--since` without a run is refused. `--json` without a run gives the most recent run, finished or not, rather than a list of live runs; with or without one, the run carries `summary` and `story` |
| `loadout team runs remove\|prune` | Forget runs you are done with, one by one or by age, count or how they ended. They go to the bin, not away |
| `loadout team runs restore <run>` | Put a run back from the bin. Refused while a run with that identifier exists |
| `loadout team blocked list\|show <run>` | Runs that ended short of their done-when (blocked, failed, limited, unrecorded, whose process died, or that handed you criteria still to tick off), each with a suggested action and the reason for it |
| `loadout team blocked resolve <run> --action <action>` | Decide what happens to one: `carry-on`, `raise` (limited runs only, with `--rounds` or `--usd`), `requeue`, `edit-requeue`, `set-aside` or `drop`. Carrying on starts a run that follows it, and the old run is linked to the new one |
| `loadout team follow-ups list [run]` | The work finished runs left for later. Each is held on its run as F1, F2 and so on until you accept or dismiss it; without a run, this lists every run with some still waiting |
| `loadout team follow-ups accept <run> <id>...` | Make follow-ups into tasks on the run's project, each with the run as its source. `task move` takes one elsewhere afterwards |
| `loadout team follow-ups dismiss <run> <id>... [--why <text>]` | Decide against follow-ups, so they stop waiting and are never offered again |
| `loadout team grants [run]` | What a run may do without asking you again: each "yes, and don't ask again" answered during it, by role, with when it was given |
| `loadout team grants allow <run> --allow <command or tool>` | Allow a command, such as `git apply`, or a tool, such as `WebFetch`, while the run goes: for every role, or one with `--role`. Nodes still running stop being refused or asking about it at their next call |
| `loadout team grants revoke <run> --role <role> --rule <rule>` | Take one back, or several with `--all` (narrowed by `--role`). Nodes still running ask you again at their next call like it |
| `loadout team run <team> "<goal>" --follows <run>` | Carry on from a run that ended short: its lead is told how that one ended, what stopped it and what you said |
| `loadout team runs close <run>` | End a run whose driver has died, so remove, prune and resume take it. Refused while anything is driving it; a run from an older build is asked about first, or takes `--yes`. A run that has already finished is refused with exit code 13, and never asked about |
| `loadout team bin` | What is in the bin: each run and team, when it was removed, how many days it has left and its size |
| `loadout team bin empty [--older-than <age>]` | Delete what is in the bin for good, all of it or only what is older than the age. Asks first, and needs `--yes` where nobody can be asked |
| `loadout team outbox` | The files a run delivered, resolved from the commits its nodes reported |
| `loadout team remedies` | What a team has worked out how to fix, and whether it is trusted here |
| `loadout team remedy show\|trust\|requests` | One remedy in full, trusting or untrusting it, and the remediations waiting on you |
| `loadout dashboard` | Every run at once, live, on a page: the daemon's if one is serving, otherwise a new one here |
| `loadout dashboard sign-out` | Sign every browser out of the dashboard on this machine, including in a daemon that is already running |
| `loadout dashboard password set` | Set a PIN or password that signs a browser in without a link: at least 6 characters, and at least 10 to work at an https link address. Read from standard input or a hidden prompt. `--sign-out-everywhere` also signs every browser out |
| `loadout dashboard password clear` | Forget the dashboard password. `--sign-out-everywhere` also signs every browser out |
| `loadout dashboard password status` | Whether a password is set, whether it is long enough for the link address, and the wrong attempts and lockout in each place |
| `loadout dashboard password unlock` | Clear the wrong attempts and lockout, on this machine and at the link address |
| `loadout dashboard pair` | Sign a phone in at the link address, to read and answer team runs there: prints a link that works once, for two minutes |
| `loadout dashboard signal <state>` | Not for typing: a Claude Code session Studio started runs it from its own hooks to say it is waiting for you, waiting on background work of its own, asking for approval, or working again |
| `loadout hook session-start --agent <agent>` | Not for typing: an agent session Loadout launched runs it, Claude Code from its own hook as a conversation starts and Codex as each turn ends, so that resuming it later knows what it was launched for |
| `loadout team office check <set>` | Whether an office set's kit (with its rules) or tile scene can be used, and each thing wrong with it by name. A kit may lack parts: it lists which, and those are drawn in the built-in kit's shapes meanwhile |
| `loadout team schedule add\|list\|remove` | Runs that should happen again and again on this machine |
| `loadout team queue add\|list\|move\|remove\|plan\|settings\|run-next` | A team's queue of fully specified tasks, worked through one run at a time, each in a worktree of its own. Only a task with a title and a done-when gets in |
| `loadout team queue run-now <team> --task <project/id> --usd <cap>` | Run the tasks given now, back to back, under one cap they share. They go to the front of the queue first, so nothing already waiting spends the cap, and each run is given what is left of it. A run checks its spend after each turn, so the one that crosses the cap finishes that turn and the batch can end a little over it. This is what approving a team plan from Ask does. `--usd none` runs them with no cap of their own |
| `loadout team launch [team] --task <project/id>` | Start a team on a task now, in the background, in a worktree and branch of its own, so your checkout is untouched and a batch already going does not hold it up. When it ends its worktree is put away and the branch is kept. A task with no done-when still starts, with a warning. A task that already has a run going or blocked is pointed at that run instead (exit 13). The team is this machine's `team-for-tasks` setting unless you name one. Starts the team daemon if it is not running. This is what the Tasks screen's `t` and Studio's Run a team do |
| `loadout team launch [team] --task <project/id> --task <project/id>` | Several tasks: queued at the front of the team's queue in the order given, and started now, one after another, without waiting for the queue's window. A task with a run already or no done-when is left out, with a line saying why. A window's caps do not apply; the cap on runs waiting for an answer does, and the queue says when that is what it is waiting on |
| `loadout team queue stop <team>` | Stop a batch started with `team launch`. The run going finishes, and the tasks not yet started stay queued for the queue's window |
| `loadout team queue window <team> --at <time> --for <duration>` | The daily window in which the daemon works through a team's queue on its own; `--off` takes it away |
| `loadout team run --task <id> --work-in <worktree>` | A run in a worktree of the project's repository instead of its own checkout, which is how a queued run keeps out of yours |
| `loadout daemon` | Stay running: fire the scheduled runs and serve the dashboard |
| `loadout daemon stop\|restart\|pause\|resume\|continue` | Control the running daemon from any shell: stop or restart it once its runs finish (`--now` does not wait), or hold and release its schedules |
| `loadout team webhook enable\|disable\|show` | Let something outside this machine start a run, or stop letting it |
| `loadout trigger list\|add\|remove\|resume` | Rules that start a team or a built-in when something happens, such as a run finishing, a pull request, a failed build, a branch landing or a release, each with a spend cap. `--queue` adds the team's work to its queue instead, with `--pr-mode` for what the run does about a pull request. The daemon acts on them |
| `loadout trigger events` | The kinds of event a trigger rule can wait for, the fields each carries for `--where`, and the built-in commands a rule can start |
| `loadout trigger adopt` | Move a team schedule that runs on a clock onto a trigger rule with a spend cap, and pause the schedule so nothing runs twice. Queue windows and schedules watching for a commit stay schedules |
| `loadout trigger stale\|release` | Events a paused rule held for longer than a day, kept for you to release rather than acted on unasked. Released ones go through the rule's caps as usual; ones nobody releases are dropped after a week, and the journal says so |
| `loadout trigger journal\|test\|prune` | What the trigger rules saw and decided, and what a rule would have done with the events already recorded, starting nothing. Prune deletes days older than you say, never the last 31 |
| `loadout trigger allow\|disallow\|allowed` | Who counts as trusted beyond a repository's collaborators: a bot, or somebody you work with, kept by GitHub id and held everywhere or on one repository or owner. Taking somebody off withdraws at once anything waiting on their trust |
| `loadout trigger approvals\|approve\|reject` | Actions a trigger rule wants to start that write, each waiting for your yes or no: what it would act on, whose words, what it would spend, and whether it would start at once or wait for headroom. Nothing is set aside until you approve, and one nobody answers is withdrawn after a day |
| `loadout trigger sources` | How each trigger source is doing: which token GitHub is read with, quota left, and repositories read less often to save it |
| `loadout trigger token set\|clear` | Keep a read-only GitHub token for trigger polling alone, or forget it. Without one, polling uses the token gh is signed in with |
| `loadout trigger suggested\|accept` | Trigger rules a team suggests for itself, and taking one as a rule of your own with a spend cap. A suggestion the team changes later is shown, never taken |
| `loadout daemon autostart enable\|disable\|show` | Start the daemon when you log in, per user |
| `loadout team gate` | Answer something a run stopped to ask |
| `loadout team message` | Say something to a run's lead, read at its next round |
| `loadout team halt` | Stop a run after its current round, hold it, or let it carry on |
| `loadout team autonomy <run> --to <autonomy>` | Change how a running team behaves: `manual`, `supervised` or `autonomous`. Its nodes' questions follow at once, its own checkpoints from its next round |
| `loadout team budget` | Change what a running team may spend in all, from its next round on: a figure, or `none` for no cap |
| `loadout team resume` | Pick up a team run that has ended, where it stopped: `--usd` for more money or `none` for no cap, `--rounds` for more rounds, `--message` for the lead, one `--answer` per question the lead stopped on, or `--without-answers` to carry on without. Refuses a run with questions open and neither when nobody can be asked. Says what the lead's next turn is likely to cost first |
| `loadout team handover` | What a run handed to you because only you could do it: a push, a CI run, or a check by hand. `--check <n>` ticks one off as review evidence in your name; once every one is ticked the run is judged again and ends done |
| `loadout team name` | Name a run's room, or clear the name to get the worked-out one back |
| `loadout team pr` | Open a pull request for what a run produced, or one node of it |
| `loadout pr list` | The branches waiting to land: a queued run's own branch with its pull request, and each node branch its gate did not merge, pending. Says how long each has waited, which have gone from the repository, and how far each is behind the branch it would land in, or that it is in it already, as of the last fetch; `--all` adds the merged and abandoned |
| `loadout pr open` | Push a pending branch and open its pull request against the default branch, titled from its task; `--draft` opens it as a draft. Works on GitHub, GitLab and Azure DevOps through their own CLIs, and checks you are signed in before anything is pushed |
| `loadout pr ready` | Mark a waiting branch's draft pull request ready for review |
| `loadout pr merge` | Ask for a waiting branch's pull request to be squash-merged once its required checks pass, with the message you give: `--subject` is required and `--body` is the rest, empty when left out. The branch stays ready in `pr list` until the merge is seen. For a project that lands with local git it squash-merges into the default branch on this machine instead, `--into` for another, after showing what goes in and asking; `--yes` where nothing can ask |
| `loadout pr abandon` | Stop waiting on a branch, closing its pull request unmerged if it has one. The branch is left where it is. Refuses a pull request with a merge already asked for, since the host may merge it at any moment |
| `loadout pr explain` | How a project's work lands and is released, and which setting decided each part: the pull request mode on the project and on each team's queue, the host and how it was worked out, and the release recipe |
| `loadout release plan` | What a release of a project would be: its recipe, the commits since the last release tag, a proposed version (patch when every commit is a repair, minor otherwise, major when one says it breaks something), notes to start from, and anything that would stop it now. Changes nothing |
| `loadout release cut` | Release a project with the `--version` and `--notes` you give. `tag-push` bumps the version file if it needs it and commits that, tags with the notes in the tag's message, checks the tagged commit's version file says the version, and pushes; `workflow` starts the release on the project's host: a GitHub Actions workflow, a GitLab pipeline or an Azure DevOps pipeline, given the version. Shows what it will do and asks; `--yes` where nothing can ask. `--proposed` takes the plan's version and notes made from the commits since, for a trigger rule's release, which waits for your approval first |
| `loadout team say` | Say something to one node while it is still working |
| `loadout team attach set` | Set the passphrase that lets the dashboard type at a running node |
| `loadout team attach show` | Say whether one is set, never what it is |
| `loadout team attach clear` | Forget it, so nothing can type at a running node |
| `loadout team notify set\|test\|show\|clear` | Send a run's call for help to Slack, Discord, Teams, Telegram or your own endpoint |
| `loadout checkpoint create\|list\|restore\|remove` | Mark where a project stands, under a name you can return to |
| `loadout pack list\|add\|approve\|update\|remove` | Sets of specialists, roles and teams fetched from a Git remote, approved per machine |
| `loadout share candidates\|promote` | Find guidance that belongs to everybody, and move it deliberately |
| `loadout spend refresh` | See and refresh where spending stands against your thresholds |

**The dashboard and the daemon are top-level commands,** because what they serve
is no longer only about teams. They used to live under `team`, and the old names
(team dashboard, team daemon and team autostart) still work, so a scheduled task,
a login entry or a line somebody wrote down keeps running.
`loadout daemon autostart show` says when your login entry still uses the old
name, and `loadout daemon autostart enable` rewrites it.

**Every command that can change something accepts `--dry-run`,** and it always
means the same thing: show what would happen and change nothing. Several
commands have their own older spelling — `--apply` on some, `--fix` on others —
and those still work; where both are given, the more cautious wins.

For a launch, the dry run is the whole launch described: the agent and its
executable, the working directory, the compiled context and where it went, the
MCP configuration files, the environment variables by name, the full command
line, and every specialist chosen with the reason for each and what it costs.
`--json` writes the same thing as one document. Values are never printed —
a resolved secret is exactly what a variable can hold.

Every command accepts `--json`, and everything after a bare `--` is passed to
the agent untouched:

```bash
loadout starstats --agent claude --profile database -- --verbose
```

Exit codes are stable and documented in
[`ExitCode.cs`](../src/Loadout.Models/ExitCode.cs). One is worth knowing before
you script against it: `loadout` with no arguments and nowhere to draw exits
**0**, having said on stderr that there's no terminal and to try `--help`.
It used to exit 11. Nothing had gone wrong, though, and package validators,
which run exactly that, read the 11 as a broken install. A command asked to do
something only a person can, such as a manual team run, still exits 11.

## When the daemon is running

Most of the time a short command takes is the launcher starting up, not the
command itself. A running daemon has already done all of that, so when one of
the same version is up, a command that can't need your terminal is handed to
it. It's drawn for your terminal's width and colours, and you get the same
output and exit code you'd have got without it. The daemon's log names each
command it ran this way, but not what you typed after the name.

A command stays in your terminal, as it always did, if it might ask you
something, puts an agent or a screen in front of you, opens an editor or a
window, runs a team, or is the daemon itself. A command that changes something
is only handed over when you've passed `--json`, `--non-interactive` or
`--dry-run`, because the daemon has no way to ask you anything. Nor is a
command that reads what you pipe into it, such as `task apply` or
`voice check --stdin`, while something is piped in.

If the daemon is a different version, isn't running, or can't be reached
within two seconds, the command runs where you typed it. To run everything
here regardless, set `LOADOUT_LOCAL=1`.

## Counting what Loadout reads

Set `LOADOUT_READ_TRACE=1` and each Loadout process counts the files it reads:
run journals, the event feed, transcripts, configuration, memory topics,
session state and the rest. As it ends, and every minute while it runs, it
writes a summary to `read-trace` under the state directory, named after the
command, such as `20261028-182844-31396-team-runs.json`. The minute is there
because the daemon is more often stopped than left to exit, and a stopped
process writes nothing on the way out. Each summary records the Loadout version
that wrote it, so a reading taken either side of an update can be told apart.

Each read notes the file's length and last-write time, so the summary can tell
a second read of the same contents from a read of new ones. `readsPerChange`
is that figure: above one, a file was read again when nothing in it had
changed. Files of the same kind, such as every run's journal, are grouped
under one pattern, and the exact files are listed beside them.

It counts only the reads it was put around, so treat it as a floor. A command
handed to the daemon is counted in the daemon's summary, not its own; set
`LOADOUT_LOCAL=1` as well to keep them apart. Off, it costs nothing.

The first summaries from a running daemon showed where the repeats were. The
launch ledger, which grows by a line or two for every session started, was
read whole by the daemon several times a minute, almost always unchanged. It
is now read once per process and after that only from where the last read
stopped. Each read still checks the file's length and last-write time first,
so a new launch shows up on the very next read, as it did before. A ledger
that has shrunk, or been rewritten rather than added to, is read whole again.

Memory topics are kept the same way, whole: a topic is opened again only when
its length or last-write time has moved. One written in the last two seconds
is opened every time, because a rewrite to the same length can land inside one
tick of the file system's clock and look unchanged. Ideas and task lists were
already kept by that rule, but only for one request at a time inside the
daemon; they are now kept for as long as it runs.

Set `LOADOUT_SHARED_READERS=0` to go back to reading the whole file every
time; it is there to tell a wrong answer from the sharing apart from one in
the file.

## Filtering and sorting a list

Every list takes one query, written on one line:

```sh
loadout task list --filter "state:doing,open login" --sort=-updated
```

`state:doing,open` is a field term, and the commas mean any of them. A minus in
front leaves those out instead, so `-state:done,dropped` hides finished work.
Words without a colon are looked for in every text field, and a quoted phrase
is looked for whole. Quote a word with a colon in it, such as a URL, to search
for it as text. `sort:updated` sorts oldest first and `sort:-updated` newest
first. Several fields, with commas between, break ties in turn.

Dates take an age or a day. `updated:<7d` is under a week old, `updated:>7d`
older than that, and a bare `updated:7d` means within the week. `h`, `d` and
`w` count hours, days and weeks. `updated:>=2026-10-01` is that day or after,
and a bare day is that day only, in UTC.

A task can be filtered on `id`, `title`, `state`, `kind`, `type`, `label`, `project`, `by`,
`updated`, `note`, `detail`, `runs` and `launches`. A word with no field is
looked for in the detail too, so a task is found by its full description and
not only its title. `runs` counts the team runs started for it and
`launches` the sessions started on it, so `sort:-launches` puts what you keep
coming back to first. Counting them means reading every run and the whole
launch ledger, so the list only does it when a query names one. A field it doesn't have is refused, and the refusal names the ones it
does, the same words in Studio and the terminal. Without `--filter`, done and
dropped tasks are hidden, as they always were, and `--all` shows them. A
`--filter` replaces that default rather than adding to it, so a filter that
names done work finds it.

The other lists take the same `--filter` and `--sort`, each over its own fields:

| Command | Fields |
| --- | --- |
| `loadout list` | `id`, `name`, `agent`, `where` (`here` or `elsewhere`), `pinned`, `launched`, `launches` |
| `loadout idea list` | `id`, `title`, `project`, `stage`, `type`, `by`, `updated`, `unanswered` |
| `loadout sessions` | `id`, `title`, `project`, `agent`, `branch`, `active` |
| `loadout team runs` | `id`, `team`, `project`, `state` (`waiting`, `running` or `ended`), `goal`, `ended`, `started`, `cost`, `rounds` |

Without either option each prints what it always has, in the order it always
had. `loadout sessions` and `loadout team runs` filter the newest ones
`--limit` reads, 20 unless you say, so a filter over a long history wants a
bigger limit.

A query that starts with a minus goes as `--filter=-state:open`, and a
descending sort as `--sort=-updated`. Given with a space, the command line
reads the minus as the start of another option and refuses it.

A filter you set in Studio is saved for that list, as the config key
`studio-query-tasks`, and it's what the list opens with next time, in Studio
and in the terminal. The other lists keep theirs the same way, as
`studio-query-projects`, `studio-query-ideas`, `studio-query-sessions` and
`studio-query-runs`. `loadout task list` uses it when it writes for a person,
and says so on its first line. With `--json` it is left alone unless you add
`--saved`, so a script gets the same list whoever last changed a filter on a
screen. `--filter` or `--all` sets it aside for that run. To set it by hand:

```sh
loadout config set studio-query-tasks --value=-state:done,dropped
```

`--value=` is there for the minus, the same as `--filter=`. Setting it to an
empty value puts the list back to its default. A cleared filter isn't
remembered for the same reason: an empty value and no value are one setting.

## Changing several tasks at once

`loadout task apply` takes a JSON array of changes and makes them together:

```sh
loadout task apply - --project website <<'JSON'
[
  {"op": "declare", "id": "fix-login", "state": "done"},
  {"op": "add", "title": "Write the release notes"},
  {"op": "move", "id": "dns", "to": "homelab"}
]
JSON
```

There are four ops. `add` names a new task from its title, `declare` says where
one stands (and adds it if the id is new), `remove` forgets one and `move` sends
one to another list. Each can also carry `title`, `note`, `detail`, `kind`,
`type`, `project`, `by` and `doneWhen` (a list of conditions), and a title over 72 characters is shortened as `task declare`
shortens it. `add` and `declare` also take `source`, the run, idea or
conversation that put the work off: `run:<run id>`, `idea:<idea id>` or
`transcript:<session id>`. It's recorded once and `task show` lists it. A
declare naming a different source for a task that already has one is refused,
because where a piece of work came from doesn't change.
A change that names no project is made on the list the command names, the
same as every other `task` command, and `"project": "-"` is the workspace-wide
list.

The changes to one list are made together or not at all. If the third change
to a list is refused, the first two aren't made either, and each of them says
which change stopped it. A list is one file, and one file is the only thing
that can honestly be changed all at once. A move changes two lists, so a
refusal on either one holds back both. Lists with nothing in common go their
own way, and the output says which were changed. With `--json`, every change
gets a result with its reason and the task as it now stands.

A list has a revision, a hash of its text, which `task list --json` and
`task show <id> --json` give you. A change carrying `"revision"` is refused if the list has changed since you
read it, so a script working from an old read can't overwrite something newer.
A move refuses a task that has an idea record or a plan beside it, because only
`task move` takes those with it.

`loadout_task_show` and `loadout_task_apply` are the same two things over MCP.
Studio has the same changes under `/api/v1/projects/{project}/tasks`, with `-`
for the workspace-wide list: GET for the list or for one task, POST to add one,
PATCH and DELETE on a task, and `POST .../tasks:batch` for the array. The list's
revision comes back as an ETag, a change carrying `If-Match` is refused with 409
if the list has moved on since, and a change made anywhere, from a terminal, by
an agent or by a pull, reaches Studio within a second.

### Ideas the same way

`loadout idea apply` takes the same kind of array for ideas, with six ops.
`capture` drops a new one in from its `text` (and an optional `title` or `id`).
`answer` takes a `question` and an `answer`, `choose` a `layer` and an `option`,
and `judge` a `piece`, a `verdict` (`keep`, `drop`, `later` or `improve`) and, for
`improve`, a `request`. `dismiss` clears a failed round and `remove` forgets the
idea.

```sh
loadout idea apply - --global <<'JSON'
[
  {"op": "answer", "id": "status-page", "question": "Q1", "answer": "Just me"},
  {"op": "answer", "id": "status-page", "question": "Q2", "answer": "Email"},
  {"op": "choose", "id": "status-page", "layer": "L1", "option": "b"}
]
JSON
```

The changes to one idea are made together or not at all, for the reason a
list's are: an idea's record is one file. A capture or a remove changes the
idea's list as well as its record, so each one stands on its own. Refining
isn't one of the ops. A round takes minutes and starts an agent, and a batch
waiting on one would hold that idea's changes open the whole time. Run
`idea refine` for that.

An idea's record has a revision too, and `"revision"` refuses a change made
from an older read. `loadout_idea_apply` is the same thing over MCP, and Studio
has the ideas under `/api/v1/projects/{project}/ideas`: GET for the list or one
idea, POST to capture one, DELETE to forget one, and `POST .../ideas:batch` for
the array. A change to a record, and a round starting or ending, reaches Studio
within a second.

## Editors

VS Code keeps settings, extensions and keybindings in named profiles, and
working with an agent usually wants a different set from working without one.
`loadout code` opens a project under the profile that suits it, so opening the
same repository for Claude and for Codex can put the editor in two different
states.

```yaml
# config.yaml
editor:
  command: code          # or code-insiders, codium, cursor
  profiles:
    claude: Agents
    codex: Codex
```

It uses the project's own profile if it names one, then whatever's configured
for the agent it uses, then none. So if you don't use profiles, you get the
editor you always get.

```bash
loadout code                            # this repository, its agent's profile
loadout code starstats --agent codex    # that project, as Codex would want it
loadout code --editor-profile Agents    # this profile, whatever is configured
```

`--editor-profile`, not `--profile`: that one already exists and means a context
profile — which instructions an agent loads — and has nothing to do with the
editor.

Profiles are opened, never written. Their contents live in a layout the editor
does not publish, and rewriting it would be a promise that could not be kept
across editor versions. Reading it to report on it is a different matter, so
`loadout doctor` says which editor was found and which profiles exist, and warns
when a project or an agent names one that does not. Where the profiles cannot be
read at all it says so rather than reporting them as missing — a wrong "that
does not exist" sends you looking for a problem you do not have.

## Sessions

Each agent records its own conversations in its own private layout, and neither
can say which project a session belonged to. `loadout sessions` reads both and
attributes them:

```text
1 minute ago   claude storefront-api     Fix the upload path
5 minutes ago  claude storefront-web     Redesign the settings screen
2 days ago     codex  storefront-api     Tidy the deploy script
```

The sessions Studio runs in its Terminals mode are hosted by the daemon, and
`loadout session` reaches them from any terminal. `session list` shows each with
its id, `session rename` and `session end` take an id, the start of one, or the
name, and a name two sessions share is refused with both ids listed rather than
guessed at. Both go through the same routes as Studio, so every browser shows a
new name at once, and a session ended here stays on Studio's Sessions page,
ended. With no daemon running they say so and fail.

`loadout resume` opens a picker, or takes a session id or `--last`. Resuming
goes through the launcher rather than straight to the agent, so the workspace
syncs and the context recompiles instead of just reopening a bare transcript.
The task, mode, profile and worktree the session launched with are carried
over, so it reopens with the specialists it had. `--task`, `--mode`,
`--profile` and `--worktree` replace them when the work has changed shape,
`--task-id` links the resumed session to a recorded task, as it does on
`loadout launch`, and `--fresh` carries nothing over at all. The interactive
launcher offers the same picker per project.

What carries over is known, not guessed. A Claude Code session Loadout launches
runs `loadout hook session-start` from its own hook as each conversation starts,
which files the conversation under its launch in the ledger. Resuming reads that
link and nothing else. Before this, resume picked the newest launch of the same
project and agent, and it was wrong whenever two sessions overlapped: one
conversation quietly took the other's task, and with it the other's
specialists. So a conversation from before links, or one Loadout didn't launch,
now carries nothing over. That's a deliberate trade: a blank you can see beats
a confident wrong answer you can't, and conversations without a link age out
within weeks.

Codex conversations are linked as well, through its `notify` setting, once the
first answer comes back. If the project's own Codex configuration already sets
`notify`, Loadout leaves it alone and says that the conversation won't carry
anything over.

Resume also says when a conversation looks to be running already: its launch is
still going, or, for one with no link, its transcript was written in the last
five minutes. It's a warning rather than a refusal, because the check can be
wrong, and a second copy is sometimes what you want. If a worktree it ran in
has since been removed, it reopens in the main checkout and says so, rather
than failing inside the launch.

`loadout sessions --json` gives each conversation's `launchedFor`, which is the
launch it's filed under (task, mode, profile and worktree), and `running`,
which is `none`, `elsewhere` or `hosted:<id>` when Studio has it open. These are
the same values Studio's history shows.

Neither storage format is a published contract, so both readers are best-effort
by design: a transcript nobody can make sense of costs you that one session,
never the listing.

What a session *isn't* is anything the agent spawned inside one. Claude Code
grew a folder of subagent transcripts beside each session's own, and reading
every `.jsonl` under a project folder turned all of them into resumable rows:
39 subagent files against 13 real sessions here, a picker full of research
prompts, and the real sessions pushed off the end by the limit. The listing now
reads each project folder's own files and goes no deeper, with a name guard
beside that, because the layout has already moved once and nothing inside such a
file marks it out. The limit is also applied after the read rather than before,
so it's spent on sessions rather than on whatever happened to be newest.

Nor is it anything Loadout started with nobody at a terminal. Every team node,
idea round and dump split leaves a transcript like any other, in the project it
worked in, and a few runs were enough to bury your own sessions under them. The
launch ledger now notes each one's session id the moment the agent names it, and
every list you resume from leaves those out: `loadout sessions`, `resume` and the
launcher's recent sessions. `loadout running` still shows a live node, marked
headless, because a team at work is worth seeing.

Claude Code's own `/resume` picker reads its projects folder directly, so the
only way out of that list is out of the folder. When a node finishes, Loadout
moves its transcript, and the folder of subagent files beside it, into
`headless/transcripts` under its state directory, and puts it back just before
anything resumes it: a team picking up its lead, or you taking a node over with
`loadout resume <session id>`. Naming the id in full is what reaches it; the
picker leaves nodes out. You don't have to dig for the id: once a run has ended,
`team status` prints the whole command under each node, and picking a node
under "What it said" on its dashboard page shows it with a button to copy it.

A moved transcript is kept as long as Claude would have kept it, its own
`cleanupPeriodDays` or thirty days, because out of Claude's folder it's out of
reach of Claude's clean-up. One the agent is still holding is left where it is
rather than fought over. Runs from before any of this are caught up on once,
from their journals, which name every node's session; idea rounds and dump
splits from then left no record of theirs, so those stay listed until they age
out.

Rows are escaped before they're drawn, too. A session is named after the first
thing said in it, and whoever said it was writing prose — a title opening with
`[SYSTEM NOTIFICATION]` was read as a style tag and took the whole picker down
with it, which looks like Resume crashing rather than like one row being
unprintable.

## Launches, which are not sessions

`loadout sessions` reads the transcripts the agents write and says what a
conversation was about. `loadout launches` reads what this launcher recorded as
it started one, and says what it was told to be — the mode, the profile, the task
and every specialist composed into it.

```console
$ loadout launches --show aa11
StarStats  aa11bb22

  Started       2026-09-04 00:31:42Z
  Agent         claude
  Mode          implement
  Outcome       ok
  Ran for       31 minutes
  Task          fix the upload path
  Instructions  2,400 estimated token(s) against a budget of 12,000

Composed  3
  foundation.change-safety
  foundation.verification
  language.csharp
```

They're separate lists on purpose, and neither turns into the other: an agent
picks its own session identifier and the launcher never learns it. This also
won't tell you what a launch spent. Token counts are aggregated by directory and
day, so pinning them on one of the three launches you made that day would be
arithmetic dressed up as fact. The tokens shown are the instruction tokens the
launcher estimated and recorded, and those really are per launch.

A launch has three outcomes rather than two. `unclosed` means no ending was
recorded — killed, terminal closed, or still going — and `never ran` means it
ended without the agent starting. Calling either a failure would invent a result
neither has.

## Documentation that still describes the code

Loadout checks its own documentation three ways, by hand: a test that every
command the docs name exists, one that the install examples name the version
that ships, one that the specialist count is the count. Each guards a way prose
rots while still reading perfectly — a table naming sub-commands that were
renamed, a total left behind by the thing it counts, a download link pointing at
a version no longer at the top of the releases page. `loadout docs audit` is
that habit offered to any repository.

```console
$ loadout docs audit
+ 20 document(s), every reference resolves.
```

It reads `docs/` and the Markdown beside the root README, and reports three
things: a link that goes nowhere, a named file that isn't in the repository, and
a page nothing links to. It reports and changes nothing — what to do about a
stale page is a judgement about a codebase.

What it deliberately stays quiet about is the more interesting half. A URL, an
anchor, a home-relative path and anything holding a `<placeholder>` are all left
alone. So is a backticked path that doesn't start at a directory the repository
actually has: pointed at this project first time round it produced seven
findings and every one was wrong — an invented Rust path inside a paragraph about
deriving globs, and a table addressing real files relative to `src/<project>`
rather than the root. A check that's wrong about seven good references and right
about none is one you turn off.

### Numbers in prose

A project can also say which of its numbers have a right answer. The policy
lives in the workspace, at `projects/<slug>/docs.yaml`, so the repository keeps
holding source and the rules about it live elsewhere:

```yaml
root: docs
counts:
  specialist: "src/Loadout.Core/Specialists/**/*.md"
counts_exclude:
  # A page whose figures are about somebody else's library rather than yours.
  - vendor-comparison.md
```

This is the drift that rots invisibly, because the sentence still reads
perfectly. A page can claim a total the library passed months ago and nothing
about it will look wrong. Keyed by the singular; the plural is
derived, because writing both out is configuration nobody keeps in step. The
number one is never read as a total — "the full text of one specialist" is a
quantity in a sentence, and prose is full of them.

`counts_exclude` is there because counting assumes a noun means the same thing
on every page, and sometimes it doesn't. A page comparing your library against
somebody else's, or quoting figures from a specification, reports as stale on
every number it contains — and every one of those numbers is right about the
thing it actually describes. A project with no policy still gets all the checks
above, which need nothing configured.

## Saving what a session produced

Agents change workspace files during a session — context notes, decisions,
handoffs. When the agent exits, the launcher applies the exit policy from
`config.yaml`:

| `sync-exit` | Behaviour |
|---|---|
| `prompt` (default) | Offers save-and-sync, save-locally, review, or leave |
| `always` | Commits and pushes without asking |
| `never` | Leaves the changes alone |

Whatever the policy, the changes are screened before anything is committed. The
workspace is a Git repository that gets pushed — under `always`, without anybody
being asked — so a credential reaching it is a credential disclosed, and an audit
finding afterwards doesn't undo that. A change that looks like it carries one
refuses the save and names the file and the pattern, never the value:

```text
The workspace was not saved. These changes look like they carry credentials,
and the workspace is a Git repository that gets pushed:
  projects/starstats/handoffs/2026-02-01.md — GitHub token
Take the value out and put it in the credential store with 'loadout secret set',
then save again.
```

Memory is screened as it's written. The same screening applies to everything
else the policy commits — handoffs, project instructions, context notes,
profiles, MCP definitions — and to anything an agent wrote into the workspace
directly, which no check at the point of writing can see. Binary files are left alone. A file that can't be read gets reported rather
than passed, because "clean" is the one thing a scan must never say about
something it never opened.

Commits follow the format in spec section 46, so a workspace history reads as a
record of which machine did what:

```text
agent-workspace: update StarStats context

Project: StarStats
Agent: claude
Machine: DEV-PC
```

A session that only read produces no commit. If a push fails, the commit has
already happened, and the message says so rather than implying your work went
nowhere. The fourth option is deliberately "leave them uncommitted" and not
"discard" — the launcher has no business deleting work somebody just did.

The prompt lives in the CLI, not in core. Core decides whether somebody needs to
be asked; it never asks, because spec section 37 forbids a menu turning up in a
pipe or a CI job. With nobody there, the changes are left in place and it
suggests `loadout workspace save --project <slug>`, for the session's own
project.

A session saves its own project and nothing else. The workspace is shared by
every session on the machine, and saving everything pending used to commit, and
under `always` push, whatever another session had half-written in another
project. Only the files under that project's directory are listed and
committed; if others are pending, you are told in one line how many files
that is, counting each file inside a new folder rather than the folder once,
and they stay where they are. Under `always` you are told even when the
session changed nothing of its own, because nobody is asked.

`loadout workspace save` on its own still saves everything, because that is
what the command is for. `--project <slug>` narrows it to one project, and
`--dry-run --json` then reports that project's count, not the whole workspace's.

## MCP servers

An agent loads MCP servers from several places at once — an account's
connectors, installed plugins, a project file, a user file — and nothing
reconciles them. Nobody sees the whole set until something behaves oddly.

`loadout mcp list` shows it, with where each server came from:

```text
serena              installed  uvx --from git+https://github.com/oraios/serena …
claude.ai Context7  installed  https://mcp.context7.com/mcp
context7            project    https://mcp.context7.com/mcp

claude.ai Context7, context7  the same service under more than one name, so every
tool it offers is loaded twice and the model sees each one twice
```

Servers the workspace declares live there rather than in the repository, and get
handed to the agent with `--mcp-config` at launch. So they're the same on every
machine that clones the workspace, instead of on whichever one happened to have
them configured.

Three things are reported:

| | |
|---|---|
| **The same service twice** | Two names reaching one endpoint. Every tool loads twice and the model sees each capability twice. |
| **A shadowed name** | One name declared in two places. One will not load, and which is not obvious. |
| **A machine-specific path** | A command or argument naming an absolute path. It cannot be right on another machine that clones the workspace. |

`loadout mcp add` runs the same check before writing and refuses a server that
clashes, unless you pass `--force`. Nothing is ever reconciled automatically:
which of two servers should win is a decision, and a launcher is the wrong place
to make it on somebody's behalf.

Only enabled plugins are counted. A plugin that is installed and switched off
contributes nothing, and warning about its servers would describe something that
is not happening.

### The launcher's own server

Every launch declares Loadout itself as an MCP server, so the handoff runs both
ways: a session can ask the launcher things rather than parse console output
written for a person.

Twenty-four tools, each making the same call its command makes:

| | |
|---|---|
| `loadout_specialist` | The full text of one specialist, as `instructions show` prints it |
| `loadout_effective_instructions` | What this session was given, and what triggered each part |
| `loadout_recall` | Search what the project already knows, as `memory find` does |
| `loadout_locate` | Where a type or member is declared, as `docs find` says |
| `loadout_code_map` | The map of the code as it stands now, one line per directory |
| `loadout_remember` | Record one durable fact about the project, with a description, screened for credentials |
| `loadout_tasks` | What the project is working on, and what the repository does not back up, as `task list` says it |
| `loadout_task_declare` | Record where a task stands, attributed and dated, as `task declare` does, with the same 72-character title and a `detail` for the rest. `source` says where the work was put off, and `this-conversation` names the conversation the agent is in without it knowing its id |
| `loadout_task_show` | One task and the revision of its list, as `task show --json` gives it |
| `loadout_task_apply` | Several task changes at once, each list all or nothing, as `task apply` makes them |
| `loadout_task_move` | Move a task or idea from this project to the one it belongs on, as `task move` does |
| `loadout_idea_add` | Drop an idea in without leaving the work in hand, as `idea add` does |
| `loadout_ideas` | Every idea and where it stands, or one in full, as `idea list` and `idea show` say it |
| `loadout_idea_apply` | Several idea changes at once, each idea's all or nothing, as `idea apply` makes them |
| `loadout_mode` | Change the posture for the rest of the session, and get what that changes |
| `loadout_project_settings` | This project's `project.yaml` as it is now: the agent and model it launches, the context files every session gets, its profiles and specialist preferences |
| `loadout_propose_settings` | Propose a change to `project.yaml` for a person to review and apply. Proposed rather than written, because the settings decide what every later session is told |
| `loadout_permission` | For a node of a team run: whether it may make a tool call it stopped to ask about, from its role's policy. The agent calls it itself |
| `loadout_progress` | For a node of a team run: say what you are doing, in your own words |
| `loadout_teams` | What the team runs on this machine are doing, and which have stopped to ask |
| `loadout_tools_search` | The machine's shared tools matching some words, as `tools search` finds them |
| `loadout_tools_show` | One shared tool in full: its purpose, inputs, outputs, versions and why it exists |
| `loadout_tools_submit` | Send the catalogue a candidate, idea, bug or lesson, screened for credentials, as `tools submit` does |
| `loadout_tools_used` | Say how a use of a shared tool went, as `tools used` does |

`loadout_recall` exists because only the memory index reaches the context — one
line per topic — and a session deciding from that alone either opens six files
or opens none. It searches inside them. It matches words rather than meanings,
which it says when it finds nothing, so an agent doesn't conclude a fact is
unrecorded when it is recorded in other words.

Its description is written around *when* to call it rather than around what it
does — before diagnosing a failure, before an unfamiliar error, before anything
about how the project builds, tests, releases or is configured, and before
recording a fact of its own. The accurate mechanical description it used to
carry was acted on once in twelve thousand turns, and a tool nothing calls is a
tool that isn't there. The memory index in the compiled context now says the
same thing in the same words; see [Memory](memory.md#telling-a-session-when-to-look).

`loadout_locate` answers the question an agent asks most often and most
expensively — where is this thing declared — with one line each, from a symbol
index cached against the commit it was built at. It matches names rather than
meanings, in whichever of the languages the scan reads each file turns out to
be in, and says so when it finds nothing, so an agent doesn't conclude a thing
is absent when it is merely called something else.

`loadout_mode` is there because a mode is a session-wide directive and work
changes shape: a session that started out investigating a bug ends up fixing it.
The agent asks for the new posture and adopts it, rather than drifting into it
without saying so. A mode it doesn't recognise is refused with the list of real
ones instead of being treated as the default. `skill.mode-switch` tells it when
the switch is worth making.

Nothing offered pushes to a remote, changes the machine or starts an agent. A
tool an agent can call unprompted is a decision taken with nobody watching, so
what is offered is the part of the launcher where that is safe — and a test
asserts no tool is ever named for the rest.

The declaration is written into the launch's runtime directory rather than the
workspace, for the reason in the table above: it names the executable running
right now, and an absolute path in a shared file is right on the machine that
wrote it and wrong on every other one that clones the workspace. It goes when
the session does.

```bash
loadout config set agent-tools false
```

turns it off. What it offers is reading plus one screened fact, so it is on by
default — but preferring that an agent could not reach the workspace at all is a
legitimate position, and the launcher does not overrule it.

You would not normally run `loadout mcp serve` yourself: it speaks JSON-RPC on
stdin and stdout, and the agent starts it.

### The daemon's MCP server

The server above belongs to one session and ends with it. The daemon can serve
the same tools at an address that stays up, for the clients Loadout didn't
start: an editor, a desktop app, another agent. It's off until you turn it on.

```bash
loadout mcp daemon enable          # makes a token, prints it once
loadout daemon
```

Each project has its own address, and every request carries the token:

```
http://127.0.0.1:47611/mcp/<project>
Authorization: Bearer <your token>
```

In Claude Code, with the token in `LOADOUT_MCP_TOKEN`, that's a `.mcp.json` of:

```json
{
  "mcpServers": {
    "loadout-daemon": {
      "type": "http",
      "url": "http://127.0.0.1:47611/mcp/my-project",
      "headers": { "Authorization": "Bearer ${LOADOUT_MCP_TOKEN}" }
    }
  }
}
```

A session Loadout launches already has these tools, so it doesn't need this.

Three settings say what a client gets. They belong to this machine, and a
change applies from the next request, with no restart:

| Setting | |
|---|---|
| `daemon-mcp-access` | `read`, the default, offers only the tools that read. `full` adds the ones that record: facts, tasks, ideas and proposed settings |
| `daemon-mcp-projects` | The projects it answers about, separated by commas. Unset means every registered project |
| `daemon-mcp-tools` | The only tools to offer, out of those the access allows. Naming a tool never grants more than `daemon-mcp-access` does |

```bash
loadout config set daemon-mcp-projects "my-project, my-other-project"
loadout mcp daemon show            # on or off, the address, and the tools offered
```

Naming projects also takes away `loadout_ideas`, `loadout_teams`,
`loadout_task_apply`, `loadout_idea_apply` and `loadout_task_move`, because each
of those can list or change a project you left out. `loadout_permission` and
`loadout_progress` are never offered: they answer for a node of a team run.

It answers this machine only, even when `team-webhook-listen` puts the dashboard
on your network, and it refuses a web page in your own browser. The token is
kept in the operating system's credential store and isn't the dashboard's, so a
client holding it can't answer a run's questions or stop one. Run `enable` again
for a new token, which ends the old one, or `disable` to turn it off. The
daemon's log names each call that records something, and never what it said.
