// Where a run's work landed, as the run page shows it: the same four cases
// 'loadout team status' prints, and the command it is read from.
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/svelte';
import RunLanded, { landedWords, type RunLanding } from './RunLanded.svelte';

const landing = (over: Partial<RunLanding>): RunLanding => ({
  target: 'main',
  branches: ['teams-r1-implementer-1'],
  commit: '5752e962a8b2b7cb0a0c8ad5e2e13c13cad26485',
  repository: 'D:/git/website',
  ...over,
});

describe('landedWords', () => {
  it('says the work has left this machine when its commit is on the upstream', () => {
    const words = landedWords(landing({ upstream: 'origin/main', pushed: true }));

    expect(words.headline).toBe('Merged 1 branch into main');
    expect(words.standing).toBe('Pushed: 5752e96 is on origin/main.');
    expect(words.local).toBe(false);
    expect(words.next).toBeNull();
  });

  it('says only this machine has it, and what to do, when the commit is not on the upstream yet', () => {
    const words = landedWords(landing({ upstream: 'origin/main', pushed: false }));

    expect(words.standing).toBe('Not pushed: 5752e96 is not on origin/main yet, so only this machine has it.');
    expect(words.local).toBe(true);
    expect(words.next).toBe('Push main, or put it on a branch of its own and open a pull request.');
  });

  it('says the target has no upstream when git answered but named none', () => {
    const words = landedWords(landing({ pushed: false }));

    expect(words.standing).toBe('Not pushed: main has no upstream, so only this machine has it.');
    expect(words.next).not.toBeNull();
  });

  it('still says a run never pushes when whether it was pushed could not be asked', () => {
    const words = landedWords(landing({ commit: undefined, repository: undefined, branches: ['a', 'b'] }));

    expect(words.headline).toBe('Merged 2 branches into main');
    expect(words.where).toBeNull();
    expect(words.standing).toBe('A run never pushes, so this is only on this machine until main is pushed.');
    expect(words.local).toBe(true);
  });
});

describe('RunLanded', () => {
  it('shows where it went, how it stands, each branch, and the command it is read from', () => {
    render(RunLanded, { run: 'r1', landing: landing({ upstream: 'origin/main', pushed: false, branches: ['teams-r1-implementer-1', 'teams-r1-implementer-2'] }) });

    expect(screen.getByText('Merged 2 branches into main')).toBeTruthy();
    expect(screen.getByText('D:/git/website')).toBeTruthy();
    // Svelte trims a space at the start of an {#if}, which once read 'mainin'.
    expect(screen.getByText('Merged 2 branches into main').closest('p')?.textContent).toBe('Merged 2 branches into main in D:/git/website');
    expect(screen.getByText('Not pushed: 5752e96 is not on origin/main yet, so only this machine has it.')).toBeTruthy();
    expect(screen.getByText('Next: Push main, or put it on a branch of its own and open a pull request.')).toBeTruthy();
    expect(screen.getAllByRole('listitem').map((one) => one.textContent)).toEqual(['teams-r1-implementer-1', 'teams-r1-implementer-2']);
    expect(screen.getByText('$ loadout team status r1')).toBeTruthy();
  });
});
