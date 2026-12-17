<script lang="ts">
  // The bar at the top of every mode: the switcher, search, and whatever is
  // waiting on you, sessions and team runs together, so no focus mode ever
  // hides a question. Pressing the count goes to the oldest.
  import ModeSwitcher from './ModeSwitcher.svelte';
  import Signal from './Signal.svelte';
  import ActivityPanel from './ActivityPanel.svelte';
  import type { ActivityEntry } from '../activity';
  import type { ModeInfo, Waiting } from '../modes';


  interface Props {
    mode: string;
    modes?: ModeInfo[] | { key: string; name: string; desc: string; icon: string }[];
    onmode?: (mode: string) => void;
    compact?: boolean;
    onsearch?: () => void;
    waiting?: Waiting[];
    onwaiting?: (waiting: Waiting) => void;
    /** Everything doing work or just done, for the Activity panel. */
    activity?: ActivityEntry[];
    /** How many are doing work now. */
    running?: number;
    onstop?: (entry: ActivityEntry) => void;
  }

  let { mode, modes = undefined, onmode = undefined, compact = false, onsearch = undefined, waiting = [], onwaiting = undefined, activity = [], running = 0, onstop = undefined }: Props = $props();

  // Always shown, on every page and in every mode, count or none: where to
  // look for what is running should not move or vanish.
  let open = $state(false);
  let button = $state<HTMLButtonElement | null>(null);

  function close() {
    open = false;
    button?.focus();
  }

  const oldest = $derived(waiting.slice().sort((a, b) => a.at - b.at));
</script>

<div class="ls-modebar" role="region" aria-label="Mode">
  <ModeSwitcher {mode} {modes} {compact} onchange={onmode} />
  <span class="grow"></span>
  {#if onsearch}
    <button type="button" class="tool" aria-label="Search: go to or do" aria-keyshortcuts="Control+K Meta+K" title="Ctrl K" onclick={onsearch}>
      <svg viewBox="0 0 20 20" aria-hidden="true"><path d="M8.5 3.5a5 5 0 1 0 0 10a5 5 0 1 0 0-10 M12.2 12.2L16.5 16.5" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" /></svg>
    </button>
  {/if}
  <span class="actwrap">
    <button type="button" class="tool activity" class:pulse={running > 0} bind:this={button} aria-label={`Activity: ${running} running`} aria-expanded={open} aria-controls="ls-activity-panel" title="Activity" onclick={() => (open ? close() : (open = true))}>
      <svg viewBox="0 0 20 20" aria-hidden="true"><path d="M2.5 10h3l2-5l4 10l2-5h4" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" /></svg>
      <b class="actcount">{running}</b>{#if !compact}<span class="wn"> running</span>{/if}
    </button>
    {#if open}
      <ActivityPanel id="ls-activity-panel" entries={activity} onclose={close} {onstop} />
    {/if}
  </span>
  {#if oldest.length}
    <button type="button" class="waiting" onclick={() => onwaiting?.(oldest[0])}>
      <Signal word="waiting for you" />
      <b>{oldest.length}<span class="wn">{oldest.length === 1 ? ' needs you' : ' need you'}</span></b>
      <span class="wl">· {oldest[0].label}</span>
    </button>
  {:else}
    <span class="calmword">nothing waiting on you</span>
  {/if}
</div>

<style>
  .actwrap { position: relative; display: inline-flex; }
  .activity { display: inline-flex; align-items: center; gap: 0.25rem; }
  .activity.pulse svg { animation: ls-act-pulse 1.6s ease-in-out infinite; }
  @keyframes ls-act-pulse { 50% { opacity: 0.35; } }
  @media (prefers-reduced-motion: reduce) { .activity.pulse svg { animation: none; } }
  :global([data-motion=none]) .activity.pulse svg, :global([data-motion=reduced]) .activity.pulse svg { animation: none; }
</style>
