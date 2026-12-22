// What has run is on the Activity page now: the Commands page no longer keeps
// its own 'Run from here' list, points to Activity instead, and a job's old
// address, which may be bookmarked, still opens that job there.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/svelte';
import type { Job } from '../lib/api';

const JOB = { id: 'j1', path: 'doctor', line: 'loadout doctor', state: 'done', exitCode: 0, startedAt: '2026-12-17T10:00:00Z', endedAt: '2026-12-17T10:00:02Z', truncated: false, output: 'All well.', error: '', origin: null } as Job;

vi.mock('../lib/api', async (original) => {
  const real = await original<typeof import('../lib/api')>();

  return {
    ...real,
    commands: {
      ...real.commands,
      catalogue: vi.fn(async () => []),
      jobs: vi.fn(async () => [{ ...JOB }]),
      job: vi.fn(async () => ({ ...JOB })),
    },
  };
});

const { router } = await import('../lib/router.svelte');
const { default: Commands } = await import('./Commands.svelte');

describe('the Commands page', () => {
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it('keeps no list of what ran from here', () => {
    render(Commands, { rest: [], onlaunch: () => undefined });

    expect(screen.queryByText(/Run from here/i)).toBeNull();
  });

  it('points to the Activity page for what is running and what has run', () => {
    render(Commands, { rest: [], onlaunch: () => undefined });

    const link = screen.getByRole('link', { name: /what is running and what has run/i });
    expect(link.getAttribute('href')).toBe('#activity');
  });

  it('opens a job at its old address on the Activity page', async () => {
    const replace = vi.spyOn(router, 'replace').mockImplementation(() => undefined);

    render(Commands, { rest: ['run', 'j1'], onlaunch: () => undefined });

    await vi.waitFor(() => expect(replace).toHaveBeenCalledWith('activity', 'job', 'j1'));
  });
});
