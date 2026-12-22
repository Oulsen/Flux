namespace Flux.Hue;

/// <summary>
/// A bridge Flux has found, or the one it is paired with.
/// </summary>
/// <param name="Id">
/// The bridge's own identifier. This is the identity that survives the network:
/// credentials belong to it, not to wherever DHCP last put it.
/// </param>
/// <param name="Address">
/// Where it answered from, this time. Expected to change between sessions, which is
/// why nothing stores it.
/// </param>
public sealed record HueBridge(string Id, string Address);

/// <summary>
/// An entertainment area on the bridge, as the picker needs to show it.
/// </summary>
/// <param name="Id">The configuration id, which is what a stream is opened against.</param>
/// <param name="Name">What it is called in the Hue app, for a human to recognise.</param>
/// <param name="ChannelCount">
/// How many channels the area drives. Worth showing next to the name, because a user
/// with two areas has usually named them badly and can still tell three lights from
/// ten.
/// </param>
/// <param name="Streaming">
/// Whether something is already streaming to this area. A bridge allows exactly one
/// session, so this is the pre-flight answer to a failure that otherwise arrives as
/// an opaque DTLS timeout - and it does not say <i>who</i>, because the bridge does
/// not offer a name to blame.
/// </param>
/// <param name="Channels">
/// Each light's channel and where the bridge says it stands, or null where nothing was
/// read. Kept from the same answer that supplies the count, so the preview can draw the
/// room as it is laid out without opening a stream to ask; the stream still reads its own
/// copy when it opens, because the channels it streams to are the ones that decide.
/// </param>
/// <param name="Streamer">
/// The bridge's own id for the application that holds the session, or null when none does
/// or the bridge did not say. No name comes with it, so it cannot be shown to anybody: it
/// only tells one application from another.
/// </param>
public sealed record HueArea(
  Guid Id,
  string Name,
  int ChannelCount,
  bool Streaming,
  IReadOnlyList<HueChannel>? Channels = null,
  Guid? Streamer = null);

/// <summary>One look at the area being streamed to, which can go unanswered.</summary>
/// <param name="Answered">Whether the bridge answered at all. When it did not, nothing is known about the area.</param>
/// <param name="Area">The area, or null when the bridge did not list it.</param>
/// <param name="Elsewhere">
/// Another area that something is streaming to, or null. A bridge serves one stream at a
/// time, so a stream starting there is what ends the one here.
/// </param>
public readonly record struct HueAreaReading(bool Answered, HueArea? Area, HueArea? Elsewhere = null);
