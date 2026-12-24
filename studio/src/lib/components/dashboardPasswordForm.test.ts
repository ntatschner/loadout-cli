// Settings > Signing in: the dashboard password. It reads where things stand
// with 'loadout dashboard password status', sends a new password with the
// current one whenever one is set, and leaves unlocking to the terminal.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import type { PasswordChange } from '../api';

const sent: PasswordChange[] = [];
const read: { path: string; words: string[] }[] = [];
let standing: unknown;
let refuse: Error | null = null;

const place = (failures = 0, locked = false) => ({ failures, locked, lastFailure: null, waitSeconds: 0 });

vi.mock('../api', async (original) => {
  const real = await original<typeof import('../api')>();

  return {
    ...real,
    readJson: vi.fn(async (path: string, words: string[] = []) => {
      read.push({ path, words });

      return standing;
    }),
    changePassword: vi.fn(async (change: PasswordChange) => {
      if (refuse) {
        throw refuse;
      }

      sent.push(change);

      return { set: true };
    }),
  };
});

const { default: DashboardPasswordForm } = await import('./DashboardPasswordForm.svelte');
const { Refused } = await import('../api');

async function type(label: string, value: string) {
  await fireEvent.input(screen.getByLabelText(label), { target: { value } });
}

describe('the dashboard password on Settings', () => {
  beforeEach(() => {
    sent.length = 0;
    read.length = 0;
    refuse = null;
    standing = { set: false, setAt: null, longEnoughForLink: false, local: place(), link: place() };
  });

  afterEach(() => vi.clearAllMocks());

  it('reads where things stand with the status command', async () => {
    render(DashboardPasswordForm);

    expect(await screen.findByText('not set')).toBeTruthy();
    expect(read).toContainEqual({ path: 'dashboard password status', words: [] });
  });

  it('sets a first password once it is long enough and typed the same twice', async () => {
    render(DashboardPasswordForm);
    await screen.findByText('not set');

    await type('Password or PIN', '12345');
    await type('The same again', '12345');
    expect(screen.getByText(/at least 6 characters/)).toBeTruthy();

    await type('Password or PIN', 'tryme-123');
    await type('The same again', 'tryme-12');
    expect(screen.getByText(/do not match/)).toBeTruthy();

    await type('The same again', 'tryme-123');
    await fireEvent.click(screen.getByRole('button', { name: /set it/i }));

    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({ action: 'set', password: 'tryme-123', current: undefined, signOutEverywhere: false });
  });

  it('asks for the current password before changing or forgetting one', async () => {
    standing = { set: true, setAt: '2026-12-24T10:00:00Z', longEnoughForLink: true, local: place(), link: place() };
    render(DashboardPasswordForm);
    await screen.findByLabelText('Current password');

    await type('New password', 'a longer secret');
    await type('The same again', 'a longer secret');
    expect(screen.getAllByText(/current password first/).length).toBeGreaterThan(0);

    await type('Current password', 'tryme-123');
    await fireEvent.click(screen.getByRole('button', { name: /forget it/i }));

    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({ action: 'clear', current: 'tryme-123', password: undefined });
  });

  it('shows the daemon refusal where it can be read', async () => {
    standing = { set: true, setAt: null, longEnoughForLink: false, local: place(1), link: place() };
    refuse = new Refused('The current password is wrong, so nothing was changed.', 401);
    render(DashboardPasswordForm);
    await screen.findByLabelText('Current password');

    await type('Current password', 'not it');
    await fireEvent.click(screen.getByRole('button', { name: /forget it/i }));

    expect((await screen.findByRole('alert')).textContent).toContain('current password is wrong');
  });

  it('points a lockout at the terminal, where it is lifted', async () => {
    standing = { set: true, setAt: null, longEnoughForLink: true, local: place(10, true), link: place() };
    render(DashboardPasswordForm);

    expect(await screen.findByText('locked after 10 wrong attempts')).toBeTruthy();
    expect(screen.getByText('$ loadout dashboard password unlock')).toBeTruthy();
  });
});
