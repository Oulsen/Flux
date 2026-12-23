<script lang="ts">
  /*
   * The readings over the picture, and the source and look panel opened from them.
   *
   * Everything here is what is glanced at with music playing, which is why the controls
   * on it (anchor, strobe, start and stop, the look panel) are the ones that take the
   * pointer back from the HUD's sheet of glass.
   */

  import { MediaQuery } from 'svelte/reactivity';
  import AlignmentBadge from './AlignmentBadge.svelte';
  import AnchorButton from './AnchorButton.svelte';
  import BarShift from './BarShift.svelte';
  import BeatIndicator from './BeatIndicator.svelte';
  import BpmReadout from './BpmReadout.svelte';
  import ConnectionBadge from './ConnectionBadge.svelte';
  import DeckPanel from './DeckPanel.svelte';
  import LookChoices from './LookChoices.svelte';
  import ReplayControl from './ReplayControl.svelte';
  import SourceSelector from './SourceSelector.svelte';
  import StrobeButton from './StrobeButton.svelte';
  import WaveformStrip from './WaveformStrip.svelte';
  import { showsDeck } from '../lib/deckPanel.ts';
  import { stagePhrase } from '../lib/diagnostics.ts';
  import type { FluxCommands } from '../lib/commands.ts';
  import type { FluxStore } from '../lib/flux.svelte.ts';
  import { colorChangeLabel, showsRooms } from '../lib/hue.ts';
  import { PROTOCOL_VERSION } from '../lib/protocol.ts';
  import type { WaveformStyle } from '../lib/preferences.ts';

  interface Props {
    store: FluxStore;
    commands: FluxCommands;
    /** Whether the bridge needs setting up, which the settings button says by colour. */
    needsSetup: boolean;
    drawerOpen: boolean;
    toggleDrawer: () => void;
    waveformOn: boolean;
    waveformStyle: WaveformStyle;
    /**
     * Whether the source and look panel is open. Bound, because a press on the stage
     * closes it from outside.
     */
    lookOpen: boolean;
  }

  let {
    store,
    commands,
    needsSetup,
    drawerOpen,
    toggleDrawer,
    waveformOn,
    waveformStyle,
    lookOpen = $bindable(),
  }: Props = $props();

  /*
   * A window with no height to spare: a phone held sideways, or a small one held upright.
   * The bottom row is what is pressed in the dark and nothing here scrolls, so the track
   * shrinks to one line and its waveform goes before a button leaves the screen.
   */
  const short = new MediaQuery('(max-height: 30rem), ((max-width: 40rem) and (max-height: 34.9rem))');

  /*
   * The source and the look, one tap from the stage.
   *
   * Opened from the corner reading that already names the palette, so the thing that
   * says what the look is is also the way to change it. A panel rather than a standing
   * row of chips, because eight palettes, six intervals and four sources laid across the
   * picture would cover the spectrum they are chosen by, and on a phone would push the
   * beat off the bottom. It closes the way the drawer does - a press on the stage, or
   * Escape - and stays open while choices are made, since a palette is often tried
   * twice before it stays.
   */
  let lookPanel: HTMLDivElement | undefined = $state();
  let lookToggle: HTMLButtonElement | undefined = $state();

  /*
   * Escape closes the panel, and only the panel: listened for on the way down rather
   * than up, so it runs before the drawer's own Escape and can mark the key handled -
   * otherwise one press with both open would close both. Focus inside the panel goes
   * back to the corner it was opened from rather than falling to the page.
   */
  function closeLookOnEscape(event: KeyboardEvent): void {
    if (!lookOpen || event.key !== 'Escape' || document.querySelector(':popover-open') !== null) {
      return;
    }

    event.preventDefault();

    if (lookPanel?.contains(document.activeElement)) {
      lookToggle?.focus();
    }

    lookOpen = false;
  }

  /** The engine as this page believes it to be: the server's picture under its own unconfirmed changes. */
  const engine = $derived(store.hue === null ? null : { ...store.hue.engine, ...store.pendingEngine });

  /** The deck to show, while the beat Flux follows can be that deck's. */
  const deck = $derived(showsDeck(store.source) ? store.deck : null);

  /*
   * Whether to say on the stage that the lights are off. The stage looks the same drawn
   * from the preview as from a running stream, so without this nothing on the picture
   * says whether the room is lit - and the corner reading is too small to be the only
   * answer to the one question somebody glances at the page to ask. Only in a build that
   * can light a room at all; a beat lab has no lights to be off.
   */
  const lightsOff = $derived(store.hue !== null && store.light === null && !store.protocolMismatch);
</script>

<svelte:window onkeydowncapture={closeLookOnEscape} />

<!--
  Everything worth reading at a glance, floating over the picture.

  The layer ignores the pointer so that the stage below it is not covered by an
  invisible rectangle; the two things in here that are actually controls take it back.
-->
<div class="hud" class:beside={drawerOpen}>
  <div class="row top">
    <div class="cluster">
      <h1>Flux</h1>
      <ConnectionBadge connection={store.connection} sourceState={store.sourceState} source={store.source} />
    </div>

    <!-- The reading is also the switch, where there is a room to start: saying the lights
         are off and then sending somebody into the drawer to change it is two steps for
         the one thing they glanced at the page to do. Without a room it stays a reading,
         since a start would be refused. Stopping is offered in the same place, so the
         switch does not move between the two states.

         The dot says the state before the words do, because on and off were the same
         grey pill with one word different: green while the room is lit, amber while the
         stage shows a preview of what it would be, grey with nothing to show. A phone
         gets the short form, which says the same in a third of the width. -->
    {#if lightsOff && store.reopening}
      <!-- Still a stop: the light sync somebody asked for is on its way back, and this
           is where they call it off. -->
      <button type="button" class="sync switch" onclick={commands.stopStream}>
        <span class="dot quiet"></span>
        <span class="long">lights lost · reconnecting</span>
        <span class="short">reconnecting</span>
        · <span class="go">stop</span>
      </button>
    {:else if lightsOff && store.hue?.selectedAreaId != null}
      <button type="button" class="sync switch" onclick={commands.startStream}>
        <span class="dot" class:quiet={store.preview !== null}></span>
        <span class="long">light sync off{store.preview !== null ? ' · showing a preview' : ''}</span>
        <span class="short">lights off</span>
        · <span class="go">start</span>
      </button>
    {:else if lightsOff}
      <p class="sync">
        <span class="dot" class:quiet={store.preview !== null}></span>
        <span class="long">light sync off{store.preview !== null ? ' · showing a preview' : ''}</span>
        <span class="short">lights off</span>
      </p>
    {:else if store.hue !== null && store.light !== null && !store.protocolMismatch}
      <button type="button" class="sync switch" onclick={commands.stopStream}>
        <span class="dot live"></span>
        <span class="long">light sync on</span>
        <span class="short">lights on</span>
        · <span class="go">stop</span>
      </button>
    {/if}

    <button
      type="button"
      class="settings"
      class:wants={needsSetup}
      aria-expanded={drawerOpen}
      onclick={toggleDrawer}
    >
      settings
    </button>
  </div>

  {#if store.connection === 'refused'}
    <p class="notice">
      Flux no longer knows this device. Scan the QR code in the Flux window on the computer again: it is under
      "phone" in the setup tab.
    </p>
  {:else if store.protocolMismatch}
    <p class="notice">
      This page speaks protocol {PROTOCOL_VERSION} and Flux speaks {store.protocol}. Reload to pick up the
      current page; until then the readings below are frozen at the last values this page could trust.
    </p>
  {/if}

  <!--
    Three columns with equal sides rather than a flex row spread apart, because
    space-between only centres the middle item when the two beside it happen to be the
    same width - and they never are. The beat dots drifted right by however much wider
    the BPM was than the frame rate.
  -->
  <!-- Between the look panel and the readings it explains: the beat dots count Flux's
       bars, and the strip shows where those bars fall on the track. -->
  {#if deck !== null || store.replay !== null}
    <div class="deck">
      {#if store.replay !== null}
        <ReplayControl replay={store.replay} setPlaying={commands.setReplayPlaying} seek={commands.seekReplay} />
      {/if}
      {#if deck !== null}
        <div class="track" class:yields={lookOpen}>
          <DeckPanel held={deck} compact={short.current} />
        </div>
        {#if waveformOn && !short.current}
          <WaveformStrip held={deck} grid={store.grid} aligned={store.alignment.aligned} quantum={store.quantum} style={waveformStyle} />
        {/if}
      {/if}
    </div>
  {/if}

  <div class="row bottom">
    <div class="cluster left" class:told={deck !== null}>
      <BpmReadout bpm={store.grid?.bpm ?? null} stale={store.sourceState === 'quiet'} />
    </div>

    <!--
      The anchor sits outside the boxed readings rather than in with them. It carries
      its own edge already, and a circle inside a rounded rectangle is two frames
      around one control.
    -->
    <div class="centre">
      <!--
        On the stage rather than only in the drawer: this is pressed on the downbeat
        while music is playing, which is exactly when nobody is opening a panel.

        The wrapper is what takes the pointer back from the HUD, and it is a wrapper
        rather than a rule on the button because the button's own class is scoped to its
        component: reaching it from here would need `:global`, which would then apply to
        the copy in the drawer that never wanted this. Without it the control is a
        painting of a button - no hover, no press, and no tap on a phone.
      -->
      <div class="control">
        {#if store.source === 'rekordbox'}
          <BarShift shift={commands.shiftBar} />
        {:else}
          <AnchorButton manual={store.source === 'manual'} tap={commands.tap} />
          {#if store.alignment.method === 'rekordbox'}
            <BarShift shift={commands.shiftBar} />
          {/if}
        {/if}

        <!-- Only where there is a room to strobe. Offered without one, the press would
             be refused by a build with no bridge and would light nothing in one with. -->
        {#if showsRooms(store.hue)}
          <StrobeButton hold={commands.holdStrobe} />
        {/if}
      </div>

      <div class="cluster">
        <BeatIndicator
          quantum={store.quantum}
          position={store.positionInBar}
          tick={store.beatTick}
          phrase={stagePhrase(store.source, store.diagnostics)}
        />
        <AlignmentBadge aligned={store.alignment.aligned} method={store.alignment.method} />
      </div>
    </div>

    <button
      type="button"
      class="cluster right look-toggle"
      bind:this={lookToggle}
      aria-expanded={lookOpen}
      aria-controls="look"
      onclick={() => (lookOpen = !lookOpen)}
    >
      <!-- In two unbreakable halves, so a narrow corner wraps between the palette and
           the interval rather than inside "every 4 bars". -->
      <span class="reading">
        {#if showsRooms(store.hue) && engine !== null}
          <span class="whole">{engine.palette} &middot;</span>
          <span class="whole">{colorChangeLabel(engine.colorChangeBars)}</span>
        {:else}
          <span class="whole">beat: {store.source}</span>
        {/if}
      </span>

      <!-- `light` is the one field that says whether Flux is streaming, so the absence
           of a frame rate is the reading rather than a gap in one. -->
      <span class="reading dim numeric fps">
        {store.light === null ? 'lights idle' : `${store.light.fps.toFixed(1)} fps`}
      </span>
    </button>
  </div>

  <!-- Always rendered and hidden while closed, so the toggle's `aria-controls` always
       names something. A group rather than a dialog: it takes no focus and traps none. -->
  <div class="look" id="look" role="group" aria-label="Beat source and look" hidden={!lookOpen} bind:this={lookPanel}>
    <section class="look-part">
      <h2>beat</h2>
      <SourceSelector
        sources={store.sources}
        active={store.source}
        pending={store.pendingSource}
        select={commands.selectSource}
      />
    </section>

    {#if showsRooms(store.hue) && engine !== null}
      <section class="look-part">
        <h2>look</h2>
        <LookChoices {engine} setEngine={commands.setLightSettings} />
      </section>
    {/if}
  </div>
</div>

<style>
  /*
   * The readings, over the picture.
   *
   * A grid of three rows rather than four absolutely positioned corners, so the middle
   * row absorbs every spare pixel and the two that carry text stay where a person
   * learned to look for them regardless of window height.
   */
  .hud {
    position: fixed;
    inset: 0;
    z-index: 1;
    display: grid;
    grid-template-rows: auto 1fr auto auto;

    /* At least zero rather than the implicit auto, which grows to fit min-content: a
       badge that cannot shrink then made the whole HUD wider than a phone, and the
       settings button - the drawer's only standing opener - was past the right edge. */
    grid-template-columns: minmax(0, 1fr);
    padding: var(--gap);
    padding-bottom: max(var(--gap), env(safe-area-inset-bottom));

    /* The layer is a sheet of glass. Without this it is an invisible rectangle over the
       whole window, and everything under it - the stage, and whatever an overlay puts
       there - stops receiving a pointer. The two things in here that are controls take
       it back individually. */
    pointer-events: none;

    /* The drawer's own timing, so the readings move aside with it rather than after. */
    transition: right 180ms ease;
  }

  /*
   * Moved aside for the open drawer on a screen wide enough to show both.
   *
   * The drawer is not modal so that anchor and strobe can be pressed while something is
   * being adjusted, and that only works if they are not underneath it: centred on the
   * whole window, they slid under the drawer at about 1100px and the corner readings
   * were always covered. Inset by the drawer's width, the centre column is centred in
   * the stage that is left. The picture stays full width behind the drawer, since
   * resizing the canvas on every open would redraw the spectrum for nothing.
   *
   * Not on a phone, where the drawer is the full width and there is nothing beside it.
   */
  @media (min-width: 60rem) {
    .hud.beside {
      right: var(--drawer-width);
    }
  }

  @media (prefers-reduced-motion: reduce) {
    .hud {
      transition: none;
    }
  }

  /*
   * A soft vignette at the two edges, under the boxed readings rather than instead of
   * them.
   *
   * It is deliberately weak. What it is there for is the anchor button, which carries
   * its own chrome and so has no box behind it, and the general business of keeping a
   * bright canvas from running right into the edge of the window. The readings get
   * their contrast from their own surfaces below.
   */
  .hud::before,
  .hud::after {
    content: '';
    position: absolute;
    left: 0;
    right: 0;
    height: 10rem;

    /* Behind the readings but still inside the HUD's own stacking context, so it
       covers the canvas and never the text. */
    z-index: -1;
    pointer-events: none;
  }

  .hud::before {
    top: 0;
    background: linear-gradient(to bottom, rgb(7 9 13 / 62%), rgb(7 9 13 / 0%));
  }

  .hud::after {
    bottom: 0;
    background: linear-gradient(to top, rgb(7 9 13 / 70%), rgb(7 9 13 / 0%));
  }

  .row {
    display: flex;
    align-items: flex-start;
    justify-content: space-between;
    gap: var(--gap);
  }

  /* The look panel opens into the height the rows below it leave, and in a short window
     the track's panel leaves it next to nothing. A phone opens it over the rows instead. */
  @media (min-width: 40.01rem) and (max-height: 45rem) {
    .track.yields {
      display: none;
    }
  }

  .deck {
    grid-row: 3;
    display: flex;
    flex-direction: column;
    gap: var(--space-2);
    min-width: 0;
    margin-bottom: var(--space-3);
  }

  .bottom {
    grid-row: 4;
    display: grid;
    grid-template-columns: 1fr auto 1fr;
    align-items: end;
  }

  /*
   * Each group of readings gets its own surface.
   *
   * The first attempt at this was the same idea at 55% opacity with a blur, and it
   * failed on real music for a reason worth keeping: blur removes detail, not
   * brightness. Over a saturated spectrum it produced a slightly softer green
   * rectangle with grey text on it. The shape was right and the number was not - so
   * the surface is nearly opaque now, and the blur stays for the edge of it.
   */
  .cluster {
    display: flex;
    flex-direction: column;
    gap: var(--space-2);
    padding: 0.6rem 0.9rem;
    border-radius: var(--radius);
    background: rgb(7 9 13 / 88%);
    border: 1px solid var(--edge);
    backdrop-filter: blur(8px);
  }

  /*
   * Badge, light sync and settings across the top. The outer columns size to their
   * contents and the middle takes what is left, rather than three equal columns: equal
   * columns centre the pill exactly but squeeze the badge into an ellipsis the moment
   * the drawer narrows the stage, and the badge is the more important of the two.
   */
  .top {
    display: grid;
    grid-template-columns: auto minmax(0, 1fr) auto;
    align-items: start;

    /* Measured for the pill's short form below: the drawer narrows this row without
       the window changing, so a media query cannot see it. */
    container-type: inline-size;
  }

  /* Short enough that the long form would wrap beside the badge and the settings
     button: at 1100px with the drawer open it broke across two lines with its own
     "start" stranded on the right. */
  @container (max-width: 50rem) {
    .sync .long {
      display: none;
    }

    .sync .short {
      display: inline;
    }
  }

  .top .sync {
    justify-self: center;
  }

  .top .settings {
    grid-column: 3;
  }

  .top .cluster {
    flex-direction: row;
    align-items: center;
    gap: var(--space-3);

    /* Lets the badge inside give way before the settings button does. */
    min-width: 0;
  }

  /* Not a cluster itself: it stacks a control above one, and only the readings want a
     surface. */
  .centre {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: var(--space-2);

    /* Smaller than the drawer's, because the drawer has room for a thumb target beside
       a caption and this sits above the beat dots in the middle of a picture. */
    --anchor-size: 3.75rem;
  }

  .centre .cluster {
    align-items: center;
  }

  /* Taken back from the sheet of glass, and sized to the control so the reclaimed
     area is the circle rather than a rectangle around it. */
  .control {
    pointer-events: auto;
    display: flex;
    gap: var(--space-3);
  }

  /* Sized to their contents and pushed to their own edges. A grid stretches its
     children by default, which would run each surface across a full third of the
     window with a line of text adrift inside it. */
  .left {
    justify-self: start;
  }

  .centre {
    justify-self: center;
  }

  .right {
    justify-self: end;
    align-items: flex-end;
    text-align: right;
  }

  /*
   * A corner reading rather than the middle of a phone, so the clamp the component
   * falls back to would be two thirds of the window wide.
   *
   * The unit is dragged to the same edge as the number. Left in the component's own
   * centring it sat under the middle of "126.16", which reads as a caption that missed
   * rather than as a label.
   */
  .left {
    --bpm-size: clamp(2.5rem, 8vw, 4.5rem);
    --bpm-align: left;
  }

  h1 {
    margin: 0;
    font-size: var(--text-md);
    font-weight: 600;
    letter-spacing: 0.4em;
    text-indent: 0.4em;
    text-transform: uppercase;
  }

  /* A step brighter than the same text would be in a panel. `--ink-faint` is legible
     against `--panel` and disappears over a lit spectrum, which is what the first
     screenshot of this layout showed. */
  .reading {
    margin: 0;
    font-size: var(--text-sm);
    letter-spacing: 0.06em;
    color: var(--ink);
  }

  .reading.dim {
    font-size: var(--text-sm);
    color: var(--ink-dim);
  }

  .settings {
    /* Taken back from the sheet of glass above. */
    pointer-events: auto;

    /* Never the thing that shrinks: the badge beside it ellipsizes instead. */
    flex: none;
    padding: 0 var(--space-4);

    /* Opaque, unlike the readings around it. A control needs a findable edge, and the
       scrim bands are a gradient - at the top of a tall window this button sits in the
       strong end of one and at the bottom of a short one it does not. */
    background: var(--panel);
    border: 1px solid var(--edge);
    border-radius: 999px;
    color: var(--ink-dim);
    font: inherit;
    font-size: var(--text-xs);
    letter-spacing: var(--tracking-label);
    text-transform: uppercase;
    cursor: pointer;
    min-height: var(--control);
  }

  /* Nothing works until a bridge is chosen, and the drawer only prompts once. After
     that this is the only thing on screen saying so - by colour rather than by a
     second label, so the one button that opens the drawer is always called the same. */
  .settings.wants {
    border-color: var(--accent);
    color: var(--accent);
  }

  h2 {
    margin: 0;
    font-size: var(--text-sm);
    letter-spacing: var(--tracking-label);
    text-transform: uppercase;
    color: var(--ink);
    font-weight: 600;
  }

  /* Quiet rather than alarmed, because lights being off or on is a state somebody
     chose, not a fault. */
  .sync {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    gap: 0.4em;
    margin: 0;
    padding: 0.35rem 0.9rem;
    border: 1px solid var(--edge);
    border-radius: 999px;
    background: rgb(11 13 18 / 70%);
    color: var(--ink-dim);
    font-size: var(--text-xs);
    letter-spacing: var(--tracking-label);
    text-transform: uppercase;

    /* Wraps inside the window rather than running off it on a phone. */
    max-width: 100%;
    text-align: center;
    min-height: var(--control);
  }

  .switch {
    /* Taken back from the sheet of glass, like the other controls on it. */
    pointer-events: auto;
    font-family: inherit;
    cursor: pointer;
  }

  .switch:hover,
  .switch:focus-visible {
    border-color: var(--accent);
    color: var(--ink);
  }

  .go {
    color: var(--accent);
  }

  .sync .dot {
    flex: none;
    width: 0.5rem;
    height: 0.5rem;
    border-radius: 50%;
    background: var(--dead);
  }

  .sync .dot.quiet {
    background: var(--quiet);
  }

  .sync .dot.live {
    background: var(--live);
  }

  .short {
    display: none;
  }

  /* Taken back from the sheet of glass, with a control's edge on hover like the pill. */
  .look-toggle {
    pointer-events: auto;
    font: inherit;
    color: inherit;
    cursor: pointer;
  }

  .look-toggle:hover,
  .look-toggle:focus-visible,
  .look-toggle[aria-expanded='true'] {
    border-color: var(--accent);
  }

  /*
   * Just above the bottom row, in the space between it and the top: the HUD's middle
   * row, placed explicitly so it can share that cell with a notice. Sized
   * to that row and scrolling inside it, so on a short window it never covers the
   * buttons it was opened beside.
   */
  .look {
    grid-row: 2;
    grid-column: 1;
    align-self: end;
    justify-self: end;
    width: min(24rem, 100%);
    max-height: calc(100% - 2 * var(--space-2));
    overflow-y: auto;
    overscroll-behavior: contain;
    margin-bottom: var(--space-2);
    display: flex;
    flex-direction: column;
    gap: var(--space-4);
    padding: var(--space-4);
    border: 1px solid var(--edge);
    border-radius: var(--radius);
    background: var(--surface);
    pointer-events: auto;
  }

  .whole {
    white-space: nowrap;
  }

  /* The panel sets its own display, which would otherwise outrank `hidden`. */
  .look[hidden] {
    display: none;
  }

  .look-part {
    display: flex;
    flex-direction: column;
    gap: var(--space-2);
  }

  .notice {
    grid-row: 2;
    align-self: start;
    justify-self: center;
    margin: var(--gap) 0 0;
    padding: 0.75rem var(--gap);
    border: 1px solid var(--alarm);
    border-radius: var(--radius);
    background: rgb(11 13 18 / 80%);
    color: var(--alarm);
    font-size: var(--text-sm);
    max-width: 40rem;
  }

  /*
   * A phone in the booth, where the bottom row will not fit across.
   *
   * The BPM leads because it is the reading somebody looks up for, and the frame rate
   * drops out of the row entirely rather than being squeezed: it is a diagnostic, and
   * the drawer has it.
   */
  @media (max-width: 40rem) {
    /* The window's title bar already says Flux, and on a phone the width it takes is
       the width the connection badge needs. */
    h1 {
      display: none;
    }

    .bottom {
      grid-template-columns: 1fr;
    }

    /* Centred with everything else once it is the only thing in its row, unit
       included - the left edge it was dragged to no longer exists. */
    .left {
      justify-self: center;
      --bpm-align: center;
    }

    /* The palette summary stays, since it is the way into the look panel; the frame
       rate goes, being a diagnostic the drawer has. */
    .right {
      justify-self: center;
      align-items: center;
      text-align: center;
    }

    .fps {
      display: none;
    }

    /* The pill under the badge and settings rather than squeezed between them. */
    .top {
      grid-template-columns: minmax(0, 1fr) auto;
      row-gap: var(--space-2);
    }

    .top .sync {
      grid-column: 1 / -1;
      grid-row: 2;
    }

    .top .settings {
      grid-column: 2;
      grid-row: 1;
    }

    /* The track's panel says the tempo too, and a phone has no height to say it twice:
       with both, the way into the look panel was pushed off the bottom. */
    .left.told {
      display: none;
    }

    /* Over the readings rather than between them, where a phone leaves a slit to scroll
       in. It stops above its own toggle, which stays in reach to close it again. */
    .look {
      --toggle: calc(max(var(--gap), env(safe-area-inset-bottom)) + 3.25rem);

      position: absolute;
      grid-area: auto;
      inset: auto var(--gap) var(--toggle);
      z-index: 1;
      width: auto;
      max-height: calc(100% - var(--toggle) - var(--gap));
      margin: 0;
    }
  }
</style>
