// The Teams components driven as a person would: answering a Gate, the five
// depths on keys 1 to 5, the Outbox's tree by keyboard with its filter and
// its viewer per kind of file, and Clear out runs said back first.
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/svelte';
import { createRawSnippet, tick } from 'svelte';
import Bin from './Bin.svelte';
import BlockedRuns from './BlockedRuns.svelte';
import type { BlockedRead } from '../blocked';
import Gate from './Gate.svelte';
import FollowUps from './FollowUps.svelte';
import Handover from './Handover.svelte';
import Grants from './Grants.svelte';
import RunCard from './RunCard.svelte';
import Outbox from './Outbox.svelte';
import RunDepths from './RunDepths.svelte';

describe('Gate', () => {
  it('sends the answer pressed, and says so once it is taken', async () => {
    const onanswer = vi.fn(() => true);
    render(Gate, { kind: 'question', run: 'r1', gate: 'g1', question: 'Ship it?', options: ['Ship it', 'Hold'], recommendation: 'Ship it', onanswer });

    await fireEvent.click(screen.getByRole('button', { name: /Hold/ }));
    await tick();

    expect(onanswer).toHaveBeenCalledWith({ answer: 'Hold', reason: null });
    expect(screen.getByRole('status').textContent).toBe('✓ You answered: Hold.');
    expect(screen.queryByRole('button', { name: /Ship it/ })).toBeNull();
  });

  it('shows each answer’s command, and offers no Think again on a confirmation', () => {
    render(Gate, { kind: 'confirm', run: 'r1', gate: 'g2', question: 'Merge it?' });

    expect(screen.getByText('$ loadout team gate r1 --gate g2 --answer yes --by dashboard')).toBeTruthy();
    expect(screen.queryByRole('button', { name: /Think again/ })).toBeNull();
  });

  it('sends a changed brief instead, and keeps the box as sent', async () => {
    const onanswer = vi.fn(() => true);
    render(Gate, { kind: 'brief', run: 'r1', gate: 'g3', node: 'writer', question: 'Brief writer', brief: 'Fix the README.', onanswer });

    const box = screen.getByRole('textbox', { name: /The brief writer will be given/ }) as HTMLTextAreaElement;
    await fireEvent.input(box, { target: { value: 'Fix the README and the CHANGELOG.' } });
    expect(screen.getByText(/--instead "Fix the README and the CHANGELOG."/)).toBeTruthy();

    await fireEvent.click(screen.getByRole('button', { name: /Send your brief/ }));

    expect(onanswer).toHaveBeenCalledWith({ answer: 'yes', instead: 'Fix the README and the CHANGELOG.' });
    expect(box.readOnly).toBe(true);
  });

  it('draws a permission as its plain line, the refused part, the warning and the command apart', () => {
    const command = 'ls build && rm -rf build';
    render(Gate, {
      kind: 'permission',
      run: 'r1',
      gate: 'g4',
      question: `implementer (builder) wants to list the build output. The command: '${command}'. Let it`,
      ask: { line: 'implementer (builder) wants to list the build output', command, blocked: 'rm -rf build', flags: ['deletes files'], careful: 'Careful: the command deletes files.' },
    });

    expect(screen.getByRole('group', { name: 'implementer (builder) wants to list the build output.' })).toBeTruthy();
    expect(screen.getByText('Not allowed by its role: rm -rf build')).toBeTruthy();
    expect(screen.getByText('Careful: the command deletes files.')).toBeTruthy();
    expect(screen.getByText(command).tagName).toBe('PRE');
  });

  it('stays open when the answer was not taken', async () => {
    render(Gate, { kind: 'confirm', run: 'r1', question: 'Go?', onanswer: () => false });

    await fireEvent.click(screen.getByRole('button', { name: /Yes/ }));

    expect(screen.getByRole('button', { name: /No/ })).toBeTruthy();
  });
});

describe('RunDepths', () => {
  const panel = createRawSnippet((index: () => number) => ({ render: () => `<p>depth ${index()}</p>` }));

  it('picks a depth with keys 1 to 5, and leaves them alone in a field or a dialog', async () => {
    render(RunDepths, { children: panel });

    // Read off the tabs: a raw snippet draws once and does not follow its argument.
    const picked = () => screen.getAllByRole('tab').findIndex((tab) => tab.getAttribute('aria-selected') === 'true');

    await fireEvent.keyDown(document.body, { key: '3' });
    expect(picked()).toBe(2);
    expect(document.activeElement?.textContent).toContain('The papers');

    const input = document.body.appendChild(document.createElement('input'));
    await fireEvent.keyDown(input, { key: '5' });
    expect(picked()).toBe(2);

    const dialog = document.body.appendChild(document.createElement('div'));
    dialog.setAttribute('role', 'dialog');
    const inside = dialog.appendChild(document.createElement('button'));
    await fireEvent.keyDown(inside, { key: '1' });
    expect(picked()).toBe(2);

    input.remove();
    dialog.remove();
  });

  it('shows each depth’s key', () => {
    render(RunDepths, { children: panel });

    expect(screen.getAllByRole('tab').map((tab) => tab.getAttribute('aria-keyshortcuts'))).toEqual(['1', '2', '3', '4', '5']);
  });

  it('does nothing with the keys when single-letter shortcuts are off', async () => {
    render(RunDepths, { children: panel, keys: false });

    await fireEvent.keyDown(document.body, { key: '4' });

    expect(screen.getAllByRole('tab')[0].getAttribute('aria-selected')).toBe('true');
  });
});

describe('Outbox', () => {
  const files = [
    { path: 'docs/README.md', change: 'changed' as const, commit: 'a1b2c3d', node: 'writer' },
    { path: 'data/out.csv', change: 'added' as const, commit: 'a1b2c3d', node: 'writer' },
    { path: 'src/App.cs', change: 'removed' as const, commit: 'e4f5a6b', node: 'coder' },
  ];
  const loose = [{ path: 'PLAN.md', kind: 'plan', bytes: 120, node: 'lead' }];

  const read = vi.fn(async (entry: { path: string }) => {
    if (entry.path.endsWith('.md')) {
      return { text: '# Plan\n\n<script>alert(1)</script>\n\n[ok](https://example.com) [no](file:///etc/passwd)', redacted: 2 };
    }

    if (entry.path.endsWith('.csv')) {
      return { text: 'name,count\nalpha,3\n' };
    }

    return { text: 'class App {}' };
  });

  const items = () => screen.getAllByRole('treeitem').filter((item) => !item.closest('[hidden]'));
  // By its key: a group's text holds its children's, so finding by text picks the group.
  const item = (key: string) => screen.getAllByRole('treeitem').find((one) => one.getAttribute('data-item') === key)!;

  it('walks the tree by keyboard: Down, Up, Right, Left, Home and End', async () => {
    render(Outbox, { run: 'r1', repository: '/repo', files, loose, read });
    await tick();

    const first = items()[0];
    first.focus();
    await fireEvent.keyDown(first, { key: 'ArrowDown' });
    await tick();
    expect(document.activeElement).toBe(items()[1]);

    await fireEvent.keyDown(document.activeElement!, { key: 'ArrowUp' });
    await tick();
    expect(document.activeElement).toBe(items()[0]);

    // Left folds a group, Right opens it again.
    const count = items().length;
    await fireEvent.keyDown(items()[0], { key: 'ArrowLeft' });
    await tick();
    expect(items().length).toBeLessThan(count);
    await fireEvent.keyDown(items()[0], { key: 'ArrowRight' });
    await tick();
    expect(items().length).toBe(count);

    await fireEvent.keyDown(items()[0], { key: 'End' });
    await tick();
    expect(document.activeElement).toBe(items()[items().length - 1]);

    await fireEvent.keyDown(document.activeElement!, { key: 'Home' });
    await tick();
    expect(document.activeElement).toBe(items()[0]);
  });

  it('opens a file with Enter and shows Markdown as elements, never as HTML from the file', async () => {
    const { container } = render(Outbox, { run: 'r1', repository: '/repo', files, loose, read });
    await tick();

    const plan = item('loose:PLAN.md');
    plan.focus();
    await fireEvent.keyDown(plan, { key: 'Enter' });
    await vi.waitFor(() => expect(container.querySelector('.ls-md h1')?.textContent).toBe('Plan'));

    expect(container.querySelector('.vbody script')).toBeNull();
    expect(container.querySelector('.vbody')?.textContent).toContain('<script>alert(1)</script>');
    expect([...container.querySelectorAll('.vbody a')].map((link) => link.getAttribute('href'))).toEqual(['https://example.com']);
    expect(screen.getByText(/2 lines that looked like credentials were taken out/)).toBeTruthy();
    expect(screen.getByText('In a terminal: $ cat PLAN.md')).toBeTruthy();
  });

  it('shows a CSV as a table and a removed file as it was before', async () => {
    const { container } = render(Outbox, { run: 'r1', repository: '/repo', files, loose, read, picked: 'a1b2c3d:data/out.csv' });
    await vi.waitFor(() => expect(container.querySelector('.ls-csv td')?.textContent).toBe('alpha'));

    await fireEvent.click(item('e4f5a6b:src/App.cs').querySelector('.ti')!);
    await vi.waitFor(() => expect(screen.getByText(/e4f5a6b removed it/)).toBeTruthy());
    expect(screen.getByText('In a terminal: $ git -C /repo show e4f5a6b~1:src/App.cs')).toBeTruthy();
  });

  it('names a reported file from the repository, though the run reported its whole path', () => {
    const { container } = render(Outbox, { run: 'r1', repository: 'C:/repo', files: [], loose: [{ path: 'C:/repo/docs/PLAN.md', kind: 'plan', bytes: 12, node: 'planner' }], read });

    expect(container.querySelector('[data-item="loose:C:/repo/docs/PLAN.md"] .nm')?.textContent).toBe('docs/PLAN.md');
  });

  it('filters the tree as you type', async () => {
    render(Outbox, { run: 'r1', repository: '/repo', files, loose, read });

    await fireEvent.input(screen.getByRole('searchbox', { name: 'Find a file' }), { target: { value: 'csv' } });
    await tick();

    const shown = items().filter((one) => one.getAttribute('aria-expanded') === null && one.hasAttribute('data-item'));
    expect(shown.map((one) => one.getAttribute('data-item'))).toEqual(['a1b2c3d:data/out.csv']);

    await fireEvent.input(screen.getByRole('searchbox', { name: 'Find a file' }), { target: { value: 'nothing-like-this' } });
    expect(screen.getByText(/No delivered file matches/)).toBeTruthy();
  });

  it('takes the words the list query takes: each one, its node, and a minus to leave out', async () => {
    render(Outbox, { run: 'r1', repository: '/repo', files, loose, read });

    const leaves = () =>
      items().filter((one) => one.getAttribute('aria-expanded') === null && one.hasAttribute('data-item')).map((one) => one.getAttribute('data-item'));

    await fireEvent.input(screen.getByRole('searchbox', { name: 'Find a file' }), { target: { value: 'writer -csv' } });
    await tick();

    expect(leaves()).toEqual(['a1b2c3d:docs/README.md']);
  });
});

describe('Bin', () => {
  it('says Clear out runs back as a sentence before it goes', async () => {
    const { container } = render(Bin, { entries: [] });

    expect(container.querySelector('.sentence')?.textContent).toBe(
      'Moves the runs older than 30d to the bin, never the newest 20, and never one still going or one that left a branch nothing merged.',
    );
    expect(screen.getByText('$ loadout team runs prune --older-than 30d --keep 20 --dry-run')).toBeTruthy();
  });
});

describe('Handover', () => {
  const items = [
    { criterion: 'Green on the Unix CI legs', needs: 'needs-ci', todo: 'Push it and wait for CI.', checkedBy: 'nigel' },
    { criterion: 'End run checked by hand in Studio', needs: 'needs-person', todo: 'Press End run on a dead run.', checkedBy: null },
  ];

  it('offers a tick only on what is still open, by its number in the list', async () => {
    const oncheck = vi.fn(() => true);
    render(Handover, { run: 'r1', items, branches: ['teams-r1-implementer-1'], oncheck });

    const ticks = screen.getAllByRole('button', { name: /tick it off/ });
    expect(ticks).toHaveLength(1);
    expect(screen.getByText('✓ checked by nigel')).toBeTruthy();

    await fireEvent.click(ticks[0]);

    expect(oncheck).toHaveBeenCalledWith(2);
  });

  it('says the last open one judges the run again', () => {
    render(Handover, { run: 'r1', items });

    expect(screen.getByText('$ loadout team handover r1 --check 2 · the last one, so it is judged again')).toBeTruthy();
  });
});

describe('FollowUps', () => {
  const items = [
    { id: 'F1', title: 'Document --since', why: 'Nobody will find it otherwise', state: 'proposed' as const, task: null, by: null, reason: null },
    { id: 'F2', title: 'Colour the output', why: null, state: 'dismissed' as const, task: null, by: 'nigel', reason: 'not wanted' },
    { id: 'F3', title: 'Pin the clock', why: null, state: 'accepted' as const, task: 'pin-the-clock', by: 'nigel', reason: null },
  ];

  it('offers a decision only on what still waits, and says what became of the rest', async () => {
    const onaccept = vi.fn(() => true);
    render(FollowUps, { run: 'r1', items, onaccept });

    expect(screen.getByText('left for later · 1 of 3 waiting')).toBeTruthy();
    expect(screen.getByText('dismissed by nigel: not wanted')).toBeTruthy();
    expect(screen.getByText('✓ made the task pin-the-clock by nigel')).toBeTruthy();

    const accepts = screen.getAllByRole('button', { name: /Make it a task/ });
    expect(accepts).toHaveLength(1);
    expect(screen.getByText('$ loadout team follow-ups accept r1 F1')).toBeTruthy();

    await fireEvent.click(accepts[0]);

    expect(onaccept).toHaveBeenCalledWith('F1');
  });

  it('asks why before dismissing, and sends the reason given', async () => {
    const ondismiss = vi.fn(() => true);
    render(FollowUps, { run: 'r1', items, ondismiss });

    await fireEvent.click(screen.getByRole('button', { name: /Dismiss…/ }));
    expect(ondismiss).not.toHaveBeenCalled();

    await fireEvent.input(screen.getByRole('textbox', { name: /Why not/ }), { target: { value: 'done elsewhere' } });
    expect(screen.getByText('$ loadout team follow-ups dismiss r1 F1 --why "done elsewhere"')).toBeTruthy();

    await fireEvent.click(screen.getByRole('button', { name: /Dismiss it/ }));

    expect(ondismiss).toHaveBeenCalledWith('F1', 'done elsewhere');
  });
});

describe('RunCard', () => {
  it('counts the follow-ups still waiting, linked to the run', () => {
    render(RunCard, { run: { id: 'r1', goal: 'Add --since', team: 'iterating-project', word: 'done', followUps: 2 }, href: '#teams/r1' });

    const chip = screen.getByRole('link', { name: '2 follow-ups waiting' });
    expect(chip.getAttribute('href')).toBe('#teams/r1');
  });

  it('says nothing about follow-ups when none wait', () => {
    render(RunCard, { run: { id: 'r1', goal: 'Add --since', team: 'iterating-project', word: 'done' }, href: '#teams/r1' });

    expect(screen.queryByText(/follow-up/)).toBeNull();
  });

  it('marks the card while a notification about its run is open, a Problem first, and drops the mark once answered', async () => {
    const { toasts } = await import('../toasts.svelte');
    const asked = toasts.add({ level: 'needs', text: 'r1 is waiting for you', subject: { kind: 'run', ref: 'r1' } });
    toasts.add({ level: 'needs', text: 'a session also named r1', subject: { kind: 'session', ref: 'r1' } });
    toasts.add({ level: 'problem', text: 'r2 failed', subject: { kind: 'run', ref: 'r2' } });
    const { container } = render(RunCard, { run: { id: 'r1', goal: 'Add --since', team: 'iterating-project', word: 'waiting' }, href: '#teams/r1' });
    await tick();

    const mark = () => container.querySelector('.ls-run .top [data-mark]');
    expect(mark()?.getAttribute('data-mark')).toBe('needs');
    expect(mark()?.textContent).toBe('!Needs you');

    const failed = toasts.add({ level: 'problem', text: 'r1 round 3 failed', subject: { kind: 'run', ref: 'r1' } });
    await tick();
    expect(mark()?.getAttribute('data-mark')).toBe('problem');
    expect(mark()?.textContent).toBe('✕Problem · 2');

    toasts.settle(asked, 'Answered.');
    toasts.settle(failed, 'Seen.');
    await tick();
    expect(mark()).toBeNull();
    toasts.list = [];
  });
});

describe('BlockedRuns', () => {
  const handedOver: BlockedRead = {
    id: '20261025-0900-ab12',
    team: 'iterating-project',
    project: 'loadout-cli',
    task: 'fix-login',
    goal: 'Fix the login',
    kind: 'handover',
    ended: 'needs-decision: handed over 2 criterion(s) the run cannot meet itself',
    cost: 4.8,
    budget: 5,
    rounds: 3,
    roundLimit: 6,
    origin: null,
    follows: null,
    chain: 1,
    merged: [],
    unmerged: ['teams-20261025-0900-ab12'],
    lead: null,
    suggested: { action: 'set-aside', label: 'Set aside', reason: 'Nothing left is the run’s to do.', rule: 'handover' },
    offered: [{ action: 'set-aside', label: 'Set aside' }],
    raise: null,
  };

  it('sends a run that handed over to its page to tick them off, rather than suggesting setting it aside', () => {
    render(BlockedRuns, { runs: [handedOver], onresolve: async () => 'done' });

    expect(screen.getByRole('link', { name: 'Tick them off on its page' }).getAttribute('href')).toBe('#teams/20261025-0900-ab12');
    expect(screen.queryByText(/Suggested: Set aside/)).toBeNull();
  });

  it('still suggests for any other kind', () => {
    render(BlockedRuns, { runs: [{ ...handedOver, kind: 'blocked' }], onresolve: async () => 'done' });

    expect(screen.queryByRole('link', { name: 'Tick them off on its page' })).toBeNull();
    expect(screen.getByText(/Suggested: Set aside/)).toBeTruthy();
  });
});

describe('Grants', () => {
  const grants = [
    { role: 'role.implementer', rule: 'Bash(git status:*)', said: "'git status' commands", at: '2026-12-08T12:00:00Z' },
    { role: 'role.implementer', rule: 'Edit', said: 'Edit', at: null },
    { role: 'role.reviewer', rule: 'WebFetch(https://learn.microsoft.com/*)', said: 'fetches from learn.microsoft.com', at: null },
  ];

  it('starts folded, saying how many there are and across how many roles', () => {
    const { container } = render(Grants, { run: 'r1', grants });

    expect((container.querySelector('details') as HTMLDetailsElement).open).toBe(false);
    expect(screen.getByText('3 things · 2 roles')).toBeTruthy();
  });

  it('lists each grant under its role, with its revoke command', () => {
    render(Grants, { run: 'r1', grants, open: true });

    expect(screen.getByRole('heading', { name: 'role.implementer' })).toBeTruthy();
    expect(screen.getByRole('heading', { name: 'role.reviewer' })).toBeTruthy();
    expect(screen.getByText("'git status' commands")).toBeTruthy();
    expect(screen.getAllByRole('button', { name: /Revoke/ })).toHaveLength(3);
    expect(screen.getByText('$ loadout team grants revoke r1 --role role.implementer --rule Edit')).toBeTruthy();
  });

  it('takes back the one pressed, by its role and rule', async () => {
    const onrevoke = vi.fn(() => true);
    render(Grants, { run: 'r1', grants, onrevoke, open: true });

    await fireEvent.click(screen.getAllByRole('button', { name: /Revoke/ })[2]);

    expect(onrevoke).toHaveBeenCalledWith('role.reviewer', 'WebFetch(https://learn.microsoft.com/*)');
  });

  it('offers nothing to press while Studio is only watching', () => {
    const onrevoke = vi.fn(() => true);
    render(Grants, { run: 'r1', grants, onrevoke, disabledReason: 'Studio is only watching', open: true });

    for (const button of screen.getAllByRole('button', { name: /Revoke/ })) {
      expect((button as HTMLButtonElement).disabled || button.getAttribute('aria-disabled') === 'true').toBe(true);
    }
  });
});
