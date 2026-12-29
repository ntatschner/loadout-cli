<script lang="ts">
  // Everything doing work, and what has just been done: the jobs commands
  // run as, team runs as their own entries, hosted sessions and refine
  // rounds. A job opens here with what it said; a run opens its own page.
  import JobResult from '../lib/components/JobResult.svelte';
  import LongText from '../lib/components/LongText.svelte';
  import Signal from '../lib/components/Signal.svelte';
  import { activityOf, type ActivityEntry, type ActivityKind, type ActivityState } from '../lib/activity';
  import { router } from '../lib/router.svelte';
  import { showPicked } from '../lib/showPicked';
  import { studio } from '../lib/state.svelte';

  let { rest, onstop = undefined }: { rest: string[]; onstop?: (entry: ActivityEntry) => void } = $props();

  let kind = $state<ActivityKind | ''>('');
  let stateFilter = $state<ActivityState | ''>('');

  const jobId = $derived(rest[0] === 'job' ? (rest[1] ?? null) : null);
  const entries = $derived(activityOf({ jobs: studio.jobs, runs: studio.runs, sessions: studio.sessions, busy: studio.busy, ideas: studio.ideas }, studio.now));
  const shown = $derived(entries.filter((one) => (!kind || one.kind === kind) && (!stateFilter || one.state === stateFilter)));

  // The chosen entry, brought into view in the list when it is chosen or first
  // listed, and not when the list is read again as jobs end.
  let side = $state<HTMLElement | null>(null);
  const picked = $derived(jobId && entries.some((one) => one.id === `job:${jobId}`) ? jobId : null);

  $effect(() => {
    if (picked) {
      showPicked(side);
    }
  });

  const KINDS: [ActivityKind, string][] = [['job', 'Commands'], ['run', 'Team runs'], ['session', 'Sessions'], ['round', 'Refine rounds']];
  const STATES: ActivityState[] = ['running', 'done', 'failed', 'stopped', 'interrupted'];
  const when = (at: string) => new Date(at).toLocaleString([], { hour: '2-digit', minute: '2-digit', day: 'numeric', month: 'short' });
</script>

<div class="head"><div><h1>Activity</h1><span class="fact">what is running, and what has run</span></div></div>

<div class="memory" class:open={!!jobId}>
  <aside class="memside pinlist" aria-label="Activity" bind:this={side}>
    <div class="filters">
      <label class="fld"><span class="lab">Kind</span>
        <select name="kind" bind:value={kind}><option value="">every kind</option>{#each KINDS as [key, name] (key)}<option value={key}>{name}</option>{/each}</select>
      </label>
      <label class="fld"><span class="lab">State</span>
        <select name="state" bind:value={stateFilter}><option value="">every state</option>{#each STATES as one (one)}<option value={one}>{one}</option>{/each}</select>
      </label>
    </div>

    <ul class="slist" aria-label="Every entry">
      {#each shown as entry (entry.id)}
        <li class="act">
          <LongText text={entry.title}>
            {#snippet around(words)}
              <a class="srow" href={entry.href} aria-current={jobId && entry.id === `job:${jobId}` ? 'page' : undefined}>
                <span class="t">{@render words()}</span>
                <span class="x"><Signal word={entry.state} /> {entry.kind} · {when(entry.startedAt)}</span>
              </a>
            {/snippet}
          </LongText>
          {#if entry.stop && onstop}
            <button type="button" class="stop" disabled={studio.watchOnly} title={studio.watchOnly ? studio.watchOnlyReason : undefined} onclick={() => onstop?.(entry)}>{entry.stop.label}</button>
          {/if}
        </li>
      {:else}
        <li><p class="calm">Nothing matches.</p></li>
      {/each}
    </ul>
  </aside>

  <section class="memmain" aria-label="Entry">
    {#if jobId}
      {#key jobId}
        <JobResult id={jobId} onagain={(ran) => router.go('commands', ...ran.path.split(' '))} />
      {/key}
    {:else}
      <p class="calm">Choose a command's entry to see what it said. A team run, a session or an idea opens its own page.</p>
    {/if}
  </section>
</div>
