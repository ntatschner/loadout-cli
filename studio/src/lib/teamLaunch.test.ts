// Starting a team on tasks: the words in the order picked, a run already on
// the task read as an answer rather than a failure, and what each answer says.
import { describe, expect, it } from 'vitest';
import { JobFailed, type Job } from './api';
import { launchSaid, launchTeam, launchWords, teamable } from './teamLaunch';

const job = (output: string, exitCode = 0): Job => ({
  id: 'j1', path: 'team launch', line: '', state: exitCode === 0 ? 'done' : 'failed', exitCode, startedAt: '', endedAt: '', truncated: false, output, error: null,
});

describe('team launch from Studio', () => {
  it('names the tasks in the order picked, and the team only when one was chosen', () => {
    expect(launchWords([{ project: 'web', id: 'b' }, { project: 'api', id: 'a' }])).toEqual(['--task', 'web/b', '--task', 'api/a']);
    expect(launchWords([{ project: 'web', id: 'b' }], 'docs-crew')).toEqual(['docs-crew', '--task', 'web/b']);
  });

  it('reads a run already on the task, exit 13, as the answer it is', async () => {
    const answer = { team: 'builders', launched: false, existing: { run: 'r1', project: 'web', task: 'b', blocked: true, offer: "'b' already has run r1" } };
    const read = await launchTeam(async () => {
      throw new JobFailed(job(JSON.stringify(answer), 13), 'refused');
    }, [{ project: 'web', id: 'b' }]);

    expect(read.existing?.run).toBe('r1');
    expect(launchSaid(read)).toEqual([{ level: 'needs', text: "'b' already has run r1", run: 'r1' }]);
  });

  it('lets any other failure through', async () => {
    await expect(launchTeam(async () => {
      throw new JobFailed(job('', 2), 'No team named that');
    }, [{ project: 'web', id: 'b' }])).rejects.toThrow('No team named that');
  });

  it('asks for JSON and says a single start with its branch and where to follow it', async () => {
    let asked: string[] = [];
    const read = await launchTeam(async (_path, words) => {
      asked = words;

      return job(JSON.stringify({ team: 'builders', launched: true, task: 'b', project: 'web', branch: 'queue/b-1', warnings: ["'b' has no done-when"], follow: 'loadout team queue list builders', daemonStarted: true }));
    }, [{ project: 'web', id: 'b' }]);

    expect(asked.at(-1)).toBe('--json');
    const lines = launchSaid(read);
    expect(lines.map((one) => one.level)).toEqual(['info', 'needs', 'done']);
    expect(lines[2].text).toContain('on branch queue/b-1');
    expect(lines[2].cmd).toBe('loadout team queue list builders');
  });

  it('says what a batch left out and why, and what started first', () => {
    const lines = launchSaid({
      team: 'builders',
      queued: ['web/a', 'web/c'],
      leftOut: [{ task: 'b', project: 'web', reason: 'already has run r2', run: 'r2' }],
      started: { task: 'a', project: 'web', branch: 'queue/a-1' },
      stop: 'loadout team queue stop builders',
    });

    expect(lines[0]).toEqual({ level: 'needs', text: 'Left out b: already has run r2', run: 'r2' });
    expect(lines[1].text).toContain('2 task(s) queued on builders, in the order picked');
    expect(lines[1].text).toContain('a started first, on branch queue/a-1');
    expect(lines[1].cmd).toBe('loadout team queue stop builders');
  });

  it('says what a batch that started nothing is waiting on', () => {
    expect(launchSaid({ team: 'builders', queued: ['web/a'], started: null, waiting: 'cap reached' })[0].text).toContain('Waiting: cap reached');
  });

  it('offers a team only on a task still to be done', () => {
    expect(['open', 'doing', 'blocked'].every((state) => teamable({ state }))).toBe(true);
    expect(teamable({ state: 'done' })).toBe(false);
    expect(teamable({ state: 'dropped' })).toBe(false);
    expect(teamable({ state: 'open', kind: 'idea' })).toBe(false);
  });
});
