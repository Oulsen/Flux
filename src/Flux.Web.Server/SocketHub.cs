using Flux.Audio;
using Flux.Beat;
using Flux.Hue;
using Flux.Web.Server.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace Flux.Web.Server;

/// <summary>
/// Every connected browser, and the one place frames are written to them.
///
/// The rule the whole class exists to enforce: <b>nothing that produces a frame
/// ever waits for a client to receive it.</b> Beats are produced on the
/// scheduler thread, and a phone on bad Wi-Fi that could stall that thread would
/// stall the light show along with it. So a broadcast is a non-blocking write
/// into one bounded queue per client, and the socket is only ever touched by
/// that client's own send loop.
///
/// Two consequences worth stating, because they are design and not oversight. A
/// slow client loses its oldest queued messages rather than slowing anyone down.
/// And because exactly one loop per connection writes to the socket, no send can
/// ever overlap another on the same socket, which <see cref="WebSocket"/> does
/// not permit and does not check. The close frame honours the same rule: a close
/// decided on the receive side is not written until the send loop has exited.
/// </summary>
public sealed class SocketHub {
  /// <summary>
  /// How long a closing connection may spend draining its queue before it is
  /// torn down without the parting close frame. A live LAN client drains in
  /// milliseconds; this exists so a stalled one cannot hold its slot open.
  /// </summary>
  private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

  private readonly ConcurrentDictionary<Guid, Client> clients = new ConcurrentDictionary<Guid, Client>();
  private readonly WebOptions options;
  private readonly SyncSourceManager sources;
  private readonly ManualSource manual;

  /// <summary>
  /// Null in a build with no audio support. Both messages that need it answer
  /// <c>rejected</c> in that case, which is the same answer an unplugged device
  /// gets: from the page's side, "that device is not there" covers both, and both
  /// leave the selection exactly where it was.
  /// </summary>
  private readonly IAudioDevices? audio;

  /// <summary>
  /// Null in a build with no Hue support. Every bridge message answers
  /// <c>rejected</c> in that case, except the two the protocol promises never to
  /// refuse.
  /// </summary>
  private readonly HueBridgeService? hue;

  /// <summary>
  /// How the stage looks, which every page is told on arrival and on every change.
  ///
  /// Not nullable, unlike the two above it: a build without a bridge still has a stage,
  /// and a build without audio still has one somebody can restyle.
  /// </summary>
  private readonly StageService stage;

  /// <summary>Null in a host with no updater, which sends no update frames and ignores the two update messages.</summary>
  private readonly IAppUpdates? updates;

  /// <summary>
  /// Null in a build with no Hue support. Starting answers <c>rejected</c> and
  /// stopping does nothing, which is the same pair of answers a build with a bridge
  /// and no chosen area gives.
  /// </summary>
  private readonly HueStreamService? stream;

  /// <summary>
  /// How long a bridge command may run, and deliberately not the connection it
  /// arrived on.
  ///
  /// Pairing is the reason. The person who pressed "pair" is walking to a cupboard
  /// with a phone whose screen is about to sleep, and a socket that drops on the
  /// stairs must not cancel the loop they are walking towards. The window bounds it
  /// at about a minute either way.
  /// </summary>
  private readonly CancellationToken stopping;

  private readonly ILogger<SocketHub> log;
  private readonly int quantum;

  /// <summary>Null where nothing finds one, as in the tests: the greeting then says null.</summary>
  private readonly PhoneAddress? phone;

  /// <summary>Null in a build with no audio source, which then sends no <c>audio</c> frame.</summary>
  private readonly IAudioSensitivity? sensitivity;

  /// <summary>
  /// Null where nothing gates the page, as in most tests: the phone address then carries no
  /// key and <c>forgetPhones</c> is refused.
  /// </summary>
  private readonly PageKey? pageKey;

  /// <summary>
  /// The quantum comes from the beat settings rather than from the web settings
  /// because it is a property of the music, not of the transport. It is also the
  /// one part of the beat that no source can supply: bar <em>position</em> gets
  /// anchored by a cue press or a tap, but bar <em>length</em> is only ever
  /// configuration, which is why switching sources cannot change this greeting.
  ///
  /// <see cref="ManualSource"/> arrives as itself rather than through the
  /// manager, because tapping and typing a tempo are that one source's own
  /// operations: routing them through a registry that deliberately knows nothing
  /// about any particular source would mean teaching it about this one.
  /// </summary>
  public SocketHub(
    IOptions<WebOptions> options,
    IOptions<BeatOptions> beat,
    SyncSourceManager sources,
    ManualSource manual,
    IAudioDevices? audio,
    HueBridgeService? hue,
    HueStreamService? stream,
    StageService stage,
    IAppUpdates? updates,
    IHostApplicationLifetime lifetime,
    ILogger<SocketHub> log,
    PhoneAddress? phone = null,
    IAudioSensitivity? sensitivity = null,
    PageKey? pageKey = null) {
    ArgumentNullException.ThrowIfNull(options);
    ArgumentNullException.ThrowIfNull(beat);
    ArgumentNullException.ThrowIfNull(lifetime);

    this.options = options.Value;
    this.sources = sources ?? throw new ArgumentNullException(nameof(sources));
    this.manual = manual ?? throw new ArgumentNullException(nameof(manual));
    this.audio = audio;
    this.hue = hue;
    this.stream = stream;
    this.stage = stage ?? throw new ArgumentNullException(nameof(stage));
    this.updates = updates;
    this.stopping = lifetime.ApplicationStopping;
    this.log = log ?? throw new ArgumentNullException(nameof(log));
    this.phone = phone;
    this.sensitivity = sensitivity;
    this.pageKey = pageKey;

    this.quantum = beat.Value.Quantum;
  }

  /// <summary>
  /// The hello frame, encoded per connection.
  ///
  /// Everything in it is fixed for the life of the process except the phone address:
  /// a laptop that moves to another network, or a lease renewed onto a new address,
  /// changes it under a running Flux, and a page that connects should show the code
  /// that works now. The address itself is cached by <see cref="PhoneAddress"/> and
  /// refreshed on a network change, so this costs an encode and no adapter walk. A page
  /// already connected keeps the code it was greeted with until it reconnects.
  /// </summary>
  private ReadOnlyMemory<byte> Greeting() {
    return Frames.Hello(
      FluxVersion.Current,
      this.quantum,
      this.options.StateHz,
      this.options.SpectrumHz,
      this.options.DevicesHz,
      this.PhoneUrl());
  }

  /// <summary>
  /// The address the QR code carries: the phone's address with the page key on it, which is
  /// what lets a camera app open the page signed in. Null when no phone can reach the page.
  /// </summary>
  private Uri? PhoneUrl() {
    Uri? address = this.phone?.Current;
    if(address is null || this.pageKey is null) {
      return address;
    }

    return new UriBuilder(address) { Query = $"{RequestGate.QueryName}={this.pageKey.Current}" }.Uri;
  }

  /// <summary>
  /// Whether anyone is listening.
  ///
  /// The state pump checks this before it builds a snapshot: with no browser
  /// open, serialising twenty frames a second into nowhere is the only wasted
  /// work in an otherwise idle process.
  /// </summary>
  public bool HasClients => !this.clients.IsEmpty;

  /// <summary>Whether anyone has asked for spectrum frames.</summary>
  public bool HasSpectrumSubscribers => this.clients.Values.Any(client => client.WantsSpectrum);

  /// <summary>Whether anyone has asked for the device list.</summary>
  public bool HasDeviceSubscribers => this.clients.Values.Any(client => client.WantsDeviceLevels);

  /// <summary>Sends one already-encoded frame to every connected client.</summary>
  public void Broadcast(ReadOnlyMemory<byte> frame) {
    foreach(Client client in this.clients.Values) {
      client.Enqueue(frame);
    }
  }

  /// <summary>
  /// Sends a spectrum frame to the clients that asked for one.
  /// </summary>
  public void BroadcastSpectrum(ReadOnlyMemory<byte> frame) {
    foreach(Client client in this.clients.Values) {
      if(client.WantsSpectrum) {
        client.EnqueueSpectrum(frame);
      }
    }
  }

  /// <summary>
  /// Sends the device list to the clients that asked for it.
  ///
  /// This goes through the ordinary queue rather than the spectrum slot: it is
  /// small, it is rare, and a device list that arrived out of date would leave a
  /// picker showing a device that is no longer there.
  /// </summary>
  public void BroadcastDevices(ReadOnlyMemory<byte> frame) {
    foreach(Client client in this.clients.Values) {
      if(client.WantsDeviceLevels) {
        client.Enqueue(frame);
      }
    }
  }

  /// <summary>
  /// Runs one connection until it closes, the client goes away, or the host
  /// stops.
  /// </summary>
  /// <param name="socket">The accepted socket.</param>
  /// <param name="stoppingToken">Ends the connection when the host stops.</param>
  /// <param name="thisPc">Whether the connection comes from this PC, which "forget phones" leaves connected.</param>
  /// <param name="keyGeneration">The page key's generation the connection was let in under: an older one is dropped at once.</param>
  public async Task ServeAsync(WebSocket socket, CancellationToken stoppingToken, bool thisPc, int keyGeneration = 0) {
    ArgumentNullException.ThrowIfNull(socket);

    Guid id = Guid.NewGuid();
    Client client = new Client(this.options.ClientQueueCapacity, thisPc);
    using CancellationTokenSource connection = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
    client.Attach(connection);

    // Greeted before registered, so the greeting cannot end up queued behind a
    // state frame that a broadcast slipped in first. The protocol promises hello
    // arrives before anything else.
    client.Enqueue(this.Greeting());

    // The bridge picture follows immediately, and is the only other frame sent
    // unasked-for. Everything else on this socket repeats; hue is pushed on change,
    // so a page that waited for the next one could show an empty pairing screen
    // through a whole set. Sent here rather than by the broadcaster because only this
    // knows a client has just arrived.
    if(this.hue is not null) {
      client.Enqueue(HueFrames.Snapshot(this.hue.Connection));
    }

    // And the stage's look, for exactly the same reason: it is pushed on change, so a
    // page that waited for the next one would draw the defaults over somebody's chosen
    // look until the next time anybody touched a control.
    client.Enqueue(StageFrames.Snapshot(this.stage.Settings));

    // The audio source's sensitivity, pushed on change like the stage.
    if(this.sensitivity is not null) {
      client.Enqueue(Frames.Audio(new AudioData(this.sensitivity.Sensitivity)));
    }

    // And whether a newer Flux is waiting, once more for the same reason. Not sent by a
    // host with no updater, which is how the page knows to show no control for it.
    if(this.updates is not null) {
      client.Enqueue(UpdateFrames.Snapshot(this.updates.State));
    }

    this.clients[id] = client;
    this.log.LogInformation("Web client connected. {Count} now watching.", this.clients.Count);

    // A key replaced while this connection was still being let in has already walked past
    // the clients it closed, so the check has to be made again now that it is on the list.
    if(!thisPc && this.pageKey is not null && keyGeneration < this.pageKey.Generation) {
      client.Disconnect();
    }

    try {
      Task sending = SendAsync(socket, client, connection.Token);
      Task<CloseIntent?> receiving = this.ReceiveAsync(socket, client, connection.Token);

      // Either half finishing means the connection is over: a closed socket ends
      // the receive, and a dead one ends the send.
      await Task.WhenAny(sending, receiving).ConfigureAwait(false);
      client.Complete();

      // A close decided by the receive loop is written only once the send loop
      // has drained and exited: WebSocket permits one outstanding send, and the
      // close frame is a send. A client too stalled to drain within DrainTimeout
      // forfeits the parting frame it could not have received anyway.
      if(receiving.IsCompletedSuccessfully && receiving.Result is CloseIntent close) {
        await Task.WhenAny(sending, Task.Delay(DrainTimeout, stoppingToken)).ConfigureAwait(false);

        if(sending.IsCompletedSuccessfully) {
          await CloseAsync(socket, close.Status, close.Reason, stoppingToken).ConfigureAwait(false);
        }
      }

      await connection.CancelAsync().ConfigureAwait(false);
      await Task.WhenAll(sending, receiving).ConfigureAwait(false);
    } catch(OperationCanceledException) {
      // Shutdown, or the other half of the connection ending first.
    } catch(WebSocketException ex) {
      // A browser tab closed mid-frame is the ordinary way for this to end.
      this.log.LogDebug(ex, "A web client's connection ended abruptly ({Error}).", ex.WebSocketErrorCode);
    } finally {
      // A connection ending is a finger leaving the button, whatever the last thing it
      // said was. The lease would end the hold on its own within a second and a half;
      // this ends it now, because a closed socket is certain and a lease is a timeout.
      this.hue?.Strobe.Release(client);
      this.clients.TryRemove(id, out _);
      this.log.LogInformation("Web client disconnected. {Count} still watching.", this.clients.Count);
    }
  }

  /// <summary>
  /// Drains one client's two queues into its socket. The only writer to that
  /// socket, still: two queues, one loop, so no send can overlap another.
  ///
  /// The ordinary queue is always emptied before a spectrum frame is looked at.
  /// That is the whole reason the spectrum has a queue of its own - a 30 Hz
  /// picture sharing the main queue would fill it in about a second and push the
  /// beats out of it, and a beat lost to make room for a picture of a beat is
  /// the wrong trade in a lighting app.
  ///
  /// The two pending waits are held across iterations rather than created fresh
  /// each time. Creating a wait on both channels every pass and abandoning the
  /// loser would leave one dangling waiter per frame on whichever channel is
  /// quiet, which over a long set is a leak with no symptom until it is a large
  /// one.
  /// </summary>
  private static async Task SendAsync(WebSocket socket, Client client, CancellationToken token) {
    Task<bool>? ordinary = null;
    Task<bool>? spectrum = null;

    while(true) {
      if(client.Reader.TryRead(out ReadOnlyMemory<byte> frame)
        || client.SpectrumReader.TryRead(out frame)) {
        await socket.SendAsync(frame, WebSocketMessageType.Text, endOfMessage: true, token).ConfigureAwait(false);
        continue;
      }

      ordinary ??= client.Reader.WaitToReadAsync(token).AsTask();
      spectrum ??= client.SpectrumReader.WaitToReadAsync(token).AsTask();

      Task<bool> ready = await Task.WhenAny(ordinary, spectrum).ConfigureAwait(false);

      // Awaited rather than inspected, so a cancelled wait throws here and ends
      // the connection the same way every other cancellation does.
      bool more = await ready.ConfigureAwait(false);

      if(ReferenceEquals(ready, ordinary)) {
        ordinary = null;

        // Only the ordinary queue is ever completed, so this is the connection
        // ending with its queue drained. The spectrum wait left pending here is
        // abandoned with the client it belongs to.
        if(!more) {
          return;
        }
      } else {
        spectrum = null;
      }
    }
  }

  /// <summary>
  /// Reads client messages until the connection ends, and returns the close the
  /// connection has earned rather than sending it: the send loop owns the
  /// socket, so <see cref="ServeAsync"/> writes the close once that loop is done.
  ///
  /// The buffer is exactly the documented maximum and is reused for the life of
  /// the connection, so a client cannot make Flux allocate by talking - the
  /// oldest trick against a socket that takes input from every phone that has scanned
  /// the code.
  /// </summary>
  private async Task<CloseIntent?> ReceiveAsync(WebSocket socket, Client client, CancellationToken token) {
    byte[] message = new byte[Frames.MaxInboundBytes];
    int length = 0;

    while(!token.IsCancellationRequested) {
      ValueWebSocketReceiveResult received = await socket
        .ReceiveAsync(message.AsMemory(length), token)
        .ConfigureAwait(false);

      if(received.MessageType == WebSocketMessageType.Close) {
        return new CloseIntent(WebSocketCloseStatus.NormalClosure, "Goodbye.");
      }

      if(received.MessageType == WebSocketMessageType.Binary) {
        // The protocol is text-only. Saying so with the status code the RFC
        // reserves for it beats letting a binary client watch its frames vanish.
        return new CloseIntent(WebSocketCloseStatus.InvalidMessageType, "Flux speaks JSON text frames.");
      }

      length += received.Count;

      if(!received.EndOfMessage) {
        if(length == message.Length) {
          return new CloseIntent(WebSocketCloseStatus.MessageTooBig, "Message exceeds 4096 bytes.");
        }

        continue;
      }

      this.Dispatch(client, message.AsSpan(0, length));
      length = 0;
    }

    return null;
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

    switch(type) {
      case "ping":
        if(Frames.TryReadEcho(envelope.Data, out long t)) {
          client.Enqueue(Frames.Pong(t));
        } else {
          client.Enqueue(Frames.Error("invalid_data", "A ping needs a numeric 'data.t'."));
        }

        break;

      case "subscribe":
        if(Frames.TryReadSubscribe(envelope.Data, out bool spectrum, out bool deviceLevels)) {
          client.Subscribe(spectrum, deviceLevels);

          // The list goes out at once rather than on the broadcaster's next tick,
          // because a picker that opens blank looks broken for as long as it stays
          // blank. Sent on any subscribe that wants the levels rather than only on
          // the transition into wanting them: a client re-stating its wants gets a
          // fresh list, which is the answer it would have wanted either way.
          if(deviceLevels && this.audio is not null) {
            client.Enqueue(DeviceFrames.Snapshot(this.audio));
          }
        } else {
          client.Enqueue(Frames.Error(
            "invalid_data",
            "A subscribe needs boolean 'data.spectrum' and 'data.deviceLevels'."));
        }

        break;

      case "selectSource":
        this.SelectSource(client, envelope.Data);
        break;

      case "selectAudioDevice":
        this.SelectAudioDevice(client, envelope.Data);
        break;

      case "tap":
        // Timed inside ManualSource, on arrival. Nothing in the payload is read:
        // the two clocks are unrelated, so a timestamp from the browser would
        // place the beat somewhere arbitrary.
        this.manual.Tap();
        break;

      case "anchor":
        // The downbeat without the tempo, which is what a tap cannot say under the
        // manual source: a tap there is also a tempo press, so two of them in quick
        // succession retune the grid to however fast somebody pressed. Routed straight
        // to the grid's owner rather than through ManualSource, because a downbeat is
        // a statement about the music in the room and not one source's opinion about
        // tempo - the same argument that lets a tap align the bar while Link plays.
        this.sources.AlignBar(BarAlignmentMethod.Tap);
        break;

      case "shiftBar":
        this.ShiftBar(client, envelope.Data);
        break;

      case "setBpm":
        this.SetBpm(client, envelope.Data);
        break;

      case "discoverBridges":
        this.DiscoverBridges(client);
        break;

      case "pairBridge":
        this.PairBridge(client, envelope.Data);
        break;

      case "selectArea":
        this.SelectArea(client, envelope.Data);
        break;

      case "startStream":
        this.StartStream(client);
        break;

      case "stopStream":
        this.StopStream(client);
        break;

      case "forgetBridge":
        this.ForgetBridge(client);
        break;

      case "setLatencyOffset":
        this.SetLatencyOffset(client, envelope.Data);
        break;

      case "setLightSettings":
        this.SetLightSettings(client, envelope.Data);
        break;

      case "setStageSettings":
        this.SetStageSettings(client, envelope.Data);
        break;

      case "setSensitivity":
        this.SetSensitivity(client, envelope.Data);
        break;

      case "strobe":
        this.HoldStrobe(client, envelope.Data);
        break;

      // No answer of their own: the next update frame is the answer, and it goes to
      // every page, since a restart takes Flux away from all of them.
      case "checkUpdate":
        this.updates?.Check();
        break;

      case "applyUpdate":
        this.updates?.RestartToUpdate();
        break;

      case "forgetPhones":
        this.ForgetPhones(client);
        break;

      default:
        // Answered rather than ignored: the client half of this protocol is one
        // codebase, so an unrecognised type is a bug in it and should be loud.
        client.Enqueue(Frames.Error("unknown_type", $"Unknown message type '{Frames.Quote(type)}'."));
        break;
    }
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

    this.log.LogInformation("A web client selected the {Source} sync source.", source);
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

    this.log.LogInformation("A web client selected the audio device {DeviceId}.", deviceId);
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
  /// class exists to enforce. Closing the session joins the pump thread, which is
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

    this.log.LogInformation("A web client asked to pair with bridge {BridgeId}.", bridgeId);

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

    if(this.hue is null || !this.hue.TrySetLatencyOffset(offsetMs)) {
      client.Enqueue(Frames.Error(
        "rejected",
        $"A latency offset must be between -{HueOptions.MaxLatencyOffsetMs} and {HueOptions.MaxLatencyOffsetMs} ms."));
    }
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
        "Setting the light engine needs strings 'data.palette' and 'data.colorLayout', booleans 'data.strobe' and 'data.followPhrases' and integers 'data.colorChangeBars', 'data.pulseMs', 'data.brightness', 'data.pulseDepth', 'data.colorCount' and 'data.strobeCycle'."));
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
      engine.FollowPhrases);

    if(this.hue is null || !this.hue.TrySetLightSettings(settings)) {
      client.Enqueue(Frames.Error(
        "rejected",
        $"Colour changes must be between 0 and {LightSettings.MaxColorChangeBars} bars, a pulse between 0 and {LightSettings.MaxPulseMs} ms, brightness and depth between 0 and {LightSettings.MaxPercent} per cent, between 1 and {LightSettings.MaxColorCount} colours, and a strobe cycle between {LightSettings.MinStrobeCycle} and {LightSettings.MaxStrobeCycle} per cent of a beat."));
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
  /// of the setting having moved to the server - a shape chosen on a phone has to move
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

  private static async Task CloseAsync(
    WebSocket socket,
    WebSocketCloseStatus status,
    string reason,
    CancellationToken token) {
    if(socket.State is WebSocketState.Open or WebSocketState.CloseReceived) {
      await socket.CloseAsync(status, reason, token).ConfigureAwait(false);
    }
  }

  /// <summary>
  /// A close the receive loop has decided on but must not send itself.
  /// </summary>
  private readonly record struct CloseIntent(WebSocketCloseStatus Status, string Reason);

  /// <summary>
  /// One connected browser: two bounded queues and what it has asked to be sent.
  /// </summary>
  private sealed class Client {
    private readonly Channel<ReadOnlyMemory<byte>> outbound;

    /// <summary>
    /// The one spectrum frame waiting to go out.
    ///
    /// Capacity one, dropping the oldest, which together mean the queued frame
    /// is always the newest one produced. A visualiser is worth exactly one
    /// frame of latency: an older frame is not a smaller version of the picture,
    /// it is the wrong picture.
    /// </summary>
    private readonly Channel<ReadOnlyMemory<byte>> spectrum = Channel.CreateBounded<ReadOnlyMemory<byte>>(
      new BoundedChannelOptions(1) {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false,
      });

    /// <summary>Set once the connection's token exists, which is after the queues.</summary>
    private CancellationTokenSource? connection;

    public Client(int capacity, bool thisPc) {
      this.IsThisPc = thisPc;

      this.outbound = Channel.CreateBounded<ReadOnlyMemory<byte>>(
        new BoundedChannelOptions(capacity) {
          // Dropping the oldest is right for this feed rather than merely
          // convenient: a state frame is a complete snapshot, so a stale one is
          // worthless the moment a newer one exists, and a beat that arrives
          // late is worse than one that never arrives.
          FullMode = BoundedChannelFullMode.DropOldest,
          SingleReader = true,

          // The state pump, the beat pump and this connection's own receive loop
          // all write here, on three different threads.
          SingleWriter = false,
        });
    }

    /// <summary>
    /// Whether this client asked for spectrum frames. Written by its own receive
    /// loop and read by the broadcasters, so it is volatile rather than locked:
    /// a broadcaster reading the previous answer sends or skips one frame at
    /// 30 Hz, which is not worth a lock on the path a beat also takes.
    /// </summary>
    public volatile bool WantsSpectrum;

    /// <summary>Whether this client asked for the device list.</summary>
    public volatile bool WantsDeviceLevels;

    /// <summary>Whether this connection came from the PC Flux runs on.</summary>
    public bool IsThisPc { get; }

    public void Attach(CancellationTokenSource connection) {
      this.connection = connection;
    }

    /// <summary>Ends the connection from outside its own loops.</summary>
    public void Disconnect() {
      try {
        this.connection?.Cancel();
      } catch(ObjectDisposedException) {
        // The connection ended on its own first: nothing is left to close.
      }
    }

    public ChannelReader<ReadOnlyMemory<byte>> Reader => this.outbound.Reader;

    public ChannelReader<ReadOnlyMemory<byte>> SpectrumReader => this.spectrum.Reader;

    public void Enqueue(ReadOnlyMemory<byte> frame) {
      this.outbound.Writer.TryWrite(frame);
    }

    public void EnqueueSpectrum(ReadOnlyMemory<byte> frame) {
      this.spectrum.Writer.TryWrite(frame);
    }

    /// <summary>
    /// Records a complete statement of what this client wants. Never a delta:
    /// the protocol has no unsubscribe, so each message replaces the last answer.
    /// </summary>
    public void Subscribe(bool wantsSpectrum, bool wantsDeviceLevels) {
      this.WantsSpectrum = wantsSpectrum;
      this.WantsDeviceLevels = wantsDeviceLevels;
    }

    /// <summary>
    /// Ends the connection's send loop once its ordinary queue has drained.
    ///
    /// The spectrum channel is deliberately never completed. It is the loop's
    /// second wait, and completing it would make that wait return "no more"
    /// immediately and forever - a wait that never blocks, in a loop that has
    /// nothing else to do, is a spinning core. The loop ends on the ordinary
    /// queue, which is the one every message that matters travels through.
    /// </summary>
    public void Complete() {
      this.outbound.Writer.TryComplete();
    }
  }
}
