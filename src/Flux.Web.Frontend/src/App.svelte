<script lang="ts">
  /*
   * The page: a store of what the server has said, a socket carrying it, and the three
   * layers that show it - the stage behind, the readings over it, the drawer beside it.
   * What each layer draws and how it is laid out is its own component; what lives here
   * is what more than one of them needs to agree on.
   */

  import { onMount } from 'svelte';
  import SettingsDrawer from './components/SettingsDrawer.svelte';
  import StageBackdrop from './components/StageBackdrop.svelte';
  import StageHud from './components/StageHud.svelte';
  import { FluxCommands } from './lib/commands.ts';
  import { FluxStore } from './lib/flux.svelte.ts';
  import { bridgeNeedsSetup } from './lib/hue.ts';
  import {
    browserStorage,
    readDrawerTab,
    readStageOn,
    readWaveformOn,
    readWaveformStyle,
    writeStageOn,
    writeWaveformOn,
    writeWaveformStyle,
    type DrawerTab,
    type WaveformStyle,
  } from './lib/preferences.ts';
  import { FluxSocket, socketUrl } from './lib/socket.ts';

  /** How often the round trip is measured. Often enough to notice, rarely enough to ignore. */
  const PING_INTERVAL_MS = 2000;

  const store = new FluxStore();

  // Held outside onMount because the controls send on it. Not reactive state:
  // nothing renders from the socket itself, only from what it delivers.
  let socket: FluxSocket | null = null;

  const commands = new FluxCommands(store, () => socket);

  const storage = browserStorage();

  /*
   * Whether the visualizer is drawn, which is the whole page rather than a panel in it.
   *
   * Remembered per device and defaulting to on: with the visualizer being the page, an
   * off default would hand a phone an empty rectangle instead of an app. The switch is
   * in the drawer, for the phone that genuinely wants the numbers and nothing else.
   */
  let stageOn = $state(readStageOn(storage));

  /** Whether this device draws the deck strip when a deck is followed; local, like the stage switch. */
  let waveformOn = $state(readWaveformOn(storage));
  let waveformStyle = $state<WaveformStyle>(readWaveformStyle(storage));

  /** Closed by default, so nothing subscribes to the device feed unasked. */
  let devicesOpen = $state(false);

  let drawerOpen = $state(false);
  let lookOpen = $state(false);

  /*
   * Which part of the drawer is showing.
   *
   * Tabs rather than one long column, because the column had grown to six panels in a
   * strip a phone's width wide, and on the desktop that meant scrolling a narrow ribbon
   * beside a screen of empty stage. Grouped by how often each part is touched, so the
   * tab open with music playing holds everything reached for then and nothing else.
   */
  let drawerTab = $state<DrawerTab>(readDrawerTab(storage));

  const needsSetup = $derived(bridgeNeedsSetup(store.hue));

  /** How the stage draws: the server's picture under this page's own unconfirmed changes. Never null. */
  const stage = $derived({ ...store.stage, ...store.pendingStage });

  /*
   * Opens the drawer, on setup when that is what the button is asking for. Not
   * remembered as the chosen tab: it is Flux choosing, and once the bridge is done the
   * drawer goes back to opening where this device left it - read back on every open,
   * because a setup tab Flux forced earlier in the session is still the one in hand.
   */
  function toggleDrawer(): void {
    if (!drawerOpen) {
      drawerTab = needsSetup ? 'setup' : readDrawerTab(storage);
    }

    drawerOpen = !drawerOpen;
  }

  function closePanels(): void {
    drawerOpen = false;
    lookOpen = false;
  }

  /*
   * The drawer shows itself once, the first time Flux says the bridge needs setting up.
   *
   * Once rather than reactively, which is the difference between a prompt and a trap.
   * A refresh passes briefly through a state with no room selected, and a drawer that
   * tracked that condition would spring open over the stage every time somebody pressed
   * refresh - and could not be closed while it lasted.
   */
  let prompted = $state(false);

  $effect(() => {
    if (needsSetup && !prompted) {
      prompted = true;
      drawerTab = 'setup';
      drawerOpen = true;
    }
  });

  onMount(() => {
    socket = new FluxSocket(socketUrl(), {
      message: (message) => store.apply(message),
      connection: (state) => {
        store.connection = state;

        // On an opening too: a refused page reports nothing between its attempts, so a
        // setting touched there would otherwise come along and overwrite newer ones.
        store.disconnected();
      },
    });

    socket.start();

    const ping = setInterval(commands.ping, PING_INTERVAL_MS);

    return () => {
      clearInterval(ping);
      socket?.stop();
      socket = null;
    };
  });

  function setStageOn(on: boolean): void {
    stageOn = on;
    writeStageOn(storage, on);
  }

  function setWaveformOn(on: boolean): void {
    waveformOn = on;
    writeWaveformOn(storage, on);
  }

  function setWaveformStyle(style: WaveformStyle): void {
    waveformStyle = style;
    writeWaveformStyle(storage, style);
  }

  /*
   * What this client wants, restated in full whenever it changes.
   *
   * This is an effect rather than a line in `onMount` because a subscription is a
   * preference held by one socket and deliberately does not survive a reconnect, so a
   * page that subscribed once would go quiet forever after the first Wi-Fi hiccup.
   *
   * The device feed follows its own panel, because that one really is a panel: nothing
   * on screen draws a level meter unless the picker is showing.
   */
  $effect(() => {
    const spectrum = stageOn;
    const deviceLevels = devicesOpen;

    if (store.connection === 'open') {
      commands.subscribe(spectrum, deviceLevels);
    }
  });

  /*
   * The frame that clears the picture goes out once, to the pages drawing it. A page whose
   * stage was off when the audio stopped still holds music, so it starts from nothing.
   */
  $effect(() => {
    if (stageOn) {
      store.latestSpectrum = null;
    }
  });
</script>

<StageBackdrop {store} {stage} on={stageOn} pressed={closePanels} />

<StageHud
  {store}
  {commands}
  {needsSetup}
  {drawerOpen}
  {toggleDrawer}
  {waveformOn}
  {waveformStyle}
  bind:lookOpen
/>

<SettingsDrawer
  {store}
  {commands}
  {storage}
  open={drawerOpen}
  close={() => (drawerOpen = false)}
  bind:drawerTab
  bind:devicesOpen
  {stage}
  {stageOn}
  {waveformOn}
  {waveformStyle}
  {setStageOn}
  {setWaveformOn}
  {setWaveformStyle}
/>
