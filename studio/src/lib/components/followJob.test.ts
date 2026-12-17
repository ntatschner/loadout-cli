// A control finds the job it started again after its page has gone and come
// back: still running, then how it ended. A result dismissed stays
// dismissed on return.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import type { Job } from '../api';

const KEY = 'teams/team%20message/r1';
let listed: Job[] = [];

vi.mock('../api', async (original) => {
  const real = await original<typeof import('../api')>();

  return { ...real, commands: { ...real.commands, jobs: vi.fn(async () => listed.map((one) => ({ ...one }))) } };
});

vi.mock('../state.svelte', () => ({ studio: { signedOut: false } }));

const { default: FollowProbe } = await import('./FollowProbe.svelte');

const job = (id: string, state: Job['state'], startedAt: string, output = ''): Job =>
  ({ id, path: 'team message', line: 'loadout team message r1', state, exitCode: state === 'running' ? null : 0, startedAt, endedAt: null, truncated: false, output, error: '', origin: KEY }) as Job;

const shown = () => screen.getByTestId('state').textContent;

describe('followJob', () => {
  afterEach(() => {
    cleanup();
    sessionStorage.clear();
  });

  it('finds the newest job again on return, running, then how it ended', async () => {
    // An older, ended job listed first: the newest is the one followed.
    listed = [job('old', 'done', '2026-12-17T09:00:00Z', 'the old answer'), job('new', 'running', '2026-12-17T10:00:00Z')];

    const first = render(FollowProbe, { origin: KEY });
    await vi.waitFor(() => expect(shown()).toBe('running'));
    first.unmount();

    render(FollowProbe, { origin: KEY });
    await vi.waitFor(() => expect(shown()).toBe('running'));

    listed = [listed[0], job('new', 'done', '2026-12-17T10:00:00Z', 'The lead reads it.')];
    await vi.waitFor(() => expect(shown()).toBe('ended: The lead reads it.'), { timeout: 2000 });
  });

  it('keeps a dismissed result dismissed after the page comes back', async () => {
    listed = [job('j1', 'done', '2026-12-17T10:00:00Z', 'Done.')];

    const first = render(FollowProbe, { origin: KEY });
    await vi.waitFor(() => expect(shown()).toBe('ended: Done.'));
    await fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
    await vi.waitFor(() => expect(shown()).toBe('resting'));
    first.unmount();

    render(FollowProbe, { origin: KEY });
    // Let the read on mount land before judging what is shown.
    await new Promise((resolve) => setTimeout(resolve, 50));

    expect(shown()).toBe('resting');
  });

  it('keeps reading after a read fails for a moment, and ends showing the result', async () => {
    const { commands } = await import('../api');
    vi.mocked(commands.jobs).mockRejectedValueOnce(new Error('connection reset'));
    listed = [job('j2', 'running', '2026-12-17T11:00:00Z')];

    render(FollowProbe, { origin: KEY });
    await vi.waitFor(() => expect(shown()).toBe('running'), { timeout: 2000 });

    listed = [job('j2', 'done', '2026-12-17T11:00:00Z', 'Finished after the blip.')];
    await vi.waitFor(() => expect(shown()).toBe('ended: Finished after the blip.'), { timeout: 2000 });
  });
});
