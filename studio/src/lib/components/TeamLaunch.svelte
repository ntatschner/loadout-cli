<script lang="ts">
  // Starts a team on one task, or several picked in order, through 'loadout
  // team launch'. One click uses this machine's team for tasks; 'Choose team…'
  // beside it offers the same teams the terminal's T does. Whatever the
  // command answers - started, queued, left out, or a run already on it - is
  // said as toasts, and a run it names can be opened from there.
  import HaloButton from './HaloButton.svelte';
  import { readJson, SignedOut, type Job } from '../api';
  import { lineFor } from '../commandLine';
  import { runJob } from '../jobs';
  import { reveal } from '../reveal.svelte';
  import { studio } from '../state.svelte';
  import { launchSaid, launchTeam, launchWords, type LaunchRead, type Launching } from '../teamLaunch';
  import { toasts } from '../toasts.svelte';

  interface Props {
    /** The tasks, in the order they were picked. */
    tasks: Launching[];
    /** What the button says. */
    label?: string;
    disabledReason?: string;
    /** Runs a command as a job and waits for it; the real one unless a test gives its own. */
    run?: (path: string, words: string[]) => Promise<Job>;
    /** Told what the launch answered, once it has. */
    onlaunched?: (read: LaunchRead) => void;
  }

  let { tasks, label = 'Run a team', disabledReason = undefined, run = (path, words) => runJob(path, words, 60_000), onlaunched = undefined }: Props = $props();

  const uid = `ls-tl-${Math.random().toString(36).slice(2, 7)}`;
  let choosing = $state(false);
  let teams = $state<string[] | null>(null);
  let chosen = $state('');
  let busy = $state(false);

  const reason = $derived(busy ? 'Starting…' : tasks.length === 0 ? 'Pick a task first.' : disabledReason);

  async function choose() {
    choosing = true;

    if (teams) {
      return;
    }

    try {
      const read = await readJson<{ teams: { name: string; template: boolean }[] }>('team list');

      teams = read.teams.filter((team) => !team.template).map((team) => team.name);
      chosen = teams[0] ?? '';
    } catch (error) {
      if (error instanceof SignedOut) {
        studio.signedOut = true;
      } else {
        toasts.fail(error, { cmd: lineFor('team list', []) });
      }

      choosing = false;
    }
  }

  async function launch(team: string | null) {
    if (studio.watchOnly) {
      toasts.add({ level: 'info', text: 'Studio is only watching, so nothing was started.', cmd: lineFor('team launch', launchWords(tasks, team)) });

      return;
    }

    busy = true;

    try {
      const read = await launchTeam(run, tasks, team);

      for (const line of launchSaid(read)) {
        toasts.add({
          level: line.level,
          text: line.text,
          cmd: line.cmd,
          actions: line.run ? [{ label: 'Open the run', cmd: `opens run ${line.run}`, onpress: () => reveal({ kind: 'run', id: line.run! }) }] : [],
        });
      }

      choosing = false;
      onlaunched?.(read);
    } catch (error) {
      if (error instanceof SignedOut) {
        studio.signedOut = true;
      } else {
        toasts.fail(error, { cmd: lineFor('team launch', launchWords(tasks, team)) });
      }
    } finally {
      busy = false;
    }
  }
</script>

<div class="ls-tlaunch">
  <HaloButton {label} size="small" glyph="▶" cmd={lineFor('team launch', launchWords(tasks))} disabledReason={reason} onpress={() => void launch(null)} />
  {#if !choosing}
    <button type="button" class="linkish" disabled={!!reason} onclick={() => void choose()}>Choose team…</button>
  {:else if teams === null}
    <span class="calm" role="status">Reading the teams…</span>
  {:else}
    <label for={`${uid}-team`}>Team</label>
    <select id={`${uid}-team`} bind:value={chosen}>
      {#each teams as team (team)}<option value={team}>{team}</option>{/each}
    </select>
    <HaloButton label={`Run on ${chosen || 'that team'}`} size="small" cmd={lineFor('team launch', launchWords(tasks, chosen))} disabledReason={reason ?? (chosen ? undefined : 'Choose a team.')} onpress={() => void launch(chosen)} />
    <button type="button" class="linkish" onclick={() => (choosing = false)}>Cancel</button>
  {/if}
</div>

<style>
  .ls-tlaunch { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
  .ls-tlaunch label { font-size: 12.5px; color: var(--muted); }
  .linkish { border: 0; background: none; padding: 0; color: var(--accent); font: inherit; font-size: 12.5px; cursor: pointer; text-decoration: underline; text-underline-offset: 3px; }
  .linkish:disabled { color: var(--muted); cursor: default; text-decoration: none; }
  .linkish:focus-visible { outline: 2px solid var(--focus); outline-offset: 2px; }
</style>
