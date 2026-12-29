// What the stand-in daemon answers for each page: invented, and long enough
// that every list and everything picked from one is taller than the window.
import type { Answer, Answers } from './daemon';

const many = <T>(count: number, make: (index: number) => T) => Array.from({ length: count }, (_, index) => make(index));

export const LONG = many(40, (index) => `Sentence ${index + 1} of a launch prompt that goes on for a good while.`).join(' ');
export const SHORT = 'Fix the footer link';

const JOBS = many(150, (index) => ({
  id: `j${index}`,
  path: 'project list',
  // Long enough that what is picked fills more than the window, since what it said has a scroll of its own.
  line: index === 2 ? `loadout ask ${LONG} ${LONG} ${LONG} ${LONG}` : `loadout project list --page ${index}`,
  state: 'done',
  kind: 'command',
  origin: null,
  runId: null,
  exitCode: 0,
  startedAt: new Date(Date.UTC(2026, 0, 5, 9) - index * 60_000).toISOString(),
  endedAt: new Date(Date.UTC(2026, 0, 5, 9) - index * 60_000 + 2_000).toISOString(),
  truncated: false,
  output: null,
  error: null,
}));

const jobs: Record<string, unknown> = {
  '/api/v1/jobs': JOBS,
  ...Object.fromEntries(JOBS.map((job) => [`/api/v1/jobs/${job.id}`, { ...job, output: many(400, (line) => `line ${line + 1} of what it said`).join('\n') }])),
};

const COMMANDS = many(150, (index) => ({
  path: `thing do${index}`,
  description: `Does the thing numbered ${index}`,
  category: 'Things',
  example: `loadout thing do${index}`,
  runnable: true,
  reach: { page: 'commands', effect: 'reads', reason: null, changesOnlyWith: null },
  arguments: many(60, (at) => ({ name: `part${at}`, position: at, required: true, many: false, description: `Part ${at} of it` })),
  options: [],
}));

const TOPICS = many(150, (index) => ({ name: `topic-${index}`, scope: 'project', description: `What topic ${index} is about`, kind: 'lesson', written: '2026-01-05', facts: 3, editable: true }));

const memory = {
  '/api/v1/projects': [{ slug: 'website', name: 'Website' }],
  '/api/v1/projects/website/memory': { project: 'website', topics: TOPICS, agent: null },
  ...Object.fromEntries(TOPICS.map((topic) => [`/api/v1/projects/website/memory/project/${topic.name}`, { ...topic, version: 'v1', text: many(200, (line) => `- fact ${line + 1}`).join('\n') }])),
};

const audit: Answer = () => ({ verdict: 'needs a look', topics: TOPICS.length, findings: many(120, (index) => ({ severity: 'warning', kind: 'stale', detail: `Finding ${index}`, topic: `topic-${index}` })) });

/** The three pages with a long list beside what it picks: where each is, and its parts. */
export const LISTS = [
  { page: 'Memory', address: '#memory/website/project/topic-2', bare: null, list: 'nav.ls-stores', entry: 'nav.ls-stores li a', main: '.memmid', answers: { gets: memory, reads: { 'memory audit': audit } } },
  { page: 'Commands', address: '#commands/thing/do2', bare: '#commands', list: 'aside.memside', entry: 'aside.memside a.srow', main: '.memmain', answers: { gets: { '/api/v1/commands': COMMANDS } } },
  { page: 'Activity', address: '#activity/job/j2', bare: '#activity', list: 'aside.memside', entry: 'aside.memside a.srow', main: '.memmain', answers: { gets: jobs } },
] satisfies { page: string; address: string; bare: string | null; list: string; entry: string; main: string; answers: Answers }[];

const session = (id: string, title: string) => ({
  id, title, startedAt: '2026-01-05T08:00:00Z', ended: true, exitCode: 0, endedAt: '2026-01-05T08:30:00Z', viewers: 0, columns: 80, rows: 24, terminal: 'test', memory: null,
  project: 'website', agent: 'claude', mode: 'implement', task: null, taskId: null, command: null, lastOutputAt: null,
});

export const activity: Answers = { gets: { '/api/v1/sessions': [session('long', LONG), session('short', SHORT)] } };

export const PROJECTS = many(14, (index) => `project-${index}`);

const LISTED = PROJECTS.map((id) => ({ id, name: id, available: true, path: `C:/example/${id}`, defaultAgent: 'claude', pinned: false }));

/** Projects, with every read of a count going through hold first. */
export function projects(hold: (read: string) => Promise<void>): Answers {
  return {
    reads: {
      'project list': () => ({ projects: LISTED, recorded: LISTED.length }),
      'task list': async (words) => {
        await hold(`task list ${words[1]}`);

        return { tasks: [...many(12, () => ({ state: 'doing' })), ...many(3, () => ({ state: 'blocked' }))] };
      },
      drift: async () => {
        await hold('drift');

        return PROJECTS.map((project) => ({ project, findings: many(12, () => ({ fixable: true })) }));
      },
      'idea list': async () => {
        await hold('idea list');

        return { ideas: PROJECTS.flatMap((project) => many(9, () => ({ project, stage: 'refining' }))) };
      },
    },
  };
}

const TOTALS = { input: 10, output: 5, thinking: 0, cacheRead: 80, total: 95, billedInputEquivalent: 40, savedFraction: 0.8, cacheHitFraction: 0.9 };

export const spend: Answers = {
  reads: {
    usage: () => ({ since: '2026-01-01', complete: true, totals: TOTALS, groupedBy: 'project', groups: [{ name: 'website', registered: true, totals: TOTALS }] }),
    launches: () => [LONG, SHORT].map((task, index) => ({ id: `l${index}`, startedAt: '2026-01-05T09:00:00Z', projectName: 'website', agent: 'claude', mode: 'implement', task, estimatedTokens: 9000, tokenBudget: 20000 })),
    running: () => [],
    sessions: () => [LONG, SHORT].map((title, index) => ({ agent: 'claude', id: `s${index}`, title, directory: 'C:/example/website', branch: 'main', lastActive: '2026-01-05T09:00:00Z' })),
    'telemetry status': () => ({ enabled: false, endpoint: '', sessions: 0, tokens: 0, listRateCostUsd: 0 }),
    status: () => ({ workspace: { configured: true, cloned: true }, projects: { registered: 1, availableLocally: 1, remoteOnly: 0 }, agents: [{ name: 'claude', installed: true }], defaultAgent: 'claude' }),
  },
};
