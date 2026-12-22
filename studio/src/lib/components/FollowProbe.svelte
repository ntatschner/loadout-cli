<script lang="ts">
  // A control reduced to following its job, for followJob.test.ts.
  import { followJob } from '../followJob.svelte';

  let { origin }: { origin: string } = $props();
  const followed = followJob(() => origin);
</script>

<p data-testid="state">{followed.running ? 'running' : followed.result ? `ended: ${followed.result.output}` : 'resting'}</p>
<button type="button" onclick={() => followed.dismiss()}>Dismiss</button>
