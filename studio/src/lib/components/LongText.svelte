<script lang="ts">
  // Text somebody else wrote, such as a launch prompt: two lines of it, and a
  // Show all button only where that hides something. Whether it does is
  // measured, not guessed from its length, and measured again when the width
  // or the text changes. Opening is kept here, so in a list keyed by entry it
  // lasts when the list is read again.
  // With around, the text goes where the caller puts it, inside a link say,
  // and the button stays outside.
  import type { Snippet } from 'svelte';

  let { text, around = undefined }: { text: string; around?: Snippet<[Snippet]> } = $props();

  const id = $props.id();
  let box = $state<HTMLElement | null>(null);
  let open = $state(false);
  let over = $state(false);

  function measure() {
    if (!box) {
      return;
    }

    // Open, it is counted in lines rather than clamped to be measured: that
    // would shorten the list for a moment, and could move where it is scrolled.
    // The spare pixel is for heights the browser has rounded.
    const two = open ? 2 * parseFloat(getComputedStyle(box).lineHeight) : box.clientHeight;

    over = box.scrollHeight > two + 1;
  }

  $effect(() => {
    void text;
    measure();
  });

  $effect(() => {
    if (!box) {
      return;
    }

    let gone = false;
    const watcher = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(measure);

    watcher?.observe(box);
    // A font arriving late rewraps the text without resizing two clamped lines.
    void document.fonts?.ready.then(() => !gone && measure());

    return () => {
      gone = true;
      watcher?.disconnect();
    };
  });
</script>

{#snippet words()}<span class="ls-long-text" class:clamped={!open} {id} bind:this={box}>{text}</span>{/snippet}

<div class="ls-long">
  {#if around}{@render around(words)}{:else}{@render words()}{/if}
  {#if over}<button type="button" class="ls-long-more" aria-expanded={open} aria-controls={id} onclick={() => (open = !open)}>{open ? 'Show less' : 'Show all'}</button>{/if}
</div>
