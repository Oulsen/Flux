<script lang="ts">
  /*
   * Everything that is adjusted rather than watched, in tabs: the lights, the screen and
   * the setup of the bridge, audio device and phone.
   *
   * Every tab stays mounted and the ones not showing are hidden, so what is halfway
   * through (a bridge discovery, a device list) survives a visit to another tab.
   */

  import BarShift from './BarShift.svelte';
  import BridgePanel from './BridgePanel.svelte';
  import DevicePicker from './DevicePicker.svelte';
  import Diagnostics from './Diagnostics.svelte';
  import Drawer from './Drawer.svelte';
  import LatencySlider from './LatencySlider.svelte';
  import LightsPanel from './LightsPanel.svelte';
  import ManualTempo from './ManualTempo.svelte';
  import PhoneCode from './PhoneCode.svelte';
  import RangeSetting from './RangeSetting.svelte';
  import StagePanel from './StagePanel.svelte';
  import UpdateNotice from './UpdateNotice.svelte';
  import { showsDeck } from '../lib/deckPanel.ts';
  import type { FluxCommands } from '../lib/commands.ts';
  import type { FluxStore } from '../lib/flux.svelte.ts';
  import { bridgeNeedsSetup, showsRooms } from '../lib/hue.ts';
  import {
    DRAWER_TABS,
    type DrawerTab,
    type PreferenceStore,
    type WaveformStyle,
    writeDrawerTab,
  } from '../lib/preferences.ts';
  import { SENSITIVITY_MAX, SENSITIVITY_MIN } from '../lib/protocol.ts';
  import type { DiagnosticsData, StageData } from '../lib/protocol.ts';

  interface Props {
    store: FluxStore;
    commands: FluxCommands;
    storage: PreferenceStore | null;
    open: boolean;
    close: () => void;
    /** Which part of the drawer is showing. Bound, because the page opens it on setup by itself. */
    drawerTab: DrawerTab;
    /** Whether the audio device list is showing, which is what subscribes to the device feed. */
    devicesOpen: boolean;
    /** The stage as this page believes it to be: the server's picture under its own unconfirmed changes. */
    stage: StageData;
    stageOn: boolean;
    waveformOn: boolean;
    waveformStyle: WaveformStyle;
    setStageOn: (on: boolean) => void;
    setWaveformOn: (on: boolean) => void;
    setWaveformStyle: (style: WaveformStyle) => void;
  }

  let {
    store,
    commands,
    storage,
    open,
    close,
    drawerTab = $bindable(),
    devicesOpen = $bindable(),
    stage,
    stageOn,
    waveformOn,
    waveformStyle,
    setStageOn,
    setWaveformOn,
    setWaveformStyle,
  }: Props = $props();

  const needsSetup = $derived(bridgeNeedsSetup(store.hue));
  const sourceName = $derived(store.source === 'link' ? 'Ableton Link' : store.source);

  function showTab(next: DrawerTab): void {
    drawerTab = next;
    writeDrawerTab(storage, next);
  }

  /** Left and right move between tabs, as they do in any tab strip a keyboard reaches. */
  function tabKeydown(event: KeyboardEvent): void {
    const step = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0;
    if (step === 0) {
      return;
    }

    event.preventDefault();
    const next = DRAWER_TABS[(DRAWER_TABS.indexOf(drawerTab) + step + DRAWER_TABS.length) % DRAWER_TABS.length];
    if (next === undefined) {
      return;
    }

    showTab(next);
    document.getElementById(`tab-${next}`)?.focus();
  }

  /**
   * Whether somebody has asked to see the bridge setup, which is not the same as
   * whether it is showing.
   *
   * Setup collapses once it is done and is forced open while there is anything to do
   * there, so the toggle only decides the case where the panel is genuinely finished:
   * a bridge paired, a room chosen, nothing to fix. Collapsing a panel that still needs
   * attention would hide the pairing screen from the person walking to the cupboard.
   */
  let bridgeToggled = $state(false);

  /** Closed by default: the code is for the moment a phone joins, not for every visit. */
  let phoneOpen = $state(false);

  const bridgeNeedsAttention = $derived(!showsRooms(store.hue) || store.hue?.selectedAreaId === null);
  const bridgeOpen = $derived(bridgeNeedsAttention || bridgeToggled);

  /*
   * What the collapsed row says, so closing the panel does not also hide the answer to
   * "which room is this driving". That question is asked far more often than the room
   * is changed, which is the whole argument for collapsing the rest of it.
   */
  const bridgeSummary = $derived(
    store.hue?.areas.find((area) => area.id === store.hue?.selectedAreaId)?.name ?? 'ready',
  );

  /** Whether the drawer's beat panel has anything the stage does not, for this source. */
  const sensitivityShown = $derived(store.source === 'audio' && store.sensitivity !== null);
  const beatPanelShown = $derived(
    store.source === 'rekordbox' ||
      store.source === 'manual' ||
      store.alignment.method === 'rekordbox' ||
      sensitivityShown,
  );

  /*
   * Most bridge controls set no pending flag, and that is not an omission: pairing and
   * the first discovery are answered by a `hue` frame carrying the state they moved to,
   * so the screen already shows the request having been taken.
   *
   * Refreshing is the exception, and it earned one. For a paired bridge it deliberately
   * does not move the state - moving it was what made the whole panel vanish for five
   * seconds - and it answers in about eighty milliseconds with a room list that is
   * usually identical. Nothing on screen changes, so without this the button reads as
   * broken while working perfectly.
   */
  let refreshing = $state(false);

  /** So a refresh that is never answered cannot leave the button stuck. */
  const REFRESH_TIMEOUT_MS = 15000;

  function discoverBridges(): void {
    refreshing = true;
    setTimeout(() => (refreshing = false), REFRESH_TIMEOUT_MS);
    commands.discoverBridges();
  }

  /*
   * Cleared by the frame rather than by a timer, so the acknowledgement is the server's
   * answer and not this page's guess about how long one takes.
   */
  $effect(() => {
    if (store.hue !== null) {
      refreshing = false;
    }
  });

  /* The source's reason in words while it has one, and which deck it follows while it
     does not - diagnostics carry only the active source's fields, which is rekordbox
     whenever this is shown. */
  function rekordboxStatus(diagnostics: DiagnosticsData): string | null {
    if (diagnostics.detail !== undefined) {
      return diagnostics.detail;
    }

    return diagnostics.deck !== undefined ? `following deck ${diagnostics.deck}` : null;
  }
</script>

<Drawer {open} {close} scrollKey={drawerTab}>
  {#snippet header()}
    <div class="drawer-head">
      <h2 class="heading">settings</h2>
      <button type="button" class="settings" onclick={close}>close</button>
    </div>

    <div class="tabs" role="tablist" aria-label="Settings" tabindex="-1" onkeydown={tabKeydown}>
      {#each DRAWER_TABS as tab (tab)}
        <button
          type="button"
          role="tab"
          id={`tab-${tab}`}
          class="tab"
          class:active={drawerTab === tab}
          class:wants={tab === 'setup' && needsSetup}
          aria-selected={drawerTab === tab}
          aria-controls={`panel-${tab}`}
          tabindex={drawerTab === tab ? 0 : -1}
          onclick={() => showTab(tab)}
        >
          {tab}
        </button>
      {/each}
    </div>
  {/snippet}

  <!--
    Every tab stays mounted and the ones not showing are hidden, for the reason the
    drawer itself is never unmounted: the bridge panel keeps a discovery that is halfway
    through, and the pickers keep a list that was already right.
  -->
  <div class="tab-panel" role="tabpanel" id="panel-lights" aria-labelledby="tab-lights" hidden={drawerTab !== 'lights'}>
    <!--
      The lights first, because they are what gets touched with music playing: start and
      stop, then colour, pulse and strobe in the order they are reached for.
    -->
    {#if showsRooms(store.hue) && store.hue !== null}
      <section class="panel">
        <h2>lights</h2>
        <LightsPanel
          hue={store.hue}
          engine={{ ...store.hue.engine, ...store.pendingEngine }}
          light={store.light}
          reopening={store.reopening}
          phrases={store.source === 'rekordbox'}
          setEngine={commands.setLightSettings}
          startStream={commands.startStream}
          stopStream={commands.stopStream}
        />
      </section>
    {/if}

    <!-- Said rather than left as a gap: without a room the lights panel is not
         offered, and a lights tab holding only the beat reads as one that lost half. -->
    {#if store.hue !== null && !showsRooms(store.hue)}
      <button type="button" class="hint" onclick={() => showTab('setup')}>
        the lights appear here once a bridge is set up &rarr;
      </button>
    {/if}

    <!--
      The beat after the lights, holding only what the stage does not: the source buttons
      and the tap or anchor button are on the stage, one press from the music, and this is
      what is left for each source - a typed tempo and a downbeat-only press under manual,
      the grid correction rekordbox offers, and audio's sensitivity. Under Link alone there
      is nothing, and the panel is not drawn rather than drawn empty.

      rekordbox reads bar one from the track, so a tap there is a second opinion it
      overrules at the next seek; what it offers instead is a correction to its grid. It
      reads bar one under another source's tempo too, and there the correction is offered
      as well, because rekordbox going quiet leaves its last downbeat labelled as its own.
    -->
    {#if beatPanelShown}
      <section class="panel">
        <h2>beat</h2>
        {#if store.source === 'rekordbox'}
          <BarShift shift={commands.shiftBar} captions status={rekordboxStatus(store.diagnostics)} />
        {:else}
          {#if store.source === 'manual'}
            <ManualTempo bpm={store.grid?.bpm ?? null} anchor={commands.anchor} setBpm={commands.setBpm} />
          {/if}
          {#if store.alignment.method === 'rekordbox'}
            <BarShift shift={commands.shiftBar} captions />
          {/if}
        {/if}

        <!-- Only while audio is the source: it is the one source whose beats this decides,
             and a slider that moves nothing under Link or rekordbox reads as broken. -->
        {#if sensitivityShown && store.sensitivity !== null}
          <RangeSetting
            id="beat-sensitivity"
            name="sensitivity"
            min={SENSITIVITY_MIN}
            max={SENSITIVITY_MAX}
            step={1}
            value={store.pendingSensitivity ?? store.sensitivity}
            format={(sensitivity) => `${sensitivity}`}
            hint="How eagerly the audio source hears a beat."
            detail="Turn it up for music with a soft kick, down when beats are found in the hi-hats. A tempo read at half or double is a different problem, and this is not the setting for it."
            commit={commands.setSensitivity}
          />
        {/if}
      </section>
    {/if}
  </div>

  <div class="tab-panel" role="tabpanel" id="panel-screen" aria-labelledby="tab-screen" hidden={drawerTab !== 'screen'}>
    <!--
      The settings on this page that are about the device rather than about the show,
      which is why they are remembered here and never sent to the server.
    -->
    <section class="panel">
      <StagePanel
        on={stageOn}
        {waveformOn}
        hasDeck={showsDeck(store.source) && store.deck !== null}
        {setWaveformOn}
        {waveformStyle}
        {setWaveformStyle}
        {stage}
        lit={store.light?.color !== undefined}
        previewing={store.light === null && store.preview !== null}
        setOn={setStageOn}
        setStage={commands.setStage}
      />
    </section>
  </div>

  <div class="tab-panel" role="tabpanel" id="panel-setup" aria-labelledby="tab-setup" hidden={drawerTab !== 'setup'}>
    <!--
      Setup, and collapsed once it is done. Forced open whenever there is something to
      do here - unpaired, pairing, failed, or paired with no room chosen - because a
      collapsed panel is only an improvement when the thing inside it is finished.
    -->
    <section class="panel">
      <button
        type="button"
        class="disclosure"
        class:open={bridgeOpen}
        aria-expanded={bridgeOpen}
        disabled={bridgeNeedsAttention}
        onclick={() => (bridgeToggled = !bridgeToggled)}
      >
        <span class="heading">bridge</span>
        <span class="toggle">{bridgeNeedsAttention ? 'set up' : bridgeOpen ? 'hide' : bridgeSummary}</span>
      </button>

      {#if bridgeOpen}
        <BridgePanel
          hue={store.hue}
          discover={discoverBridges}
          pair={commands.pairBridge}
          selectArea={commands.selectArea}
          forget={commands.forgetBridge}
          {refreshing}
        />
      {/if}
    </section>

    <!-- Here rather than with the lights: it is set once per room and bridge, by ear,
         and between those visits it is the one slider nobody should brush mid-set. -->
    {#if showsRooms(store.hue) && store.hue !== null}
      <section class="panel">
        <h2>latency</h2>
        <LatencySlider offsetMs={store.hue.latencyOffsetMs} bpm={store.grid?.bpm ?? null} setOffset={commands.setLatencyOffset} />
      </section>
    {/if}

    <section class="panel">
      <button
        type="button"
        class="disclosure"
        class:open={devicesOpen}
        aria-expanded={devicesOpen}
        onclick={() => (devicesOpen = !devicesOpen)}
      >
        <span class="heading">audio device</span>
        <span class="toggle">{devicesOpen ? 'hide' : 'show'}</span>
      </button>

      {#if devicesOpen}
        <DevicePicker devices={store.devices} pending={store.pendingDevice} select={commands.selectAudioDevice} />
      {/if}
    </section>

    <!-- Only when another device can reach this page at all: a loopback bind has no
         address to offer, and a code that leads nowhere is worse than none. -->
    {#if store.phoneUrl !== null}
      <section class="panel">
        <button
          type="button"
          class="disclosure"
          class:open={phoneOpen}
          aria-expanded={phoneOpen}
          onclick={() => (phoneOpen = !phoneOpen)}
        >
          <span class="heading">phone</span>
          <span class="toggle">{phoneOpen ? 'hide' : 'show'}</span>
        </button>

        {#if phoneOpen}
          <PhoneCode url={store.phoneUrl} forget={commands.forgetPhones} />
        {/if}
      </section>
    {/if}

    <section class="panel">
      <h2>{sourceName}</h2>
      <Diagnostics
        source={store.source}
        diagnostics={store.diagnostics}
        beatIndex={store.grid?.beatIndex ?? null}
        latencyMs={store.latencyMs}
      />
    </section>

    <UpdateNotice update={store.update} check={commands.checkUpdate} restart={commands.applyUpdate} />
    <p class="version">Flux {store.app ?? '--'} &middot; protocol {store.protocol ?? '--'}</p>
  </div>
</Drawer>

<style>
  .drawer-head {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: var(--gap);
  }

  /* The drawer's title out-ranks the section headings inside it, which share its
     element and so would otherwise share its size. */
  .drawer-head .heading {
    font-size: var(--text-lg);
  }

  .settings {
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

  .drawer-head .settings {
    background: none;
  }

  /*
   * The tab strip. Pills like the settings button, so the drawer's controls read as one
   * family, and the active one filled rather than underlined: an underline two pixels
   * high is the first thing lost on a phone held at arm's length.
   */
  .tabs {
    display: flex;
    gap: var(--space-2);
  }

  .tab {
    flex: 1;
    padding: 0.45rem 0.6rem;
    background: none;
    border: 1px solid var(--edge);
    border-radius: 999px;
    color: var(--ink-dim);
    font: inherit;
    font-size: var(--text-xs);
    letter-spacing: var(--tracking-label);
    text-transform: uppercase;
    cursor: pointer;
    transition:
      background 120ms ease,
      color 120ms ease;
    min-height: var(--control);
  }

  .tab:hover {
    color: var(--ink);
  }

  .tab.active {
    background: var(--panel);
    color: var(--ink);
  }

  /* The same call to attention the settings button makes, on the tab it leads to. */
  .tab.wants {
    border-color: var(--accent);
    color: var(--accent);
  }

  .tab:focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 2px;
  }

  .tab-panel {
    display: flex;
    flex-direction: column;
    gap: var(--gap);
  }

  /* The attribute has to win over the display above, which it does not by default. */
  .tab-panel[hidden] {
    display: none;
  }

  .hint {
    padding: 0.75rem var(--gap);
    background: none;
    border: 1px dashed var(--edge);
    border-radius: var(--radius);
    color: var(--ink-dim);
    font: inherit;
    font-size: var(--text-sm);
    text-align: left;
    cursor: pointer;
  }

  .hint:hover {
    color: var(--ink);
  }

  .panel {
    display: flex;
    flex-direction: column;
    gap: var(--gap);
    padding: var(--gap);
    background: var(--panel);
    border: 1px solid var(--edge);
    border-radius: var(--radius);
  }

  h2,
  .heading {
    margin: 0;
    font-size: var(--text-sm);
    letter-spacing: var(--tracking-label);
    text-transform: uppercase;
    color: var(--ink);
    font-weight: 600;
  }

  .disclosure {
    width: 100%;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: var(--gap);
    padding: 0;
    background: none;
    border: none;
    font: inherit;
    cursor: pointer;
    min-height: var(--control);
  }

  .toggle {
    font-size: var(--text-xs);
    letter-spacing: var(--tracking-label);
    text-transform: uppercase;
    color: var(--ink-dim);
  }

  .version {
    margin: 0;
    font-size: var(--text-xs);
    color: var(--ink-dim);
    text-align: center;
  }
</style>
