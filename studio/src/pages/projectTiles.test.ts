// The counts on a project's tile: a set place for each from the first draw,
// blank until its read ends. jsdom has no layout, so no height or position is
// measured here: this checks the places are there and what each says, and the
// stylesheet's rules that fix their size.
import { readFileSync } from 'node:fs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor } from '@testing-library/svelte';

const PLACES = ['doing', 'blocked', 'health', 'ideas'];
const LISTED = ['website', 'elsewhere'].map((id) => ({ id, name: id, available: id === 'website', path: `C:/example/${id}`, defaultAgent: 'claude', pinned: false }));

// Each read of a count is held until the test answers it.
interface Held { answer: (value: unknown) => void; refuse: () => void }
const held: Record<string, Held> = {};

vi.mock('../lib/api', async (original) => {
  const real = await original<typeof import('../lib/api')>();

  return {
    ...real,
    readJson: vi.fn((path: string, words: string[] = []) => {
      if (path === 'project list') {
        return Promise.resolve({ projects: LISTED, recorded: LISTED.length });
      }

      return new Promise((resolve, reject) => {
        held[path === 'task list' ? `task list ${words[1]}` : path] = { answer: resolve, refuse: () => reject(new real.Refused('It could not be read.', 400)) };
      });
    }),
  };
});

const { default: Projects } = await import('./Projects.svelte');
const { default: ProjectTile } = await import('../lib/components/ProjectTile.svelte');

const tile = (id: string) => document.querySelector<HTMLElement>(`a[href="#projects/${id}"]`)!;
const places = (of: HTMLElement) => [...of.querySelectorAll<HTMLElement>('.counts > [data-count]')];
const says = (of: HTMLElement) => places(of).map((one) => one.textContent!.trim());

const TASKS = { tasks: [{ id: 'a', title: 'A', state: 'doing' }, { id: 'b', title: 'B', state: 'doing' }, { id: 'c', title: 'C', state: 'blocked' }] };
const DRIFT = [{ project: 'website', findings: [{ name: 'x', severity: 'Warning', detail: '', fixable: true }] }];
const IDEAS = { ideas: [{ project: 'website', stage: 'new' }] };

beforeEach(() => {
  for (const key of Object.keys(held)) {
    delete held[key];
  }
});

afterEach(cleanup);

async function wall() {
  render(Projects, { rest: [], onlaunch: () => undefined });
  await waitFor(() => expect(tile('website')).toBeTruthy());
  await waitFor(() => expect(Object.keys(held)).toContain('idea list'));
}

describe('the places for counts on the Projects wall', () => {
  it('are all there, blank and unread, before any count arrives', async () => {
    await wall();

    for (const id of ['website', 'elsewhere']) {
      expect(places(tile(id)).map((one) => one.dataset.count)).toEqual(PLACES);
      expect(says(tile(id))).toEqual(['', '', '', '']);
      expect(places(tile(id)).every((one) => one.getAttribute('aria-hidden') === 'true')).toBe(true);
    }
  });

  it('are filled one by one, in place, as each read ends', async () => {
    await wall();
    const before = places(tile('website'));

    held['idea list'].answer(IDEAS);
    await waitFor(() => expect(says(tile('website'))).toEqual(['', '', '', '1 idea']));

    held['task list website'].answer(TASKS);
    await waitFor(() => expect(says(tile('website'))).toEqual(['2 doing', '1 blocked', '', '1 idea']));

    held['drift'].answer(DRIFT);
    await waitFor(() => expect(says(tile('website'))).toEqual(['2 doing', '1 blocked', '1 to put right', '1 idea']));

    expect(places(tile('website'))).toEqual(before);
    expect(places(tile('website')).some((one) => one.hasAttribute('aria-hidden'))).toBe(false);
    // The other tile's tasks are still being read.
    expect(says(tile('elsewhere'))).toEqual(['', '', '✓ healthy', '']);
  });

  const FAILURES: [string, string, string[]][] = [
    ['task list website', 'first', ['', '', '1 to put right', '1 idea']],
    ['task list website', 'last', ['', '', '1 to put right', '1 idea']],
    ['drift', 'first', ['2 doing', '1 blocked', '', '1 idea']],
    ['drift', 'last', ['2 doing', '1 blocked', '', '1 idea']],
    ['idea list', 'first', ['2 doing', '1 blocked', '1 to put right', '']],
    ['idea list', 'last', ['2 doing', '1 blocked', '1 to put right', '']],
  ];

  it.each(FAILURES)('leave blank only what %s would have said when it fails %s', async (failed, when, expected) => {
    await wall();
    const answers: Record<string, unknown> = { 'task list website': TASKS, 'drift': DRIFT, 'idea list': IDEAS };

    const others = () => Object.keys(answers).filter((one) => one !== failed).forEach((path) => held[path].answer(answers[path]));
    const settle = () => new Promise((resolve) => setTimeout(resolve));

    if (when === 'first') {
      held[failed].refuse();
      await settle();
      others();
    } else {
      others();
      await waitFor(() => expect(says(tile('website'))).toEqual(expected));
      held[failed].refuse();
      await settle();
    }

    await waitFor(() => expect(says(tile('website'))).toEqual(expected));
    expect(places(tile('website')).map((one) => one.dataset.count)).toEqual(PLACES);
    expect(tile('website').querySelector('.counts')!.textContent).not.toContain('0');
  });
});

describe('ProjectTile', () => {
  it('says a count that was read as nought, and not one that was not read', () => {
    render(ProjectTile, { project: { id: 'website', name: 'website' }, href: '#projects/website', doing: 0 });

    expect(screen.getByRole('link')).toBeTruthy();
    expect(says(tile('website'))).toEqual(['0 doing', '', '', '']);
  });

  it('has its places sized by the stylesheet and not by what is in them', () => {
    const css = readFileSync('src/styles/components.css', 'utf-8');
    const counts = css.match(/\.ls-ptile \.counts \{([^}]*)\}/)![1];
    const one = css.match(/\.ls-ptile \.counts > \[data-count\] \{([^}]*)\}/)![1];

    expect(counts).toMatch(/display: grid;/);
    expect(counts).toMatch(/grid-template-columns: minmax\(0, \d+fr\) minmax\(0, \d+fr\);/);
    expect(counts).toMatch(/grid-template-rows: repeat\(2, 1\.5em\);/);
    expect(one).toMatch(/white-space: nowrap;/);
    expect(one).toMatch(/overflow: hidden;/);
  });
});
