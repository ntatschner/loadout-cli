---
id: skill.root-cause-analysis
kind: skill
title: Root cause analysis
summary: A procedure for getting from a reported defect to its proven cause, and from there to the fix.
task_phrases:
  - 'root cause'
  - 'why did'
  - 'what caused'
  - 'keeps happening'
  - 'bug report'
  - 'investigate'
  - 'reported issue'
  - 'defect'
---

## When to use

A defect has been reported, or something is failing and the cause is not
obvious. `skill.flaky-test-investigation` covers a test that fails sometimes,
and `skill.performance-investigation` covers something slow.

## First, one command that fails

Everything after this step consumes a signal, so build the signal first. It is
ready when you can name one command that:

- you have already run, with its output in front of you;
- fails on the symptom that was reported, rather than on something nearby;
- gives the same verdict every run, or fails often enough to measure;
- takes seconds, and runs without a person.

Until that command exists, reading code is for finding a way to build it. An
explanation formed earlier is a guess you will then defend.

Ways to build one, roughly in the order to try them:

1. A failing test at whatever level reaches the defect.
2. A request sent to a running server, or the command line given a fixed input
   and its output compared with a known-good copy.
3. A scripted browser or terminal that checks what the user would see.
4. A captured request, file or event log, replayed through the code alone.
5. A small harness that starts only the part that fails.
6. Many random inputs, when the output is wrong only sometimes.
7. The same input through the version that worked and the one that does not, or
   `git bisect run` between them.
8. A script that tells a person what to do and records what they saw, when
   nothing else reaches it.

If none of these works, stop there. Say what you tried and what would settle
it: access to an environment, a captured file, or logging to add. Report that
in place of a cause.

## Procedure

1. State observed versus expected in one sentence each, with the version,
   platform and configuration it was reported on.
2. Build the command above and capture the exact failure: message, exit code,
   stack, timestamps.
3. Shrink it. Remove one input, step or setting at a time and run it again,
   until removing anything else makes it pass.
4. Establish whether it is a regression, and if so bisect to the change.
5. Find the first point where actual diverges from expected. Bisect rather than
   read.
6. Write down at least two hypotheses, each with its prediction: if this is the
   cause, changing that makes the failure go away. One with no prediction
   cannot be tested, so sharpen it or drop it.
7. Test them one change at a time. Start every temporary log line with the same
   unique tag, so that one search finds them all afterwards.
8. Establish the cause by making the failure appear and disappear on demand.
9. State the cause, its severity, who else is affected and whether data is at
   risk. When the task was to investigate, finish here.
10. Turn the shrunken failure into a regression test and watch it fail. Put it
    where the defect really happens: a test that cannot reach the calls that
    caused it passes for the wrong reason. If no such place exists, report that
    as a finding.
11. Apply the smallest repair that addresses the cause, not the symptom.
12. Verify: the regression test passes, the covering tests pass, and the
    original failure, before you shrank it, is gone.
13. Search for the log tag and remove every line it finds, along with anything
    else built only for this.

## Done when

- The failure can be produced and removed on demand, by a command you can name.
- The cause is stated, with the evidence for it, its severity and the versions
  affected.
- If it was fixed, a test exists that would have caught it.
- No temporary logging or scaffolding is left behind.
