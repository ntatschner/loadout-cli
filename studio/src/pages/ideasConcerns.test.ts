// Concerns and the objectivity level on the Ideas page: a concern is kept,
// dropped or answered with the same commands as an addition, the level picker
// runs 'idea level', the warning for a round that worked at another level is
// shown, and a kept concern that disagrees with the chosen option is shown in
// the plan preview, whose Confirm then passes --yes.
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/svelte';
import type { Job } from '../lib/api';

const runs: [string, string[]][] = [];
const job = (path: string): Job => ({ id: 'j1', path, line: '', state: 'running', exitCode: null, startedAt: '', endedAt: null, truncated: false, output: '', error: '' });

const disagreement = "C1 argues for 'SQLite' in Storage, but 'Plain file' is chosen.";

vi.mock('../lib/api', async (original) => {
  const real = await original<typeof import('../lib/api')>();

  return {
    ...real,
    readJson: vi.fn(async (path: string) => {
      if (path === 'idea list') {
        return { ideas: [{ id: 'i1', title: 'An idea', project: 'p', stage: 'proposed', state: 'open', unanswered: 0, running: false }] };
      }

      if (path === 'idea show') {
        return {
          id: 'i1', project: 'p', stage: 'proposed', ask: 'Ask', questions: [], accepted: null,
          level: { effective: 'challenge', source: 'idea', own: 'challenge', changed: true },
          plan: {
            revision: 2, title: 'Status page', understanding: 'A page.', level: 'balanced', echo: 'as-asked',
            levelWarning: 'The round was sent at balanced, but the agent said it worked at as-asked.',
            layers: [], additions: [],
            concerns: [
              {
                id: 'C1', what: 'A plain file loses checks.', why: 'Two writers race.', insteadDo: 'Use SQLite.',
                layer: 'Storage', option: 'SQLite', sources: ['https://sqlite.org/whentouse.html', 'javascript:alert(1)'], verdict: 'keep',
              },
            ],
            disagreements: [disagreement],
            doneWhen: ['every host is listed'], placement: { slug: 'p', isNew: false, name: 'P', reason: 'it is about p' },
          },
        };
      }

      if (path === 'idea plan') {
        return { id: 'i1', project: 'p', state: 'preview', markdown: '# Status page\n', hash: 'abc123', undecided: [], gapFilled: [], disagreements: [disagreement] };
      }

      return new Promise(() => undefined);
    }),
    memory: { ...real.memory, projects: vi.fn(async () => [{ slug: 'p', name: 'P' }]) },
    commands: {
      ...real.commands,
      run: vi.fn(async (path: string, words: string[]) => {
        runs.push([path, words]);

        return job(path);
      }),
      jobs: vi.fn(async () => []),
    },
  };
});

const { default: Ideas } = await import('./Ideas.svelte');

async function opened() {
  runs.length = 0;
  render(Ideas, { rest: ['p', 'i1'] });
  await vi.waitFor(() => expect(screen.getAllByRole('region', { name: /Concern C1/ }).length).toBeGreaterThan(0));

  return screen.getAllByRole('region', { name: /Concern C1/ }).at(-1)!;
}

describe('Concerns and the level on the Ideas page', () => {
  it('draws a concern with what to do instead, what it argues for and only web addresses as links', async () => {
    const card = await opened();

    expect(card.textContent).toContain('Instead: Use SQLite.');
    expect(card.textContent).toContain('Argues for SQLite in Storage');

    const links = Array.from(card.querySelectorAll('a'));
    expect(links.map((a) => a.getAttribute('href'))).toEqual(['https://sqlite.org/whentouse.html']);
    expect(links[0].getAttribute('rel')).toContain('noopener');
    expect(card.textContent).toContain('javascript:alert(1)');
  });

  it('drops a concern with idea drop, as an addition is dropped', async () => {
    const card = await opened();

    const drop = Array.from(card.querySelectorAll('button')).find((b) => b.textContent?.includes('Drop it'))!;
    await fireEvent.click(drop);

    await vi.waitFor(() => expect(runs.length).toBe(1));
    expect(runs[0]).toEqual(['idea drop', ['i1', 'C1', '--project', 'p']]);
  });

  it('sets the level with idea level and says the plan was made at another', async () => {
    await opened();

    const picker = screen.getAllByLabelText('Level').at(-1) as HTMLSelectElement;
    expect(picker.value).toBe('challenge');
    expect(screen.getAllByText(/the plan there now was made at balanced/).length).toBeGreaterThan(0);
    expect(screen.getAllByText(/worked at as-asked/).length).toBeGreaterThan(0);

    await fireEvent.change(picker, { target: { value: 'default' } });

    await vi.waitFor(() => expect(runs.length).toBe(1));
    expect(runs[0]).toEqual(['idea level', ['i1', 'default', '--project', 'p']]);
  });

  it('shows a disagreement in the plan preview and accepts anyway with --yes', async () => {
    await opened();

    const accepts = screen.getAllByRole('button', { name: 'Accept the plan' });
    await fireEvent.click(accepts[accepts.length - 1]);
    await vi.waitFor(() => expect(screen.getAllByRole('button', { name: 'Accept anyway' }).length).toBeGreaterThan(0));

    const dialog = screen.getByRole('dialog', { name: 'Read the plan, then confirm' });
    expect(dialog.textContent).toContain(disagreement);
    expect(runs).toEqual([]);

    const anyway = screen.getAllByRole('button', { name: 'Accept anyway' });
    await fireEvent.click(anyway[anyway.length - 1]);

    await vi.waitFor(() => expect(runs.length).toBe(1));
    expect(runs[0]).toEqual(['idea accept', ['i1', '--project', 'p', '--to', 'p', '--plan-hash=abc123', '--yes']]);
  });
});
