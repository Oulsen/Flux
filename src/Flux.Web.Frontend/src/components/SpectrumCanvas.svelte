<script lang="ts">
  /*
   * The drawing half of the stage, and deliberately only that half.
   *
   * What a bar's height should be lives in `lib/spectrum.ts` and where it should go
   * lives in `lib/scene.ts` and `lib/stageDraw.ts`, all under tests, because those are
   * the parts that can be wrong without looking wrong. What is left here is the part no
   * test can settle: a redraw loop and the resize observer a canvas always needs. The
   * painting itself, with its gradients and fill styles, is `lib/stagePainter.ts`.
   *
   * This is a test instrument as well as the show, which is what `docs/protocol.md`
   * says of the spectrum feed and what governs two choices below. The beat marker is
   * drawn from what the detector decided rather than from the beat grid, so the picture
   * can disagree with the grid and show that it does. And under `randomBeat` the colour
   * is the colour the bridge was sent, read back off the wire - never a second engine
   * computed here, because two implementations of one tuned behaviour would put a
   * screen and a room in disagreement with nobody able to say which was right.
   *
   * prefers-reduced-motion is not honoured, on the same argument `BeatIndicator`
   * makes: a still spectrum is not a calmer spectrum, it is no instrument at all.
   */

  import type {
    LightChannelData,
    LightColorData,
    SpectrumData,
    StageData,
  } from '../lib/protocol.ts';
  import { StagePainter } from '../lib/stagePainter.ts';

  interface Props {
    /**
     * The newest analyzer frame, or null while none has arrived.
     *
     * Null is not silence: it is what an unsubscribed page, a page opened a
     * moment ago and a dropped socket all look like, so it is drawn as an
     * absence rather than as a flat spectrum.
     */
    frame: SpectrumData | null;
    /**
     * The colour the bridge was last sent, or null while Flux is not streaming.
     *
     * Null draws a neutral colour rather than black. A dark stage during setup is
     * indistinguishable from a broken page, and the HUD already says the lights are
     * idle - so the absence is stated in words and not by turning the picture off.
     */
    color: LightColorData | null;
    /**
     * What each light was sent, or empty while Flux is not streaming.
     *
     * Empty falls back to painting the whole picture in `color`, which is what the
     * stage did before the engine had a colour per light and is still right for a
     * stream that has opened and not yet sent a frame.
     */
    lights: LightChannelData[];
    /** The rate that colour arrives at, which is what it is interpolated over. */
    stateHz: number;
    /**
     * How to draw, as the server has it with this page's own unconfirmed changes over
     * it.
     *
     * On the wire rather than in local storage because the look is part of the show. Its
     * `bands` is deliberately *not* read here: the count is what the analyzer produced,
     * so the frame's own length is the authority and a frame in flight when the setting
     * changed still draws correctly.
     */
    stage: StageData;
  }

  const { frame, color, lights, stateHz, stage }: Props = $props();

  let canvas = $state<HTMLCanvasElement | null>(null);

  /*
   * The palette lives in `app.css` and a canvas cannot read a custom property,
   * so it is resolved from the element once rather than restated here. A second
   * copy of these colours would drift the first time one of them is retuned.
   */
  function paletteColor(element: Element, name: string, fallback: string): string {
    const value = getComputedStyle(element).getPropertyValue(name).trim();

    return value === '' ? fallback : value;
  }

  $effect(() => {
    const element = canvas;
    if (element === null) {
      return;
    }

    // A machine that cannot give a 2d context cannot be drawn on, and that is a
    // blank stage rather than a broken page: everything else on it still works.
    const context = element.getContext('2d');
    if (context === null) {
      return;
    }

    const painter = new StagePainter(
      element,
      context,
      {
        live: paletteColor(element, '--live', '#4ade80'),
        accent: paletteColor(element, '--accent', '#60a5fa'),
        surface: paletteColor(element, '--surface', '#0b0d12'),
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

    const step = (now: number): void => {
      // The props are read here, inside the callback, and that is load-bearing rather
      // than incidental. A read in the effect body would make every arriving frame and
      // every setting a dependency, so the loop and the observer would be torn down and
      // rebuilt thirty times a second.
      painter.step(now, { frame, color, lights, stateHz, stage });
      handle = requestAnimationFrame(step);
    };

    let handle = requestAnimationFrame(step);

    return () => {
      cancelAnimationFrame(handle);
      observer.disconnect();
    };
  });
</script>

<div class="visualizer">
  <!-- The text inside is the canvas element's own fallback content, which is
       how the HTML specification says to describe one. An ARIA role would say
       the same thing and is invalid here: a canvas is interactive content. -->
  <canvas bind:this={canvas}>A live audio spectrum, marked at each detected beat.</canvas>

  {#if frame === null}
    <p class="waiting">waiting for analyzer frames</p>
  {/if}
</div>

<style>
  /* Fills whatever box it is given and decides nothing about its own size, which is
     the caller's business now that the caller is the whole window. */
  .visualizer {
    position: relative;
    width: 100%;
    height: 100%;
  }

  canvas {
    display: block;
    width: 100%;
    height: 100%;
  }

  .waiting {
    position: absolute;
    inset: 0;
    margin: 0;
    display: flex;
    align-items: center;
    justify-content: center;
    font-size: var(--text-sm);
    letter-spacing: 0.08em;
    color: var(--ink-dim);
  }
</style>
