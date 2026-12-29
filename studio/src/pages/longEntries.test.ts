// Long prompts and titles on Spend and Activity: two lines with Show all, and
// an entry somebody opened stays open when the list is read again. jsdom has
// no layout, so the measurement is stubbed and no size is checked here.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/svelte';
import type { Job, Run } from '../lib/api';
import { stubLines, type Lines } from '../lib/components/longTextFixture';

const LONG = 'put the whole of this long prompt somewhere it can be read '.repeat(4).trim();
const TITLE = 'a session whose title is the whole of what was first typed '.repeat(4).trim();

const launch = (id: string, task: string | null) => ({ id, startedAt: '2026-12-17T10:00:00Z', projectName: `project-${id}`, agent: 'claude', mode: 'implement', task, estimatedTokens: 1000, tokenBudget: 2000 });
const session = (id: string, title: string | null) => ({ agent: 'claude', id, title, directory: `C:/example/${id}`, branch: null, lastActive: '2026-12-17T10:00:00Z' });

let launches = [launch('one', LONG), launch('two', 'Fix it'), launch('three', null)];
let sessions = [session('s1', TITLE), session('s2', 'Short')];
let reads = 0;

vi.mock('../lib/api', async (original) => {
  const real = await original<typeof import('../lib/api')>();

  return {
    ...real,
    readJson: vi.fn(async (path: string) => {
      if (path === 'launches') {
        reads++;

        return launches;
      }

      return path === 'sessions' ? sessions : new Promise(() => undefined);
    }),
  };
});

const { studio } = await import('../lib/state.svelte');
const { default: Spend } = await import('./Spend.svelte');
const { default: Activity } = await import('./Activity.svelte');

const job = (id: string, path: string) => ({ id, path, line: `loadout ${path}`, state: 'done', exitCode: 0, startedAt: '2026-12-17T10:00:00Z', endedAt: '2026-12-17T10:00:02Z', truncated: false, output: 'Done.', error: '', origin: null }) as unknown as Job;
const run = (id: string, goal: string, started = '2026-12-17T10:00:00Z') => ({ id, team: 'web', goal, running: true, outcome: null, started }) as unknown as Run;

let lines: Lines;

beforeEach(() => {
  lines = stubLines();
  launches = [launch('one', LONG), launch('two', 'Fix it'), launch('three', null)];
  sessions = [session('s1', TITLE), session('s2', 'Short')];
  reads = 0;
});

afterEach(() => {
  cleanup();
  lines.restore();
  studio.jobs = [];
  studio.runs = [];
  location.hash = '';
});

const row = (text: string) => within(screen.getByText(text).closest('li')!);

describe('Spend', () => {
  it('offers Show all on a long prompt and a long title, and not on short ones', async () => {
    render(Spend, {});

    await waitFor(() => expect(screen.getByText(LONG)).toBeTruthy());
    await waitFor(() => expect(screen.getByText(TITLE)).toBeTruthy());

    expect(row(LONG).getByRole('button', { name: 'Show all' })).toBeTruthy();
    expect(row(TITLE).getByRole('button', { name: 'Show all' })).toBeTruthy();
    expect(row('Fix it').queryByRole('button')).toBeNull();
    expect(row('Short').queryByRole('button')).toBeNull();
    expect(row('project-three').queryByRole('button')).toBeNull();
  });

  it('keeps a prompt and a title open when newer ones arrive above them', async () => {
    render(Spend, {});

    await waitFor(() => expect(screen.getByText(LONG)).toBeTruthy());
    await waitFor(() => expect(screen.getByText(TITLE)).toBeTruthy());
    await fireEvent.click(row(LONG).getByRole('button'));
    await fireEvent.click(row(TITLE).getByRole('button'));

    const newer = `newer: ${LONG}`;
    launches = [launch('zero', newer), ...launches.map((one) => ({ ...one }))];
    sessions = [session('s0', `newer: ${TITLE}`), ...sessions.map((one) => ({ ...one }))];
    studio.jobs = [job('ended', 'drift')];

    await waitFor(() => expect(screen.getByText(newer)).toBeTruthy());
    await waitFor(() => expect(screen.getByText(`newer: ${TITLE}`)).toBeTruthy());

    expect(reads).toBe(2);
    expect(row(LONG).getByRole('button').textContent).toBe('Show less');
    expect(row(TITLE).getByRole('button').textContent).toBe('Show less');
    expect(row(newer).getByRole('button').textContent).toBe('Show all');
    expect(row(`newer: ${TITLE}`).getByRole('button').textContent).toBe('Show all');
  });
});

describe('Activity', () => {
  it('puts Show all beside the link, not in it, and pressing it opens no entry', async () => {
    studio.runs = [run('r1', LONG)];
    location.hash = '#activity';
    render(Activity, { rest: [] });

    const button = screen.getByRole('button', { name: 'Show all' });
    const link = screen.getByRole('link', { name: new RegExp(LONG) });

    expect(button.closest('a')).toBeNull();
    expect(link.contains(button)).toBe(false);
    expect(link.closest('li')).toBe(button.closest('li'));

    await fireEvent.click(button);

    expect(button.textContent).toBe('Show less');
    expect(location.hash).toBe('#activity');
    expect(link.getAttribute('aria-current')).toBeNull();
  });

  it('offers nothing on a short title', () => {
    studio.runs = [run('r1', 'Fix it')];
    render(Activity, { rest: [] });

    expect(screen.getByRole('link', { name: /Fix it/ })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Show all' })).toBeNull();
  });

  it('keeps an entry open when the list is read again with a newer one above it', async () => {
    studio.runs = [run('r1', LONG)];
    render(Activity, { rest: [] });
    await fireEvent.click(screen.getByRole('button', { name: 'Show all' }));

    studio.runs = [run('r2', `newer ${LONG}`, '2026-12-17T11:00:00Z'), run('r1', LONG)];

    await waitFor(() => expect(screen.getAllByRole('listitem')).toHaveLength(2));
    const old = screen.getAllByRole('listitem').find((one) => within(one).getByRole('link').getAttribute('href') === '#teams/r1')!;
    const fresh = screen.getAllByRole('listitem').find((one) => one !== old)!;

    expect(within(old).getByRole('button', { name: 'Show less' })).toBeTruthy();
    expect(within(fresh).getByRole('button', { name: 'Show all' })).toBeTruthy();
  });
});
