<script lang="ts">
  // What a run may do without asking, because somebody answered "yes, and
  // don't ask again" or allowed it. A role of "*" is every role in the run. Each stays in force for the rest of the run until it is
  // revoked here, and a node still running asks again at its next call like it.
  import HaloButton from './HaloButton.svelte';
  import type { RunGrant } from '../api';
  import { runLines } from '../teamsAct';

  interface Props {
    run: string;
    grants: RunGrant[];
    disabledReason?: string;
    /** Takes one back; resolves false where it was not taken. */
    onrevoke?: (role: string, rule: string) => Promise<boolean | void> | boolean | void;
    /** Whether the list is unfolded. Folded at first: it is a record, not something waiting on you. */
    open?: boolean;
  }

  let { run, grants, disabledReason = undefined, onrevoke = undefined, open = $bindable(false) }: Props = $props();

  // By role, in the order the run gave them, so one role's list reads as
  // what that role was trusted with.
  const roles = $derived.by(() => {
    const byRole = new Map<string, RunGrant[]>();

    for (const one of grants) {
      byRole.set(one.role, [...(byRole.get(one.role) ?? []), one]);
    }

    return [...byRole.entries()];
  });

  let sending = $state<string | null>(null);

  const key = (one: RunGrant) => `${one.role}\u0000${one.rule}`;

  const since = (at: string | null) => {
    if (!at) {
      return null;
    }

    const when = new Date(at);

    return Number.isNaN(when.getTime()) ? null : when.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  };

  async function revoke(one: RunGrant) {
    if (sending !== null) {
      return;
    }

    sending = key(one);

    try {
      await onrevoke?.(one.role, one.rule);
    } finally {
      sending = null;
    }
  }
</script>

<details class="grants" bind:open>
  <summary>
    <h2 class="ls-zone" id="tr-grants">Allowed without asking</h2>
    <span class="count">{grants.length === 1 ? '1 thing' : `${grants.length} things`} · {roles.length === 1 ? '1 role' : `${roles.length} roles`}</span>
  </summary>
  <p class="ls-note">
    You answered "yes, and don't ask again" to these, or allowed them. Every node of the role may do them for the rest of the run. Revoke one and the next
    call like it is put to you again, even on a node that is running now.
  </p>
  {#each roles as [role, items] (role)}
    <h3 class="role">{role === '*' ? 'Every role' : role}</h3>
    <ul class="list">
      {#each items as one (key(one))}
        <li>
          <span class="said">{one.said}</span>
          {#if one.rule !== one.said || since(one.at)}
            <span class="m">{#if one.rule !== one.said}<code>{one.rule}</code>{/if}{#if one.rule !== one.said && since(one.at)} · {/if}{#if since(one.at)}since {since(one.at)}{/if}</span>
          {/if}
          <HaloButton
            label={sending === key(one) ? 'Revoking…' : 'Revoke'}
            size="small"
            cmd={runLines.revoke(run, one.role, one.rule)}
            disabledReason={disabledReason ?? (sending !== null ? 'revoking one' : undefined)}
            onpress={() => void revoke(one)}
          />
        </li>
      {/each}
    </ul>
  {/each}
  <p class="ls-note">In a terminal: <code>$ loadout team grants {run}</code></p>
</details>

<style>
  summary {
    display: flex;
    flex-wrap: wrap;
    align-items: baseline;
    gap: var(--space-3, 0.75rem);
    cursor: pointer;
  }

  summary h2 {
    margin: 0;
  }

  /* display: flex drops the browser's own marker, so it is drawn here:
     folded points right, open points down. */
  summary::before {
    content: '▸';
    opacity: 0.75;
  }

  details[open] > summary::before {
    content: '▾';
  }

  .count {
    opacity: 0.75;
  }

  .role {
    margin: var(--space-3, 0.75rem) 0 var(--space-1, 0.25rem);
    font-size: inherit;
    font-weight: 600;
  }

  .list {
    list-style: none;
    margin: 0;
    padding: 0;
  }

  /* One under another and all on the left, so each Revoke sits under the
     grant it takes back whatever the length of the command beside it. */
  .list li {
    display: flex;
    flex-direction: column;
    align-items: flex-start;
    gap: var(--space-1, 0.25rem);
    padding: var(--space-2, 0.5rem) 0;
  }

  .list li + li {
    border-top: 1px solid color-mix(in srgb, currentColor 12%, transparent);
  }

  .m {
    opacity: 0.75;
    overflow-wrap: anywhere;
  }
</style>
