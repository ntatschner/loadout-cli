// RunStory: where a run stands, in the server's words, with the latest of the
// round shown and the rest one press away.
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/svelte';
import RunStory from './RunStory.svelte';

const lines = (count: number) => Array.from({ length: count }, (_, index) => `line ${index + 1}`);

describe('RunStory', () => {
  it('says what the run is doing now, then what happened this round', () => {
    render(RunStory, { now: 'docs-crew is working: implementer/1 · round 2 of 5', story: ['Round 2 of 5', 'implementer/1 was working: running the tests'], totals: '2 rounds · 12m' });

    const section = screen.getByRole('region', { name: 'Where it stands' });
    expect(within(section).getByText('docs-crew is working: implementer/1 · round 2 of 5')).toBeTruthy();
    expect(within(section).getByRole('list', { name: 'This round so far' }).textContent).toContain('implementer/1 was working: running the tests');
    expect(within(section).getByText('2 rounds · 12m')).toBeTruthy();
  });

  it('shows the latest six and the rest when asked', async () => {
    render(RunStory, { story: lines(9) });

    const list = screen.getByRole('list', { name: 'This round so far' });
    expect(within(list).getAllByRole('listitem').map((one) => one.textContent)).toEqual(['line 4', 'line 5', 'line 6', 'line 7', 'line 8', 'line 9']);

    await fireEvent.click(screen.getByRole('button', { name: 'Show the 3 earlier this round' }));

    expect(within(list).getAllByRole('listitem')).toHaveLength(9);
  });

  it('says so when nothing has happened yet', () => {
    render(RunStory, { story: [] });

    expect(screen.getByText('Nothing has happened this round yet.')).toBeTruthy();
  });
});
