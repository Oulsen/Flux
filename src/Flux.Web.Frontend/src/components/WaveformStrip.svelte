<script lang="ts">
  /*
   * The deck being followed, as a strip across the stage: the track's waveform scrolling
   * under a fixed playhead, the track's beatgrid over it, and Flux's own bar 1 marked.
   *
   * What it is for is the mark. rekordbox's downbeats are the brighter grid lines and
   * Flux's bar 1 is a green line with a "1" on it; when it covers rekordbox's line the
   * lights count bars where the track does, and when it does not, the beat shift on the
   * stage is the fix. Green because neither palette's bands use it: a small blue tick,
   * the first try, disappeared into Flux's own blue bands. Drawn only while Flux's bar
   * is anchored, since an unanchored count has no bar 1 to show.
   *
   * The waveform comes once per track over HTTP and the playhead with every state frame;
   * between frames the playhead is carried on at the deck's own rate and eased onto each
   * new frame, so the strip scrolls at the screen's rate rather than in 50 ms steps.
   * Three styles, after rekordbox's own views. RGB, the default, is rekordbox's colour
   * waveform, each column in the colour rekordbox gave it, so the strip looks like the
   * deck on the screen beside it. 3-band is rekordbox's other detail waveform in its blue,
   * amber and white, and flux is the same data in Flux's blues. All are mirrored about the
   * centre as rekordbox draws them; the 3-band ones low first and high last, so the
   * treble's detail stays on top. A style whose waveform the track lacks draws the other.
   */

  import type { GridData, TrackData } from '../lib/protocol.ts';
  import { beatAt, decodeTrack, type DeckTrack, fluxDownbeat, type HeldDeck } from '../lib/waveform.ts';
  import { WaveformPainter } from '../lib/waveformPainter.ts';
  import type { WaveformStyle } from '../lib/preferences.ts';

  interface Props {
    /** The deck and when its frame arrived. Never null here: the caller hides the strip without one. */
    held: HeldDeck;
    /** Flux's grid on the same state frame, for where its bar 1 falls. */
    grid: GridData | null;
    /** Whether Flux's bar position means anything; without it there is no bar 1 to mark. */
    aligned: boolean;
    quantum: number;
    /** Which waveform is drawn, and in whose colours. */
    style: WaveformStyle;
  }

  const { held, grid, aligned, quantum, style }: Props = $props();

  /**
   * How long to wait before asking again for a track that did not arrive. Flux's own
   * number: soon enough after a restart or a dropped Wi-Fi that the strip fills in while
   * the track is still playing, rare enough not to matter to anyone.
   */
  const RETRY_MS = 2000;

  let canvas = $state<HTMLCanvasElement | null>(null);
  let track = $state<DeckTrack | null>(null);

  /*
   * The id alone, derived so that it notifies only when it changes. The deck itself is a
   * new object on every state frame, and an effect reading it directly re-ran 20 times a
   * second, each run's cleanup aborting the fetch the run before had started - so no
   * waveform ever arrived.
   */
  const trackId = $derived(held.deck.track);

  // One fetch per track id. The id changes with the track and with its analysis, and
  // the response for one never changes, so the browser may keep it for good. A fetch
  // that fails - Flux restarting, the Wi-Fi gone, the deck changed between the frame and
  // the request - is tried again while the id stays, since the id alone never changes
  // for the same track and would otherwise never ask again.
  $effect(() => {
    const id = trackId;
    track = null;
    const controller = new AbortController();
    let retry: ReturnType<typeof setTimeout> | undefined;

    const load = (): void => {
      fetch(`/api/track/${encodeURIComponent(id)}`, { signal: controller.signal })
        .then((response) => (response.ok ? (response.json() as Promise<TrackData>) : null))
        .then((data) => {
          if (controller.signal.aborted) {
            return;
          }

          if (data === null) {
            retry = setTimeout(load, RETRY_MS);
          } else {
            track = decodeTrack(data);
          }
        })
        .catch(() => {
          if (!controller.signal.aborted) {
            retry = setTimeout(load, RETRY_MS);
          }
        });
    };

    load();

    return () => {
      controller.abort();
      clearTimeout(retry);
    };
  });

  /** Grid beat of one of Flux's bar 1s, from this frame; null with nothing to pair. */
  const downbeat = $derived.by(() => {
    if (track === null || track.beatTimesMs.length < 2 || grid === null || !aligned) {
      return null;
    }

    return fluxDownbeat(beatAt(track.beatTimesMs, held.deck.positionMs), grid.beat, grid.positionInBar);
  });

  function paletteColor(element: Element, name: string, fallback: string): string {
    const value = getComputedStyle(element).getPropertyValue(name).trim();
    return value === '' ? fallback : value;
  }

  $effect(() => {
    const element = canvas;
    if (element === null) {
      return;
    }

    const context = element.getContext('2d');
    if (context === null) {
      return;
    }

    const painter = new WaveformPainter(
      element,
      context,
      {
        ink: paletteColor(element, '--ink', '#e8ecf4'),
        dim: paletteColor(element, '--ink-dim', '#8b93a7'),
        faint: paletteColor(element, '--ink-faint', '#5b6274'),
        accent: paletteColor(element, '--accent', '#60a5fa'),
        live: paletteColor(element, '--live', '#4ade80'),
      },
      performance.now(),
    );

    const observer = new ResizeObserver((entries) => {
      const box = entries[0]?.contentRect;
      if (box !== undefined) {
        painter.cssWidth = box.width;
        painter.cssHeight = box.height;
      }
    });
    observer.observe(element);

    // The values are read inside the callback so that a new frame is not a dependency of
    // the effect: reading them here would tear the loop down on every state frame.
    const draw = (): void => {
      frame = requestAnimationFrame(draw);
      painter.draw(performance.now(), { held, track, downbeat, quantum, style });
    };

    let frame = requestAnimationFrame(draw);

    return () => {
      cancelAnimationFrame(frame);
      observer.disconnect();
    };
  });
</script>

<div class="strip" role="img" aria-label="Deck {held.deck.number}: the track's waveform and beatgrid, with Flux's bar 1 marked">
  <span class="label">deck {held.deck.number}</span>
  <canvas bind:this={canvas}></canvas>
</div>

<style>
  .strip {
    position: relative;
    height: 4.5rem;
    border: 1px solid var(--edge);
    border-radius: var(--radius);
    background: rgb(11 13 18 / 72%);
    overflow: hidden;
  }

  canvas {
    display: block;
    width: 100%;
    height: 100%;
  }

  .label {
    position: absolute;
    top: var(--space-1);
    left: var(--space-2);
    font-size: var(--text-xs);
    letter-spacing: var(--tracking-label);
    text-transform: uppercase;
    color: var(--ink-dim);
    pointer-events: none;
  }

  @media (max-width: 40rem) {
    .strip {
      height: 3.5rem;
    }
  }
</style>
