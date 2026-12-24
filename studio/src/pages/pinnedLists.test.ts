// The lists beside what they pick, on Memory, Commands, Activity and Ideas.
// jsdom draws no boxes, so this checks the two halves the layout is made of:
// the stylesheets' rules, read as lane.test.ts reads them, and what the pages
// put on their elements. Whether anything moves on screen needs a browser.
import { readFileSync } from 'node:fs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/svelte';
import type { Job, StudioCommand } from '../lib/api';

const CATALOGUE = Array.from({ length: 40 }, (_, at) => ({ path: `sample ${at}`, description: `Does thing ${at}`, category: 'Samples', example: '', runnable: true, reach: { page: 'commands', effect: 'read', reason: null, changesOnlyWith: null }, arguments: [], options: [] })) as unknown as StudioCommand[];
const JOBS = Array.from({ length: 40 }, (_, at) => ({ id: `j${at}`, path: `sample ${at}`, line: `loadout sample ${at}`, state: 'done', exitCode: 0, startedAt: '2026-12-17T10:00:00Z', endedAt: '2026-12-17T10:00:02Z', truncated: false, output: 'Done.', error: '', origin: null })) as unknown as Job[];

vi.mock('../lib/api', async (original) => {
  const real = await original<typeof import('../lib/api')>();

  return { ...real, commands: { ...real.commands, catalogue: vi.fn(async () => CATALOGUE), jobs: vi.fn(async () => JOBS), job: vi.fn(async (id: string) => JOBS.find((one) => one.id === id)) } };
});

const { studio } = await import('../lib/state.svelte');
const { default: Commands } = await import('./Commands.svelte');
const { default: Activity } = await import('./Activity.svelte');
const { default: StoreList } = await import('../lib/components/StoreList.svelte');

/** A list 300px tall at 100px down the window, its entries 50px each. */
function boxes() {
  vi.spyOn(HTMLElement.prototype, 'clientHeight', 'get').mockImplementation(function (this: HTMLElement) {
    return this.classList.contains('pinlist') ? 300 : 0;
  });
  vi.spyOn(HTMLElement.prototype, 'scrollHeight', 'get').mockImplementation(function (this: HTMLElement) {
    return this.classList.contains('pinlist') ? 2000 : 0;
  });
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
    const list = this.closest<HTMLElement>('.pinlist');

    if (!list || this === list) {
      return new DOMRect(0, 100, 280, 300);
    }

    return new DOMRect(0, 100 + [...list.querySelectorAll('li a')].indexOf(this) * 50 - list.scrollTop, 280, 50);
  });
}

let sheet: HTMLStyleElement;

beforeEach(() => {
  sheet = document.createElement('style');
  sheet.textContent = '.pinlist { overflow-y: auto; }';
  document.head.append(sheet);
});

afterEach(() => {
  cleanup();
  sheet.remove();
  vi.restoreAllMocks();
  studio.jobs = [];
});

describe('the entry an address names', () => {
  it('is brought into view in the Commands list, moving only that list', async () => {
    boxes();
    const scrolled = vi.spyOn(window, 'scrollTo').mockImplementation(() => undefined);
    render(Commands, { rest: ['sample', '30'], onlaunch: () => undefined });

    // Entry 30 ends 1550px down a list showing 300px of itself.
    await vi.waitFor(() => expect(screen.getByRole('complementary', { name: 'Commands' }).scrollTop).toBe(1250));
    expect(scrolled).not.toHaveBeenCalled();
  });

  it('is brought into view in the Activity list', async () => {
    boxes();
    studio.jobs = JOBS;
    render(Activity, { rest: ['job', 'j30'] });

    const list = screen.getByRole('complementary', { name: 'Activity' });
    const at = [...list.querySelectorAll('li a')].findIndex((one) => one.getAttribute('aria-current') === 'page');
    expect(at).toBeGreaterThan(6);
    await vi.waitFor(() => expect(list.scrollTop).toBe((at + 1) * 50 - 300));
  });

  it('is brought into view in the Memory list, and one already in view is left alone', async () => {
    boxes();
    const topics = Array.from({ length: 40 }, (_, at) => ({ name: `topic-${at}` }));
    const props = { stores: [{ key: 'project', label: 'This project', topics }], href: (store: string, name: string) => `#${store}/${name}`, picked: { store: 'project', name: 'topic-30' } };
    const { rerender } = render(StoreList, props);
    const list = screen.getByRole('navigation', { name: 'Topics' });

    await vi.waitFor(() => expect(list.scrollTop).toBe(1250));
    await rerender({ ...props, picked: { store: 'project', name: 'topic-28' } });
    expect(list.scrollTop).toBe(1250);
  });

  it('does not pull a list you scrolled back when it is read again', async () => {
    boxes();
    const topics = Array.from({ length: 40 }, (_, at) => ({ name: `topic-${at}` }));
    const props = { stores: [{ key: 'project', label: 'This project', topics }], href: (store: string, name: string) => `#${store}/${name}`, picked: { store: 'project', name: 'topic-30' } };
    const { rerender } = render(StoreList, props);
    const list = screen.getByRole('navigation', { name: 'Topics' });
    await vi.waitFor(() => expect(list.scrollTop).toBe(1250));

    list.scrollTop = 0;
    await rerender({ ...props, stores: [{ key: 'project', label: 'This project', topics: [...topics] }], picked: { store: 'project', name: 'topic-30' } });
    expect(list.scrollTop).toBe(0);
  });
});

describe('the layout, marked open', () => {
  it('is open on Commands only with a command chosen', async () => {
    const { container, rerender } = render(Commands, { rest: [], onlaunch: () => undefined });
    await screen.findByText('sample 3');
    expect(container.querySelector('.memory')!.classList.contains('open')).toBe(false);

    await rerender({ rest: ['sample', '3'] });
    expect(container.querySelector('.memory')!.classList.contains('open')).toBe(true);
  });

  it('is open on Activity only with an entry chosen', async () => {
    studio.jobs = JOBS;
    const { container, rerender } = render(Activity, { rest: [] });
    expect(container.querySelector('.memory')!.classList.contains('open')).toBe(false);

    await rerender({ rest: ['job', 'j3'] });
    expect(container.querySelector('.memory')!.classList.contains('open')).toBe(true);
  });
});

const read = (name: string) => readFileSync(`src/styles/${name}.css`, 'utf-8').replace(/\/\*[\s\S]*?\*\//g, '');

/** The rules inside every at-rule that opens with these words, up to its closing brace. */
function within(css: string, opening: string): string {
  let found = '';

  for (let at = css.indexOf(opening); at >= 0; at = css.indexOf(opening, at + 1)) {
    let depth = 0;
    let end = css.indexOf('{', at);

    do {
      depth += css[end] === '{' ? 1 : css[end] === '}' ? -1 : 0;
      end++;
    } while (depth);

    found += css.slice(at, end);
  }

  return found;
}

const STATIC = '{ position: static; max-height: none; overflow: visible; }';

describe('the one rule the lists share', () => {
  const pages = read('pages');
  const studioCss = read('studio');

  it('is on all four lists', () => {
    for (const [file, list] of [['pages/Commands', 'memside pinlist'], ['pages/Activity', 'memside pinlist'], ['pages/Ideas', 'shelf pinlist'], ['lib/components/StoreList', 'ls-stores pinlist']]) {
      expect(readFileSync(`src/${file}.svelte`, 'utf-8'), file).toContain(`class="${list}"`);
    }
  });

  it('pins below the mode bar, with a height limit and its own scroll', () => {
    expect(pages).toMatch(/\n\.pinlist \{ --pin-top: calc\(var\(--ls-focus-top\) \+ 13px\);[^}]*position: sticky; top: var\(--pin-top\); max-height: calc\(100vh - var\(--pin-top\) - var\(--pin-rest\)\); overflow: auto;/);
  });

  it('makes room for the notification lane', () => {
    expect(pages).toMatch(/\[data-lane\] \.pinlist \{ --pin-top: calc\(var\(--ls-focus-top\) \+ var\(--ls-lane-h\) \+ 13px\); \}/);
  });

  it('clears no mode bar in a split pane that scrolls itself', () => {
    expect(within(pages, '@media (min-width: 1100px)')).toMatch(/\.ls-beside \.pinlist \{ --pin-top: 14px;/);
  });

  it('is dropped wherever the columns stack', () => {
    expect(within(pages, '@media (max-width: 860px)')).toContain(`.shelf, .memside ${STATIC}`);
    expect(within(pages, '@media (max-width: 760px)')).toContain(`.memgrid > .ls-stores ${STATIC}`);
    expect(within(pages, '@container page (max-width: 900px)')).toContain(`.pinlist ${STATIC}`);
    expect(pages).toContain(`[data-mode="minimal"] .ls-qpage .all .pinlist, .ls-focus .pinlist ${STATIC}`);
  });

  it('puts what is chosen above the list where they stack', () => {
    for (const at of ['@media (max-width: 860px)', '@container page (max-width: 900px)']) {
      expect(within(studioCss, at), at).toContain('.memory { grid-template-columns: minmax(0, 1fr); }');
      expect(within(studioCss, at), at).toContain('.memory.open > .memmain { order: -1; }');
    }
  });
});
