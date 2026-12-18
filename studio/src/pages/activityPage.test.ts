// A team run is its own entry on the Activity page, and can be stopped from
// there: the Stop button hands the page's owner the run's stop action, which
// App turns into teamsAct.stop.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/svelte';
import type { Run } from '../lib/api';
import type { ActivityEntry } from '../lib/activity';

const { studio } = await import('../lib/state.svelte');
const { default: Activity } = await import('./Activity.svelte');

const RUN = { id: '20261217-1000-abcd', team: 'iterating-project', goal: 'Fix it', running: true, outcome: null, started: '2026-12-17T10:00:00Z' } as unknown as Run;

describe('a running team run on the Activity page', () => {
  afterEach(() => {
    cleanup();
    studio.runs = [];
  });

  it('is listed as its own entry, and Stop asks for the run to be stopped', async () => {
    studio.runs = [RUN];
    const onstop = vi.fn<(entry: ActivityEntry) => void>();

    render(Activity, { rest: [], onstop });

    const list = screen.getByRole('list', { name: 'Every entry' });
    const link = within(list).getByRole('link', { name: /iterating-project: Fix it/ });
    expect(link.getAttribute('href')).toBe('#teams/20261217-1000-abcd');

    const row = link.closest('li')!;
    await fireEvent.click(within(row as HTMLElement).getByRole('button', { name: 'Stop' }));

    expect(onstop).toHaveBeenCalledTimes(1);
    expect(onstop.mock.calls[0][0].stop).toEqual({ kind: 'stop-run', id: '20261217-1000-abcd', label: 'Stop' });
  });
});
