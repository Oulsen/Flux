using Flux.Audio;
using Flux.Beat;
using System.Text.Json;

namespace Flux.Hue.Tests.Replay;

/// <summary>What the room sounds like for a stretch of a score.</summary>
internal enum Passage {
  /// <summary>A kick on every beat, hats between them and a steady top.</summary>
  Groove,

  /// <summary>A groove whose kick and mids never fall far, so it reads as the track's loudest passage.</summary>
  Drop,

  /// <summary>No kick, the mids swelling and falling, the grid still publishing beats.</summary>
  Break,

  /// <summary>Everything under the analyzer's floor: the sound is there and says nothing.</summary>
  Quiet,

  /// <summary>Every band reading exactly zero, with the room's memory of how loud it was still in place.</summary>
  Dead,

  /// <summary>Nothing from the analyzer at all and no beats: the source has gone away.</summary>
  Silence,
}

/// <summary>
/// A stretch of a score. A groove and a break keep their own tempo; a new tempo starts a
/// new beat grid. With <paramref name="Beats"/> false the sound carries on and the grid
/// publishes nothing, as it does when its source has gone away under a song that is still playing.
/// With <paramref name="Snare"/> true a groove or a drop has one on every second beat.
/// </summary>
internal sealed record Section(Passage Kind, double Seconds, double Bpm = 120, bool Beats = true, bool Snare = false);

/// <summary>
/// Scores for the replay: sequences of steps generated in code from a seed, so a scenario
/// is a few lines of intent and not a data file, and the same score gives the same steps
/// on any machine.
///
/// A score is a model of a track, not a track. What matters for the engine is that the
/// kick, the hats and the swell arrive in the shapes the engine reads, at moments that
/// are not multiples of the frame, which is how real music meets a 25 Hz stream. The
/// numbers in the groove were chosen so each detector in <c>BandDynamics</c> has
/// something to find - a kick well above its own average, a hat rising over the quiet
/// before it, a sub band that swings - and are not claims about any real recording.
/// </summary>
internal static class ReplayScores {
  /// <summary>The stream's own cadence: the bridge takes about 25 updates a second.</summary>
  internal const double FrameMicros = 40_000;

  /// <summary>How far ahead of its moment a beat is handed over, as the scheduler does.</summary>
  private const double BeatLookaheadMicros = 60_000;

  /// <summary>
  /// A score from sections, with things the test does at given moments and the beats that
  /// number the bar from a new position 1.
  /// </summary>
  /// <param name="seed">Seeds the small jitter every band carries.</param>
  /// <param name="quantum">Beats to the bar, which numbers the beats.</param>
  /// <param name="sections">The track, in order.</param>
  /// <param name="acts">What the test does, by the second it happens, applied at the first frame at or after it.</param>
  /// <param name="anchors">Beat indexes that carry position 1 and start the bar count, as a press of the anchor button stamps them. Telling the engine about the press is an act of its own.</param>
  internal static List<ReplayStep> Track(
    int seed,
    int quantum,
    IReadOnlyList<Section> sections,
    IReadOnlyList<(double Seconds, Action<ReplayRig> Act)>? acts = null,
    IReadOnlyList<long>? anchors = null) {
    List<(double At, long Index, double Bpm, Section Section, double SectionStart)> beats = BeatsOf(sections);
    double total = sections.Sum(section => section.Seconds) * 1_000_000;
    List<(double Micros, Action<ReplayRig> Act)> pending = [.. (acts ?? []).Select(act => (act.Seconds * 1_000_000, act.Act)).OrderBy(act => act.Item1)];
    long[] anchorList = [.. (anchors ?? []).Order()];
    Random jitter = new Random(seed);
    List<ReplayStep> steps = [];
    int nextBeat = 0;

    for(double at = 0; at <= total; at += FrameMicros) {
      // Three draws a frame whatever the passage, so a change in one passage never
      // moves the jitter of another.
      double[] noise = [jitter.NextDouble(), jitter.NextDouble(), jitter.NextDouble()];

      List<BeatEvent> delivered = [];
      while(nextBeat < beats.Count && beats[nextBeat].At - BeatLookaheadMicros <= at) {
        if(beats[nextBeat].Section.Beats) {
          delivered.Add(BeatOf(beats[nextBeat], quantum, anchorList));
        }

        nextBeat++;
      }

      Action<ReplayRig>? act = null;
      while(pending.Count > 0 && pending[0].Micros <= at) {
        act += pending[0].Act;
        pending.RemoveAt(0);
      }

      steps.Add(new ReplayStep(at, HeardAt(at, sections, beats, noise), delivered, act));
    }

    return steps;
  }

  /// <summary>
  /// Frames read from a recording made with <c>Audio:RecordFramesPath</c>, with beats at
  /// a fixed tempo from the first frame. The recording holds the analyzer's frames and
  /// not the beats the grid published, so the tempo is the caller's to give.
  /// </summary>
  internal static List<ReplayStep> Recording(string path, int quantum, double bpm) {
    List<RecordedFrame> frames = [.. RecordedFrames.Read(path)];
    List<ReplayStep> steps = [];
    if(frames.Count == 0) {
      return steps;
    }

    double start = frames[0].T;
    double period = 60_000_000.0 / bpm;
    long index = 0;

    foreach(RecordedFrame frame in frames) {
      double at = frame.T - start;
      List<BeatEvent> delivered = [];
      while((index * period) - BeatLookaheadMicros <= at) {
        delivered.Add(new BeatEvent(index, (int)(index % quantum) + 1, IsBarAligned: false, bpm, index * period, Bar: index / quantum));
        index++;
      }

      steps.Add(new ReplayStep(at, new SpectrumLevels(frame.Kick, frame.Mids, frame.Highs) { HatsDb = frame.Hats, SubDb = frame.Sub, SnareDb = frame.Snare }, delivered));
    }

    return steps;
  }

  /// <summary>
  /// Where the kicks fall, in every section that has sound. Those of a section without beats
  /// are heard and never published, and take no index, as a grid that is not running gives none.
  /// </summary>
  private static List<(double At, long Index, double Bpm, Section Section, double SectionStart)> BeatsOf(IReadOnlyList<Section> sections) {
    List<(double, long, double, Section, double)> beats = [];
    double start = 0;
    long index = 0;

    foreach(Section section in sections) {
      double end = start + (section.Seconds * 1_000_000);
      if(section.Kind != Passage.Silence) {
        double period = 60_000_000.0 / section.Bpm;
        for(double at = start; at < end; at += period) {
          beats.Add((at, section.Beats ? index++ : index, section.Bpm, section, start));
        }
      }

      start = end;
    }

    return beats;
  }

  private static BeatEvent BeatOf((double At, long Index, double Bpm, Section Section, double SectionStart) beat, int quantum, long[] anchors) {
    // Counted from the latest anchor that has happened by this beat, or from the first one
    // when none has: a beat before the anchor is numbered backwards from it, which is
    // how a grid that is told the downbeat ahead of time stamps what came before.
    long anchor = anchors.Length == 0 ? 0 : anchors.Where(candidate => candidate <= beat.Index).DefaultIfEmpty(anchors[0]).Max();
    long fromAnchor = beat.Index - anchor;
    long inBar = ((fromAnchor % quantum) + quantum) % quantum;

    return new BeatEvent(
      beat.Index,
      (int)inBar + 1,
      IsBarAligned: anchors.Length > 0,
      beat.Bpm,
      beat.At,
      Bar: (fromAnchor - inBar) / quantum);
  }

  private static SpectrumLevels? HeardAt(
    double at,
    IReadOnlyList<Section> sections,
    List<(double At, long Index, double Bpm, Section Section, double SectionStart)> beats,
    double[] noise) {
    double start = 0;
    foreach(Section section in sections) {
      double end = start + (section.Seconds * 1_000_000);
      if(at < end || ReferenceEquals(section, sections[^1])) {
        return section.Kind switch {
          Passage.Groove => Groove(at, section, beats, noise),
          Passage.Drop => Drop(at, section, beats, noise),
          Passage.Break => Break(at, start, section, noise),
          Passage.Quiet => new SpectrumLevels(0.01, 0.01, 0.01),
          Passage.Dead => new SpectrumLevels(0, 0, 0),
          _ => null,
        };
      }

      start = end;
    }

    return null;
  }

  private static SpectrumLevels Groove(double at, Section section, List<(double At, long Index, double Bpm, Section Section, double SectionStart)> beats, double[] noise) {
    double period = 60_000_000.0 / section.Bpm;
    double sinceBeat = SinceBeat(at, section, beats) / 1_000_000;

    // The hat falls between two beats, half a beat after the one before it, and lands in
    // whichever frame holds that moment.
    double sinceHat = (SinceBeat(at, section, beats) - (period / 2)) % period;
    bool hat = sinceHat >= 0 && sinceHat < FrameMicros;
    bool snare = beats.Count(beat => ReferenceEquals(beat.Section, section) && beat.At <= at) % 2 == 0;

    return new SpectrumLevels(
      Kick: 0.25 + (0.7 * Math.Exp(-sinceBeat / 0.12)),
      Mids: 0.5 + (0.12 * (noise[0] - 0.5)),
      Highs: 0.3 + (0.05 * noise[1]) + (hat ? 0.25 : 0)) {
      HatsDb = hat ? -28 : -58 + (4 * noise[2]),
      SubDb = -48 + (28 * Math.Exp(-sinceBeat / 0.15)),
      SnareDb = section.Snare ? -55 + ((snare ? 20 : 5) * Math.Exp(-sinceBeat / 0.1)) : SpectrumLevels.SilentDb,
    };
  }

  private static SpectrumLevels Drop(double at, Section section, List<(double At, long Index, double Bpm, Section Section, double SectionStart)> beats, double[] noise) {
    SpectrumLevels groove = Groove(at, section, beats, noise);

    return groove with { Kick = 0.8 + (0.2 * groove.Kick), Mids = 0.8 + (0.2 * groove.Mids) };
  }

  private static SpectrumLevels Break(double at, double start, Section section, double[] noise) {
    double seconds = (at - start) / 1_000_000;
    double progress = Math.Clamp(seconds / section.Seconds, 0, 1);
    double swell = Math.Sin(2 * Math.PI * seconds / 6);

    // The bass stays in and holds its level, which is what makes a break read as one to
    // the kick presence and not as a quiet kick.
    return new SpectrumLevels(
      Kick: 0.03 + (0.01 * noise[0]),
      Mids: 0.35 + (0.3 * swell * swell),
      Highs: 0.2 + (0.25 * progress)) {
      HatsDb = -70,
      SubDb = -46 + (2 * noise[1]),
    };
  }

  /// <summary>How long ago the last beat of the section's own grid was, or a long time when it has not begun.</summary>
  private static double SinceBeat(double at, Section section, List<(double At, long Index, double Bpm, Section Section, double SectionStart)> beats) {
    double last = double.NegativeInfinity;
    foreach((double At, long Index, double Bpm, Section Section, double SectionStart) beat in beats) {
      if(beat.At > at) {
        break;
      }

      if(ReferenceEquals(beat.Section, section)) {
        last = beat.At;
      }
    }

    return double.IsNegativeInfinity(last) ? 10_000_000 : at - last;
  }
}

/// <summary>One line of a recording, as the frame recorder writes it.</summary>
internal sealed record RecordedFrame(double T, double Kick, double Mids, double Highs, double Hats, double Sub, double Snare);

/// <summary>
/// Reads the file <c>Audio:RecordFramesPath</c> makes: one JSON object per line, with the
/// frame's timestamp in microseconds as <c>t</c> and the three band energies as
/// <c>kick</c>, <c>mids</c> and <c>highs</c>. The hats, sub and snare bands, in decibels, are
/// <c>hats</c>, <c>sub</c> and <c>snare</c>, and a recording made before one existed reads as
/// silent in it - which is how the recorder itself defaults them.
/// </summary>
internal static class RecordedFrames {
  internal static IEnumerable<RecordedFrame> Read(string path) {
    foreach(string line in File.ReadLines(path)) {
      if(line.Length == 0) {
        continue;
      }

      using JsonDocument document = JsonDocument.Parse(line);
      JsonElement root = document.RootElement;

      yield return new RecordedFrame(
        root.GetProperty("t").GetDouble(),
        root.GetProperty("kick").GetDouble(),
        root.GetProperty("mids").GetDouble(),
        root.GetProperty("highs").GetDouble(),
        root.TryGetProperty("hats", out JsonElement hats) ? hats.GetDouble() : SpectrumLevels.SilentDb,
        root.TryGetProperty("sub", out JsonElement sub) ? sub.GetDouble() : SpectrumLevels.SilentDb,
        root.TryGetProperty("snare", out JsonElement snare) ? snare.GetDouble() : SpectrumLevels.SilentDb);
    }
  }
}
