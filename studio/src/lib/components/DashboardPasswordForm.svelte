<script lang="ts">
  // The dashboard password on Settings: whether one is set and how each
  // place's attempts stand, read with 'loadout dashboard password status',
  // and setting, changing or forgetting it through the daemon, which runs
  // 'loadout dashboard password set' or 'clear' with the password on the
  // command's input. Only a browser on the machine itself may change it, and
  // only with the current password once one is set. Unlocking is left to the
  // terminal: a lockout is there to stop whoever is at the browser.
  import { untrack } from 'svelte';
  import HaloButton from './HaloButton.svelte';
  import Switch from './Switch.svelte';
  import { changePassword, readJson, Refused, SignedOut } from '../api';
  import { studio } from '../state.svelte';
  import { toasts } from '../toasts.svelte';

  interface Place { failures: number; locked: boolean; lastFailure?: string | null; waitSeconds: number }
  interface Standing { set: boolean; setAt?: string | null; longEnoughForLink: boolean; local: Place; link: Place }

  const SET = '$ loadout dashboard password set';
  const CLEAR = '$ loadout dashboard password clear';
  const UNLOCK = '$ loadout dashboard password unlock';

  let standing = $state<Standing | null>(null);
  let current = $state('');
  let fresh = $state('');
  let again = $state('');
  let signOutEverywhere = $state(false);
  let busy = $state(false);
  let said = $state<string | null>(null);

  function read() {
    readJson<Standing>('dashboard password status').then((read) => (standing = read), () => (standing = null));
  }

  $effect(() => {
    untrack(read);
  });

  /** Why the form cannot be sent yet, or undefined when it can. */
  const notYet = $derived.by(() => {
    if (studio.watchOnly) {
      return 'Studio is only watching';
    }

    if (busy) {
      return 'Working on it';
    }

    if (standing?.set && current.length === 0) {
      return 'Give the current password first';
    }

    return undefined;
  });

  const setRefusal = $derived.by(() => {
    if (notYet) {
      return notYet;
    }

    if ([...new Intl.Segmenter().segment(fresh)].length < 6) {
      return 'A new password needs at least 6 characters';
    }

    return fresh === again ? undefined : 'The two new passwords do not match';
  });

  async function send(action: 'set' | 'clear') {
    busy = true;
    said = null;

    try {
      await changePassword({ action, password: action === 'set' ? fresh : undefined, current: standing?.set ? current : undefined, signOutEverywhere });

      toasts.add({ level: 'info', text: action === 'set' ? 'The dashboard password is set.' : 'The dashboard password is forgotten.', cmd: action === 'set' ? SET : CLEAR });

      current = '';
      fresh = '';
      again = '';

      if (signOutEverywhere) {
        studio.signedOut = true;
      }
    } catch (error) {
      if (error instanceof SignedOut) {
        studio.signedOut = true;
      } else {
        said = error instanceof Refused ? error.message : String(error);
      }
    } finally {
      busy = false;
      read();
    }
  }

  function placeWords(place: Place): string {
    if (place.locked) {
      return `locked after ${place.failures} wrong attempts`;
    }

    if (place.failures === 0) {
      return 'no wrong attempts';
    }

    return `${place.failures} wrong in a row${place.waitSeconds > 0 ? `, the next checked in ${place.waitSeconds} s` : ''}`;
  }
</script>

<div class="pw">
  <h3 class="sub" id="z-password">Dashboard password</h3>
  <p class="lead">
    A PIN or password a browser on this machine can sign in with at <code>localhost</code>, without a link. At an https link address it works too once it is at least 10 characters.
  </p>

  {#if standing}
    <dl class="facts">
      <dt>Password</dt><dd>{standing.set ? `set${standing.setAt ? `, since ${new Date(standing.setAt).toLocaleString()}` : ''}` : 'not set'}</dd>
      {#if standing.set}
        <dt>Link address</dt><dd>{standing.longEnoughForLink ? 'long enough, accepted there when it is https' : 'too short, so refused there'}</dd>
        <dt>This machine</dt><dd>{placeWords(standing.local)}</dd>
        <dt>At the link</dt><dd>{placeWords(standing.link)}</dd>
      {/if}
    </dl>
  {/if}

  {#if standing?.local.locked || standing?.link.locked}
    <p class="locked" role="status">Unlocking is done in a terminal on this machine, because a lockout is there to stop whoever is at the browser: <code class="ls-cmd">{UNLOCK}</code></p>
  {/if}

  <form class="fields" onsubmit={(event) => { event.preventDefault(); if (!setRefusal) void send('set'); }}>
    {#if standing?.set}
      <div class="ls-field">
        <label class="lab" for="pw-current">Current password</label>
        <input id="pw-current" class="ls-text" type="password" autocomplete="current-password" bind:value={current} disabled={studio.watchOnly} />
      </div>
    {/if}
    <div class="ls-field">
      <label class="lab" for="pw-new">{standing?.set ? 'New password' : 'Password or PIN'}</label>
      <input id="pw-new" class="ls-text" type="password" autocomplete="new-password" bind:value={fresh} disabled={studio.watchOnly} />
    </div>
    <div class="ls-field">
      <label class="lab" for="pw-again">The same again</label>
      <input id="pw-again" class="ls-text" type="password" autocomplete="new-password" bind:value={again} disabled={studio.watchOnly} />
    </div>
    <Switch label="Sign every browser out as well" sub="this one included · otherwise browsers signed in stay signed in" bind:checked={signOutEverywhere} disabledReason={studio.watchOnly ? 'Studio is only watching' : undefined} />
  </form>

  {#if said}
    <p class="said" role="alert">{said}</p>
  {/if}

  <div class="acts">
    <HaloButton label={standing?.set ? 'Change it' : 'Set it'} size="small" cmd={SET} disabledReason={setRefusal} onpress={() => void send('set')} />
    {#if standing?.set}
      <HaloButton label="Forget it" kind="danger" size="small" cmd={CLEAR} disabledReason={notYet} onpress={() => void send('clear')} />
    {/if}
  </div>
</div>

<style>
  .pw { display: grid; gap: 12px; }
  .pw :global(h3.sub) { margin-bottom: 0; }
  .fields { display: grid; gap: 12px; max-width: 34ch; }
  .acts { display: flex; flex-wrap: wrap; gap: 18px; }
  .said { margin: 0; padding: 4px 12px; box-shadow: inset 3px 0 0 var(--danger, #c0392b); }
  .locked { margin: 0; }
</style>
