# Contributing

Thanks for looking. This is a small project with some deliberate rules, most of
which exist because something went wrong once.

## Getting a build

You need the .NET SDK **10.0.405 exactly**. `global.json` pins it and
`rollForward` is off, so a different 10.x will refuse rather than quietly build
you something else.

```sh
dotnet restore --locked-mode
dotnet build Loadout.slnx
dotnet test tests/Loadout.Tests/Loadout.Tests.csproj
```

Warnings are errors. The build should be silent.

The tests also need **node** on the path. `OfficeEngineTests` runs the office
page's own JavaScript, cut out of `dashboard.html`, against floors the planner
generates, because testing a C# copy of it would test the copy. Without node
that test fails and says why, rather than skipping, so it can't pass for a test
that never ran. CI's runners and `build/docker` have it.

## Dependencies

Package versions live in `Directory.Packages.props`, pinned exactly, with a
`packages.lock.json` per project. Nothing floats, so the same commit builds the
same binaries in a year's time, which matters because releases ship signed
installers.

Changing a package means editing `Directory.Packages.props`, running a plain
`dotnet restore`, and committing the changed lock files with the rest of the
work. If CI complains that the lock file is inconsistent, that is the check
doing its job: you have a dependency change that is not in the commit.

## Style

`.editorconfig` has it, and it describes what the code already does rather than
an opinion imposed on it: file-scoped namespaces, braces on their own line,
four spaces, `_camelCase` private fields, PascalCase constants including local
ones. `dotnet format` will apply it.

It is deliberately not enforced at build time. Warnings are errors here and a
formatting preference has no business failing a release.

## Things that will get a change sent back

**An OS-suffixed target framework.** `net10.0-windows` compiles happily on a
Windows machine and breaks Linux and macOS outright. There is a test that fails
the build if one appears.

**Shared code reaching into a platform implementation.** `Loadout.Core` and
everything above it may use `Loadout.Platform.Abstractions` and nothing else. A
second test reads the compiled assemblies and fails if `Loadout.Platform.Windows`
or its siblings turn up where they should not.

**A feature that only works on one platform, quietly.** If something genuinely
cannot be done somewhere, report it as an unsupported capability so
`loadout doctor` can show it. Silently doing nothing is the thing being
avoided.

**Printing a secret.** Detection reports the pattern that matched and never the
value, anywhere: not to stdout, not to logs, not in an exception message, not
in `--json`. This is not negotiable and there is no debug flag that relaxes it.

**Rewriting somebody's Git history, or reaching the network without being
asked.** Neither is something a launcher should do on your behalf.

## Tests

They are split by what they need, and the split matters:

| Folder | What it is for |
| --- | --- |
| `Unit` | No filesystem, no processes, fast |
| `Integration` | Real repositories on disk, the real `git` binary |
| `Contract` | Spawns the built `loadout` executable and treats it as a stranger would |
| `Platform` | Behaviour that genuinely differs per OS |
| `Architecture` | The structural rules above |

Contract tests run the real binary, so rebuilding while they run will fail them
for reasons that have nothing to do with your change.

### Auditing the dashboard

`loadout team dashboard` says `connect-src 'self'`, which correctly stops a
browser pulling axe-core in from anywhere, so the audit cannot run against the
live page. axe reads the DOM rather than the response headers, so serve the
same file from an origin with no such policy and audit that:

1. Start a real dashboard and record its answers - `/api/runs`, `/api/office`,
   `/api/roles`, `/api/waiting`, and `/spent` and `/documents` for a run or two.
   **Record them; do not write a stub.** The one on this branch before used a
   `state` field where the real JSON has `running` and `ended`, and a running
   run drew as "stopped" - which read as a page bug and was the harness.
2. Serve `dashboard.html` unchanged except for one `<script src>` loading axe,
   with those recordings replayed at their own paths and no security policy.
3. Write `data-presentation` onto the opening tag yourself, both ways: there
   are two pages and they are different markup, so auditing one proves nothing
   about the other.
4. Run axe over every destination, the settings page, and a run open at each of
   its four depths.

Record the date and the version in `docs/accessibility.md`, and record what came
back **incomplete** as well as what came back as a violation - incomplete means
axe could not work it out, which is worth knowing and is not a pass.

A test that fails only in the full suite is worth two minutes of thought before
you re-run it. It is usually a disturbed binary. It is sometimes a race, and
those look identical from the outside.

## Releasing

The simplest way is **Cut a release** on the Actions page, run on main. Choose
what the release carries (`feature` for a minor, `fix` for a patch, `breaking`,
or `exact` with a version) and write the two or three sentences for the release
page. It works out the version from the newest tag, and refuses a version you
type that does not match what you chose. When main still declares the last
release, it commits the new version to main, as a release commit does by hand.
It tags that commit, adding the merged pull requests to your notes, and starts
CI and Release. Tick **dry-run** to see the version, the commit and the notes
without anything being pushed.

By hand, a release is cut by pushing an annotated tag, `vX.Y.Z`, on a commit
whose `Directory.Build.props` already carries that version. Pushing the tag is
what publishes. Running the Release workflow itself by hand on a branch builds
everything, goes green, and publishes nothing, which is easy to mistake for a
release.

- **Minor** when the commits since the last tag add something you can do.
  **Patch** when they only repair. Read the range (`git log vLAST..HEAD`)
  rather than deciding from memory.
- The notes go in the tag's **body**. GitHub drops the first line of the
  message, so start with a title line, then the notes. Git also drops any line
  starting with `#`, so a line of pull request links starts with a word:
  "Pull requests: #181 #182".
- Before pushing, check the tag points at the bumped version:
  `git show vX.Y.Z:Directory.Build.props | grep '<Version>'`.

### Before Studio becomes the default

Studio ships as a preview, behind `loadout config set dashboard studio`, while
the classic dashboard stays the default. It becomes the default once it has
spent two minor releases as a preview with no open Studio bug labelled
`blocking`. Coverage, the other half, is already checked by
`StudioCoverageTests`. This part is checked by hand, once, when the switching
release is cut:

1. Review every open issue **without** the `studio` label and add it to any
   that is about Studio. Studio's "Report a problem" opens the Studio bug
   form, which labels itself, but a report through the general form or a blank
   issue arrives without it:

   ```sh
   gh issue list --state open --search "-label:studio" --limit 200
   ```

2. Then the gate. Studio becomes the default only if this lists nothing:

   ```sh
   gh issue list --state open --label studio --label blocking
   ```

This section, the Studio bug form and its link in Studio's rail all go once the
switch has shipped.

## Commits

Write the message for somebody reading it in a year with no memory of the
conversation. Say what changed and why it was worth changing, and where a
decision has a cost, say what the cost is rather than only the benefit.
