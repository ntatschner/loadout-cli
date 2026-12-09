// Running a team from the task views: one task from its detail, several
// picked on the board in an order the person can see, and a team chosen
// other than this machine's own, each the 'team launch' line shown.
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/svelte';
import TaskBoard from './TaskBoard.svelte';
import TaskDetail from './TaskDetail.svelte';
import TeamLaunch from './TeamLaunch.svelte';
import type { Job } from '../api';
import type { Task } from '../tasks';

vi.mock('../api', async (original) => {
  const real = await original<typeof import('../api')>();

  return {
    ...real,
    readJson: vi.fn(async (path: string) =>
      path === 'team list'
        ? { teams: [{ name: 'builders', template: false }, { name: 'docs-crew', template: false }, { name: 'shape', template: true }] }
        : { project: 'website', revision: 'r1', task: { id: 'fix-login', title: 'Fix the login', state: 'open', by: 'nigel' }, idea: null }),
  };
});

const TASKS: Task[] = [
  { id: 'fix-login', title: 'Fix the login', state: 'open' },
  { id: 'cache', title: 'Cache it', state: 'blocked' },
  { id: 'shipped', title: 'Shipped', state: 'done' },
];

const lineOf = (button: HTMLElement) => button.closest('.ls-action')?.querySelector('.ls-cmd')?.textContent;
const card = (title: string) => within(screen.getByRole('article', { name: new RegExp(`^${title},`) }));

describe('Running a team from the task views', () => {
  it('offers one task on a project its own Run a team, typed as team launch', () => {
    render(TaskDetail, { task: { id: 'fix-login', title: 'Fix the login', state: 'open', project: 'website' }, onclose: () => undefined });

    const button = screen.getByRole('button', { name: 'Run a team' });

    expect(lineOf(button)).toBe('$ loadout team launch --task website/fix-login');
    expect(screen.getByRole('button', { name: 'Choose team…' })).toBeTruthy();
  });

  it('offers none on a finished task or one on the workspace-wide list', () => {
    const done = render(TaskDetail, { task: { id: 'shipped', title: 'Shipped', state: 'done', project: 'website' }, onclose: () => undefined });

    expect(screen.queryByRole('button', { name: 'Run a team' })).toBeNull();
    done.unmount();

    render(TaskDetail, { task: { id: 'loose', title: 'Loose', state: 'open', project: null }, onclose: () => undefined });

    expect(screen.queryByRole('button', { name: 'Run a team' })).toBeNull();
  });

  it('keeps tasks picked on the board in the order they were picked, and runs them in it', async () => {
    render(TaskBoard, { tasks: TASKS, where: ['--project', 'website'], project: 'website' });

    expect(card('Shipped').queryByRole('checkbox')).toBeNull();

    await fireEvent.click(card('Cache it').getByRole('checkbox', { name: 'Pick for a team' }));
    await fireEvent.click(card('Fix the login').getByRole('checkbox', { name: 'Pick for a team' }));

    const picked = screen.getByRole('region', { name: 'Picked for a team' });

    expect(picked.textContent).toContain('2 picked, run in this order: 1. Cache it, 2. Fix the login');
    expect(card('Cache it').getByRole('checkbox', { name: 'Picked 1' })).toBeTruthy();
    expect(lineOf(within(picked).getByRole('button', { name: 'Run as a team' })))
      .toBe('$ loadout team launch --task website/cache --task website/fix-login');

    await fireEvent.click(card('Cache it').getByRole('checkbox', { name: 'Picked 1' }));

    expect(card('Fix the login').getByRole('checkbox', { name: 'Picked 1' })).toBeTruthy();

    await fireEvent.click(within(screen.getByRole('region', { name: 'Picked for a team' })).getByRole('button', { name: 'Clear' }));

    expect(screen.queryByRole('region', { name: 'Picked for a team' })).toBeNull();
  });

  it('chooses a team other than this machine s own from the same teams the terminal offers', async () => {
    const asked: string[][] = [];
    const run = async (_path: string, words: string[]): Promise<Job> => {
      asked.push(words);

      return { id: 'j', path: 'team launch', line: '', state: 'done', exitCode: 0, startedAt: '', endedAt: '', truncated: false, error: null,
        output: JSON.stringify({ team: 'docs-crew', launched: true, task: 'fix-login', project: 'website', branch: 'queue/fix-login-1', warnings: [] }) };
    };

    render(TeamLaunch, { tasks: [{ project: 'website', id: 'fix-login' }], run });

    await fireEvent.click(screen.getByRole('button', { name: 'Choose team…' }));

    const choice = await screen.findByLabelText('Team');

    expect([...(choice as HTMLSelectElement).options].map((one) => one.value)).toEqual(['builders', 'docs-crew']);

    await fireEvent.change(choice, { target: { value: 'docs-crew' } });

    const go = screen.getByRole('button', { name: 'Run on docs-crew' });

    expect(lineOf(go)).toBe('$ loadout team launch docs-crew --task website/fix-login');
    await fireEvent.click(go);
    await waitFor(() => expect(asked).toEqual([['docs-crew', '--task', 'website/fix-login', '--json']]));
  });
});

describe('A task card says what run is on it', () => {
  it('names a run going and opens it, and says one waiting for you', () => {
    render(TaskBoard, {
      tasks: [
        { id: 'fix-login', title: 'Fix the login', state: 'doing', run: { id: 'r1', state: 'going', team: 'builders' } },
        { id: 'cache', title: 'Cache it', state: 'blocked', run: { id: 'r2', state: 'waiting' } },
        { id: 'docs', title: 'Docs', state: 'open', run: { id: null, state: 'starting', branch: 'queue/docs-1' } },
        { id: 'quiet', title: 'Quiet', state: 'open' },
      ],
      where: ['--project', 'website'],
      project: 'website',
    });

    expect(card('Fix the login').getByRole('status').textContent).toContain('A team run is going (builders)');
    expect(card('Fix the login').getByRole('button', { name: 'Open the run' })).toBeTruthy();
    expect(card('Cache it').getByRole('status').textContent).toContain('waiting for you');
    expect(card('Docs').getByRole('status').textContent).toContain('starting on queue/docs-1');
    expect(card('Docs').queryByRole('button', { name: 'Open the run' })).toBeNull();
    expect(card('Quiet').queryByRole('status')).toBeNull();
  });
});
