// The one list behind the ModeBar's count, its panel and the Activity page:
// what counts as running, where a finished team job leads, and the order.
import { describe, expect, it } from 'vitest';
import { activityOf, runningCount, type ActivityInput } from './activity';
import type { Idea, Job, Run, Session } from './api';

const job = (id: string, state: Job['state'], startedAt: string, more: Partial<Job> = {}): Job =>
  ({ id, path: 'doctor', line: 'loadout doctor', state, exitCode: state === 'running' ? null : 0, startedAt, endedAt: null, truncated: false, output: '', error: '', ...more }) as Job;
const run = (id: string, running: boolean, started: string) => ({ id, team: 'iterating-project', goal: 'Fix it', running, outcome: running ? null : 'done', started }) as unknown as Run;
const session = (id: string, ended: boolean, startedAt: string) => ({ id, title: `Session ${id}`, ended, exitCode: ended ? 0 : null, startedAt }) as unknown as Session;
const idea = (id: string) => ({ title: `Idea ${id}`, detail: { id, lastRound: { when: '2026-12-17T10:00:00Z' } } }) as unknown as Idea;

const empty: ActivityInput = { jobs: [], runs: [], sessions: [], busy: [], ideas: [] };
const NOW = Date.parse('2026-12-17T12:00:00Z');

describe('activityOf', () => {
  it('counts running jobs, runs, sessions and refine rounds', () => {
    const input: ActivityInput = {
      jobs: [job('j1', 'running', '2026-12-17T10:00:00Z'), job('j2', 'done', '2026-12-17T10:01:00Z')],
      runs: [run('r1', true, '2026-12-17T09:00:00Z'), run('r2', false, '2026-12-17T08:00:00Z')],
      sessions: [session('s1', false, '2026-12-17T07:00:00Z'), session('s2', true, '2026-12-17T06:00:00Z')],
      busy: ['i1'],
      ideas: [idea('i1'), idea('i2')],
    };

    expect(runningCount(input)).toBe(4);
  });

  it('a finished team job links to its run', () => {
    const started = job('j1', 'done', '2026-12-17T10:00:00Z', { kind: 'team-start', runId: '20261217-1000-abcd', origin: 'teams/team%20start/iterating-project' });
    const [entry] = activityOf({ ...empty, jobs: [started] }, NOW);

    expect(entry.href).toBe('#teams/20261217-1000-abcd');
    expect(entry.from).toBe('teams');
  });

  it('running entries come before finished, then newest first', () => {
    const input: ActivityInput = {
      ...empty,
      jobs: [job('old', 'running', '2026-12-17T08:00:00Z'), job('newest', 'done', '2026-12-17T11:00:00Z'), job('middle', 'failed', '2026-12-17T09:00:00Z')],
      runs: [run('r1', true, '2026-12-17T10:00:00Z')],
    };

    expect(activityOf(input, NOW).map((entry) => entry.id)).toEqual(['run:r1', 'job:old', 'job:newest', 'job:middle']);
  });
});
