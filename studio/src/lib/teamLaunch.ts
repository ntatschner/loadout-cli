// Starting a team on tasks from a task's detail or the board: the words of
// 'loadout team launch', what it answered, and what to tell the person. The
// command decides everything - which team, whether a task already has a run,
// what a batch leaves out - and this only says it back.
import { JobFailed, type Job } from './api';

/** A task to launch, as the board and the detail know it. */
export interface Launching {
  project: string;
  id: string;
}

/** A run already on a task, which a launch offers instead of starting another. */
export interface LaunchExisting {
  run: string | null;
  project: string;
  task: string;
  blocked: boolean;
  branch?: string | null;
  offer: string;
}

/** What 'team launch --json' says, one task or several. */
export interface LaunchRead {
  team: string;
  launched?: boolean;
  task?: string;
  project?: string;
  branch?: string;
  warnings?: string[];
  existing?: LaunchExisting;
  queued?: string[];
  leftOut?: { task: string; project: string; reason: string; run?: string | null }[];
  started?: { task: string; project: string; branch: string } | null;
  waiting?: string | null;
  held?: boolean;
  stop?: string;
  follow?: string;
  daemonStarted?: boolean;
  daemonProblem?: string | null;
}

/** What to say about a launch: a line, how it reads, and the command or run it points at. */
export interface LaunchLine {
  level: 'done' | 'info' | 'problem' | 'needs';
  text: string;
  cmd?: string;
  run?: string;
}

/** Exit 13: a run is already on the task, and the answer names it. */
const ALREADY = 13;

/** The words after 'loadout team launch', in the order the tasks were picked. */
export function launchWords(tasks: Launching[], team?: string | null): string[] {
  return [...(team ? [team] : []), ...tasks.flatMap((task) => ['--task', `${task.project}/${task.id}`])];
}

/**
 * Runs a launch and reads its answer. A task with a run already on it ends
 * the command with exit 13 and says which run; that is an answer, not a
 * failure, so it is read rather than thrown.
 */
export async function launchTeam(
  run: (path: string, words: string[]) => Promise<Job>,
  tasks: Launching[],
  team?: string | null,
): Promise<LaunchRead> {
  try {
    return JSON.parse((await run('team launch', [...launchWords(tasks, team), '--json'])).output ?? '{}') as LaunchRead;
  } catch (error) {
    if (error instanceof JobFailed && error.job.exitCode === ALREADY && error.job.output) {
      return JSON.parse(error.job.output) as LaunchRead;
    }

    throw error;
  }
}

/** What a launch's answer says, each line its own toast. */
export function launchSaid(read: LaunchRead): LaunchLine[] {
  const lines: LaunchLine[] = [];

  if (read.existing) {
    lines.push({ level: 'needs', text: read.existing.offer, run: read.existing.run ?? undefined });

    return lines;
  }

  if (read.daemonStarted) {
    lines.push({ level: 'info', text: 'Started the team daemon in the background to look after it.' });
  }

  if (read.daemonProblem) {
    lines.push({ level: 'problem', text: read.daemonProblem });
  }

  for (const warning of read.warnings ?? []) {
    lines.push({ level: 'needs', text: warning });
  }

  for (const out of read.leftOut ?? []) {
    lines.push({ level: 'needs', text: `Left out ${out.task}: ${out.reason}`, run: out.run ?? undefined });
  }

  if (read.launched) {
    lines.push({
      level: 'done',
      text: `${read.task} started on ${read.team} in the background, on branch ${read.branch}. Your checkout is untouched; when it ends the branch is kept.`,
      cmd: read.follow,
    });
  } else if (read.queued?.length) {
    const first = read.started ? ` ${read.started.task} started first, on branch ${read.started.branch}.` : '';
    const waits = !read.started && read.held ? ' The daemon’s schedules are held, so nothing starts until they are resumed.' : !read.started && read.waiting ? ` Waiting: ${read.waiting}` : '';

    lines.push({
      level: 'done',
      text: `${read.queued.length} task(s) queued on ${read.team}, in the order picked, to start one after another.${first}${waits}`,
      cmd: read.stop,
    });
  }

  return lines;
}

/**
 * Whether a team can be started on a task: one still to be done, and a task
 * rather than an idea. The command refuses the rest; this keeps the button
 * off them rather than offering a refusal.
 */
export function teamable(task: { state: string; kind?: string; followUps?: number }): boolean {
  // A finished task still takes a run for what its idea left for later.
  return (['open', 'doing', 'blocked'].includes(task.state) || (task.state === 'done' && (task.followUps ?? 0) > 0)) && task.kind !== 'idea';
}
