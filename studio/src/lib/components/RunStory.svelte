<script lang="ts">
  // Where a run stands, in words: one line for now, then what happened this
  // round, a sentence each. The sentences come from the server, which builds
  // them from the journal by fixed templates, so this page and 'team status'
  // say the same thing.
  interface Props {
    /** The one line for now, or nothing from an older server. */
    now?: string | null;
    /** What happened this round, oldest first. */
    story: string[];
    /** Rounds, time, cost and nodes, in one line. */
    totals?: string | null;
  }

  let { now = null, story, totals = null }: Props = $props();

  let all = $state(false);

  // The latest few are what somebody glancing needs; the rest is one press away.
  const shown = $derived(all || story.length <= 6 ? story : story.slice(-6));
</script>

<section class="runstory" aria-labelledby="tr-stands">
  <h2 class="ls-zone" id="tr-stands">Where it stands</h2>
  {#if now}
    <p class="now">{now}</p>
  {/if}
  {#if story.length}
    {#if shown.length < story.length}
      <button type="button" class="linkish more" onclick={() => (all = true)}>Show the {story.length - shown.length} earlier this round</button>
    {/if}
    <ol class="told" aria-label="This round so far">
      {#each shown as line, index (index)}
        <li>{line}</li>
      {/each}
    </ol>
  {:else}
    <p class="calm small">Nothing has happened this round yet.</p>
  {/if}
  {#if totals}
    <p class="calm small">{totals}</p>
  {/if}
</section>

<style>
  .runstory {
    margin-block: 0.5rem 1rem;
    max-inline-size: 76ch;
  }

  .now {
    font-weight: 600;
    margin-block: 0.25rem 0.5rem;
  }

  .told {
    margin: 0;
    padding-inline-start: 1.25rem;
    line-height: 1.5;
  }

  .more {
    margin-block-end: 0.25rem;
  }
</style>
