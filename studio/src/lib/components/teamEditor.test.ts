// The team editor: each field runs the one command that changes it, a list
// is sent an item at a time, emptied is taken out, and a refusal keeps what
// was typed.
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/svelte';
import TeamEditor from './TeamEditor.svelte';
import { nodeRows, teamGroups, type ShownTeam } from '../teamFields';

const TEAM: ShownTeam = {
  name: 'crew',
  description: 'Does the work.',
  goal: 'Ship it',
  template: false,
  lead: 'lead',
  nodes: [
    { name: 'lead', role: 'role.project-lead', agent: '', model: 'opus', delegates: ['reviewer'], worktree: false, parallel: 1 },
    { name: 'reviewer', role: 'role.reviewer', agent: 'claude', model: '', delegates: [], worktree: true, parallel: 2, parameters: { department: 'support', desk: '2' }, allowed: ['Read', 'Bash(git log:*)'], denied: ['Edit'] },
  ],
  rules: {
    autonomy: 'supervised',
    budget: { usd: 25, uncapped: false, turnsPerNode: 40, wallClock: '4h' },
    gates: { outward: 'ask', merge: ['reviewer'], outwardAllowedWhenAutonomous: ['git.push'], deliver: 'pull-request' },
    allow: ['git apply'],
    allowOnRequest: ['npm install'],
    stopWhen: ['goal_met'],
    takeRecommendationAfter: '30m',
    onTimeout: 'once',
    quietLimit: '20m',
  },
  doneWhen: ['it works'],
  declarations: ['Say what you tried'],
  capabilities: ['remedies'],
  findings: [],
};

const row = (name: string) => screen.getByRole('group', { name });
const said = (button: HTMLElement) => button.closest('.ls-action')?.querySelector('.ls-cmd')?.textContent ?? '';

async function type(name: string, value: string) {
  const box = within(row(name)).getByLabelText(name);
  await (box.tagName === 'SELECT' ? fireEvent.change(box, { target: { value } }) : fireEvent.input(box, { target: { value } }));
}

describe('TeamEditor', () => {
  it('shows every field with what the team has', () => {
    const values = Object.fromEntries([...teamGroups(TEAM).flatMap((group) => group.rows), ...nodeRows(TEAM.nodes[1], [])].map((one) => [one.name, one.value]));

    expect(values).toEqual({
      autonomy: 'supervised',
      allow: 'git apply',
      'allow-on-request': 'npm install',
      'outward-allowed-when-autonomous': 'git.push',
      merge: 'reviewer',
      description: 'Does the work.',
      goal: 'Ship it',
      'done-when': 'it works',
      lead: 'lead',
      declarations: 'Say what you tried',
      capabilities: 'remedies',
      budget: '25',
      'turns-per-node': '40',
      'quiet-limit': '20m',
      'take-recommendation-after': '30m',
      'on-timeout': 'once',
      deliver: 'pull-request',
      'nodes.reviewer.role': 'role.reviewer',
      'nodes.reviewer.agent': 'claude',
      'nodes.reviewer.model': '',
      'nodes.reviewer.delegates': '',
      'nodes.reviewer.worktree': 'true',
      'nodes.reviewer.parallel': '2',
      'nodes.reviewer.parameters': 'department=support\ndesk=2',
    });
  });

  it('sends a list one item at a time, and shows the command first', async () => {
    const onchange = vi.fn(async () => true);
    render(TeamEditor, { team: TEAM, onchange });

    expect(within(row('allow-on-request')).queryByRole('button', { name: /Set it/ })).toBeNull();
    await type('allow-on-request', 'npm install\n\n npx playwright install \n');

    const set = within(row('allow-on-request')).getByRole('button', { name: /Set it/ });
    expect(said(set)).toBe("$ loadout team set crew allow-on-request 'npm install' 'npx playwright install'");
    await fireEvent.click(set);

    expect(onchange).toHaveBeenCalledWith('team set', ['crew', 'allow-on-request', 'npm install', 'npx playwright install'], expect.any(String));
  });

  it('takes out what is emptied, but not what a team needs', async () => {
    const onchange = vi.fn(async () => true);
    render(TeamEditor, { team: TEAM, onchange });

    await type('budget', '');
    await fireEvent.click(within(row('budget')).getByRole('button', { name: /Clear it/ }));
    expect(onchange).toHaveBeenCalledWith('team unset', ['crew', 'budget'], expect.any(String));

    await type('nodes.reviewer.role', ' ');
    await fireEvent.click(within(row('nodes.reviewer.role')).getByRole('button', { name: /Clear it/ }));
    expect(onchange).toHaveBeenCalledTimes(1);
  });

  it('keeps what was typed when the change is refused', async () => {
    render(TeamEditor, { team: TEAM, onchange: async () => false });

    await type('autonomy', 'autonomous');
    await fireEvent.click(within(row('autonomy')).getByRole('button', { name: /Set it/ }));

    expect((within(row('autonomy')).getByLabelText('autonomy') as HTMLSelectElement).value).toBe('autonomous');
  });

  it('adds a node, and takes one out only when asked twice', async () => {
    const onchange = vi.fn(async () => true);
    render(TeamEditor, { team: TEAM, roles: ['role.reviewer', 'role.verifier'], onchange });

    await fireEvent.click(screen.getByRole('button', { name: /Add it/ }));
    expect(onchange).not.toHaveBeenCalled();

    await fireEvent.input(screen.getByLabelText('Its name'), { target: { value: 'checker' } });
    await fireEvent.change(screen.getByLabelText('The role it plays'), { target: { value: 'role.verifier' } });
    await fireEvent.change(screen.getByLabelText('Who may ask for it'), { target: { value: 'reviewer' } });
    await fireEvent.click(screen.getByRole('button', { name: /Add it/ }));
    expect(onchange).toHaveBeenCalledWith('team node add', ['crew', 'checker', '--role', 'role.verifier', '--briefed-by', 'reviewer'], expect.any(String));

    // The lead can't be taken out, so there is one button and it is the reviewer's.
    onchange.mockClear();
    await fireEvent.click(screen.getByRole('button', { name: /Take it out of the team/ }));
    expect(onchange).not.toHaveBeenCalled();
    await fireEvent.click(screen.getByRole('button', { name: /Yes, take reviewer out/ }));
    expect(onchange).toHaveBeenCalledWith('team node remove', ['crew', 'reviewer'], expect.any(String));
  });

  it('says what a role may and may never run', () => {
    render(TeamEditor, { team: TEAM });

    expect(screen.getByText('What it may run without asking (2)')).toBeTruthy();
    expect(screen.getByText('Bash(git log:*)')).toBeTruthy();
    expect(screen.getByText('What it may never run (1)')).toBeTruthy();
  });

  it('shows a choice the file spells another way', () => {
    render(TeamEditor, { team: TEAM });

    expect((within(row('on-timeout')).getByLabelText('on-timeout') as HTMLSelectElement).value).toBe('once');
  });

  it('copies a role so its lists can be changed', async () => {
    const onchange = vi.fn(async () => true);
    render(TeamEditor, { team: TEAM, onchange });

    await fireEvent.click(screen.getByRole('button', { name: /Copy the role to change it/ }));
    expect(onchange).toHaveBeenCalledWith('instructions export', ['role.reviewer'], expect.any(String));
  });

  it('changes nothing while Studio is only watching', async () => {
    const onchange = vi.fn(async () => true);
    render(TeamEditor, { team: TEAM, disabledReason: 'Studio is only watching', onchange });

    await type('budget', '5');
    await fireEvent.click(within(row('budget')).getByRole('button', { name: /Set it/ }));
    expect(onchange).not.toHaveBeenCalled();
  });
});
