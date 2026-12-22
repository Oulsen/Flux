<script lang="ts">
  /*
   * The stage, and it is the page rather than an element on it.
   *
   * Behind everything and never interactive: it carries no controls, and a canvas that
   * swallowed a tap would take it from the HUD floating over it. A press that reaches it
   * closes the drawer, which is the window listening rather than the stage.
   *
   * A press on the picture closes the drawer, and a press on a stage control does not.
   * No hit-testing is needed for that: the HUD is a sheet of glass, so a press on empty
   * stage or on a reading falls through to the stage, while a control that took the
   * pointer back receives the press itself - and the HUD is the stage's sibling, not
   * its child. A new stage control therefore has to take the pointer back the way
   * `.control` and `.settings` do, or it will close the drawer instead of working.
   *
   * On the window rather than on the stage, because the stage is hidden from assistive
   * technology and a handler on it would be a control nobody but a mouse can find.
   */

  import SpectrumCanvas from './SpectrumCanvas.svelte';
  import type { FluxStore } from '../lib/flux.svelte.ts';
  import type { StageData } from '../lib/protocol.ts';

  interface Props {
    store: FluxStore;
    /** How to draw: the server's picture under this page's own unconfirmed changes. */
    stage: StageData;
    /** Whether this device draws the visualizer at all. */
    on: boolean;
    /** Called for a press that lands on the picture itself. */
    pressed: () => void;
  }

  const { store, stage, on, pressed }: Props = $props();

  let stageEl: HTMLDivElement | undefined = $state();

  function closeFromStage(event: PointerEvent): void {
    if (event.target instanceof Node && stageEl?.contains(event.target)) {
      pressed();
    }
  }
</script>

<svelte:window onpointerdown={closeFromStage} />

<div class="stage" aria-hidden="true" bind:this={stageEl}>
  {#if on}
    <!-- The colour comes off the wire rather than being computed here, which is the
         whole reason it is on the wire: a second engine in the browser would drift from
         the one driving the bulbs and neither could be called wrong. With the lights off
         it is the server's preview of the same engine, so the look can be judged before
         the room is lit; the HUD says which of the two is being drawn. -->
    <SpectrumCanvas
      frame={store.latestSpectrum}
      color={store.light?.color ?? store.preview?.color ?? null}
      lights={store.light?.channels ?? store.preview?.channels ?? []}
      stateHz={store.stateHz}
      {stage}
    />
  {/if}
</div>

<style>
  .stage {
    position: fixed;
    inset: 0;
    z-index: 0;
    background: var(--surface);
  }
</style>
