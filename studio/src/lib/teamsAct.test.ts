// What the page sends when a question is answered: the daemon reads the
// fields by name, so a field it does not read arrives as nothing and the
// page would still say it was done. Think again is a flag sent with no
// answer beside it, since the command refuses the pair.
import { describe, expect, it, vi } from 'vitest';

const sent: { run: string; verb: string; body: Record<string, unknown> }[] = [];
const said: string[] = [];

vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  runs: {
    act: vi.fn(async (run: string, verb: string, body: Record<string, unknown>) => {
      sent.push({ run, verb, body });

      return 'Done.';
    }),
  },
}));

vi.mock('./state.svelte', () => ({
  studio: {
    perform: async (work: () => Promise<unknown>, _done: string, cmd: string) => {
      said.push(cmd);
      await work();

      return true;
    },
  },
}));

const { acceptFollowUp, allowGrant, answerGate, checkOff, dismissFollowUp, pickUp, revokeGrant, setAutonomy } = await import('./teamsAct');

describe('answerGate', () => {
  it('sends an answer with its reason, and shows the same command', async () => {
    sent.length = 0;
    said.length = 0;
    await answerGate('r1', 'g1', { answer: 'Ship it', reason: 'the tests pass' });

    expect(sent).toEqual([{ run: 'r1', verb: 'gate', body: { gate: 'g1', answer: 'Ship it', reason: 'the tests pass' } }]);
    expect(said).toEqual(['$ loadout team gate r1 --gate g1 --answer "Ship it" --by dashboard --reason "the tests pass"']);
  });

  it('sends a changed brief as instead', async () => {
    sent.length = 0;
    await answerGate('r1', 'g2', { answer: 'yes', instead: 'Fix the README.' });

    expect(sent[0].body).toEqual({ gate: 'g2', answer: 'yes', instead: 'Fix the README.' });
  });

  it('sends Think again as a flag, with no answer beside it', async () => {
    sent.length = 0;
    said.length = 0;
    await answerGate('r1', 'g3', { answer: 'Think again', thinkAgain: true });

    expect(sent[0].body).toEqual({ gate: 'g3', thinkAgain: true });
    expect(said[0]).toBe('$ loadout team gate r1 --gate g3 --think-again --by dashboard');
  });
});

describe('pickUp', () => {
  it('sends one answer per question, in order, and shows each as --answer', async () => {
    sent.length = 0;
    said.length = 0;
    await pickUp('r1', ['Merge through the gate', '-- yes, as built']);

    expect(sent).toEqual([{ run: 'r1', verb: 'pickup', body: { answers: ['Merge through the gate', '-- yes, as built'], origin: 'teams/team%20resume/r1' } }]);
    expect(said).toEqual(['$ loadout team resume r1 --answer "Merge through the gate" --answer "-- yes, as built"']);
  });

  it('sends carrying on without answers as its own flag, with no answers beside it', async () => {
    sent.length = 0;
    said.length = 0;
    await pickUp('r1', [], true);

    expect(sent).toEqual([{ run: 'r1', verb: 'pickup', body: { withoutAnswers: true, origin: 'teams/team%20resume/r1' } }]);
    expect(said).toEqual(['$ loadout team resume r1 --without-answers']);
  });

  it('sends only its origin for a run that stopped on no questions', async () => {
    sent.length = 0;
    said.length = 0;
    await pickUp('r1');

    expect(sent).toEqual([{ run: 'r1', verb: 'pickup', body: { origin: 'teams/team%20resume/r1' } }]);
    expect(said).toEqual(['$ loadout team resume r1']);
  });
});

describe('checkOff', () => {
  it('sends the number ticked as checks, and shows it as --check', async () => {
    sent.length = 0;
    said.length = 0;
    await checkOff('r1', 2);

    expect(sent).toEqual([{ run: 'r1', verb: 'check', body: { checks: ['2'] } }]);
    expect(said).toEqual(['$ loadout team handover r1 --check 2']);
  });
});

describe('follow-ups', () => {
  it('sends the id accepted as followUps, and shows the accept command', async () => {
    sent.length = 0;
    said.length = 0;
    await acceptFollowUp('r1', 'F2');

    expect(sent).toEqual([{ run: 'r1', verb: 'followup-accept', body: { followUps: ['F2'] } }]);
    expect(said).toEqual(['$ loadout team follow-ups accept r1 F2']);
  });

  it('sends a dismissal with its reason, quoted in the command', async () => {
    sent.length = 0;
    said.length = 0;
    await dismissFollowUp('r1', 'F1', 'done elsewhere');

    expect(sent).toEqual([{ run: 'r1', verb: 'followup-dismiss', body: { followUps: ['F1'], reason: 'done elsewhere' } }]);
    expect(said).toEqual(['$ loadout team follow-ups dismiss r1 F1 --why "done elsewhere"']);
  });

  it('sends no reason when none was given', async () => {
    sent.length = 0;
    said.length = 0;
    await dismissFollowUp('r1', 'F1');

    expect(sent).toEqual([{ run: 'r1', verb: 'followup-dismiss', body: { followUps: ['F1'] } }]);
    expect(said).toEqual(['$ loadout team follow-ups dismiss r1 F1']);
  });
});

describe('grants', () => {
  it('sends the role and rule taken back by name, shows the revoke command, and reads the grants again', async () => {
    sent.length = 0;
    said.length = 0;
    const then = vi.fn(async () => undefined);
    await revokeGrant('r1', 'role.implementer', 'Bash(git status:*)', then);

    expect(sent).toEqual([{ run: 'r1', verb: 'grant-revoke', body: { role: 'role.implementer', rule: 'Bash(git status:*)' } }]);
    expect(said).toEqual(['$ loadout team grants revoke r1 --role role.implementer --rule "Bash(git status:*)"']);
  });

  it('allows for every role unless one is chosen, sending the role only when it is', async () => {
    sent.length = 0;
    said.length = 0;
    const then = vi.fn(async () => undefined);
    await allowGrant('r1', 'git apply', '', then);
    await allowGrant('r1', 'WebFetch', 'role.implementer', then);

    expect(sent).toEqual([
      { run: 'r1', verb: 'grant-allow', body: { rule: 'git apply' } },
      { run: 'r1', verb: 'grant-allow', body: { rule: 'WebFetch', role: 'role.implementer' } },
    ]);
    expect(said).toEqual(['$ loadout team grants allow r1 --allow "git apply"', '$ loadout team grants allow r1 --allow WebFetch --role role.implementer']);
  });
});

describe('autonomy', () => {
  it('sends the autonomy chosen and shows the command', async () => {
    sent.length = 0;
    said.length = 0;
    await setAutonomy('r1', 'autonomous');

    expect(sent).toEqual([{ run: 'r1', verb: 'autonomy', body: { autonomy: 'autonomous' } }]);
    expect(said).toEqual(['$ loadout team autonomy r1 --to autonomous']);
  });
});
