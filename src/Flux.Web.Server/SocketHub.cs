using Flux.Audio;
using Flux.Beat;
using Flux.Hue;
using Flux.Web.Server.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Net.WebSockets;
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
/// Two consequences, which are design and not oversight. A slow client loses its oldest
/// queued messages rather than slowing anyone down. Exactly one loop per connection
/// writes to the socket, so no send overlaps another, which <see cref="WebSocket"/> does
/// not permit and does not check; the close frame waits for that loop to exit too.
/// </summary>
public sealed partial class SocketHub {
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

  /// <summary>Null in a build with no audio; with audio, its status is null unless a recording is replayed.</summary>
  private readonly IAudioReplay? replay;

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
    PageKey? pageKey = null,
    IAudioReplay? replay = null) {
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
    this.replay = replay;

    this.quantum = beat.Value.Quantum;
    this.handlers = this.BuildHandlers();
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
  /// picker showing a device that has been unplugged.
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

    // Where a replay is, which a paused one does not repeat.
    if(this.replay?.Status is ReplayStatus replayed) {
      client.Enqueue(Frames.Replay(replayed));
    }

    this.clients[id] = client;
    this.log.LogInformation("Web client connected. {Count} now watching.", this.clients.Count);

    // A key replaced while this connection was still being let in has already walked past
    // the clients it closed, so the check has to be made again once it is on the list.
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
      if(receiving.IsCompletedSuccessfully && await receiving.ConfigureAwait(false) is CloseIntent close) {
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
      this.LogConnectionEnded(ex, ex.WebSocketErrorCode);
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
  /// The two pending waits are held across iterations rather than created fresh each time:
  /// creating a wait on both channels every pass and abandoning the loser would leave one
  /// dangling waiter per frame on whichever channel is quiet, a leak with no symptom until
  /// it is large.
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

  [LoggerMessage(Level = LogLevel.Debug, Message = "A web client's connection ended abruptly ({Error}).")]
  private partial void LogConnectionEnded(Exception exception, WebSocketError error);
}
