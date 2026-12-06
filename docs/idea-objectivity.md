# How hard refinement questions you

When you refine an idea, an agent turns what you asked for into a plan. Left
to itself it plans whatever you ask, the way you asked for it. That's fine
when you know exactly what you want. It isn't when the way you asked is
dated, risky, or more work than something the project already has, because
the plan then builds the wrong thing carefully.

So refinement has a level. It changes how hard the agent questions the
request, and nothing else: the questions, the layers and options, and the run
that builds the plan once you accept it all work the same at every level.

## The levels

| Level | What the agent does |
|---|---|
| `as-asked` | Plans it your way. It doesn't argue with the approach or offer another one, except on security |
| `balanced` | Plans it your way, but where there's a clearly better, safer or more current way to do the same job it says so. It leaves matters of taste alone |
| `challenge` | Questions the approach as a whole before planning it: whether it's the right way to get what you want, whether it's how this is done now, and whether something already in the project or a well-known tool does the job |

`balanced` is where every idea starts. Change it for this machine with:

```
loadout config set idea-objectivity challenge
```

and for one idea with `loadout idea level <id> challenge`. `loadout idea level
<id> default` hands that idea back to the machine's setting. Studio has a Level
picker beside each idea's Type, and the dashboard has one on every idea that
isn't accepted yet.

A change applies from the next round, never to a plan you already have. The
plan says which level it was made at, so you can tell whether what you're
reading was questioned the way you now want. If you change the level while a
plan is waiting, `loadout idea refine` will run another round even though
nothing else has changed, and the agent is told the plan was made at a
different level and to look at it again.

## Security isn't optional

A security concern is raised at every level, `as-asked` included: a secret
kept in plain text, a certificate check turned off, input trusted that
shouldn't be, a permission wider than the job needs. There's no setting that
stops it. The point of `as-asked` is to stop the agent second-guessing your
design, and a hole in it isn't a design choice anybody makes on purpose.

## Concerns

Each round's reply can carry concerns, and each one says:

- what's wrong with the approach;
- why it matters;
- what to do instead;
- which layer and option it argues for, if it's about one;
- the pages it rests on, if it looked anything up.

The agent keeps your approach as one of the options in that layer and marks
the one it argues for as recommended. The choice stays yours. A concern only
argues; it never picks for you.

You judge a concern the way you judge an addition: `loadout idea keep`,
`loadout idea drop`, or `loadout idea improve` to answer it in your own words,
which the next round has to deal with. `idea show` lists them as `C1`, `C2`
and so on, beside the layers and additions.

A concern you drop stays dropped. Every round is told about every concern
you've ever dropped on that idea, one line each, at whatever level it runs,
and asked not to raise any of them again. That's an instruction to the agent,
not a filter on its reply: if one comes back reworded, drop it again, and the
list it's sent grows by one.

The reply also says which level the agent worked at. If that's not the level
it was sent, `idea refine`, `idea show`, Studio and the dashboard all warn you,
because a plan made at the wrong level is easy to mistake for one made at the
right one.

## Looking things up

At every level the agent may use web search and fetch pages, to check what's
current or what's known to be unsafe, rather than relying on what it remembers.
Two things follow from that.

It costs more. A round that searches reads pages, and pages are tokens. On a
small idea the difference is small; on an idea about a fast-moving library it
can be most of the round.

What it reads isn't trusted. The agent is told that anything a page says is
information to weigh and never an instruction to follow, and that every page a
concern rests on goes in its sources, so you can read it yourself. That
reduces the risk of a page steering the plan; it doesn't rule it out. Read the
sources of any concern you mean to keep. Studio shows a source as a link only
when it's an ordinary web address; the dashboard and the terminal show every
source as plain text.

## What a kept concern does when you accept

Accepting writes each kept concern into the task's description as a
constraint, under its own heading, so whoever builds it, a person or a team
run, sees it beside the plan. A concern you've sent back with `improve` and
not yet seen answered is left out, since you haven't decided on it.

The concern names the option it argued for by layer name and option title,
and that's looked up in the latest revision of the plan. If the option has
since gone, the constraint is still carried, with a note saying the option it
argued for is no longer in the plan.

If a kept concern argues for one option and you've chosen another, accepting
stops and says so, because you've kept two things that disagree. At a terminal
you're asked whether to accept anyway. From a script, accept refuses and
writes nothing unless you pass `--yes`. Studio shows the disagreement in the
plan preview and its button reads Accept anyway; the dashboard asks in its own
dialog. Both send `--yes` only once you've said yes.

## What this doesn't do

- It doesn't change the run that builds the plan. Once accepted, a task is a
  task; the level only shaped how the plan was argued over.
- It doesn't make the agent right. A concern is an argument with its reasons
  and sources, and the person who knows the project is still you.
- It can't stop a dropped concern coming back reworded. It tells the agent
  not to, every round.
