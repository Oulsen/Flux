<script lang="ts">
  import type { ReplayData } from '../lib/protocol.ts';
  import { formatTimestamp, parseTimestamp } from '../lib/replay.ts';

  interface Props {
    replay: ReplayData;
    setPlaying: (playing: boolean) => void;
    seek: (position: number) => void;
  }

  const { replay, setPlaying, seek }: Props = $props();

  /* A command rather than a display, like the tempo box: the position is shown beside it. */
  let typed = $state('');

  const wanted = $derived(parseTimestamp(typed));

  function jump(event: SubmitEvent): void {
    event.preventDefault();

    if (wanted !== null && wanted < replay.duration) {
      seek(wanted);
      typed = '';
    }
  }
</script>

<div class="replay" role="group" aria-label="Replay">
  <button type="button" onclick={() => setPlaying(!replay.playing)}>{replay.playing ? 'pause' : 'play'}</button>
  <span class="numeric">{formatTimestamp(replay.position)} / {formatTimestamp(replay.duration)}</span>
  <form onsubmit={jump}>
    <input type="text" bind:value={typed} placeholder="12:34" aria-label="Jump to time" size="7" />
    <button type="submit" disabled={wanted === null || wanted >= replay.duration}>jump</button>
  </form>
</div>

<style>
  .replay {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    justify-content: center;
    align-self: center;
    gap: var(--space-3);
    padding: var(--space-2) var(--space-3);
    border: 1px solid var(--edge);
    border-radius: var(--radius);
    background: rgb(7 9 13 / 88%);
    font-size: var(--text-sm);

    /* Taken back from the HUD's sheet of glass. */
    pointer-events: auto;
  }

  form {
    display: flex;
    gap: var(--space-2);
  }

  button,
  input {
    min-height: var(--control);
    border: 1px solid var(--edge);
    border-radius: var(--radius);
    background: var(--panel);
    color: var(--ink);
    font: inherit;
  }

  button {
    min-width: 4.5rem;
    cursor: pointer;
  }

  button:disabled {
    color: var(--ink-faint);
    cursor: default;
  }

  input {
    padding: 0 var(--space-3);
  }
</style>
