using System.Text.Json;
using System.Text.Json.Serialization;

namespace Flux.Web.Server.Protocol;

/// <summary>
/// The wrapper every message in both directions wears: a type tag and its
/// payload.
///
/// Nesting the payload rather than flattening it is what lets a client switch on
/// <c>type</c> before it has to know anything about the fields, and what keeps a
/// future payload field from ever colliding with the tag itself.
/// </summary>
public sealed record Envelope<TData>(string Type, TData Data);

/// <summary>
/// Sent once per connection, before anything else.
///
/// The protocol version rides here rather than on every frame on purpose: at 20
/// frames a second a per-message version tag costs more bandwidth than it ever
/// tells anyone, and it can only ever change between connections anyway.
/// </summary>
/// <param name="Protocol">The version of <c>docs/protocol.md</c> this server speaks.</param>
/// <param name="App">Flux's own version, for the page footer.</param>
/// <param name="Quantum">Beats per bar, so the client sizes its indicator instead of assuming four.</param>
/// <param name="StateHz">Nominal state rate, so the client can size its own smoothing.</param>
/// <param name="SpectrumHz">Nominal spectrum rate for a subscriber, so a canvas can size its own decay per frame.</param>
/// <param name="DevicesHz">Nominal device list rate for a subscriber.</param>
/// <param name="PhoneUrl">Where a phone on this network opens the page, for the page's QR code. Null when nothing but this PC can reach it.</param>
public sealed record HelloData(int Protocol, string App, int Quantum, int StateHz, int SpectrumHz, int DevicesHz, string? PhoneUrl);

/// <summary>
/// Where a phone opens the page, sent to every client when the key in it changes.
/// </summary>
/// <param name="PhoneUrl">The address for the page's QR code, key included. Null when nothing but this PC can reach it.</param>
public sealed record PhoneData(string? PhoneUrl);

/// <summary>
/// How the audio source listens, pushed on change and once to every client as it
/// connects. Sent only by a build that has an audio source.
/// </summary>
/// <param name="Sensitivity">How eagerly a beat is heard, 1 to 100: higher hears softer kicks, lower ignores hi-hats.</param>
public sealed record AudioData(int Sensitivity);

/// <summary>
/// Where a replayed recording is, pushed on change and once to every client as it connects.
/// Sent only while a recording is loaded.
/// </summary>
/// <param name="Position">Seconds into the recording.</param>
/// <param name="Duration">The recording's length in seconds.</param>
/// <param name="Playing">False while paused and at the end.</param>
public sealed record ReplayData(double Position, double Duration, bool Playing);

/// <summary>
/// Where the beat is, as a snapshot rather than a delta.
/// </summary>
/// <param name="Bpm">Tempo in beats per minute.</param>
/// <param name="Beat">Fractional beats since the session anchor. May be negative, and is renumbered wholesale by a tempo change.</param>
/// <param name="BeatIndex">The integer beat, floored from <paramref name="Beat"/> by the one shared definition.</param>
/// <param name="PositionInBar">1-based position in the bar.</param>
/// <param name="BarAligned">Whether <paramref name="PositionInBar"/> means anything musically. False until a cue press, tap or drop anchors the bar.</param>
public sealed record GridData(double Bpm, double Beat, long BeatIndex, int PositionInBar, bool BarAligned);

/// <summary>
/// One registered source's own view of itself, active or not.
///
/// Every source reports on every snapshot because that is what the selector has
/// to show: which sources have a signal right now. The alternative is a user
/// discovering that audio was hearing nothing by switching to it mid-set.
/// </summary>
/// <param name="Name">The source's protocol name: "link", "audio", "manual" or "rekordbox".</param>
/// <param name="State">"waiting", "live" or "quiet".</param>
/// <param name="Confidence">0 to 1. Only meaningful for a source that estimates the tempo rather than being told it.</param>
public sealed record SourceReportData(string Name, string State, double Confidence);

/// <summary>
/// Whether the bar has been anchored, and by what.
/// </summary>
/// <param name="Aligned">Whether the bar position means anything musically.</param>
/// <param name="Method">"cue", "tap", "drop" or "rekordbox"; null exactly when <paramref name="Aligned"/> is false.</param>
public sealed record AlignmentData(bool Aligned, string? Method);

/// <summary>
/// Health counters for the active source, plus the grid's own drift metric. Per-source nullable
/// fields rather than a union, because the
/// source generator cannot serialise a polymorphic payload; one that does not apply is omitted, so
/// a client renders a blank, not a zero.
/// </summary>
/// <param name="ReanchorMaxBeats">Largest disagreement between an outgoing timeline and its replacement. The grid's own metric, so it is sent for every source and should stay at zero forever.</param>
/// <param name="Packets">Link: ALIVE packets accepted so far.</param>
/// <param name="Fps">Audio: measured analyzer frames a second.</param>
/// <param name="BeatsDetected">Audio: beats the detector has accepted.</param>
/// <param name="BpmLocked">Audio: whether the tempo estimate has settled.</param>
/// <param name="LastBeatAgoMs">Audio: milliseconds since the last accepted beat.</param>
/// <param name="Taps">Manual: taps in the current sequence.</param>
/// <param name="LastTapAgoMs">Manual: milliseconds since the last tap.</param>
/// <param name="Deck">rekordbox: the master deck, from 1.</param>
/// <param name="Detail">rekordbox: why it is not following a playing deck, in words; absent while it is.</param>
/// <param name="Phrase">rekordbox: the phrase playing as rekordbox labels it, or why there is none, in words; absent while no deck is followed.</param>
public sealed record DiagnosticsData(
  double ReanchorMaxBeats,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Packets = null,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Fps = null,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? BeatsDetected = null,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? BpmLocked = null,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? LastBeatAgoMs = null,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Taps = null,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? LastTapAgoMs = null,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Deck = null,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail = null,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Phrase = null);

/// <summary>
/// The continuous picture, sent at a fixed rate whether or not anything moved.
/// </summary>
/// <param name="Source">The sync source driving the grid, or "none" in a build that has no sources at all.</param>
/// <param name="SourceState">"waiting", "live" or "quiet", for <paramref name="Source"/>.</param>
/// <param name="Sources">Every registered source and its health, for the selector.</param>
/// <param name="Grid">Null exactly when nothing has ever been received, so a client cannot render an absent tempo as 0.00 BPM.</param>
/// <param name="Alignment">Whether the bar is anchored, and by what.</param>
/// <param name="Light">Null exactly when Flux is not streaming to a bridge. The single authority on whether it is.</param>
/// <param name="Diagnostics">Counters for the active source, plus the grid's own drift metric.</param>
/// <param name="Preview">
/// What the light engine would be sending, while nothing is streaming, or null. Never present
/// alongside <paramref name="Light"/>, which stays the one authority on whether Flux is streaming.
/// </param>
/// <param name="Deck">The DJ program's deck being followed and where its playhead is, or null while none is.</param>
/// <param name="Reopening">
/// Whether the bridge dropped the stream and Flux is opening it again. Only ever true while
/// <paramref name="Light"/> is null; <c>stopStream</c> ends the attempts.
/// </param>
public sealed record StateData(
  string Source,
  string SourceState,
  IReadOnlyList<SourceReportData> Sources,
  GridData? Grid,
  AlignmentData Alignment,
  LightData? Light,
  DiagnosticsData Diagnostics,
  PreviewData? Preview = null,
  DeckData? Deck = null,
  bool Reopening = false);

/// <summary>
/// The deck being followed, for the page to draw the track's waveform under a playhead.
///
/// Sent with every state rather than on a change, like the rest of the snapshot: the page
/// carries the playhead forward between frames at <paramref name="Rate"/>, and each frame
/// puts it back where the deck really is.
/// </summary>
/// <param name="Number">The deck, counted from 1.</param>
/// <param name="Track">Opaque: fetch <c>/api/track/{track}</c> for its waveform and grid. Changes when the track or its analysis does.</param>
/// <param name="PositionMs">Milliseconds into the track at its normal speed, when this frame was composed.</param>
/// <param name="Rate">Track milliseconds per real millisecond: 1 at normal speed, more with the pitch up.</param>
/// <param name="Playing">Whether the playhead is moving. A stopped deck's frame repeats where it stopped.</param>
/// <param name="Bpm">The deck's own tempo, pitch included: <c>grid.bpm</c> is the active source's, which may not be this deck.</param>
/// <param name="Title">The track's title, or null when it is not known.</param>
/// <param name="Artist">The track's artist, or null when there is none to show.</param>
/// <param name="Key">The track's key as the DJ program writes it, or null when it is not known.</param>
/// <param name="FileName">The audio file's name without its extension, a stand-in for a title that is not known.</param>
public sealed record DeckData(
  int Number,
  string Track,
  double PositionMs,
  double Rate,
  bool Playing,
  double? Bpm = null,
  string? Title = null,
  string? Artist = null,
  string? Key = null,
  string? FileName = null);

/// <summary>
/// The light engine's output while no stream is open: the same two readings as
/// <see cref="LightData"/> without the frame rate, because nothing is being sent.
///
/// A field of its own rather than <see cref="LightData"/> with the rate left out, which
/// would have changed what a non-null <c>light</c> means - it has always meant "Flux is
/// streaming", and a page that went on believing that would show a running stream over
/// a room that is dark.
/// </summary>
/// <param name="Color">The colour the engine chose, before any one light's band is applied.</param>
/// <param name="Channels">
/// What each light of the selected area would be sent, placed as the bridge laid the area
/// out; six stand-in lights spread across the spectrum when there is no area to read.
/// </param>
public sealed record PreviewData(LightColorData Color, IReadOnlyList<LightChannelData> Channels);

/// <summary>
/// What the light stream is achieving, and the only field that says Flux is streaming at all.
/// It rides the 20 Hz state frame rather than the <c>hue</c> message because it is a moving
/// measurement and <c>hue</c> is pushed on change.
/// </summary>
/// <param name="Fps">
/// Frames a second reaching the bridge, measured over the last second, never the configured rate
/// echoed back. Not the rate a bulb renders: the bridge forwards over Zigbee at roughly 25 updates
/// a second per light and drops the excess.
/// </param>
/// <param name="Color">
/// The colour the room is on, or absent until a frame has gone out, so a page draws what the
/// room is doing instead of running a second engine that would drift from this one. Under
/// protocol 2 it is the colour before any one light's own band is applied (protocol 1 sent
/// every light's colour), so a version 1 client would draw a slightly brighter room.
/// </param>
/// <param name="Channels">
/// What each light was sent, and where it listens. Empty until a frame has gone out.
/// </param>
public sealed record LightData(
  double Fps,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LightColorData? Color = null,
  IReadOnlyList<LightChannelData>? Channels = null);

/// <summary>
/// One light, as the page is told about it.
/// </summary>
/// <param name="At">
/// Where this light listens on the frequency axis, 0 for the kick and 1 for the top.
/// The server's answer rather than something a page derives from array order, so the mapping
/// from a room's geometry to a frequency is tuned in one place. Fixed for the life of a
/// stream, but sent every frame so a page that connected mid-show does not wait for a
/// message it already missed.
/// </param>
/// <param name="R">Red, 0 to 1.</param>
/// <param name="G">Green, 0 to 1.</param>
/// <param name="B">Blue, 0 to 1.</param>
public sealed record LightChannelData(double At, double R, double G, double B);

/// <summary>
/// One colour, as the page is told about it.
///
/// Linear 0 to 1 per channel, which is <c>HueColor</c> unchanged and the same scale the
/// spectrum bands already use. Deliberately not converted to a CSS colour here, and not
/// gamma corrected anywhere - see <c>HueColor</c> for why that is settled.
/// </summary>
/// <param name="R">Red, 0 to 1.</param>
/// <param name="G">Green, 0 to 1.</param>
/// <param name="B">Blue, 0 to 1.</param>
public sealed record LightColorData(double R, double G, double B);

/// <summary>
/// One bridge, found or paired.
/// </summary>
/// <param name="Id">The bridge's own identifier, and the only value pairBridge accepts. Credentials belong to this rather than to an address.</param>
/// <param name="Address">Where it answered from, this time. For display only: DHCP moves it, and nothing on either side stores it.</param>
public sealed record HueBridgeData(string Id, string Address);

/// <summary>
/// One entertainment area, as the picker has to show it.
/// </summary>
/// <param name="Id">The configuration id a stream is opened against, and the only value selectArea accepts.</param>
/// <param name="Name">What it is called in the Hue app.</param>
/// <param name="ChannelCount">How many channels the area drives. Worth showing, because a user with two areas can still tell three lights from ten.</param>
/// <param name="Streaming">
/// Whether something already holds this area's streaming session. The pre-flight for a
/// failure that otherwise arrives as an opaque DTLS timeout - and deliberately not a
/// claim about <em>who</em>, because the bridge offers no name to blame.
/// </param>
public sealed record HueAreaData(Guid Id, string Name, int ChannelCount, bool Streaming);

/// <summary>
/// Everything the page knows about the bridge, as one snapshot. Pushed on change rather than
/// folded into <see cref="StateData"/>, which goes out twenty times a second: an area list at
/// that rate is twelve hundred copies a minute. Nothing here is omitted when null; every
/// nullable field is a documented value ("none paired", "no window is running").
/// </summary>
/// <param name="State">"disabled", "unpaired", "discovering", "pairing", "connecting", "ready" or "failed".</param>
/// <param name="Bridge">The paired bridge, or null before there is one.</param>
/// <param name="Discovered">What the last search for bridges found: a discovery's whole answer, or only the paired bridge when it answered at its last address. Kept while pairing, because that list is what the pairing screen is showing.</param>
/// <param name="Areas">The bridge's entertainment areas, empty until it is reachable.</param>
/// <param name="SelectedAreaId">The area lights will be streamed to, or null until one is chosen.</param>
/// <param name="PairingSecondsRemaining">Seconds left in the pairing window; non-null exactly when <paramref name="State"/> is "pairing".</param>
/// <param name="LatencyOffsetMs">The offset in force, signed, positive being early. Always a real number: there is no state in which no offset applies.</param>
/// <param name="Engine">How the light engine is set. Always present, for the reason the offset always is.</param>
/// <param name="Message">English prose for a human, or null. Never parsed, and never what a client branches on.</param>
public sealed record HueData(
  string State,
  HueBridgeData? Bridge,
  IReadOnlyList<HueBridgeData> Discovered,
  IReadOnlyList<HueAreaData> Areas,
  Guid? SelectedAreaId,
  int? PairingSecondsRemaining,
  int LatencyOffsetMs,
  HueEngineData Engine,
  string? Message);

/// <summary>
/// How the light engine turns beats into colour, as the controls for it have to show. Named for
/// the engine because <c>state.light</c> already means what the stream is achieving; its own object
/// inside <c>hue</c> because one message sets them together and there is no two thirds of a look.
/// </summary>
/// <param name="Palette">Which colours the engine draws from: "random", "warm", "cool", "neon", "sunset", "ocean", "forest" or "party".</param>
/// <param name="ColorChangeBars">Bars between colour changes, 0 to 16, where 0 means a new colour on every beat.</param>
/// <param name="PulseMs">How long a beat's brightness pulse takes to fade, 0 to 2000, where 0 means a steady colour and no pulse.</param>
/// <param name="Brightness">How bright a beat drives the lights, 0 to 100 per cent. The ceiling for everything sent, so 0 is a blackout.</param>
/// <param name="PulseDepth">How far the light drops between beats, 0 to 100 per cent of <paramref name="Brightness"/>. 0 never dips, 100 fades to nothing.</param>
/// <param name="ColorCount">How many colours the room is in at once, 1 to 3. Above one the lights are split into that many groups along the frequency axis.</param>
/// <param name="ColorLayout">How the room is divided between those colours: "radial", "alternating" or "random". A no-op at one colour.</param>
/// <param name="Strobe">Whether the room strobes white on the beat grid until switched off. Off by default. Holding the strobe button is a separate message and never shows here.</param>
/// <param name="StrobeCycle">How long one strobe cycle is, 10 to 100 per cent of a beat, white for the first quarter of each. Applies to a held strobe as well as a switched-on one.</param>
/// <param name="FollowPhrases">Whether a phrase starting changes the colour and restarts the bar count, when the track playing has phrases. On by default.</param>
/// <param name="Movement">How busy the room is on top of the beat: "off", "calm" or "lively".</param>
public sealed record HueEngineData(string Palette, int ColorChangeBars, int PulseMs, int Brightness, int PulseDepth, int ColorCount, string ColorLayout, bool Strobe, int StrobeCycle, bool FollowPhrases, string Movement);

/// <summary>
/// One analyzer frame, for the visualiser.
///
/// The bands and the flux ride together because the visualiser is a test
/// instrument rather than decoration: it exists to show a beat marker against
/// the sound that produced it, and without <paramref name="Flux"/> and
/// <paramref name="Beat"/> the picture shows what was heard but not what was
/// decided.
/// </summary>
/// <param name="Bins">64 log-spaced display columns, low frequency first, each 0 to 255.</param>
/// <param name="Kick">Bass band energy, 0 to 1.</param>
/// <param name="Mids">Mid band energy, 0 to 1.</param>
/// <param name="Highs">High band energy, 0 to 1.</param>
/// <param name="Flux">Spectral flux against the previous frame: what the detector triggers on.</param>
/// <param name="Beat">"none", "beat" or "strong".</param>
public sealed record SpectrumData(
  IReadOnlyList<int> Bins,
  double Kick,
  double Mids,
  double Highs,
  double Flux,
  string Beat);

/// <summary>
/// One audio endpoint Flux can see, and what it is currently hearing from it.
///
/// Only the selected device is measured, so <c>state</c>, <c>rms</c> and <c>peak</c> are
/// omitted for the rest rather than sent as zeroes: measuring every endpoint would mean
/// holding twenty of them open for a set, with real costs (exclusive-mode drivers). An
/// omitted field says "not measured"; a zero would claim the hardware is silent.
/// </summary>
/// <param name="Id">Opaque and stable while the device exists. The only value selectAudioDevice accepts.</param>
/// <param name="Name">What the operating system calls it, for a human to recognise.</param>
/// <param name="Kind">"capture" for an input, "loopback" for what a render device is playing.</param>
/// <param name="State">"signal", "digitalSilence", "noData" or "failed"; absent for a device Flux is not capturing.</param>
/// <param name="Selected">Whether audio analysis is listening to this one. Always present: the selection is never in doubt.</param>
/// <param name="Rms">Recent average level, 0 to 1; absent when nothing was measured.</param>
/// <param name="Peak">Recent peak level, 0 to 1. Sent beside the average because a clipping signal and a quiet one differ in exactly this pair.</param>
public sealed record DeviceData(
  string Id,
  string Name,
  string Kind,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? State,
  bool Selected,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Rms,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Peak);

/// <summary>
/// The complete list of audio devices, never a delta.
///
/// Wrapped in an object rather than sent as a bare array because the envelope
/// promises <c>data</c> is an object, and because a list that later needs a
/// companion field should not have to become one.
/// </summary>
public sealed record DevicesData(IReadOnlyList<DeviceData> Devices);

/// <summary>
/// One beat, sent at the instant it lands. What a flash renders from.
/// </summary>
/// <param name="Index">The Link session beat number. Not a countable sequence - see "Backpressure" in the protocol document.</param>
/// <param name="PositionInBar">1-based position in the bar.</param>
/// <param name="BarAligned">Whether the bar position has been anchored yet.</param>
/// <param name="Bpm">Tempo at the moment of the beat.</param>
public sealed record BeatData(long Index, int PositionInBar, bool BarAligned, double Bpm);

/// <summary>
/// The payload of both <c>ping</c> and <c>pong</c>: a client timestamp the
/// server never interprets and returns untouched.
///
/// Not interpreting it is what makes the measurement work. The two clocks are
/// unrelated, so the only meaningful number is the round trip measured entirely
/// against the client's own.
/// </summary>
/// <param name="T">Milliseconds since the Unix epoch, by the client's clock.</param>
public sealed record EchoData(long T);

/// <summary>
/// A message the server could not act on. Never closes the connection.
/// </summary>
/// <param name="Code">A stable machine-readable code; branch on this.</param>
/// <param name="Message">English prose for a developer console. Not stable, never parse it.</param>
public sealed record ErrorData(string Code, string Message);

/// <summary>
/// An inbound message, decoded only as far as its type tag.
///
/// The payload stays a <see cref="JsonElement"/> until the tag says what it
/// should be, so one client message with the wrong shape is answered with an
/// error rather than failing the parse of the envelope around it.
/// </summary>
public sealed record ClientEnvelope(string? Type, JsonElement Data);

/// <summary>
/// The body of <c>GET /api/track/{track}</c>: the followed track's waveforms and grid.
///
/// The waveforms are base64 strings encoded here rather than byte arrays left to the
/// serializer, which writes a null array as an empty string: a page told "null means
/// none" would read that as a waveform with no columns.
/// </summary>
/// <param name="EntriesPerSecond">Waveform columns per second of track at normal speed, for both waveforms; 0 when there is neither.</param>
/// <param name="ThreeBand">Base64 of three bytes per column, low, mid, high, each 0 to 127; null when the track has no 3-band analysis.</param>
/// <param name="Rgb">Base64 of four bytes per column, height 0 to 31 then red, green, blue each 0 to 7; null when the track has no colour waveform.</param>
/// <param name="BeatTimesMs">Each beat of the track's grid, in milliseconds into the track.</param>
/// <param name="BeatsInBar">Each beat's place in its bar, 1 to 4, as the grid says.</param>
public sealed record TrackData(int EntriesPerSecond, string? ThreeBand, string? Rgb, IReadOnlyList<int> BeatTimesMs, IReadOnlyList<int> BeatsInBar);
