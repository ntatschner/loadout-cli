// A page that picks the first project for you must not do it after it has
// gone: a read that ends late once sent the browser from Projects to
// Context, because a Context made earlier had asked for the project list.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/svelte';
import { tick } from 'svelte';
import type { Job, StudioCommand } from '../lib/api';

let release: (() => void) | null = null;

// The daemon's jobs, as the end-to-end case below starts and ends them.
let listed: Job[] = [];

const DOCTOR: StudioCommand = {
  path: 'doctor',
  description: 'Checks this machine.',
  category: 'Diagnostics',
  example: 'loadout doctor',
  runnable: true,
  reach: { page: 'commands', effect: 'reads', reason: null, changesOnlyWith: null },
  arguments: [],
  options: [],
};

vi.mock('../lib/api', async (original) => {
  const real = await original<typeof import('../lib/api')>();
  const later = <T>(value: T) => new Promise<T>((resolve) => (release = () => resolve(value)));

  return {
    ...real,
    readJson: vi.fn(async (path: string) => (path === 'project list' ? later({ projects: [{ id: 'starstats', name: 'starstats' }] }) : new Promise(() => undefined))),
    memory: { ...real.memory, projects: vi.fn(() => later([{ slug: 'starstats', name: 'starstats' }])) },
    commands: {
      ...real.commands,
      catalogue: vi.fn(async () => [DOCTOR]),
      jobs: vi.fn(async () => listed.map((one) => ({ ...one }))),
      job: vi.fn(async (id: string) => ({ ...listed.find((one) => one.id === id)! })),
      run: vi.fn(async (path: string, _words: string[], origin?: string) => {
        const started = { id: 'j1', path, line: `loadout ${path}`, state: 'running', exitCode: null, startedAt: '2026-12-17T10:00:00Z', endedAt: null, truncated: false, output: '', error: '', origin: origin ?? null } as Job;
        listed = [started];
        return { ...started };
      }),
    },
  };
});

const { router, parse } = await import('../lib/router.svelte');
const { default: Context } = await import('./Context.svelte');
const { default: Memory } = await import('./Memory.svelte');
const { default: Commands } = await import('./Commands.svelte');

describe('choosing the first project', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    release = null;
  });

  it('does not send the browser to Context once that page has gone', async () => {
    const go = vi.spyOn(router, 'go').mockImplementation(() => undefined);
    router.route = { page: 'context', rest: [] };

    const shown = render(Context, { rest: [] });
    shown.unmount();
    router.route = { page: 'projects', rest: [] };
    release?.();
    await tick();
    await Promise.resolve();

    expect(go).not.toHaveBeenCalled();
  });

  it('does not send the browser to Memory once that page has gone', async () => {
    const go = vi.spyOn(router, 'go').mockImplementation(() => undefined);
    router.route = { page: 'memory', rest: [] };

    const shown = render(Memory, { slug: null, scope: null, name: null });
    shown.unmount();
    release?.();
    await tick();
    await Promise.resolve();

    expect(go).not.toHaveBeenCalled();
  });

  it('still chooses the first project while it is on the page', async () => {
    const go = vi.spyOn(router, 'go').mockImplementation(() => undefined);
    router.route = { page: 'context', rest: [] };

    render(Context, { rest: [] });
    release?.();
    await tick();
    await Promise.resolve();

    expect(go).toHaveBeenCalledWith('context', 'starstats');
  });
});

describe('a command started on one page, after going to another and back', () => {
  afterEach(() => {
    cleanup();
    listed = [];
    sessionStorage.clear();
  });

  // Goes through the router, as a link would, and waits for the address to land.
  async function visit(...parts: string[]) {
    router.go(...parts);
    await vi.waitFor(() => expect(router.route.page).toBe(parts[0]));
  }

  const result = () => screen.getByRole('region', { name: 'Result of doctor' });

  it('shows the page its own job still running, then how it ended, with no reload', async () => {
    await visit('commands', 'doctor');
    const first = render(Commands, { rest: router.route.rest, onlaunch: () => undefined });

    await fireEvent.click(await screen.findByRole('button', { name: /^Run/ }));
    await vi.waitFor(() => expect(within(result()).getByText('running')).toBeTruthy());

    first.unmount();
    await visit('projects');
    await visit('commands', 'doctor');
    render(Commands, { rest: router.route.rest, onlaunch: () => undefined });

    // Found again by where it was started, not held by the page that went.
    await vi.waitFor(() => expect(within(result()).getByText('running')).toBeTruthy());

    listed = [{ ...listed[0], state: 'done', exitCode: 0, endedAt: '2026-12-17T10:00:02Z', output: 'All well.' }];
    await vi.waitFor(() => expect(within(result()).getByText('done')).toBeTruthy(), { timeout: 2000 });
  });
});

describe('the pages an address can name', () => {
  it('opens About Loadout at #about', () => {
    expect(parse('#about').page).toBe('about');
  });
});
