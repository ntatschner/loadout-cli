<script lang="ts" module>
  /** Where a run's merged work went, as 'loadout team status --json' gives it under "landing". */
  export interface RunLanding {
    target: string;
    branches: string[];
    /** What the target pointed at after the last merge, when the journal recorded it. */
    commit?: string;
    /** The repository it was merged in, when the run wrote it down. */
    repository?: string;
    /** The target's upstream, when it has one and git could be asked. */
    upstream?: string;
    /** Whether the commit is on that upstream; absent when it could not be asked. */
    pushed?: boolean;
  }

  /** How the landing stands, in words: whether it has left this machine, and what to do when it has not. */
  export interface LandedWords {
    headline: string;
    where: string | null;
    standing: string;
    /** True when only this machine has the work. */
    local: boolean;
    next: string | null;
  }

  /**
   * The same four cases 'loadout team status' prints under "landed": pushed,
   * not on its upstream yet, no upstream, and not known. A run never pushes,
   * so the last of these still says so.
   */
  export function landedWords(landing: RunLanding): LandedWords {
    const count = landing.branches.length === 1 ? '1 branch' : `${landing.branches.length} branches`;
    const target = landing.target;
    const commit = landing.commit ? landing.commit.slice(0, 7) : null;
    const next = `Push ${target}, or put it on a branch of its own and open a pull request.`;
    const words = { headline: `Merged ${count} into ${target}`, where: landing.repository || null };

    if (landing.pushed === true && landing.upstream) {
      return { ...words, standing: `Pushed: ${commit ?? 'its last merge'} is on ${landing.upstream}.`, local: false, next: null };
    }

    if (landing.pushed === false && landing.upstream) {
      return { ...words, standing: `Not pushed: ${commit ?? 'its last merge'} is not on ${landing.upstream} yet, so only this machine has it.`, local: true, next };
    }

    if (landing.pushed === false) {
      return { ...words, standing: `Not pushed: ${target} has no upstream, so only this machine has it.`, local: true, next };
    }

    // An older journal, or a repository that has moved: what is still true
    // is that a run does not push.
    return { ...words, standing: `A run never pushes, so this is only on this machine until ${target} is pushed.`, local: true, next: null };
  }
</script>

<script lang="ts">
  // Where a finished run's merged work went and whether it has left this
  // machine. A run merges into whatever branch was checked out and never
  // pushes, so "merged" alone reads as finished when only this machine has it.
  interface Props {
    run: string;
    landing: RunLanding;
  }

  let { run, landing }: Props = $props();
  const words = $derived(landedWords(landing));
</script>

<div class="landed">
  <p><strong>{words.headline}</strong>{#if words.where}<span class="calm lwhere">{' in '}<code>{words.where}</code></span>{/if}</p>
  <p class:lnot={words.local}>{words.standing}</p>
  {#if words.next}<p class="calm small">Next: {words.next}</p>{/if}
  <ul class="lbranches" aria-label="Branches it merged">
    {#each landing.branches as branch (branch)}<li><code>{branch}</code></li>{/each}
  </ul>
  <p class="calm small">From <code class="ls-cmd">$ loadout team status {run}</code>.</p>
</div>

<style>
  .landed p {
    margin: 2px 0 0;
    overflow-wrap: anywhere;
  }

  .lnot {
    color: var(--needs-text);
  }

  .lbranches {
    margin: var(--space-1) 0 0;
    padding-inline-start: var(--space-4);
    overflow-wrap: anywhere;
  }
</style>
