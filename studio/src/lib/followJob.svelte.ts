// Following the job a control started, by the control's origin key rather
// than an id held in the page: the page can go and come back, and the
// control finds its job again, still running or ended. A result the person
// dismissed stays dismissed for the rest of the tab's life.
import { untrack } from 'svelte';
import { commands, SignedOut, type Job } from './api';
import { studio } from './state.svelte';

const POLL = 400;
const KEY = (origin: string) => `ls-job-dismissed:${origin}`;

function dismissedOf(origin: string): string | null {
  try {
    return sessionStorage.getItem(KEY(origin));
  } catch {
    return null;
  }
}

/** The newest job of a list, by when it started. */
export function newestOf(jobs: Job[]): Job | null {
  let newest: Job | null = null;

  for (const job of jobs) {
    if (!newest || Date.parse(job.startedAt) > Date.parse(newest.startedAt)) {
      newest = job;
    }
  }

  return newest;
}

export interface Followed {
  /** The newest job this control started, unless it was dismissed. */
  readonly job: Job | null;
  readonly running: boolean;
  /** The job once it has ended, for the result under the control. */
  readonly result: Job | null;
  /** Hides the ended job, here and on return. */
  dismiss(): void;
  /** Reads again now: what a control calls once it has started a job. */
  refresh(): Promise<void>;
}

/**
 * Follows the newest job started with `origin()`. Reads on mount, then every
 * 400 ms while that job runs, and stops when the component goes. The effect
 * is keyed on the origin only, and its writes are untracked, so writing the
 * job does not start the effect again.
 */
export function followJob(origin: () => string): Followed {
  let job = $state<Job | null>(null);
  let dismissed = $state<string | null>(null);
  let read: () => Promise<void> = async () => undefined;

  $effect(() => {
    const key = origin();
    let gone = false;
    let timer: ReturnType<typeof setTimeout> | undefined;

    untrack(() => {
      dismissed = dismissedOf(key);
      job = null;
    });

    read = async () => {
      clearTimeout(timer);

      try {
        const list = await commands.jobs(key);

        if (gone) {
          return;
        }

        const newest = newestOf(list.filter((one) => one.origin === key));
        untrack(() => (job = newest));

        if (newest?.state === 'running') {
          timer = setTimeout(() => void read(), POLL);
        }
      } catch (error) {
        if (gone) {
          return;
        }

        if (error instanceof SignedOut) {
          studio.signedOut = true;
          return;
        }

        // A read that failed for a moment (the daemon restarting, a dropped
        // connection) is tried again, or a running job would freeze on show.
        timer = setTimeout(() => void read(), POLL);
      }
    };

    void read();

    return () => {
      gone = true;
      clearTimeout(timer);
    };
  });

  const shown = $derived(job && job.id !== dismissed ? job : null);

  return {
    get job() {
      return shown;
    },
    get running() {
      return shown?.state === 'running';
    },
    get result() {
      return shown && shown.state !== 'running' ? shown : null;
    },
    dismiss() {
      const one = job;
      if (!one) {
        return;
      }

      try {
        sessionStorage.setItem(KEY(origin()), one.id);
      } catch {
        // Kept for this view only where storage is refused.
      }

      dismissed = one.id;
    },
    refresh: () => read(),
  };
}
