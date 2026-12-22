using Flux.Beat;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;

namespace Flux.Rekordbox;

/// <summary>
/// rekordbox as a sync source: tempo, beat and bar from the master deck and the track's
/// own beatgrid, read from rekordbox's memory and its analysis files.
///
/// Two jobs in one source, and both are always on. As the active source it drives the
/// grid. Whichever source is active, it sets the downbeat from the grid, since a
/// downbeat is a statement about the track that is true whoever keeps time - with Link
/// selected, Link keeps the tempo and rekordbox says where bar 1 is, which no other
/// source can.
///
/// This class is the loop and the process; what a read means is
/// <see cref="RekordboxFollower"/>'s. Every way of not reading rekordbox ends in a
/// sentence on the page, because each has a different fix: start rekordbox, start it
/// without administrator rights, or find the new version's chains with the tool.
/// </summary>
public sealed partial class RekordboxSource: BackgroundService, ISyncSource {
  public const string SourceName = "rekordbox";

  /// <summary>
  /// How often rekordbox is read. Flux's own number, reasoned: a read costs well under a
  /// millisecond, and the playhead moves every 5 to 10 ms, so reading about as often
  /// as it moves catches each move while it is fresh. Timer resolution makes the real
  /// interval somewhat longer, which the follower's tolerances allow for.
  /// </summary>
  private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);

  /// <summary>How often to look for rekordbox while it is not open, or not readable. Flux's own number: soon enough after a launch to not be noticed.</summary>
  private static readonly TimeSpan AttachInterval = TimeSpan.FromSeconds(2);

  private readonly RekordboxOptions options;
  private readonly IMonotonicClock clock;
  private readonly SyncSourceManager sources;
  private readonly double staleAfterMicros;
  private readonly int quantum;
  private readonly ILogger<RekordboxSource> log;
  private readonly RekordboxFollower follower;

  /// <summary>
  /// How long a track's id is trusted before the files' write times are looked at again.
  /// Flux's own number: rekordbox can analyse a loaded track, and a page should get the
  /// new waveform within a moment of it, without the disk being asked 20 times a second.
  /// </summary>
  private static readonly TimeSpan TrackIdFor = TimeSpan.FromSeconds(2);

  /// <summary>
  /// How long a track's title, artist and key are trusted before they are read again.
  /// Flux's own number, reasoned: they change with the track, which is read at once, so
  /// this only covers a name rekordbox fills in or the user edits after the load, and a
  /// quarter of a second is soon enough for text somebody glances at.
  /// </summary>
  private static readonly TimeSpan NamesFor = TimeSpan.FromMilliseconds(250);

  /// <summary>
  /// How long to wait before reading a track's file again for a name it did not give.
  /// Flux's own number, reasoned: the poll thread should not go to the disk four times a
  /// second for a file that has none.
  /// </summary>
  private static readonly TimeSpan FileNameRetry = TimeSpan.FromSeconds(2);

  /// <summary>
  /// Part of every track id, raised whenever what <see cref="Track"/> answers changes
  /// shape. The page keeps an answer for good under its id, so a new build that answered
  /// the same id differently would be read with the stale answer: a page that had cached a
  /// track before the colour waveform existed drew no waveform at all after it.
  /// </summary>
  private const int TrackFormat = 2;

  /// <summary>The last sentence logged, so a state that lasts is logged once rather than on every read.</summary>
  private string? logged;

  private readonly Lock trackGate = new();

  /// <summary>The followed track's analysis path, its id, and when the id was worked out.</summary>
  private (string Path, string Id, double AtMicros)? named;

  /// <summary>What the followed track is called, on which deck it was read, and when.</summary>
  private Called? called;

  /// <summary>The last track handed to the page, kept because each page that opens asks for it.</summary>
  private RekordboxTrack? served;

  private readonly Func<(RekordboxAttachState State, IAttachedRekordbox? Process)> attach;

  /// <summary>The chain tables to follow by; null for the built-in ones.</summary>
  private readonly IReadOnlyDictionary<Version, RekordboxChains>? table;

  public RekordboxSource(
    SyncSourceManager sources,
    IMonotonicClock clock,
    IOptions<RekordboxOptions> options,
    IOptions<BeatOptions> beat,
    ILogger<RekordboxSource> log)
    : this(sources, clock, options, beat, log, AttachToRunning) {
  }

  /// <summary>
  /// The form the tests use, which is handed the process to follow instead of looking for
  /// one. The attach is asked again on every pass of the loop, as the real one is.
  /// <paramref name="table"/> stands in for the built-in chains, for the optional ones
  /// a built-in entry may not have.
  /// </summary>
  internal RekordboxSource(
    SyncSourceManager sources,
    IMonotonicClock clock,
    IOptions<RekordboxOptions> options,
    IOptions<BeatOptions> beat,
    ILogger<RekordboxSource> log,
    Func<(RekordboxAttachState State, IAttachedRekordbox? Process)> attach,
    IReadOnlyDictionary<Version, RekordboxChains>? table = null) {
    this.table = table;
    this.attach = attach ?? throw new ArgumentNullException(nameof(attach));
    ArgumentNullException.ThrowIfNull(options);
    ArgumentNullException.ThrowIfNull(beat);

    this.sources = sources ?? throw new ArgumentNullException(nameof(sources));
    this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    this.options = options.Value;
    this.staleAfterMicros = beat.Value.StaleAfter.TotalMilliseconds * 1000.0;
    this.quantum = beat.Value.Quantum;
    this.log = log ?? throw new ArgumentNullException(nameof(log));

    // Registered last, as every source is, so Status() finds a complete object.
    ITimelineSink sink = sources.Register(this);
    this.follower = new RekordboxFollower(sink, AnlzBeatGrid.Read, dat => AnlzPhrases.Read(AnlzFile.ExtendedPath(dat)));
    sources.BarShifted += this.follower.Shift;
  }

  /// <inheritdoc/>
  public string Name => SourceName;

  /// <summary>
  /// Live while a playing master is being followed, quiet once it has stopped being,
  /// waiting before it ever has been. Confidence is 1 whenever there is a tempo: it is
  /// read, not estimated.
  /// </summary>
  public SyncSourceStatus Status() {
    (int? deck, string? detail, string? phrase) = this.follower.Describe();
    var diagnostics = new SyncSourceDiagnostics(Deck: deck, Detail: this.options.Enabled ? detail : "turned off by Rekordbox:Enabled", Phrase: phrase);

    (bool ever, double? last) = this.follower.Published();
    if(last is not { } at) {
      return new SyncSourceStatus(ever ? SyncSourceState.Quiet : SyncSourceState.Waiting, Confidence: 0, diagnostics);
    }

    bool quiet = this.clock.NowMicros - at > this.staleAfterMicros;
    return new SyncSourceStatus(quiet ? SyncSourceState.Quiet : SyncSourceState.Live, Confidence: 1, diagnostics);
  }

  /// <summary>
  /// The deck followed and where its playhead is now, or null while no analysed track is
  /// followed. Its <see cref="RekordboxDeck.TrackId"/> is what <see cref="Track"/> takes.
  /// </summary>
  public RekordboxDeck? Deck() {
    if(this.follower.Playhead(this.clock.NowMicros) is not { } playhead || this.NamedId(playhead.TrackPath) is not { } id) {
      return null;
    }

    (TrackNames names, string? fileName) = this.CalledOn(playhead.Deck, playhead.TrackPath);
    return new RekordboxDeck(
      playhead.Deck, id, playhead.PositionMs, playhead.Rate, playhead.Playing,
      playhead.Bpm, names.Title, names.Artist, names.Key, fileName);
  }

  /// <summary>
  /// The followed track's waveform and grid, when <paramref name="trackId"/> names the
  /// track followed now; null for any other. Only the track on the deck can be asked for,
  /// so an id is never a way to have Flux open a file of the caller's choosing.
  /// </summary>
  public RekordboxTrack? Track(string trackId) {
    ArgumentNullException.ThrowIfNull(trackId);
    if(this.follower.Playhead(this.clock.NowMicros) is not { } playhead || this.NamedId(playhead.TrackPath) != trackId) {
      return null;
    }

    lock(this.trackGate) {
      if(this.served is { } kept && kept.TrackId == trackId) {
        return kept;
      }
    }

    // The grid from the file, like the waveforms, rather than the follower's copy: the id
    // names the files as last written, and the follower keeps a complete track's grid
    // from when it loaded it, so after a re-analysis its copy would go out under an id
    // that says it is current, and be kept for good.
    IReadOnlyList<AnlzBeat> grid = AnlzBeatGrid.Read(playhead.TrackPath) ?? playhead.Grid;

    // Both waveforms are 150 columns a second - each reader refuses any other rate - so
    // one rate describes whichever of them the track has.
    AnlzWaveform? threeBand = AnlzWaveformReader.Read(AnlzFile.ThreeBandPath(playhead.TrackPath));
    AnlzColorWaveform? rgb = AnlzColorWaveformReader.Read(AnlzFile.ExtendedPath(playhead.TrackPath));
    var track = new RekordboxTrack(
      trackId,
      threeBand?.EntriesPerSecond ?? rgb?.EntriesPerSecond ?? 0,
      threeBand?.LowMidHigh,
      rgb?.HeightRgb,
      [.. grid.Select(beat => beat.TimeMs)],
      [.. grid.Select(beat => beat.BeatInBar)]);

    lock(this.trackGate) {
      this.served = track;
    }

    return track;
  }

  public override void Dispose() {
    this.sources.BarShifted -= this.follower.Shift;
    base.Dispose();
  }

  protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
    // Nothing above the first await may throw, for the reason the Link listener gives:
    // a fault here would stop Flux from starting, over a source that is optional.
    await Task.Yield();
    if(!this.options.Enabled) {
      this.log.LogInformation("rekordbox source is off (Rekordbox:Enabled).");
      return;
    }

    // Said once rather than refused: the tempo and the beat are right at any quantum, and
    // only the downbeat and the phrases, which count rekordbox's bars of four, are not.
    if(this.quantum != BeatgridPosition.BeatsPerBar) {
      this.log.LogWarning(
        "Beat:Quantum is {Quantum}, but rekordbox counts bars of {BeatsPerBar}; the downbeat and phrases it sets, and any bar shift of them, will not line up.",
        this.quantum,
        BeatgridPosition.BeatsPerBar);
    }

    while(!stoppingToken.IsCancellationRequested) {
      try {
        await this.AttachAndFollowAsync(stoppingToken).ConfigureAwait(false);
      } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) {
        return;
      } catch(Exception error) {
        this.LogReadFailed(error);
        this.Lose("reading rekordbox failed; see the log");
      }

      try {
        await Task.Delay(AttachInterval, stoppingToken).ConfigureAwait(false);
      } catch(OperationCanceledException) {
        return;
      }
    }
  }

  private static (RekordboxAttachState State, IAttachedRekordbox? Process) AttachToRunning() {
    RekordboxAttachResult result = RekordboxProcess.Attach();

    return (result.State, result.Process);
  }

  /// <summary>One attach, and following it until rekordbox closes or cannot be read.</summary>
  private async Task AttachAndFollowAsync(CancellationToken stoppingToken) {
    (RekordboxAttachState state, IAttachedRekordbox? process) = this.attach();
    if(process is not { } rekordbox) {
      this.Lose(state switch {
        RekordboxAttachState.NotRunning => "rekordbox is not running",
        RekordboxAttachState.Elevated => "rekordbox runs as administrator and Flux does not, so it cannot be read; start rekordbox normally",
        RekordboxAttachState.Unsupported => "this build of Flux cannot read rekordbox (it needs 64-bit)",
        _ => "Windows refused to let Flux read rekordbox",
      });
      return;
    }

    using(rekordbox) {
      RekordboxChains chains;
      bool known = this.table is { } given
        ? RekordboxChains.TryGet(given, rekordbox.Version, out chains)
        : RekordboxChains.TryGet(rekordbox.Version, out chains);
      if(!known) {
        // Named in full, because the fix is a tool somebody has to run, not a setting.
        this.Lose($"rekordbox {rekordbox.Version.ToString(3)} is a version Flux has no chains for; find them with tools/Flux.Rekordbox.ChainFinder");
        while(!rekordbox.HasExited) {
          await Task.Delay(AttachInterval, stoppingToken).ConfigureAwait(false);
        }

        return;
      }

      this.log.LogInformation("Reading rekordbox {Version} (process {Id}).", rekordbox.Version.ToString(3), rekordbox.ProcessId);
      while(!rekordbox.HasExited) {
        RekordboxReading reading = chains.Read(rekordbox, rekordbox.ModuleBase);
        this.follower.Follow(reading, this.clock.NowMicros);
        this.NameTrack();
        this.ReadTrackNames(chains, rekordbox);
        this.LogDetail();
        await Task.Delay(PollInterval, stoppingToken).ConfigureAwait(false);
      }

      this.Lose("rekordbox closed");
    }
  }

  /// <summary>The id worked out for <paramref name="path"/>, or null until the poll thread has named it.</summary>
  private string? NamedId(string path) {
    lock(this.trackGate) {
      return this.named is { } known && known.Path == path ? known.Id : null;
    }
  }

  /// <summary>
  /// Works out an id for the followed track, when it is a new track or its id has not been
  /// checked for <see cref="TrackIdFor"/>: a hash of the path, of when its three analysis
  /// files were last written and of <see cref="TrackFormat"/>, so the page can keep a
  /// track's data for good and still fetch it again once rekordbox has re-analysed it or
  /// Flux answers in a new shape. Hashed rather than the path itself, which names the
  /// user's folders and has no business in a URL.
  ///
  /// On the poll thread, which reads the analysis files anyway, so the page's state
  /// frames, which carry the id 20 times a second, never wait on the disk for it.
  /// </summary>
  private void NameTrack() {
    double now = this.clock.NowMicros;
    if(this.follower.Playhead(now) is not { } playhead) {
      return;
    }

    string path = playhead.TrackPath;
    lock(this.trackGate) {
      if(this.named is { } known && known.Path == path && now - known.AtMicros < TrackIdFor.TotalMicroseconds) {
        return;
      }
    }

    string stamp = $"{TrackFormat}|{path}|{WrittenTicks(path)}|{WrittenTicks(AnlzFile.ExtendedPath(path))}|{WrittenTicks(AnlzFile.ThreeBandPath(path))}";
    string id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)))[..16];
    lock(this.trackGate) {
      this.named = (path, id, now);
    }

    static long WrittenTicks(string file) {
      try {
        return File.GetLastWriteTimeUtc(file).Ticks;
      } catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
        return 0;
      }
    }
  }

  /// <summary>What was read for <paramref name="path"/> on <paramref name="deck"/>, or nothing until the poll thread has read it.</summary>
  private (TrackNames Names, string? FileName) CalledOn(int deck, string path) {
    lock(this.trackGate) {
      return this.called is { } known && known.Deck == deck && known.Path == path ? (known.Names, known.FileName) : default;
    }
  }

  /// <summary>
  /// Reads what the followed track is called: the title, artist and key from rekordbox's
  /// memory, and the file name from its analysis file, once per track, as the stand-in
  /// for a title that cannot be read.
  ///
  /// The names are kept only while the deck still names the same analysis file after
  /// they were read, so a track loaded halfway through does not leave the new title on
  /// the old track.
  /// </summary>
  private void ReadTrackNames(RekordboxChains chains, IAttachedRekordbox rekordbox) {
    double now = this.clock.NowMicros;
    if(this.follower.Playhead(now) is not { } playhead) {
      return;
    }

    string path = playhead.TrackPath;
    Called? known;
    lock(this.trackGate) {
      known = this.called is { } last && last.Deck == playhead.Deck && last.Path == path ? last : null;
    }

    if(known is not null && now - known.AtMicros < NamesFor.TotalMicroseconds) {
      return;
    }

    int deck = playhead.Deck - 1;
    TrackNames names = chains.ReadNames(rekordbox, rekordbox.ModuleBase, deck);
    if(chains.ReadAnlzPath(rekordbox, rekordbox.ModuleBase, deck) != path) {
      return;
    }

    // A read can miss while rekordbox moves something, so a name that was known is only
    // dropped when it is missing twice running. Not longer than that, or the artist of the
    // track before, read in the moment of a load, would stay on one that has none.
    bool bridged = false;
    if(known is { Bridged: false }) {
      TrackNames kept = new TrackNames(
        names.Title ?? known.Names.Title,
        names.Artist ?? known.Names.Artist,
        names.Key ?? known.Names.Key);
      bridged = kept != names;
      names = kept;
    }

    // Once per track, and again after a while when the file could not be read: rekordbox
    // may have been writing it.
    string? fileName = known?.FileName;
    double fileAt = known?.FileAtMicros ?? now;
    if(known is null || (fileName is null && now - fileAt >= FileNameRetry.TotalMicroseconds)) {
      fileName = AnlzTrackFile.Name(path);
      fileAt = now;
    }

    lock(this.trackGate) {
      this.called = new Called(playhead.Deck, path, names, bridged, fileName, fileAt, now);
    }
  }

  private void Lose(string why) {
    this.follower.Lose(why);
    this.LogDetail();
  }

  private void LogDetail() {
    string? detail = this.follower.Describe().Detail;
    if(detail == this.logged) {
      return;
    }

    this.logged = detail;
    if(detail is null) {
      this.log.LogInformation("Following rekordbox deck {Deck}.", this.follower.Describe().Deck);
    } else {
      this.log.LogInformation("rekordbox source: {Detail}.", detail);
    }
  }

  [LoggerMessage(Level = LogLevel.Warning, Message = "Reading rekordbox failed; trying again.")]
  private partial void LogReadFailed(Exception exception);

  /// <summary>
  /// What a track is called. <paramref name="Bridged"/> says a name in it was missing from
  /// the newest read and is the one from the read before.
  /// </summary>
  private sealed record Called(
    int Deck,
    string Path,
    TrackNames Names,
    bool Bridged,
    string? FileName,
    double FileAtMicros,
    double AtMicros);
}

/// <summary>
/// The deck rekordbox is followed on, for the page to draw.
/// </summary>
/// <param name="Deck">The deck, counted from 1 as rekordbox shows it.</param>
/// <param name="TrackId">Names the track for <see cref="RekordboxSource.Track"/>; changes when the track does, or is analysed again.</param>
/// <param name="PositionMs">Where the playhead is, in milliseconds into the track at its normal speed.</param>
/// <param name="Rate">Track milliseconds per real millisecond: 1 at normal speed, more with the pitch up.</param>
/// <param name="Playing">Whether the playhead is moving.</param>
/// <param name="Bpm">The deck's tempo as rekordbox reads it, pitch included.</param>
/// <param name="Title">The track's title from rekordbox, or null when it is not known.</param>
/// <param name="Artist">The track's artist, or null when it is not known or the track has none.</param>
/// <param name="Key">The track's key as rekordbox writes it, or null when it is not known.</param>
/// <param name="FileName">The audio file's name without its extension: a stand-in for the title, never the title.</param>
public sealed record RekordboxDeck(
  int Deck,
  string TrackId,
  double PositionMs,
  double Rate,
  bool Playing,
  double? Bpm = null,
  string? Title = null,
  string? Artist = null,
  string? Key = null,
  string? FileName = null);

/// <summary>
/// What the page draws of a track: rekordbox's two detail waveforms and its beatgrid.
/// </summary>
/// <param name="TrackId">The id it was asked for by.</param>
/// <param name="EntriesPerSecond">Waveform columns per second of track, for both waveforms; 0 when there is neither.</param>
/// <param name="LowMidHigh">Three heights per column, low, mid and high, each 0 to 127; null when the track has no 3-band analysis.</param>
/// <param name="HeightRgb">Four bytes per column, height 0 to 31 then red, green, blue each 0 to 7; null when the track has no colour waveform.</param>
/// <param name="BeatTimesMs">Each beat of the grid, in milliseconds into the track.</param>
/// <param name="BeatsInBar">Each beat's place in its bar, 1 to 4, as rekordbox's grid says.</param>
public sealed record RekordboxTrack(string TrackId, int EntriesPerSecond, byte[]? LowMidHigh, byte[]? HeightRgb, IReadOnlyList<int> BeatTimesMs, IReadOnlyList<int> BeatsInBar);
