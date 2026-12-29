<script lang="ts">
  // One project on the Projects wall: name, slug and path, its agent, and
  // what matters at a glance: tasks doing and blocked, findings to put
  // right, ideas. Each count has a set place from the first draw, blank until
  // it is read and never shown as nought, so one arriving moves nothing.
  // With place, a hollow tile for a way to add one.
  interface Props {
    project?: { id: string; name: string; available?: boolean; path?: string; defaultAgent?: string; pinned?: boolean; branch?: string | null; clean?: boolean | null };
    href: string;
    picked?: boolean;
    doing?: number;
    blocked?: number;
    findings?: number;
    ideas?: number;
    place?: string;
    sub?: string;
  }

  let { project = undefined, href, picked = false, doing = undefined, blocked = undefined, findings = undefined, ideas = undefined, place = undefined, sub = undefined }: Props = $props();

  const away = $derived(project?.available === false);

  // What each place says, and null while it has nothing to: not read, or a
  // nought not worth saying.
  const counts = $derived([
    { key: 'doing', says: doing === undefined ? null : { n: doing, words: 'doing', needs: false } },
    { key: 'blocked', says: blocked ? { n: blocked, words: 'blocked', needs: true } : null },
    { key: 'health', says: findings === undefined ? null : findings ? { n: findings, words: 'to put right', needs: true } : { n: null, words: '✓ healthy', needs: false } },
    { key: 'ideas', says: ideas ? { n: ideas, words: ideas === 1 ? 'idea' : 'ideas', needs: false } : null },
  ]);
</script>

{#if place}
  <a class="ls-ptile place" {href} aria-current={picked ? 'page' : undefined}><span class="nm">{place}</span>{#if sub}<span class="slug">{sub}</span>{/if}</a>
{:else if project}
  <a class={['ls-ptile', away ? 'away' : ''].filter(Boolean).join(' ')} {href} aria-current={picked ? 'page' : undefined}>
    <span class="nm">{project.name || project.id}{#if project.pinned}<span class="pin">pinned</span>{/if}</span>
    <span class="slug">{project.id}{away ? '' : ` · ${project.path ?? ''}`}</span>
    <span class="facts">
      {#if away}
        <span class="ls-tag dashed">not on this machine</span>
      {:else if project.branch}
        <span class={`ls-tag ${project.clean === false ? 'needs' : ''}`}>{project.branch}{project.clean === false ? ' · uncommitted' : ' · clean'}</span>
      {/if}
      <span class="ls-tag">{project.defaultAgent || 'claude'}</span>
    </span>
    <span class="counts">
      {#each counts as { key, says } (key)}
        <span data-count={key} class={says?.needs ? 'needs' : ''} aria-hidden={says ? undefined : 'true'}>{#if says}{#if says.n !== null}<b>{says.n}</b>{' '}{/if}{says.words}{/if}</span>
      {/each}
    </span>
  </a>
{/if}
