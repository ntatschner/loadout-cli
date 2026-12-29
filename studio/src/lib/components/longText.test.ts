// LongText: two lines and a Show all button, only where something is hidden.
// jsdom draws no boxes, so the heights here are stubbed: this checks what the
// component does with a measurement, not that the browser gives that one.
import { readFileSync } from 'node:fs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { tick } from 'svelte';
import { stubLines, type Lines } from './longTextFixture';
import LongText from './LongText.svelte';

const LONG = 'a long prompt '.repeat(20).trim();

let lines: Lines;

beforeEach(() => {
  lines = stubLines();
});

afterEach(() => {
  cleanup();
  lines.restore();
  vi.restoreAllMocks();
});

const clamped = (text: string) => screen.getByText(text).classList.contains('clamped');

describe('LongText', () => {
  it('shows no button where the text fits', () => {
    render(LongText, { text: 'Fix it' });

    expect(screen.getByText('Fix it')).toBeTruthy();
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('shows Show all where the text is cut off, and opens and closes it in place', async () => {
    render(LongText, { text: LONG });

    const button = screen.getByRole('button', { name: 'Show all' });
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(button.getAttribute('aria-controls')).toBe(screen.getByText(LONG).id);
    expect(clamped(LONG)).toBe(true);

    await fireEvent.click(button);

    expect(button.textContent).toBe('Show less');
    expect(button.getAttribute('aria-expanded')).toBe('true');
    expect(clamped(LONG)).toBe(false);

    await fireEvent.click(button);

    expect(button.textContent).toBe('Show all');
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(clamped(LONG)).toBe(true);
  });

  it('measures again when the width changes', async () => {
    render(LongText, { text: LONG });
    expect(screen.queryByRole('button')).toBeTruthy();

    await lines.width(1000);
    expect(screen.queryByRole('button')).toBeNull();

    await lines.width(40);
    expect(screen.queryByRole('button', { name: 'Show all' })).toBeTruthy();
  });

  it('measures again when the text changes', async () => {
    const { rerender } = render(LongText, { text: 'Fix it' });
    expect(screen.queryByRole('button')).toBeNull();

    await rerender({ text: LONG });
    expect(screen.queryByRole('button', { name: 'Show all' })).toBeTruthy();

    await rerender({ text: 'Fix it' });
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('measures opened text without clamping it, which could move the list it is in', async () => {
    render(LongText, { text: LONG });
    await fireEvent.click(screen.getByRole('button', { name: 'Show all' }));

    const changes: MutationRecord[] = [];
    const watcher = new MutationObserver((records) => changes.push(...records));
    watcher.observe(screen.getByText(LONG), { attributes: true });

    await lines.width(60);
    await tick();
    expect(screen.getByRole('button', { name: 'Show less' })).toBeTruthy();

    // Wide enough to fit: nothing is hidden either way, so there is no button.
    await lines.width(1000);
    expect(screen.queryByRole('button')).toBeNull();

    // Narrow again, and it is still open.
    await lines.width(40);
    expect(screen.getByRole('button', { name: 'Show less' })).toBeTruthy();
    expect(changes).toHaveLength(0);
    watcher.disconnect();
  });

  it('is clamped to two lines by the stylesheet', () => {
    const css = readFileSync('src/styles/components.css', 'utf-8');

    expect(css).toMatch(/\.ls-long-text\.clamped \{[^}]*-webkit-line-clamp: 2;[^}]*overflow: hidden;/);
  });
});
