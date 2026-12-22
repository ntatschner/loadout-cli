// Everything doing work, as one list: the jobs commands run as, team runs,
// the sessions the daemon hosts and the ideas with an agent's round going.
// Pure, from what Studio already reads, so the ModeBar's count, its panel
// and the Activity page agree and a test needs no daemon.
import type { Idea, Job, Run, Session } from './api';
import { pageOfOrigin } from './origin';

export type ActivityKind = 'job' | 'run' | 'session' | 'round';
export type ActivityState = 'running' | 'done' | 'failed' | 'stopped' | 'interrupted';

/** What stopping an entry does: which of Studio's own actions, on which thing. A refine round has none. */
export interface ActivityStop {
  kind: 'cancel-job' | 'stop-run' | 'end-session';
  id: string;
  /** The button's word. */
  label: string;
}

export interface ActivityEntry {
  id: string;
  kind: ActivityKind;
  title: string;
  state: ActivityState;
  startedAt: string;
  /** Where opening it goes. */
  href: string;
  /** The page it was started from, where that is known. */
  from: string | null;
  origin: string | null;
  stop: ActivityStop | null;
}

export interface ActivityInput {
  jobs: Job[];
  runs: Run[];
  sessions: Session[];
  busy: string[];
  ideas: Idea[];
}

const jobState = (job: Job): ActivityState =>
  job.state === 'cancelled' ? 'stopped' : job.state === 'interrupted' ? 'interrupted' : job.state;

const isTeamJob = (job: Job) => job.kind === 'team-start' || job.kind === 'team-pickup';

/** A run's own page. */
export const runHref = (run: string) => `#teams/${encodeURIComponent(run)}`;
/** A job's view on the Activity page. */
export const jobHref = (job: string) => `#activity/job/${encodeURIComponent(job)}`;

function ofJob(job: Job): ActivityEntry {
  const state = jobState(job);
  const team = isTeamJob(job);
  const title = job.kind === 'team-start' ? 'Starting a team run' : job.kind === 'team-pickup' ? `Picking up ${job.runId ?? 'a run'}` : job.path;

  return {
    id: `job:${job.id}`,
    kind: 'job',
    title,
    state,
    startedAt: job.startedAt,
    // A team job that has ended done hands over to its run, which is where the work is.
    href: team && state === 'done' && job.runId ? runHref(job.runId) : jobHref(job.id),
    from: pageOfOrigin(job.origin),
    origin: job.origin ?? null,
    stop: state === 'running' ? { kind: 'cancel-job', id: job.id, label: 'Cancel' } : null,
  };
}

function ofRun(run: Run): ActivityEntry {
  const state: ActivityState = run.running ? 'running' : run.outcome === 'failed' ? 'failed' : 'done';

  return {
    id: `run:${run.id}`,
    kind: 'run',
    title: `${run.team}: ${run.goal}`,
    state,
    startedAt: run.started,
    href: runHref(run.id),
    from: 'teams',
    origin: null,
    stop: run.running ? { kind: 'stop-run', id: run.id, label: 'Stop' } : null,
  };
}

function ofSession(session: Session): ActivityEntry {
  return {
    id: `session:${session.id}`,
    kind: 'session',
    title: session.title,
    state: session.ended ? (session.exitCode && session.exitCode !== 0 ? 'failed' : 'done') : 'running',
    startedAt: session.startedAt,
    href: `#session/${encodeURIComponent(session.id)}`,
    from: 'sessions',
    origin: null,
    stop: session.ended ? null : { kind: 'end-session', id: session.id, label: 'End' },
  };
}

function ofRound(idea: Idea, now: number): ActivityEntry {
  return {
    id: `round:${idea.detail.id}`,
    kind: 'round',
    title: `Refining ${idea.title}`,
    state: 'running',
    startedAt: idea.detail.lastRound?.when ?? new Date(now).toISOString(),
    href: `#ideas/${encodeURIComponent(idea.detail.id)}`,
    from: 'ideas',
    origin: null,
    stop: null,
  };
}

/** Every entry, running first, then newest first. */
export function activityOf(input: ActivityInput, now: number): ActivityEntry[] {
  const rounds = input.ideas.filter((idea) => input.busy.includes(idea.detail.id)).map((idea) => ofRound(idea, now));
  const entries = [...input.jobs.map(ofJob), ...input.runs.map(ofRun), ...input.sessions.map(ofSession), ...rounds];
  const at = (entry: ActivityEntry) => Date.parse(entry.startedAt) || 0;

  return entries.sort((a, b) => Number(b.state === 'running') - Number(a.state === 'running') || at(b) - at(a));
}

/** How many are doing work now: running jobs, running runs, live hosted sessions and busy refine rounds. */
export function runningCount(input: ActivityInput): number {
  return (
    input.jobs.filter((job) => job.state === 'running').length +
    input.runs.filter((run) => run.running).length +
    input.sessions.filter((session) => !session.ended).length +
    input.busy.length
  );
}
