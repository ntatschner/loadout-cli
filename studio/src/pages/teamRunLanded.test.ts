// A run that has merged anything says on its page where the work went, read
// from 'team status'; a run that has merged nothing shows no such section and
// asks for nothing.
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/svelte';

const asked: [string, string[]][] = [];
let answer: () => Promise<unknown> = async () => ({});

vi.mock('../lib/api', async (original) => {
  const real = await original<typeof import('../lib/api')>();

  return {
    ...real,
    readJson: vi.fn(async (path: string, words: string[] = []) => {
      asked.push([path, words]);

      return answer();
    }),
    runs: {
      list: vi.fn(() => new Promise(() => undefined)),
      act: vi.fn(async () => 'Done.'),
    },
    teamApi: {
      ...real.teamApi,
      outcomes: vi.fn(async () => []),
      journal: vi.fn(() => () => undefined),
      attachState: vi.fn(async () => ({ here: true, set: false, can: false })),
    },
  };
});

const { studio } = await import('../lib/state.svelte');
const { default: TeamRun } = await import('./TeamRun.svelte');
type Run = import('../lib/api').Run;

function runOf(over: Partial<Run>): Run {
  return {
    id: 'r1',
    team: 'iterating-project',
    goal: 'Add the info command',
    running: false,
    waitingForYou: false,
    ended: 'done',
    outcome: 'done',
    project: 'loadout-cli',
    started: '2026-10-30T22:27:00Z',
    finished: '2026-10-30T23:10:00Z',
    rounds: 3,
    roundLimit: 6,
    elapsedSeconds: 2600,
    coverage: [],
    gates: [],
    budget: { spent: 1, cap: null, uncapped: true },
    nodes: [],
    attention: [],
    liveness: 'finished',
    ...over,
  };
}

describe('Where it landed', () => {
  beforeEach(() => {
    asked.length = 0;
  });

  it('reads team status for a run that merged, and says only this machine has the work', async () => {
    answer = async () => ({ landing: { target: 'main', branches: ['teams-r1-implementer-1'], commit: '5752e962a8b2b7cb', repository: 'D:/git/site', pushed: false } });
    studio.runs = [runOf({ merged: ['teams-r1-implementer-1'] })];
    render(TeamRun, { id: 'r1' });

    expect(screen.getByRole('heading', { name: 'Where it landed' })).toBeTruthy();
    await waitFor(() => expect(screen.getByText('Not pushed: main has no upstream, so only this machine has it.')).toBeTruthy());
    expect(asked).toContainEqual(['team status', ['r1']]);
  });

  it('says why when team status could not be read', async () => {
    answer = async () => { throw new Error('the journal could not be read'); };
    studio.runs = [runOf({ merged: ['teams-r1-implementer-1'] })];
    render(TeamRun, { id: 'r1' });

    await waitFor(() => expect(screen.getByText('Could not read where it landed: the journal could not be read')).toBeTruthy());
  });

  it('shows nothing and asks nothing for a run that merged nothing', async () => {
    answer = async () => ({});
    studio.runs = [runOf({ merged: [] })];
    render(TeamRun, { id: 'r1' });

    await Promise.resolve();
    expect(screen.queryByRole('heading', { name: 'Where it landed' })).toBeNull();
    expect(asked.some(([path]) => path === 'team status')).toBe(false);
  });
});
