<script lang="ts">
  // The ModeBar's Activity panel: the eight newest things doing work or just
  // done, each with where it opens, where it was started and a way to stop
  // it, then See all. Focus moves in when it opens and is held there; Escape
  // closes it, and the ModeBar puts focus back on its button.
  import { onMount } from 'svelte';
  import Signal from './Signal.svelte';
  import { trapTab } from '../focus';
  import type { ActivityEntry } from '../activity';

  interface Props {
    id: string;
    entries: ActivityEntry[];
    onclose: () => void;
    onstop?: (entry: ActivityEntry) => void;
  }

  let { id, entries, onclose, onstop = undefined }: Props = $props();

  let root = $state<HTMLElement | null>(null);
  const shown = $derived(entries.slice(0, 8));

  onMount(() => {
    (root?.querySelector<HTMLElement>('a, button') ?? root)?.focus();
  });

  function keys(event: KeyboardEvent) {
    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      onclose();
    } else if (root) {
      trapTab(event, root);
    }
  }

  const when = (at: string) => new Date(at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
</script>

<!-- svelte-ignore a11y_no_noninteractive_element_interactions -->
<div class="ls-activitypanel" {id} role="dialog" aria-label="Activity" tabindex="-1" bind:this={root} onkeydown={keys}>
  {#if shown.length}
    <ul class="slist">
      {#each shown as entry (entry.id)}
        <li class="act">
          <a class="srow" href={entry.href} onclick={onclose}>
            <span class="t">{entry.title}</span>
            <span class="x"><Signal word={entry.state} /> {entry.kind} · {when(entry.startedAt)}</span>
          </a>
          {#if entry.from}<a class="from" href={`#${entry.from}`} onclick={onclose}>Where it started</a>{/if}
          {#if entry.stop && onstop}
            <button type="button" class="stop" onclick={() => onstop?.(entry)}>{entry.stop.label}</button>
          {/if}
        </li>
      {/each}
    </ul>
  {:else}
    <p class="calm">Nothing is running, and nothing has run yet.</p>
  {/if}
  <a class="seeall" href="#activity" onclick={onclose}>See all</a>
</div>

<style>
  .ls-activitypanel {
    position: absolute;
    right: 0;
    top: 100%;
    z-index: 40;
    width: min(28rem, 92vw);
    max-height: 70vh;
    overflow: auto;
    padding: 0.5rem;
    background: var(--ls-surface, Canvas);
    border: 1px solid var(--ls-line, currentColor);
    border-radius: 6px;
  }
  .act { display: flex; gap: 0.5rem; align-items: center; flex-wrap: wrap; }
  .act .srow { flex: 1 1 14rem; }
  .seeall { display: block; margin-top: 0.5rem; }
</style>
