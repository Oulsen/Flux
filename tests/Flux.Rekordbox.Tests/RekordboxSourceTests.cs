using Flux.Beat;
using Flux.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text;
using Xunit;

namespace Flux.Rekordbox.Tests;

/// <summary>
/// The source as a whole: attaching, reading the desk on every pass, naming the track,
/// and what it says about itself when rekordbox is missing, unreadable or gone. Run
/// against a process the test controls, through the one seam the source has for it, and
/// against the real manager and grid so that each test asserts what the rest of Flux
/// would see.
///
/// The loop is stepped, never timed: the fake process parks the loop each time it asks
/// whether rekordbox has exited, which is once per read, and the test lets exactly one
/// read through at a time. That is what keeps a desk change from landing halfway through
/// a read, which a free-running loop against a changing memory could not rule out.
/// </summary>
public sealed class RekordboxSourceTests {
  private const double StepMicros = 5_000;

  [Fact]
  public void StaysWaitingAndNeverAttachesWhenItIsTurnedOff() {
    using Rig rig = new Rig(enabled: false);

    rig.Start();

    SyncSourceStatus status = rig.Source.Status();
    Assert.Equal(SyncSourceState.Waiting, status.State);
    Assert.Equal("turned off by Rekordbox:Enabled", status.Diagnostics.Detail);
    Assert.Equal(0, rig.Attaches);
  }

  [Theory]
  [InlineData((int)RekordboxAttachState.NotRunning, "rekordbox is not running")]
  [InlineData((int)RekordboxAttachState.Elevated, "rekordbox runs as administrator and Flux does not, so it cannot be read; start rekordbox normally")]
  [InlineData((int)RekordboxAttachState.Unsupported, "this build of Flux cannot read rekordbox (it needs 64-bit)")]
  [InlineData((int)RekordboxAttachState.Denied, "Windows refused to let Flux read rekordbox")]
  public void SaysWhyItCannotAttach(int state, string detail) {
    using Rig rig = new Rig();
    rig.AttachResults.Enqueue(((RekordboxAttachState)state, null));

    rig.Start();
    rig.Eventually(() => rig.Source.Status().Diagnostics.Detail == detail);

    Assert.Equal(SyncSourceState.Waiting, rig.Source.Status().State);
    Assert.Null(rig.Source.Deck());
  }

  [Fact]
  public void NamesTheVersionItHasNoChainsForAndReadsNothing() {
    using Rig rig = new Rig();
    rig.Process.Version = new Version(9, 9, 9, 0);
    rig.Process.Parked = false;
    rig.AttachResults.Enqueue((RekordboxAttachState.Attached, rig.Process));

    rig.Start();
    rig.Eventually(() => rig.Source.Status().Diagnostics.Detail?.StartsWith("rekordbox 9.9.9 is a version Flux has no chains for", StringComparison.Ordinal) == true);

    Assert.Equal(SyncSourceState.Waiting, rig.Source.Status().State);
    Assert.Equal(0, rig.Process.Reads);
  }

  [Fact]
  public void FollowsThePlayingDeckAndPublishesItsTempoToTheGrid() {
    using Rig rig = new Rig();
    rig.Attach();

    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);

    SyncSourceStatus status = rig.Source.Status();
    Assert.Equal(SyncSourceState.Live, status.State);
    Assert.Equal(1, status.Confidence);
    Assert.Equal(1, status.Diagnostics.Deck);
    Assert.Null(status.Diagnostics.Detail);
    Assert.True(rig.Grid.TryGetSnapshot(out BeatGridSnapshot snapshot));
    Assert.Equal(120, snapshot.Bpm, precision: 3);
    Assert.Equal(BarAlignmentMethod.Rekordbox, snapshot.AlignmentMethod);
  }

  [Fact]
  public void ReportsTheDeckItFollowsWithAnIdForItsTrackAndWhereItIs() {
    using Rig rig = new Rig();
    rig.Attach();

    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);

    RekordboxDeck deck = rig.Source.Deck()!;
    Assert.Equal(1, deck.Deck);
    Assert.Equal(16, deck.TrackId.Length);
    Assert.True(deck.Playing);
    Assert.Equal(1.0, deck.Rate, precision: 3);
    Assert.InRange(deck.PositionMs, 1_100, 1_120);
  }

  [Fact]
  public void GivesTheDecksTempoAndTheFileNameWhenThereIsNoChainForTheNames() {
    using Rig rig = new Rig(table: Rekordbox7219.TableWithoutNames());
    rig.Attach();

    rig.Play(deck: 0, fromMs: 1_000, forMs: 100, bpm: 124.8f);

    RekordboxDeck deck = rig.Source.Deck()!;
    Assert.Equal(124.8, deck.Bpm!.Value, precision: 3);
    Assert.Null(deck.Title);
    Assert.Null(deck.Artist);
    Assert.Null(deck.Key);
    Assert.Equal("track", deck.FileName);
  }

  [Fact]
  public void NamesTheTrackFromRekordboxWhereTheEntryHasChainsForIt() {
    using Rig rig = new Rig();
    rig.Title = "First Invention";
    rig.Attach();

    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);

    RekordboxDeck deck = rig.Source.Deck()!;
    Assert.Equal("First Invention", deck.Title);
    Assert.Equal("Nobody", deck.Artist);
    Assert.Equal("8A", deck.Key);
  }

  [Fact]
  public void NamesTheOtherDecksTrackOnceTheMasterMovesToIt() {
    using Rig rig = new Rig();
    rig.Title = "First Invention";
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100, track: "a");

    rig.Title = "Second Invention";
    rig.Play(deck: 1, fromMs: 20_000, forMs: 100, track: "b");

    RekordboxDeck deck = rig.Source.Deck()!;
    Assert.Equal(2, deck.Deck);
    Assert.Equal("Second Invention", deck.Title);
  }

  [Fact]
  public void KeepsANameThroughOneReadThatMissesItAndDropsItAfterTwo() {
    using Rig rig = new Rig();
    rig.Title = "First Invention";
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);

    rig.Title = null;
    rig.Play(deck: 0, fromMs: 1_100, forMs: 250);
    Assert.Equal("First Invention", rig.Source.Deck()!.Title);

    rig.Play(deck: 0, fromMs: 1_350, forMs: 300);
    Assert.Null(rig.Source.Deck()!.Title);
    Assert.Equal("Nobody", rig.Source.Deck()!.Artist);
  }

  [Fact]
  public void ReadsTheFileAgainForANameItDidNotGive() {
    using Rig rig = new Rig();
    byte[] whole = File.ReadAllBytes(rig.PathOf("a"));
    byte[] nameless = [.. whole];
    "XXXX"u8.CopyTo(nameless.AsSpan(nameless.AsSpan().IndexOf("PPTH"u8)));
    File.WriteAllBytes(rig.PathOf("a"), nameless);
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);
    Assert.Null(rig.Source.Deck()!.FileName);

    File.WriteAllBytes(rig.PathOf("a"), whole);
    rig.Play(deck: 0, fromMs: 1_100, forMs: 1_000);
    Assert.Null(rig.Source.Deck()!.FileName);

    rig.Play(deck: 0, fromMs: 2_100, forMs: 1_500);
    Assert.Equal("track", rig.Source.Deck()!.FileName);
  }

  [Fact]
  public void ReadsTheNamesAgainAfterAMomentOnTheSameTrack() {
    using Rig rig = new Rig();
    rig.Title = "First Invention";
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);
    string id = rig.Source.Deck()!.TrackId;

    rig.Title = "Edited Invention";
    rig.Play(deck: 0, fromMs: 1_100, forMs: 300);

    Assert.Equal("Edited Invention", rig.Source.Deck()!.Title);
    Assert.Equal(id, rig.Source.Deck()!.TrackId);
  }

  [Fact]
  public void HasNoDeckBeforeAnythingHasBeenRead() {
    using Rig rig = new Rig();
    rig.Attach();

    Assert.Null(rig.Source.Deck());
    Assert.Null(rig.Source.Track("anything"));
    Assert.Equal(SyncSourceState.Waiting, rig.Source.Status().State);
  }

  [Fact]
  public void ServesTheTrackItNamedWithItsGridAndWaveforms() {
    using Rig rig = new Rig();
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);
    string id = rig.Source.Deck()!.TrackId;

    RekordboxTrack track = rig.Source.Track(id)!;

    Assert.Equal(id, track.TrackId);
    Assert.Equal(150, track.EntriesPerSecond);
    Assert.Equal([30, 10, 20], track.LowMidHigh);
    Assert.Equal([19, 5, 2, 7, 0, 0, 0, 0], track.HeightRgb);
    Assert.Equal(400, track.BeatTimesMs.Count);
    Assert.Equal([0, 500, 1_000, 1_500], track.BeatTimesMs.Take(4));
    Assert.Equal([1, 2, 3, 4, 1], track.BeatsInBar.Take(5));
  }

  [Fact]
  public void ServesNothingForAnIdItDidNotName() {
    using Rig rig = new Rig();
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);

    Assert.Null(rig.Source.Track("0000000000000000"));
  }

  [Fact]
  public void KeepsAnsweringTheSameTrackWithoutReadingItsFilesAgain() {
    using Rig rig = new Rig();
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);
    string id = rig.Source.Deck()!.TrackId;
    RekordboxTrack first = rig.Source.Track(id)!;

    File.Delete(rig.PathOf("a"));

    Assert.Same(first, rig.Source.Track(id));
  }

  [Fact]
  public void FollowsTheMasterToAnotherDeckAndAnotherTrack() {
    using Rig rig = new Rig();
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100, track: "a");
    string first = rig.Source.Deck()!.TrackId;

    rig.Play(deck: 1, fromMs: 20_000, forMs: 100, track: "b");

    RekordboxDeck deck = rig.Source.Deck()!;
    Assert.Equal(2, deck.Deck);
    Assert.NotEqual(first, deck.TrackId);
    Assert.Equal(2, rig.Source.Status().Diagnostics.Deck);
    Assert.Null(rig.Source.Track(first));
    Assert.NotNull(rig.Source.Track(deck.TrackId));
  }

  [Fact]
  public void NamesTheTrackAgainOnceItsFilesAreWrittenAgain() {
    using Rig rig = new Rig();
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);
    string before = rig.Source.Deck()!.TrackId;

    // A re-analysis: the same files, written later. The id is looked at again only
    // after a couple of seconds, so the clock has to get there.
    File.SetLastWriteTimeUtc(rig.PathOf("a"), DateTime.UtcNow.AddMinutes(5));
    rig.Clock.Advance(3_000_000);
    rig.Play(deck: 0, fromMs: 1_100, forMs: 20);

    Assert.NotEqual(before, rig.Source.Deck()!.TrackId);
  }

  [Fact]
  public void FollowsAChangeOfTempoWithoutLosingTheTrack() {
    using Rig rig = new Rig();
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);
    string id = rig.Source.Deck()!.TrackId;

    rig.Play(deck: 0, fromMs: 1_100, forMs: 40, bpm: 124.8f);

    Assert.True(rig.Grid.TryGetSnapshot(out BeatGridSnapshot snapshot));
    Assert.Equal(124.8, snapshot.Bpm, precision: 1);
    Assert.Equal(SyncSourceState.Live, rig.Source.Status().State);
    RekordboxDeck deck = rig.Source.Deck()!;
    Assert.Equal(id, deck.TrackId);
    Assert.Equal(1.04, deck.Rate, precision: 2);
  }

  [Fact]
  public void SaysTheDeckIsStoppedWhenThePlayheadStopsMovingAndGoesQuietAfterAWhile() {
    using Rig rig = new Rig();
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);

    rig.Hold(deck: 0, atMs: 1_100, forMs: 400);

    Assert.Equal("deck 1 is stopped", rig.Source.Status().Diagnostics.Detail);
    Assert.False(rig.Source.Deck()!.Playing);
    Assert.Equal(SyncSourceState.Quiet, rig.Source.Status().State);
  }

  [Fact]
  public void SaysRekordboxClosedWhenTheProcessEndsAndOffersNoDeckAfterwards() {
    using Rig rig = new Rig();
    rig.Attach();
    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);

    rig.Process.Exit();
    rig.Eventually(() => rig.Source.Status().Diagnostics.Detail == "rekordbox closed");

    Assert.Null(rig.Source.Deck());
    Assert.Null(rig.Source.Status().Diagnostics.Deck);
    Assert.Equal(SyncSourceState.Quiet, rig.Source.Status().State);
  }

  [Fact]
  public void SaysReadingFailedAndKeepsTryingWhenTheAttachThrows() {
    using Rig rig = new Rig();
    rig.AttachResults.Enqueue(null);

    rig.Start();
    rig.Eventually(() => rig.Source.Status().Diagnostics.Detail == "reading rekordbox failed; see the log");

    LogEntry entry = Assert.Single(rig.Log.Entries, e => e.Level == LogLevel.Warning);
    Assert.IsType<InvalidOperationException>(entry.Error);
    Assert.Equal(SyncSourceState.Waiting, rig.Source.Status().State);
  }

  [Fact]
  public void WarnsOnceThatRekordboxCountsBarsOfFourWhenTheQuantumIsDifferent() {
    using Rig rig = new Rig(quantum: 3);

    rig.Start();
    rig.Eventually(() => rig.Attaches > 0);

    LogEntry entry = Assert.Single(rig.Log.Entries, e => e.Level == LogLevel.Warning);
    Assert.Contains("Beat:Quantum is 3", entry.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void DoesNotWarnAboutTheQuantumWhenItIsFour() {
    using Rig rig = new Rig();

    rig.Start();
    rig.Eventually(() => rig.Attaches > 0);

    Assert.DoesNotContain(rig.Log.Entries, e => e.Level == LogLevel.Warning);
  }

  [Fact]
  public void LogsWhatItIsFollowingOnceAndNotOnEveryRead() {
    using Rig rig = new Rig();
    rig.Attach();

    rig.Play(deck: 0, fromMs: 1_000, forMs: 100);

    Assert.Single(rig.Log.Entries, e => e.Message == "Following rekordbox deck 1.");
  }

  /// <summary>A process whose reads the test paces and whose memory and lifetime it controls.</summary>
  private sealed class FakeRekordbox: IAttachedRekordbox {
    private readonly SemaphoreSlim go = new SemaphoreSlim(0);
    private readonly SemaphoreSlim parked = new SemaphoreSlim(0);

    /// <summary>
    /// How long the test waits for the loop to come back to its next check. Bounded so a loop
    /// that throws or leaves fails the test that drove it, rather than hanging the whole run.
    /// </summary>
    private static readonly TimeSpan ParkTimeout = TimeSpan.FromSeconds(10);
    private volatile bool exited;
    private int reads;

    public long ModuleBase => Rekordbox7219.ModuleBase;

    public int ProcessId => 4242;

    public Version Version { get; set; } = new Version(7, 2, 19, 0);

    /// <summary>The desk as the next read finds it. Replaced whole, only while the loop is parked.</summary>
    public FakeProcessMemory Memory { get; set; } = new FakeProcessMemory();

    /// <summary>Whether each pass waits to be let through. Off for the paths that read nothing.</summary>
    public bool Parked { get; set; } = true;

    public int Reads => Volatile.Read(ref this.reads);

    public bool HasExited {
      get {
        if(!this.Parked) {
          return this.exited;
        }

        this.parked.Release();
        this.go.Wait();

        return this.exited;
      }
    }

    public bool TryRead(long address, Span<byte> destination) {
      Interlocked.Increment(ref this.reads);

      return this.Memory.TryRead(address, destination);
    }

    /// <summary>Lets the loop make one read and waits until it has finished it.</summary>
    public void Step() {
      this.go.Release();
      Assert.True(this.parked.Wait(ParkTimeout), "The loop did not come back to its next read.");
    }

    /// <summary>Waits for the loop to arrive at its first check, which is when it has attached.</summary>
    public void WaitUntilParked() {
      Assert.True(this.parked.Wait(ParkTimeout), "The loop did not reach its first read.");
    }

    public void Exit() {
      this.exited = true;
      this.go.Release();
    }

    public void Dispose() {
    }

    /// <summary>Lets a loop that is still parked run out, so the source can stop.</summary>
    public void Release() {
      this.exited = true;
      this.go.Release(4);
    }
  }

  private sealed class Rig: IDisposable {
    private readonly string directory = Path.Combine(Path.GetTempPath(), "flux-rekordbox-source-" + Guid.NewGuid().ToString("n"));
    private int attaches;
    private bool started;

    internal Rig(bool enabled = true, int quantum = 4, IReadOnlyDictionary<Version, RekordboxChains>? table = null) {
      this.Grid = new BeatGrid(this.Clock, quantum, TimeSpan.FromSeconds(2.5));
      SyncSourceManager manager = new SyncSourceManager(
        this.Grid,
        Options.Create(new BeatOptions { DefaultSource = RekordboxSource.SourceName, Quantum = quantum }),
        settings: null,
        NullLogger<SyncSourceManager>.Instance);

      this.Source = new RekordboxSource(
        manager,
        this.Clock,
        Options.Create(new RekordboxOptions { Enabled = enabled }),
        Options.Create(new BeatOptions { Quantum = quantum }),
        this.Log,
        this.NextAttach,
        table);

      this.WriteTrack("a", firstBeatInBar: 1);
      this.WriteTrack("b", firstBeatInBar: 3);
    }

    internal RekordboxFollowerTests.FakeClock Clock { get; } = new RekordboxFollowerTests.FakeClock();

    internal BeatGrid Grid { get; }

    internal RecordingLogger<RekordboxSource> Log { get; } = new RecordingLogger<RekordboxSource>();

    internal RekordboxSource Source { get; }

    internal FakeRekordbox Process { get; } = new FakeRekordbox();

    /// <summary>The title the next reads find; null for a read that misses it.</summary>
    internal string? Title { get; set; } = "Invented Title";

    /// <summary>
    /// What successive attaches answer. A null throws, and an empty queue answers that
    /// rekordbox is not running, which is also what the loop sees on every retry.
    /// </summary>
    internal Queue<(RekordboxAttachState State, IAttachedRekordbox? Process)?> AttachResults { get; } = new Queue<(RekordboxAttachState, IAttachedRekordbox?)?>();

    internal int Attaches => Volatile.Read(ref this.attaches);

    internal string PathOf(string track) => Path.Combine(this.directory, track, "ANLZ0000.DAT");

    /// <summary>Starts the loop, attached to <see cref="Process"/> and parked at its first read.</summary>
    internal void Attach() {
      this.Process.Version = new Version(7, 2, 19, 0);
      this.AttachResults.Enqueue((RekordboxAttachState.Attached, this.Process));
      this.Start();
      this.Process.WaitUntilParked();
    }

    internal void Start() {
      this.started = true;
      _ = this.Source.StartAsync(CancellationToken.None);
    }

    /// <summary>The deck playing: a read every 5 ms, the playhead moving with the clock.</summary>
    internal void Play(int deck, double fromMs, double forMs, float bpm = 120f, string track = "a") {
      for(double ms = 0; ms <= forMs; ms += 5) {
        this.Read(deck, fromMs + ms, bpm, track);
      }
    }

    /// <summary>The deck standing still at one place.</summary>
    internal void Hold(int deck, double atMs, double forMs, string track = "a") {
      for(double ms = 0; ms <= forMs; ms += 5) {
        this.Read(deck, atMs, 120f, track);
      }
    }

    internal void Eventually(Func<bool> condition) {
      DateTime until = DateTime.UtcNow.AddSeconds(10);
      while(!condition()) {
        Assert.True(DateTime.UtcNow < until, "The source did not get there in ten seconds.");
        Thread.Sleep(5);
      }
    }

    public void Dispose() {
      if(this.started) {
        Task stopping = this.Source.StopAsync(CancellationToken.None);
        this.Process.Release();
        Assert.True(stopping.Wait(TimeSpan.FromSeconds(10)), "The source did not stop.");
      }

      this.Source.Dispose();
      if(Directory.Exists(this.directory)) {
        Directory.Delete(this.directory, recursive: true);
      }
    }

    private void Read(int deck, double positionMs, float bpm, string track) {
      FakeProcessMemory memory = new FakeProcessMemory();
      Rekordbox7219.Deck(memory, deck, bpm, (long)Math.Round(positionMs * 44.1), this.PathOf(track));
      Rekordbox7219.Master(memory, (byte)deck);
      Rekordbox7219.Names(memory, deck, this.Title is { } title ? Encoding.UTF8.GetBytes(title) : null, "Nobody"u8.ToArray(), "8A"u8.ToArray());
      this.Process.Memory = memory;
      this.Clock.Advance(StepMicros);
      this.Process.Step();
    }

    private (RekordboxAttachState State, IAttachedRekordbox? Process) NextAttach() {
      Interlocked.Increment(ref this.attaches);

      if(!this.AttachResults.TryDequeue(out (RekordboxAttachState State, IAttachedRekordbox? Process)? next)) {
        return (RekordboxAttachState.NotRunning, null);
      }

      return next ?? throw new InvalidOperationException("The attach was told to fail.");
    }

    /// <summary>
    /// A track's analysis files: a steady 120 BPM grid of 400 beats with the first beat in
    /// the bar as given, a two-column colour waveform and a one-column three-band one.
    /// </summary>
    private void WriteTrack(string name, int firstBeatInBar) {
      string dat = this.PathOf(name);
      Directory.CreateDirectory(Path.GetDirectoryName(dat)!);
      File.WriteAllBytes(dat, AnlzFixture.SteadyGrid(120f, 400, firstBeatInBar));
      File.WriteAllBytes(Path.ChangeExtension(dat, ".EXT"), AnlzFixture.ColorWaveform([(5 << 13) | (2 << 10) | (7 << 7) | (19 << 2), 0]));
      File.WriteAllBytes(Path.ChangeExtension(dat, ".2EX"), AnlzFixture.Waveform([(Mid: 10, High: 20, Low: 30)]));
    }
  }
}
