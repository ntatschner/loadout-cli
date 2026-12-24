<script lang="ts">
  // Every command Loadout has, each with a form built from its own options,
  // the line it will run shown as it is filled in, and what it said. The
  // pages for each area do these better; this is how anything a page does
  // not do yet is still within reach, and what is left to the terminal says
  // why.
  import CommandForm from '../lib/components/CommandForm.svelte';
  import { SignedOut, type StudioCommand } from '../lib/api';
  import { router } from '../lib/router.svelte';
  import { showPicked } from '../lib/showPicked';
  import { studio } from '../lib/state.svelte';

  let { rest, onlaunch }: { rest: string[]; onlaunch: () => void } = $props();

  let find = $state('');
  let problem = $state<string | null>(null);

  const jobId = $derived(rest[0] === 'run' ? (rest[1] ?? null) : null);
  const path = $derived(rest[0] === 'run' ? '' : rest.join(' '));
  const chosen = $derived(studio.command(path));

  $effect(() => {
    studio.loadCatalogue().catch((error) => {
      if (error instanceof SignedOut) {
        studio.signedOut = true;
      } else {
        problem = (error as Error).message;
      }
    });
  });

  // The chosen command, brought into view in the list once the catalogue is read.
  let side = $state<HTMLElement | null>(null);
  const picked = $derived(chosen?.path);

  $effect(() => {
    if (picked) {
      showPicked(side);
    }
  });

  // A job's old address, which may be bookmarked, opens it on the Activity page.
  $effect(() => {
    if (jobId) {
      router.replace('activity', 'job', jobId);
    }
  });

  const shown = $derived.by(() => {
    const words = find.trim().toLowerCase().split(/\s+/).filter(Boolean);
    const matching = studio.catalogue.filter((one) => words.every((word) => `${one.path} ${one.description}`.toLowerCase().includes(word)));
    const groups = new Map<string, StudioCommand[]>();

    for (const one of matching) {
      const name = one.category || 'Other';
      groups.set(name, [...(groups.get(name) ?? []), one]);
    }

    return [...groups.entries()];
  });

</script>

<div class="head"><div><h1>Commands</h1><span class="fact">everything Loadout can do, each with the line it runs</span></div></div>

<div class="memory" class:open={!!chosen}>
  <aside class="memside pinlist" aria-label="Commands" bind:this={side}>
    <label class="find"><span class="ls-sr">Find a command</span><input type="search" name="find" placeholder="Find a command" bind:value={find} autocomplete="off" /></label>

    <!-- What has run, from here or anywhere, is on the Activity page. -->
    <p class="calm small"><a href="#activity">What is running and what has run</a> is on the Activity page.</p>

    <!-- Folded by area, since two hundred commands at once is a wall: the
         chosen command's area is open, and every area opens while finding. -->
    {#each shown as [category, list] (category)}
      <details class="store fold" open={find.trim().length > 0 || list.some((one) => one.path === path)}>
        <summary><h2 class="ls-zone">{category} <span class="count">{list.length}</span></h2></summary>
        <ul class="slist">
          {#each list as one (one.path)}
            <li>
              <a class="srow" href={`#commands/${one.path.split(' ').map(encodeURIComponent).join('/')}`} aria-current={path === one.path ? 'page' : undefined}>
                <span class="t">{one.path}</span><span class="x">{one.description}</span>
              </a>
            </li>
          {/each}
        </ul>
      </details>
    {:else}
      {#if studio.catalogue.length}<p class="calm">Nothing matches.</p>{:else}<p class="calm" role="status">Reading…</p>{/if}
    {/each}
  </aside>

  <section class="memmain" aria-label="Command">
    {#if problem}<p class="offline" role="alert">{problem}</p>{/if}

    {#if chosen}
      <h2 class="topicname">loadout {chosen.path}</h2>
      {#key chosen.path}
        <CommandForm command={chosen} {onlaunch} />
      {/key}
    {:else if studio.catalogue.length}
      <p class="calm">Choose a command to see what it takes and run it. Each area's own page does these better as it is built; this reaches everything in the meantime.</p>
    {/if}
  </section>
</div>
