// TaskBoard: each state offers exactly its moves, each with the line it
// runs, and done and dropped are folded away rather than left out.
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/svelte';
import TaskBoard from './TaskBoard.svelte';
import type { Task } from '../tasks';

const TASKS: Task[] = [
  { id: 't-open', title: 'Open one', state: 'open' },
  { id: 't-doing', title: 'Doing one', state: 'doing' },
  { id: 't-blocked', title: 'Blocked one', state: 'blocked', note: 'Waiting on access' },
  { id: 't-done', title: 'Done one', state: 'done' },
  { id: 't-dropped', title: 'Dropped one', state: 'dropped' },
];

const moves = (title: string) =>
  within(screen.getByRole('article', { name: new RegExp(`^${title}`) }))
    .getAllByRole('button')
    .map((button) => button.textContent);

describe('TaskBoard', () => {
  it('offers each state exactly its moves', () => {
    render(TaskBoard, { tasks: TASKS, where: ['--project', 'p'] });

    expect(moves('Open one')).toEqual(['Mark it doing', 'It is blocked', 'Drop it', 'History']);
    expect(moves('Doing one')).toEqual(['Mark it done', 'It is blocked', 'Reopen it', 'History']);
    expect(moves('Blocked one')).toEqual(['Mark it doing', 'Drop it', 'History']);
    expect(moves('Done one')).toEqual(['Reopen it', 'History']);
    expect(moves('Dropped one')).toEqual(['Reopen it', 'History']);
  });

  it('folds done and dropped away under a count', () => {
    const shown = render(TaskBoard, { tasks: TASKS, where: ['--project', 'p'] });

    const folded = shown.container.querySelector('details.closed') as HTMLDetailsElement;
    expect(folded.open).toBe(false);
    expect(within(folded).getByText('1 done, 1 dropped')).toBeTruthy();
    expect(within(folded).getByRole('article', { name: /^Done one/ })).toBeTruthy();
    expect(shown.container.querySelectorAll('.cols .task')).toHaveLength(3);
  });

  it('shows the line each move runs, and moves the card when pressed', async () => {
    const declared: [string, string][] = [];
    render(TaskBoard, { tasks: TASKS, where: ['--project', 'p'], ondeclare: (task: Task, state: string) => declared.push([task.id, state]) });

    const start = within(screen.getByRole('article', { name: /^Open one/ })).getByRole('button', { name: 'Mark it doing' });
    expect(start.closest('.ls-action')?.querySelector('.ls-cmd')?.textContent).toBe('$ loadout task declare t-open doing --project p');

    await fireEvent.click(start);

    expect(declared).toEqual([['t-open', 'doing']]);
    expect(screen.getByRole('article', { name: 'Open one, doing' })).toBeTruthy();
  });

  it('offers no session start without a project to start it in', () => {
    render(TaskBoard, { tasks: TASKS, where: ['--global'], onstart: () => undefined });

    expect(screen.queryAllByRole('button', { name: /^Start/ })).toHaveLength(0);
  });

  it('starts a session on every task but a dropped one, at once or with options', async () => {
    const started: [string, boolean][] = [];
    render(TaskBoard, { tasks: TASKS, where: ['--project', 'p'], project: 'p', onstart: (task: Task, withOptions: boolean) => started.push([task.id, withOptions]) });

    expect(moves('Open one').slice(0, 2)).toEqual(['Start', 'Start with options…']);
    expect(moves('Doing one').slice(0, 2)).toEqual(['Start', 'Start with options…']);
    expect(moves('Blocked one').slice(0, 2)).toEqual(['Start', 'Start with options…']);
    expect(moves('Done one')).toEqual(['Start', 'Start with options…', 'Reopen it', 'History']);
    expect(moves('Dropped one')).toEqual(['Reopen it', 'History']);

    const card = within(screen.getByRole('article', { name: /^Open one/ }));
    const start = card.getByRole('button', { name: 'Start' });
    expect(start.closest('.ls-action')?.querySelector('.ls-cmd')?.textContent).toBe('$ loadout launch p --task-id t-open');

    await fireEvent.click(start);
    await fireEvent.click(card.getByRole('button', { name: 'Start with options…' }));

    // Starting is not a move: the card stays where it is until the list is read again.
    expect(started).toEqual([['t-open', false], ['t-open', true]]);
    expect(screen.getByRole('article', { name: 'Open one, open' })).toBeTruthy();
  });

  it('lists what moved away apart from the columns, with only the way to where it is now', () => {
    const shown = render(TaskBoard, {
      tasks: TASKS,
      where: ['--project', 'p'],
      away: [
        { id: 'gone', title: 'Gone one', to: 'homelab', at: '2026-10-18T10:00:00Z' },
        { id: 'global', title: 'Global one', to: null, at: '2026-10-18T10:00:00Z' },
      ],
    });

    const away = within(screen.getByRole('region', { name: 'Moved away' }));
    expect(away.getByText(/Gone one moved to homelab/)).toBeTruthy();
    expect(away.getAllByRole('link', { name: 'Show it' }).map((a) => a.getAttribute('href'))).toEqual(['#projects/homelab', '#projects/+tasks']);
    expect(away.queryAllByRole('button')).toHaveLength(0);
    expect(shown.container.querySelectorAll('.cols .task')).toHaveLength(3);
    expect(screen.queryByRole('article', { name: /Gone one/ })).toBeNull();
  });

  it('says where a moved task came from on its card', () => {
    render(TaskBoard, {
      tasks: [{ id: 'came', title: 'Came one', state: 'open', moved: { from: null, at: '2026-10-18T10:00:00Z' } }],
      where: ['--project', 'p'],
    });

    expect(within(screen.getByRole('article', { name: /^Came one/ })).getByText(/Moved here from the workspace-wide list/)).toBeTruthy();
  });

  it('puts each follow-up under the task its idea became, and counts what is open', () => {
    const shown = render(TaskBoard, {
      tasks: [
        { id: 'later-one', title: 'Later one', state: 'open', parent: 'parent' },
        { id: 'unrelated', title: 'Unrelated', state: 'open' },
        { id: 'parent', title: 'Parent', state: 'open', followUps: 2 },
        { id: 'later-two', title: 'Later two', state: 'doing', parent: 'parent' },
      ] as Task[],
      where: ['--project', 'p'],
    });

    const open = Array.from(shown.container.querySelectorAll('.cols .col')[0].querySelectorAll('article')).map((card) => card.getAttribute('aria-label'));
    expect(open).toEqual(['Unrelated, open', 'Parent, open', 'Later one, open, follow-up of parent']);

    expect(within(screen.getByRole('article', { name: /^Parent/ })).getByText('2 follow-ups open')).toBeTruthy();
    expect(within(screen.getByRole('article', { name: /^Later two/ })).getByText('Follow-up of parent')).toBeTruthy();
  });

  it('offers a team on a finished task only while its follow-ups are open', () => {
    render(TaskBoard, {
      tasks: [
        { id: 'parent', title: 'Parent', state: 'done', followUps: 1 },
        { id: 'finished', title: 'Finished', state: 'done', followUps: 0 },
      ] as Task[],
      where: ['--project', 'p'],
      project: 'p',
    });

    expect(within(screen.getByRole('article', { name: /^Parent/ })).queryByText('Pick for a team')).toBeTruthy();
    expect(within(screen.getByRole('article', { name: /^Finished/ })).queryByText('Pick for a team')).toBeNull();
  });
});
