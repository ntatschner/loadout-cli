<script lang="ts">
  // Everything about a team of yours that can be changed without opening its
  // file: what it may do, what it is for, when it stops, and each of its
  // nodes with what the role it plays may run. Every change is one 'loadout
  // team set', 'unset' or 'node' command, which checks it before writing.
  import HaloButton from './HaloButton.svelte';
  import Switch from './Switch.svelte';
  import { lineFor } from '../commandLine';
  import { nodeRows, teamGroups, wordsOf, type ShownNode, type ShownTeam, type TeamFieldRow } from '../teamFields';

  interface Props {
    team: ShownTeam;
    /** The roles a node can play. */
    roles?: string[];
    disabledReason?: string;
    /** Runs one command; resolves false where it was refused, and the draft is kept. */
    onchange?: (path: string, words: string[], said: string) => Promise<boolean> | boolean;
  }

  let { team, roles = [], disabledReason = undefined, onchange = undefined }: Props = $props();

  let drafts = $state<Record<string, string>>({});
  let busy = $state<string | null>(null);
  let adding = $state({ name: '', role: '', by: '' });
  let taking = $state<string | null>(null);

  const why = $derived(disabledReason ?? (busy ? 'one change at a time' : undefined));
  const groups = $derived(teamGroups(team));
  const valueOf = (row: TeamFieldRow) => drafts[row.name] ?? row.value;
  const changed = (row: TeamFieldRow) => drafts[row.name] !== undefined && drafts[row.name] !== row.value;
  const by = $derived(adding.by || team.lead);

  // A file can spell a choice another way, and the box shows what it says.
  const optionsOf = (row: TeamFieldRow) => (!row.value || row.options?.includes(row.value) ? (row.options ?? []) : [row.value, ...(row.options ?? [])]);

  function draft(name: string, value: string) {
    drafts = { ...drafts, [name]: value };
  }

  function putBack(name: string) {
    const { [name]: _, ...left } = drafts;
    drafts = left;
  }

  /** The command a row's draft would run: emptied is taken out, anything else is set. */
  function commandOf(row: TeamFieldRow): [string, string[]] {
    const words = wordsOf(row, valueOf(row));

    return words.length ? ['team set', [team.name, row.name, ...words]] : ['team unset', [team.name, row.name]];
  }

  async function send(key: string, path: string, words: string[], said: string): Promise<boolean> {
    if (busy) {
      return false;
    }

    busy = key;

    try {
      return (await onchange?.(path, words, said)) ?? false;
    } finally {
      busy = null;
    }
  }

  async function set(row: TeamFieldRow) {
    const [path, words] = commandOf(row);

    if (await send(row.name, path, words, path === 'team set' ? `${team.name}: ${row.name} is changed` : `${team.name}: ${row.name} is back to its default`)) {
      putBack(row.name);
    }
  }

  const addWords = $derived([team.name, adding.name.trim() || '<name>', '--role', adding.role || '<role>', ...(adding.by && adding.by !== team.lead ? ['--briefed-by', adding.by] : [])]);
  const cantAdd = $derived(why ?? (!adding.name.trim() ? 'give it a name first' : !adding.role ? 'choose its role first' : undefined));

  async function add() {
    if (await send('+', 'team node add', addWords, `${adding.name.trim()} is in ${team.name}, and ${by} may ask for it`)) {
      adding = { name: '', role: '', by: '' };
    }
  }

  async function take(node: ShownNode) {
    await send(`-${node.name}`, 'team node remove', [team.name, node.name], `${node.name} is out of ${team.name}`);
    taking = null;
  }
</script>

{#snippet field(row: TeamFieldRow)}
  <div class={['crow', changed(row) ? 'changed' : ''].filter(Boolean).join(' ')} role="group" aria-label={row.name}>
    <div>
      <div class="k"><code>{row.name}</code></div>
      <p class="d">{row.what}</p>
    </div>
    <div class="ctl">
      {#if row.kind === 'flag'}
        <Switch label={row.name} bind:checked={() => valueOf(row) === 'true', (on) => draft(row.name, on ? 'true' : 'false')} />
      {:else if row.kind === 'choice'}
        <select class="ls-text" aria-label={row.name} value={valueOf(row)} onchange={(event) => draft(row.name, (event.currentTarget as HTMLSelectElement).value)}>
          {#each optionsOf(row) as option (option)}<option value={option}>{option}</option>{/each}
        </select>
      {:else if row.kind === 'text'}
        <input class="ls-text" aria-label={row.name} value={valueOf(row)} placeholder="not set" autocomplete="off" spellcheck="false" oninput={(event) => draft(row.name, (event.currentTarget as HTMLInputElement).value)} />
      {:else}
        <textarea class="ls-text" rows="2" aria-label={row.name} value={valueOf(row)} placeholder={row.placeholder ? `for example: ${row.placeholder}` : 'none'} autocomplete="off" spellcheck="false" oninput={(event) => draft(row.name, (event.currentTarget as HTMLTextAreaElement).value)}></textarea>
      {/if}
      {#if changed(row)}
        <div class="acts">
          <HaloButton
            label={busy === row.name ? 'Changing…' : wordsOf(row, valueOf(row)).length ? 'Set it' : 'Clear it'}
            solid={!why}
            size="small"
            cmd={lineFor(...commandOf(row))}
            disabledReason={why ?? (row.required && !valueOf(row).trim() ? 'a team needs one' : undefined)}
            onpress={() => void set(row)}
          />
          <HaloButton label="Put it back" size="small" cmd="changes nothing" onpress={() => putBack(row.name)} />
        </div>
      {/if}
    </div>
  </div>
{/snippet}

{#snippet rules(title: string, all: string[])}
  <p class="d">{title}</p>
  <ul class="may">{#each all as one (one)}<li><code>{one}</code></li>{/each}</ul>
{/snippet}

<div class="ls-config ls-teamedit">
  <div class="groups">
    {#each groups as group, index (group.title)}
      <details class="grp" open={index === 0}>
        <summary><h3>{group.title}</h3><span class="n">{group.rows.length}</span></summary>
        <div class="rows">{#each group.rows as row (row.name)}{@render field(row)}{/each}</div>
      </details>
    {/each}

    {#each team.nodes as node (node.name)}
      <details class="grp">
        <summary><h3>{node.name}</h3><span class="n">{node.role}</span></summary>
        <div class="rows">
          {#each nodeRows(node, roles) as row (row.name)}{@render field(row)}{/each}
          <div class="under">
            {#if node.allowed?.length}
              <details>
                <summary>What it may run without asking ({node.allowed.length})</summary>
                {@render rules('Its role allows these. Add more for the whole team with allow, above.', node.allowed)}
              </details>
            {/if}
            {#if node.denied?.length}
              <details>
                <summary>What it may never run ({node.denied.length})</summary>
                {@render rules('Its role refuses these, whatever the team or an answer allows.', node.denied)}
              </details>
            {/if}
            {#if node.allowed?.length || node.denied?.length}
              <p class="d">To change these lists, copy the role into your workspace and edit the copy. Every team that uses the role then gets yours, and updates to the one that ships no longer reach it.</p>
              <HaloButton label={busy === `=${node.role}` ? 'Copying…' : 'Copy the role to change it'} size="small" cmd={lineFor('instructions export', [node.role])} disabledReason={why} onpress={() => void send(`=${node.role}`, 'instructions export', [node.role], `${node.role} is yours to change, in your workspace`)} />
            {/if}
            {#if node.name !== team.lead}
              {#if taking === node.name}
                <div class="acts">
                  <HaloButton label={busy === `-${node.name}` ? 'Taking it out…' : `Yes, take ${node.name} out`} kind="danger" size="small" cmd={lineFor('team node remove', [team.name, node.name])} disabledReason={why} onpress={() => void take(node)} />
                  <HaloButton label="Keep it" size="small" cmd="changes nothing" onpress={() => (taking = null)} />
                </div>
              {:else}
                <HaloButton label="Take it out of the team" kind="danger" size="small" cmd="asks you first" disabledReason={why} onpress={() => (taking = node.name)} />
              {/if}
            {/if}
          </div>
        </div>
      </details>
    {/each}

    <details class="grp">
      <summary><h3>Add a node</h3></summary>
      <div class="under">
        <label class="ls-field wide"><span class="lab">Its name</span><input class="ls-text" placeholder="for example: security-reviewer" autocomplete="off" spellcheck="false" bind:value={adding.name} /></label>
        <label class="ls-field wide"><span class="lab">The role it plays</span>
          {#if roles.length}
            <select class="ls-text" bind:value={adding.role}><option value="">Choose one</option>{#each roles as role (role)}<option value={role}>{role}</option>{/each}</select>
          {:else}
            <input class="ls-text" placeholder="for example: role.reviewer" autocomplete="off" spellcheck="false" bind:value={adding.role} />
          {/if}
        </label>
        <label class="ls-field wide"><span class="lab">Who may ask for it</span>
          <select class="ls-text" value={by} onchange={(event) => (adding.by = (event.currentTarget as HTMLSelectElement).value)}>{#each team.nodes as node (node.name)}<option value={node.name}>{node.name}</option>{/each}</select>
        </label>
        <HaloButton label={busy === '+' ? 'Adding…' : 'Add it'} solid={!cantAdd} size="small" cmd={lineFor('team node add', addWords)} disabledReason={cantAdd} onpress={() => void add()} />
      </div>
    </details>
  </div>
  <p class="ls-from">The same as <code>$ loadout team set</code>, <code>loadout team unset</code>, <code>loadout team node add</code> and <code>loadout team node remove</code>. Each change is checked, then written to the team’s own file; its comments stay. A run already going keeps the team it started with.</p>
</div>
