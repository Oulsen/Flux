using Flux.Audio;
using Flux.Beat;
using Flux.Hue;
using Flux.Web.Server.Protocol;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Flux.Web.Server;

// What each client message does. The receive loop and the queues are in SocketHub.cs.
public sealed partial class SocketHub {
  /// <summary>
  /// One handler per message type, so a message is found by name rather than by walking a switch.
  /// </summary>
  private delegate void MessageHandler(Client client, JsonElement data);

  private readonly IReadOnlyDictionary<string, MessageHandler> handlers;

  private IReadOnlyDictionary<string, MessageHandler> BuildHandlers() {
    return new Dictionary<string, MessageHandler>(StringComparer.Ordinal) {
      ["ping"] = this.Ping,
      ["subscribe"] = this.Subscribe,
      ["selectSource"] = this.SelectSource,
      ["selectAudioDevice"] = this.SelectAudioDevice,
      ["tap"] = this.Tap,
      ["anchor"] = this.Anchor,
      ["shiftBar"] = this.ShiftBar,
      ["setBpm"] = this.SetBpm,
      ["discoverBridges"] = (client, _) => this.DiscoverBridges(client),
      ["pairBridge"] = this.PairBridge,
      ["selectArea"] = this.SelectArea,
      ["startStream"] = (client, _) => this.StartStream(client),
      ["stopStream"] = (client, _) => this.StopStream(client),
      ["forgetBridge"] = (client, _) => this.ForgetBridge(client),
      ["setLatencyOffset"] = this.SetLatencyOffset,
      ["setLightSettings"] = this.SetLightSettings,
      ["setStageSettings"] = this.SetStageSettings,
      ["setSensitivity"] = this.SetSensitivity,
      ["setReplayPlaying"] = this.SetReplayPlaying,
      ["seekReplay"] = this.SeekReplay,
      ["strobe"] = this.HoldStrobe,
      ["checkUpdate"] = this.CheckUpdate,
      ["applyUpdate"] = this.ApplyUpdate,
      ["forgetPhones"] = (client, _) => this.ForgetPhones(client),
    };
  }

  /// <summary>
  /// Acts on one complete client message.
  ///
  /// Replies are queued to the client rather than written here, because this
  /// runs on the receive loop and the send loop owns the socket.
  /// </summary>
  private void Dispatch(Client client, ReadOnlySpan<byte> message) {
    if(!Frames.TryDecode(message, out ClientEnvelope envelope) || envelope.Type is not string type) {
      client.Enqueue(Frames.Error("malformed", "Expected a JSON object with a string 'type'."));
      return;
    }

    if(!this.handlers.TryGetValue(type, out MessageHandler? handler)) {
      // Answered rather than ignored: the client half of this protocol is one
      // codebase, so an unrecognised type is a bug in it and should be loud.
      client.Enqueue(Frames.Error("unknown_type", $"Unknown message type '{Frames.Quote(type)}'."));
      return;
    }

    handler(client, envelope.Data);
  }

  private void Ping(Client client, JsonElement data) {
    if(Frames.TryReadEcho(data, out long t)) {
      client.Enqueue(Frames.Pong(t));
    } else {
      client.Enqueue(Frames.Error("invalid_data", "A ping needs a numeric 'data.t'."));
    }
  }

  private void Subscribe(Client client, JsonElement data) {
    if(!Frames.TryReadSubscribe(data, out bool spectrum, out bool deviceLevels)) {
      client.Enqueue(Frames.Error(
        "invalid_data",
        "A subscribe needs boolean 'data.spectrum' and 'data.deviceLevels'."));
      return;
    }

    client.Subscribe(spectrum, deviceLevels);

    // The list goes out at once rather than on the broadcaster's next tick,
    // because a picker that opens blank looks broken for as long as it stays
    // blank. Sent on any subscribe that wants the levels rather than only on
    // the transition into wanting them: a client re-stating its wants gets a
    // fresh list, which is the answer it would have wanted either way.
    if(deviceLevels && this.audio is not null) {
      client.Enqueue(DeviceFrames.Snapshot(this.audio));
    }
  }

  // Timed inside ManualSource, on arrival. Nothing in the payload is read:
  // the two clocks are unrelated, so a timestamp from the browser would
  // place the beat somewhere arbitrary.
  private void Tap(Client client, JsonElement data) {
    this.manual.Tap();
  }

  // The downbeat without the tempo, which is what a tap cannot say under the
  // manual source: a tap there is also a tempo press, so two of them in quick
  // succession retune the grid to however fast somebody pressed. Routed straight
  // to the grid's owner rather than through ManualSource, because a downbeat is
  // a statement about the music in the room and not one source's opinion about
  // tempo - the same argument that lets a tap align the bar while Link plays.
  private void Anchor(Client client, JsonElement data) {
    this.sources.AlignBar(BarAlignmentMethod.Tap);
  }

  // No answer of their own: the next update frame is the answer, and it goes to
  // every page, since a restart takes Flux away from all of them.
  private void CheckUpdate(Client client, JsonElement data) {
    this.updates?.Check();
  }

  private void ApplyUpdate(Client client, JsonElement data) {
    this.updates?.RestartToUpdate();
  }

  /// <summary>
  /// Switches the sync source, or says why it did not.
  ///
  /// There is no acknowledgement on success: the next state frame carries the
  /// active source, and that is the only confirmation worth having, because it
  /// comes from the thing that actually made the change.
  /// </summary>
  private void SelectSource(Client client, JsonElement data) {
    if(!Frames.TryReadSource(data, out string source)) {
      client.Enqueue(Frames.Error("invalid_data", "Selecting a source needs a string 'data.source'."));
      return;
    }

    if(!this.sources.TrySelect(source)) {
      client.Enqueue(Frames.Error(
        "rejected",
        $"No sync source named '{Frames.Quote(source)}' in this build."));
      return;
    }

    this.LogSourceSelected(source);
  }

  /// <summary>
  /// Points audio analysis at a different device, or says why it did not.
  ///
  /// No acknowledgement on success, for the same reason as a source switch: the
  /// next <c>devices</c> frame carries the selection, and that confirmation comes
  /// from the thing that actually made the change. A page that lit its own button
  /// on click would keep lying about it after a rejection.
  ///
  /// A rejection is the ordinary outcome rather than an error condition. The device
  /// list a browser is looking at is up to a second old, so an endpoint unplugged
  /// in the meantime is a race that will happen, and the honest answer is that the
  /// selection stands where it was.
  /// </summary>
  private void SelectAudioDevice(Client client, JsonElement data) {
    if(!Frames.TryReadDeviceId(data, out string deviceId)) {
      client.Enqueue(Frames.Error("invalid_data", "Selecting a device needs a string 'data.deviceId'."));
      return;
    }

    if(this.audio is null || !this.audio.TrySelect(deviceId)) {
      client.Enqueue(Frames.Error(
        "rejected",
        $"No audio device with id '{Frames.Quote(deviceId)}'."));
      return;
    }

    this.LogDeviceSelected(deviceId);
  }

  /// <summary>
  /// Moves the downbeat by whole beats, for a bar that is anchored but a beat or three
  /// off. Bounded to a bar either way, since four beats is the same downbeat.
  /// </summary>
  private void ShiftBar(Client client, JsonElement data) {
    if(!Frames.TryReadShiftBar(data, out int beats)) {
      client.Enqueue(Frames.Error(
        "invalid_data",
        $"Shifting the bar needs 'data.beats' as a whole number from -{Frames.MaxBarShift} to {Frames.MaxBarShift}, not 0."));
      return;
    }

    // Refused rather than ignored, unlike an anchor with nothing to anchor to: a press
    // on a shift button that did nothing and said nothing would look like a broken button.
    if(!this.sources.ShiftBar(beats)) {
      client.Enqueue(Frames.Error("rejected", "There is no downbeat to move yet."));
    }
  }

  /// <summary>
  /// Sets or clears the manual tempo.
  ///
  /// An out-of-range tempo is refused rather than clamped. The values just
  /// outside 20..200 are typos, and clamping a typo produces a plausible wrong
  /// answer, which is worse than a rejection the user can see.
  /// </summary>
  private void SetBpm(Client client, JsonElement data) {
    if(!Frames.TryReadSetBpm(data, out double? bpm)) {
      client.Enqueue(Frames.Error("invalid_data", "Setting a tempo needs 'data.bpm' as a number or null."));
      return;
    }

    if(bpm is not double value) {
      this.manual.ClearBpm();
      return;
    }

    if(!this.manual.TrySetBpm(value)) {
      client.Enqueue(Frames.Error(
        "rejected",
        $"A manual tempo must be between {ManualSource.MinBpm:F0} and {ManualSource.MaxBpm:F0} BPM."));
    }
  }

  /// <summary>
  /// Looks for bridges, and re-reads what the paired one has.
  ///
  /// The two halves are one message because they answer one question - "what is out
  /// there now" - and because the half that matters changes fastest. An area's
  /// streaming flag has a lifetime of seconds, and a page that could re-run discovery
  /// but never re-read the areas would show a stale busy flag forever with a button
  /// beside it that looked like it should have fixed that.
  ///
  /// No acknowledgement and no rejection: the <c>hue</c> frame carries whatever was
  /// found, including nothing, which is an ordinary answer rather than a failure.
  /// </summary>
  private void DiscoverBridges(Client client) {
    if(this.hue is null) {
      client.Enqueue(Frames.Error("rejected", "This build has no Hue support."));
      return;
    }

    this.RunBridgeCommand(client, async token => {
      if(this.hue.Connection.Bridge is null) {
        await this.hue.DiscoverAsync(token).ConfigureAwait(false);
      } else if(!await this.hue.TryRefreshAreasAsync(token).ConfigureAwait(false)) {
        // The cheap read first, because it is the one somebody presses repeatedly while
        // watching a room's busy flag. Only when the known address stops answering is
        // the full re-discovery worth its seconds - and at that point it is the right
        // answer, because the bridge has probably moved.
        await this.hue.RefreshAsync(token).ConfigureAwait(false);
      }

      return true;
    });
  }

  /// <summary>
  /// Opens the light stream, or says why it did not.
  ///
  /// Run off the receive loop like the other bridge commands, because it is one: the
  /// pre-flight is an HTTP request and the handshake that follows can take seconds, or
  /// can hang outright when the bridge's one session is taken.
  /// </summary>
  private void StartStream(Client client) {
    if(this.stream is null) {
      client.Enqueue(Frames.Error("rejected", "This build has no Hue support."));
      return;
    }

    this.RunBridgeCommand(
      client,
      token => this.stream.StartAsync(token),
      "The lights could not be started. Choose an entertainment room that is reachable, and check that nothing else - Hue Sync especially - is already streaming to it.");
  }

  /// <summary>
  /// Closes the light stream.
  ///
  /// Never refused, in any build: a stop that arrives when nothing is running has got
  /// what it asked for, and an error there is a red message for somebody whose lights
  /// are already off.
  ///
  /// Off the receive loop like every other bridge command, and for the reason this
  /// class exists to enforce. Closing the session waits for the pump thread, which is
  /// bounded but not instant - a stop whose pump is wedged would hold this connection's
  /// inbound processing still for two seconds, and every tap, tempo and ping queued
  /// behind it would arrive that much late.
  /// </summary>
  private void StopStream(Client client) {
    if(this.stream is null) {
      return;
    }

    this.RunBridgeCommand(
      client,
      async _ => {
        await this.stream.StopAsync().ConfigureAwait(false);
        return true;
      });
  }

  /// <summary>
  /// Discards the stored credentials and the chosen area.
  ///
  /// Never refused, in any build. Forgetting a bridge that was never paired - or that
  /// this build could not have paired - leaves the world exactly as the caller wanted
  /// it, and an error there would put a red message on the screen of somebody who got
  /// what they asked for.
  ///
  /// Off the receive loop because forgetting now waits its turn behind whatever else is
  /// talking to the bridge, which is what stops a pairing countdown writing the key
  /// back the moment after it was discarded.
  /// </summary>
  private void ForgetBridge(Client client) {
    if(this.hue is null) {
      return;
    }

    this.RunBridgeCommand(
      client,
      async token => {
        await this.hue.ForgetAsync(token).ConfigureAwait(false);
        return true;
      });
  }

  /// <summary>
  /// Starts the pairing loop for a discovered bridge.
  ///
  /// The refusal arrives promptly even though the command runs for a minute on
  /// success: the membership test is the first thing <c>PairAsync</c> does, so a
  /// bridge that is not in the discovered list is refused before any waiting starts.
  /// A second request mid-countdown does not start a competing loop - the service
  /// serialises its commands, and two phones on the same page is the normal case.
  /// </summary>
  private void PairBridge(Client client, JsonElement data) {
    if(!Frames.TryReadBridgeId(data, out string bridgeId)) {
      client.Enqueue(Frames.Error("invalid_data", "Pairing needs a string 'data.bridgeId'."));
      return;
    }

    if(this.hue is null) {
      client.Enqueue(Frames.Error("rejected", "This build has no Hue support."));
      return;
    }

    this.LogPairRequested(bridgeId);

    this.RunBridgeCommand(
      client,
      token => this.hue.PairAsync(bridgeId, token),
      $"No bridge with id '{Frames.Quote(bridgeId)}' has been discovered.");
  }

  /// <summary>
  /// Chooses the entertainment area to stream to.
  ///
  /// A malformed id is <c>invalid_data</c> and an unknown one is <c>rejected</c>,
  /// which is the distinction the protocol draws everywhere else: the first is a bug
  /// in the client, the second is an area deleted in the Hue app while its button was
  /// on screen.
  /// </summary>
  private void SelectArea(Client client, JsonElement data) {
    if(!Frames.TryReadAreaId(data, out Guid areaId)) {
      client.Enqueue(Frames.Error("invalid_data", "Selecting an area needs 'data.areaId' as a uuid string."));
      return;
    }

    if(this.hue is null) {
      client.Enqueue(Frames.Error("rejected", "This build has no Hue support."));
      return;
    }

    this.RunBridgeCommand(
      client,
      token => this.hue.SelectAreaAsync(areaId, token),
      $"The bridge has no entertainment area '{areaId}'.");
  }

  /// <summary>
  /// Sets how eagerly the audio source hears a beat. No acknowledgement: the <c>audio</c>
  /// frame that follows goes to every page, so a phone moving it moves the laptop's too.
  /// </summary>
  private void SetSensitivity(Client client, JsonElement data) {
    if(!Frames.TryReadSensitivity(data, out int requested)) {
      client.Enqueue(Frames.Error("invalid_data", "Setting the sensitivity needs an integer 'data.sensitivity'."));
      return;
    }

    if(this.sensitivity is null) {
      client.Enqueue(Frames.Error("rejected", "This build has no audio source to set a sensitivity on."));
      return;
    }

    if(!this.sensitivity.TrySetSensitivity(requested)) {
      client.Enqueue(Frames.Error(
        "rejected",
        $"A sensitivity must be between {IAudioSensitivity.Min} and {IAudioSensitivity.Max}."));
    }
  }

  /// <summary>Plays or pauses a replay. No acknowledgement: the <c>replay</c> frame that follows is the answer.</summary>
  private void SetReplayPlaying(Client client, JsonElement data) {
    if(!Frames.TryReadReplayPlaying(data, out bool playing)) {
      client.Enqueue(Frames.Error("invalid_data", "Playing or pausing a replay needs a boolean 'data.playing'."));
      return;
    }

    if(this.replay?.Status is null) {
      client.Enqueue(Frames.Error("rejected", "No recording is being replayed."));
      return;
    }

    this.replay.SetPlaying(playing);
  }

  /// <summary>Jumps in a replay. Refused rather than clamped outside it, as a mistyped time would be.</summary>
  private void SeekReplay(Client client, JsonElement data) {
    if(!Frames.TryReadSeekReplay(data, out double seconds)) {
      client.Enqueue(Frames.Error("invalid_data", "Jumping in a replay needs a number 'data.position' in seconds."));
      return;
    }

    if(this.replay is null || !this.replay.TrySeek(seconds)) {
      client.Enqueue(Frames.Error("rejected", "No recording is being replayed, or it has no such time."));
    }
  }

  /// <summary>
  /// Shifts light against the beat.
  ///
  /// Refused rather than clamped outside the range, on the same argument as a manual
  /// tempo: half a second is a whole beat at 120 BPM, so a larger value aims at a
  /// different beat, and clamping a typo produces a plausible wrong answer that
  /// somebody then tunes around.
  /// </summary>
  private void SetLatencyOffset(Client client, JsonElement data) {
    if(!Frames.TryReadLatencyOffset(data, out int offsetMs)) {
      client.Enqueue(Frames.Error("invalid_data", "Setting the latency offset needs an integer 'data.offsetMs'."));
      return;
    }

    this.ApplyHueSetting(
      client,
      hue => hue.TrySetLatencyOffset(offsetMs),
      $"A latency offset must be between -{HueOptions.MaxLatencyOffsetMs} and {HueOptions.MaxLatencyOffsetMs} ms.");
  }

  /// <summary>
  /// Sets how the light engine turns beats into colour.
  ///
  /// Three refusals with three different sentences, because they are three different
  /// mistakes: a payload that is not one complete statement, a palette that names
  /// nothing, and a number outside its range. One message saying "that did not work"
  /// would leave whoever is reading it to guess which.
  /// </summary>
  private void SetLightSettings(Client client, JsonElement data) {
    if(!Frames.TryReadLightSettings(data, out HueEngineData engine)) {
      client.Enqueue(Frames.Error(
        "invalid_data",
        "Setting the light engine needs strings 'data.palette', 'data.colorLayout' and 'data.movement', booleans 'data.strobe' and 'data.followPhrases' and integers 'data.colorChangeBars', 'data.pulseMs', 'data.brightness', 'data.pulseDepth', 'data.colorCount' and 'data.strobeCycle'."));
      return;
    }

    if(!HueFrames.TryParsePalette(engine.Palette, out LightPalette palette)) {
      client.Enqueue(Frames.Error("rejected", $"No palette named '{Frames.Quote(engine.Palette)}'."));
      return;
    }

    if(!HueFrames.TryParseColorLayout(engine.ColorLayout, out LightColorLayout layout)) {
      client.Enqueue(Frames.Error("rejected", $"No colour layout named '{Frames.Quote(engine.ColorLayout)}'."));
      return;
    }

    if(!HueFrames.TryParseMovement(engine.Movement, out LightMovement movement)) {
      client.Enqueue(Frames.Error("rejected", $"No movement named '{Frames.Quote(engine.Movement)}'."));
      return;
    }

    LightSettings settings = new LightSettings(
      palette,
      engine.ColorChangeBars,
      engine.PulseMs,
      engine.Brightness,
      engine.PulseDepth,
      engine.ColorCount,
      layout,
      engine.Strobe,
      engine.StrobeCycle,
      engine.FollowPhrases,
      movement);

    this.ApplyHueSetting(
      client,
      hue => hue.TrySetLightSettings(settings),
      $"Colour changes must be between 0 and {LightSettings.MaxColorChangeBars} bars, a pulse between 0 and {LightSettings.MaxPulseMs} ms, brightness and depth between 0 and {LightSettings.MaxPercent} per cent, between 1 and {LightSettings.MaxColorCount} colours, and a strobe cycle between {LightSettings.MinStrobeCycle} and {LightSettings.MaxStrobeCycle} per cent of a beat.");
  }

  /// <summary>
  /// Applies a setting the bridge service remembers, and answers a refusal or a failed save.
  ///
  /// The save runs on the receive loop, so an exception from the disk has to end here: escaping
  /// it would drop this page's connection over a setting it had a right to ask for. The service
  /// writes before it changes anything, so a failed save leaves the setting where it was.
  /// </summary>
  private void ApplyHueSetting(Client client, Func<HueBridgeService, bool> apply, string refusal) {
    try {
      if(this.hue is null || !apply(this.hue)) {
        client.Enqueue(Frames.Error("rejected", refusal));
      }
    } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
      this.log.LogError(e, "A Hue setting could not be saved, so it was not changed.");
      client.Enqueue(Frames.Error("rejected", "The setting could not be saved, so it was not changed."));
    }
  }

  /// <summary>
  /// Presses, renews or releases this connection's hold on the strobe.
  ///
  /// The connection itself is the holder, so a page holding from two fingers is one
  /// hold and two pages holding at once are two. No acknowledgement either way: the
  /// room is the confirmation, and a reply on every renewal would be two frames a
  /// second saying nothing. Not gated on a running stream, for the reason the light
  /// settings are not - a hold with no stream open lights nothing, and becomes a strobe
  /// the moment one opens.
  /// </summary>
  private void HoldStrobe(Client client, JsonElement data) {
    if(!Frames.TryReadStrobe(data, out bool held)) {
      client.Enqueue(Frames.Error("invalid_data", "A strobe needs a boolean 'data.held'."));
      return;
    }

    if(this.hue is null) {
      client.Enqueue(Frames.Error("rejected", "This build has no Hue support."));
      return;
    }

    if(held) {
      this.hue.Strobe.Press(client);
    } else {
      this.hue.Strobe.Release(client);
    }
  }

  /// <summary>
  /// Applies a complete stage look, or says why it did not.
  ///
  /// No acknowledgement on success: the <c>stage</c> frame that follows carries what was
  /// applied, and it goes to every page rather than to this one. That is the whole point
  /// of the setting living on the server - a shape chosen on a phone has to move
  /// the laptop's chips too, and a reply addressed to the phone would leave the laptop
  /// showing a look nobody is running.
  /// </summary>
  private void SetStageSettings(Client client, JsonElement data) {
    if(!Frames.TryReadStage(data, out StageData requested)) {
      client.Enqueue(Frames.Error(
        "invalid_data",
        "Setting the stage needs strings 'data.layout', 'data.shape' and 'data.color' and integers 'data.bands', 'data.trailMs' and 'data.hueSpeed'."));
      return;
    }

    if(!StageFrames.TryParse(requested.Layout, out StageLayout layout)) {
      client.Enqueue(Frames.Error("rejected", $"No layout named '{Frames.Quote(requested.Layout)}'."));
      return;
    }

    if(!StageFrames.TryParse(requested.Shape, out StageShape shape)) {
      client.Enqueue(Frames.Error("rejected", $"No shape named '{Frames.Quote(requested.Shape)}'."));
      return;
    }

    if(!StageFrames.TryParse(requested.Color, out StageColor color)) {
      client.Enqueue(Frames.Error("rejected", $"No colour style named '{Frames.Quote(requested.Color)}'."));
      return;
    }

    if(!this.stage.TrySet(new StageSettings(layout, shape, color, requested.Bands, requested.TrailMs, requested.HueSpeed))) {
      client.Enqueue(Frames.Error(
        "rejected",
        $"The band count must be between {SpectrumBands.Min} and {SpectrumBands.Max}, a trail between 0 and {StageSettings.MaxTrailMs} ms, and the hue speed between 0 and {StageSettings.MaxHueSpeed}."));
    }
  }

  /// <summary>
  /// Ends every other device's access: a new page key, every connection that did not come
  /// from this PC closed, and the new address sent to the ones that stay.
  ///
  /// The old key is replaced only once the new one is stored, so a disk that refuses the
  /// write leaves every phone connected and the page told why, rather than a key in memory
  /// that the next launch forgets.
  /// </summary>
  private void ForgetPhones(Client client) {
    if(this.pageKey is null) {
      client.Enqueue(Frames.Error("rejected", "This build has no page key to replace."));
      return;
    }

    try {
      this.pageKey.Rotate();
    } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
      this.log.LogError(e, "Could not store a new page key, so phones were not forgotten.");
      client.Enqueue(Frames.Error("rejected", "The new key could not be saved, so no phone was forgotten."));
      return;
    }

    int closed = 0;
    foreach(Client other in this.clients.Values) {
      if(!other.IsThisPc) {
        other.Disconnect();
        closed++;
      }
    }

    this.log.LogInformation("A web client replaced the page key. {Count} other devices were disconnected.", closed);

    // Only to this PC's pages: the phones just disconnected are still on the list, and
    // the new key is not for them.
    ReadOnlyMemory<byte> frame = Frames.Phone(this.PhoneUrl());
    foreach(Client other in this.clients.Values) {
      if(other.IsThisPc) {
        other.Enqueue(frame);
      }
    }
  }

  /// <summary>
  /// Runs a bridge command away from the receive loop, and answers a refusal.
  ///
  /// Off the loop because these talk to a device on the LAN: discovery waits seconds
  /// for mDNS and pairing waits about a minute for a human, and a receive loop that
  /// spent either of those blocked would stop reading everything else this client had
  /// to say - including, during pairing, nothing at all, which is exactly when the
  /// page needs to still be alive.
  ///
  /// The refusal is enqueued to the client that asked rather than broadcast, because
  /// it is an answer to one request. If that client has since gone, the write lands in
  /// a completed channel and is dropped, which is the correct outcome.
  /// </summary>
  private void RunBridgeCommand(Client client, Func<CancellationToken, Task<bool>> command, string refusal = "") {
    _ = Task.Run(
      async () => {
        try {
          if(!await command(this.stopping).ConfigureAwait(false)) {
            client.Enqueue(Frames.Error("rejected", refusal));
          }
        } catch(OperationCanceledException) {
          // The host is stopping, or a pairing countdown was cut short by a forget. In
          // both cases the command that ended has already been answered by the state
          // whoever cancelled it went on to set.
        } catch(HueBridgeException ex) {
          // Already reported to every page through the connection's Failed state and
          // its message; logged here so the console has the detail the wire omits.
          this.log.LogWarning(ex, "A Hue bridge command failed.");
        } catch(Exception ex) {
          // Anything else - saving the chosen area to disk is the likely one - has no
          // state to report it through, so the asking page is told directly. Without
          // this the task ends faulted, nobody observes it, and the page waits.
          this.log.LogError(ex, "A Hue bridge command failed unexpectedly.");
          client.Enqueue(Frames.Error("rejected", "That did not work: Flux hit an error, see its log."));
        }
      },
      CancellationToken.None);
  }

  [LoggerMessage(Level = LogLevel.Information, Message = "A web client selected the {Source} sync source.")]
  private partial void LogSourceSelected(string source);

  [LoggerMessage(Level = LogLevel.Information, Message = "A web client selected the audio device {DeviceId}.")]
  private partial void LogDeviceSelected(string deviceId);

  [LoggerMessage(Level = LogLevel.Information, Message = "A web client asked to pair with bridge {BridgeId}.")]
  private partial void LogPairRequested(string bridgeId);
}
