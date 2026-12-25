// What a team page can change, field by field: the name 'loadout team set'
// knows it by, what it does in a sentence, and what the team has now.
export interface ShownNode {
  name: string;
  role: string;
  agent?: string;
  model?: string;
  mode?: string;
  deliverable?: string;
  delegates: string[];
  worktree: boolean;
  parallel: number;
  allowed?: string[];
  denied?: string[];
  /** Values its role takes, such as a department. */
  parameters?: Record<string, string>;
}

export interface ShownTeam {
  name: string;
  description: string;
  goal?: string;
  template: boolean;
  lead: string;
  origin?: string;
  /** Why this team can't be changed here, for one that ships or came from a pack. */
  fixedBecause?: string | null;
  nodes: ShownNode[];
  rules: {
    autonomy: string;
    budget: { usd?: number | null; uncapped: boolean; turnsPerNode?: number | null; wallClock?: string | null };
    gates: { outward: string; merge: string[]; outwardAllowedWhenAutonomous: string[]; deliver?: string };
    allow?: string[];
    allowOnRequest?: string[];
    stopWhen: string[];
    takeRecommendationAfter?: string | null;
    onTimeout?: string | null;
    quietLimit?: string | null;
  };
  doneWhen: string[];
  declarations?: string[];
  capabilities?: string[];
  findings: { kind: string; detail: string }[];
}

export interface TeamFieldRow {
  /** The field, as 'team set' names it. */
  name: string;
  what: string;
  kind: 'text' | 'long' | 'list' | 'flag' | 'choice';
  value: string;
  options?: string[];
  /** A team can't do without it, so it can be changed and not cleared. */
  required?: boolean;
  placeholder?: string;
}

export interface TeamFieldGroup {
  title: string;
  rows: TeamFieldRow[];
}

const lines = (all: string[] | undefined | null) => (all ?? []).join('\n');
const text = (one: string | number | undefined | null) => (one === undefined || one === null ? '' : String(one));

/** The words 'team set' takes for a value: each line of a list, or the one value. */
export const wordsOf = (row: TeamFieldRow, value: string): string[] =>
  row.kind === 'list'
    ? value
        .split('\n')
        .map((line) => line.trim())
        .filter(Boolean)
    : value.trim()
      ? [value.trim()]
      : [];

/** The whole team's fields, in the order somebody setting one up meets them. */
export function teamGroups(team: ShownTeam): TeamFieldGroup[] {
  const { rules } = team;
  const nodes = team.nodes.map((node) => node.name);

  return [
    {
      title: 'What it may do without you',
      rows: [
        { name: 'autonomy', what: 'How much it asks. A supervised run asks you; an autonomous one never waits for an answer.', kind: 'choice', options: ['manual', 'supervised', 'autonomous'], value: rules.autonomy },
        { name: 'allow', what: 'Commands every node may run from the start, beyond what its role allows. One a line.', kind: 'list', value: lines(rules.allow), placeholder: 'git apply' },
        { name: 'allow-on-request', what: 'Commands the lead may turn on when a node needs one, even in an autonomous run. Anything else it asks for stops the run. One a line.', kind: 'list', value: lines(rules.allowOnRequest), placeholder: 'npm install' },
        { name: 'outward-allowed-when-autonomous', what: 'Actions that leave this machine an autonomous run may take, such as git.push. This machine has to agree as well, with team-outward-allowed.', kind: 'list', value: lines(rules.gates.outwardAllowedWhenAutonomous) },
        { name: 'merge', what: 'The nodes that must pass a change before it is merged. One a line.', kind: 'list', value: lines(rules.gates.merge) },
      ],
    },
    {
      title: 'What it is for',
      rows: [
        { name: 'description', what: 'What it does, in a sentence.', kind: 'text', value: text(team.description) },
        { name: 'goal', what: 'What the team is for, whatever a run is about. Every node reads it.', kind: 'long', value: text(team.goal) },
        { name: 'done-when', what: 'What a run is judged on when whoever starts it doesn’t say. One a line.', kind: 'list', value: lines(team.doneWhen) },
        { name: 'lead', what: 'The node that reports to you.', kind: 'choice', options: nodes, value: team.lead, required: true },
        { name: 'declarations', what: 'Rules every node follows in every run. They go in its brief, and can’t raise what it may do. One a line.', kind: 'list', value: lines(team.declarations) },
        { name: 'capabilities', what: 'What the rules above rely on, such as remedies, which gives the team somewhere to keep fixes. One a line.', kind: 'list', value: lines(team.capabilities), placeholder: 'remedies' },
      ],
    },
    {
      title: 'When it stops',
      rows: [
        { name: 'budget', what: 'What a run may spend in US dollars, or none for no cap.', kind: 'text', value: rules.budget.uncapped ? 'none' : text(rules.budget.usd) },
        { name: 'turns-per-node', what: 'The most turns a node may take.', kind: 'text', value: text(rules.budget.turnsPerNode) },
        { name: 'quiet-limit', what: 'How long a node may say nothing before it is stopped, such as 20m.', kind: 'text', value: text(rules.quietLimit) },
        { name: 'take-recommendation-after', what: 'How long a question waits for you before the lead’s recommendation is taken, such as 30m.', kind: 'text', value: text(rules.takeRecommendationAfter) },
        { name: 'on-timeout', what: 'What happens when nobody answers in time: take the recommendation, ask the lead to think again once and then take it, or ask it every time.', kind: 'choice', options: ['recommend', 'think-again-once', 'think-again'], value: rules.onTimeout || 'think-again-once' },
        { name: 'deliver', what: 'Where finished work goes: a draft pull request, or merged into your checkout.', kind: 'choice', options: ['pull-request', 'checkout'], value: rules.gates.deliver || 'pull-request' },
      ],
    },
  ];
}

/** One node's fields. */
export function nodeRows(node: ShownNode, roles: string[]): TeamFieldRow[] {
  const at = (field: string) => `nodes.${node.name}.${field}`;

  return [
    { name: at('role'), what: 'What it is told to be, which also decides what it may run.', kind: roles.length ? 'choice' : 'text', options: roles.includes(node.role) ? roles : [node.role, ...roles], value: node.role, required: true },
    { name: at('agent'), what: 'The agent that plays it. Empty uses the project’s.', kind: 'text', value: text(node.agent) },
    { name: at('model'), what: 'The model it runs on. Empty uses the agent’s own.', kind: 'text', value: text(node.model) },
    { name: at('delegates'), what: 'The nodes it may ask for work. One a line.', kind: 'list', value: lines(node.delegates) },
    { name: at('worktree'), what: 'Gives each one its own worktree. A node that changes code needs it.', kind: 'flag', value: node.worktree ? 'true' : 'false' },
    { name: at('parallel'), what: 'How many may work at once.', kind: 'text', value: text(node.parallel) },
    { name: at('parameters'), what: 'Values its role asks for, as name=value. One a line. Most roles take none.', kind: 'list', value: Object.entries(node.parameters ?? {}).map(([name, value]) => `${name}=${value}`).join('\n'), placeholder: 'department=engineering' },
  ];
}
