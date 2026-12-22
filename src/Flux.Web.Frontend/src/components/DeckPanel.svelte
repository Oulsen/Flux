<script lang="ts">
  /*
   * What is on the deck being followed: its title, artist and key, its tempo, the beat of
   * the bar it is on and the time it has left, read from across a room.
   *
   * The tempo and the beat are the deck's and its track's own, not Flux's: the beat dots
   * below already count the room's bar, and the BPM readout is the active source's, which
   * may not be rekordbox. A title that could not be read is stood in for by the file's
   * name, marked as one so that it is never taken for the title.
   */

  import { beatInBar, formatTimeLeft, timeLeftMs, trackName } from '../lib/deckPanel.ts';
  import { formatBpm, UNKNOWN } from '../lib/format.ts';
  import { followTrack } from '../lib/trackLoader.ts';
  import { type DeckTrack, type HeldDeck, SteadyPlayhead } from '../lib/waveform.ts';

  interface Props {
    /** The deck and when its frame arrived. Never null here: the caller hides the panel without one. */
    held: HeldDeck;
    /** One line, for a window without the height for more: no artist, and no beat. */
    compact: boolean;
  }

  const { held, compact }: Props = $props();

  let track = $state<DeckTrack | null>(null);
  let beat = $state<number | null>(null);
  let left = $state(UNKNOWN);

  const name = $derived(trackName(held.deck));

  // Derived so that it notifies only when the id changes, not on every state frame.
  const trackId = $derived(held.deck.track);

  $effect(() => {
    const id = trackId;
    track = null;
    return followTrack(id, (arrived) => (track = arrived));
  });

  // Carried on between frames, so the beat turns over when it does rather than up to a
  // frame late, and steadied, so a late frame does not turn it back for a moment. The
  // state only changes when what is shown does.
  $effect(() => {
    const playhead = new SteadyPlayhead();
    const tick = (): void => {
      frame = requestAnimationFrame(tick);
      const position = playhead.at(held, performance.now());
      beat = track === null ? null : beatInBar(track, position);
      left = formatTimeLeft(track === null ? null : timeLeftMs(track, position));
    };

    let frame = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(frame);
  });
</script>

<section class="panel" class:compact aria-label="Deck {held.deck.number}">
  <p class="name" class:stand-in={name.kind !== 'title'}>
    <span class="tag">deck {held.deck.number}</span>
    {#if name.kind === 'file'}
      <span class="tag file">file</span>
    {/if}
    <span class="text title">{name.text}</span>
  </p>
  {#if held.deck.artist && !compact}
    <p class="text artist">{held.deck.artist}</p>
  {/if}
  <dl>
    <div>
      <dt>bpm</dt>
      <dd class="numeric">{formatBpm(held.deck.bpm)}</dd>
    </div>
    {#if held.deck.key}
      <div>
        <dt>key</dt>
        <dd class="text">{held.deck.key}</dd>
      </div>
    {/if}
    {#if !compact}
      <div>
        <dt>beat</dt>
        <dd class="numeric">{beat ?? UNKNOWN}</dd>
      </div>
    {/if}
    <div>
      <dt>left</dt>
      <dd class="numeric">{left}</dd>
    </div>
  </dl>
</section>

<style>
  .panel {
    display: flex;
    flex-direction: column;
    gap: var(--space-1);
    min-width: 0;
    padding: var(--space-2) var(--space-3);
    border: 1px solid var(--edge);
    border-radius: var(--radius);
    background: rgb(7 9 13 / 88%);
    backdrop-filter: blur(8px);
  }

  p,
  dl,
  dd {
    margin: 0;
  }

  .name {
    display: flex;
    align-items: baseline;
    gap: var(--space-2);
  }

  /* One line each, cut off with an ellipsis: a long title must not push the numbers
     down or widen a phone's page. */
  .text {
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }

  .title {
    font-size: var(--text-lg);
    font-weight: 600;
  }

  .stand-in .title {
    color: var(--ink-dim);
    font-style: italic;
    font-weight: 400;
  }

  .artist {
    color: var(--ink-dim);
    font-size: var(--text-md);
  }

  .tag,
  dt {
    flex: none;
    font-size: var(--text-xs);
    letter-spacing: var(--tracking-label);
    text-transform: uppercase;
    color: var(--ink-dim);
  }

  .file {
    padding: 0 var(--space-1);
    border: 1px solid var(--edge);
    border-radius: 0.25rem;
  }

  dl {
    display: flex;
    justify-content: space-between;
    gap: var(--space-3);
  }

  dl div {
    min-width: 0;
  }

  dd {
    font-size: 1.75rem;
    line-height: 1.2;
  }

  .compact {
    flex-direction: row;
    align-items: baseline;
    justify-content: space-between;
    gap: var(--space-4);
  }

  .compact .name {
    min-width: 0;
  }

  .compact .title {
    font-size: var(--text-md);
  }

  .compact dl {
    flex: none;
    gap: var(--space-3);
  }

  .compact dl div {
    display: flex;
    align-items: baseline;
    gap: var(--space-1);
  }

  .compact dd {
    font-size: var(--text-md);
  }

  /* On a phone held upright the names of the numbers would take the title's room. */
  @media (max-width: 40rem) {
    .compact dt {
      display: none;
    }
  }

  /* Wide screens have the room to keep the numbers together rather than at the far ends. */
  @media (min-width: 40rem) {
    dl {
      justify-content: flex-start;
      gap: var(--space-6);
    }
  }
</style>
