namespace Flux.Hue;

/// <summary>
/// The hues the room is in: choosing them from a palette, sliding toward them and
/// handing each light the one its place in the room calls for.
///
/// The tuned numbers come from the SignalRGB scene this reimplements and are copied
/// rather than re-derived: structure gets rewritten, values somebody arrived at by
/// listening get carried across. Where this departs from the scene it says so.
///
/// Mutated on the frame path only, under the engine's render lock.
/// </summary>
internal sealed class HuePicker {
  /// <summary>
  /// How far a new hue must sit from the one it replaces, on a wheel of 1.
  ///
  /// The scene's value, and its purpose is to stop a "change" that nobody can see.
  /// It is deliberately not always satisfiable: 0.12 of the wheel is 43 degrees, and
  /// <c>Ocean</c> spans fifty in total, so only its two extremes - 170 and 220 - are
  /// that far apart. From the other six of its hues no candidate can qualify and every
  /// attempt fails. That is the intended behaviour of a tight palette rather than a bug
  /// in the threshold - see <see cref="PickHue"/> for what happens when the attempts
  /// run out.
  /// </summary>
  private const double MinHueSeparation = 0.12;

  /// <summary>How many hues to try before accepting the best of a bad set. The scene's number.</summary>
  private const int MaxHueAttempts = 50;

  /// <summary>
  /// How fast the displayed hue closes on its target, as a fraction of the remaining
  /// distance per second.
  ///
  /// The scene's transition speed defaulted to 50 on a 0-100 dial and its rate was
  /// <c>(speed / 100) * 10</c> per second, so 5. Fixed here rather than exposed:
  /// three settings is what somebody standing in a room can hold in their head, and
  /// this is the one of the four that changes the look least.
  /// </summary>
  private const double TransitionRatePerSecond = 5.0;

  private readonly Random random;

  /// <summary>
  /// The hues in play, of which the first <see cref="activeColorCount"/> are drawn.
  ///
  /// Fixed at the maximum rather than resized with the setting, so that changing the
  /// number of colours mid-set cannot allocate on the frame path and cannot leave a
  /// half-built array visible to a render. The entries past the count are stale on
  /// purpose: they are overwritten before they are ever drawn again.
  /// </summary>
  private readonly double[] targetHues = new double[LightSettings.MaxColorCount];
  private readonly double[] displayHues = new double[LightSettings.MaxColorCount];

  private int activeColorCount = 1;

  /// <summary>
  /// The number the random layout mixes into each light's rank, re-drawn whenever the
  /// colours change.
  ///
  /// Re-drawn on the change rather than per frame, which is the difference between a
  /// room whose shape changes with the music and a room full of flickering. Held even
  /// while the layout is not random, because the alternative is a draw on the frame path
  /// the first time somebody selects it.
  /// </summary>
  private uint colorRoll;

  /// <summary>Draws the first colour, from <paramref name="random"/>.</summary>
  internal HuePicker(Random random) {
    this.random = random ?? throw new ArgumentNullException(nameof(random));

    // One draw and not one per slot, which keeps a seeded engine's first colour fixed.
    // The other slots are not colours yet: they become them when somebody asks for a
    // second or third, and until then drawing for them would only move every later draw
    // along by two.
    this.targetHues[0] = this.random.Next(360) / 360.0;
    Array.Fill(this.targetHues, this.targetHues[0]);
    Array.Copy(this.targetHues, this.displayHues, this.targetHues.Length);
  }

  /// <summary>The number the random layout mixes into each light's rank.</summary>
  internal uint ColorRoll => this.colorRoll;

  /// <summary>
  /// The hue the room is showing as one colour: the first and not an average, because
  /// an average of two hues is a third colour that no light is showing.
  /// </summary>
  internal double FirstHue => this.displayHues[0];

  /// <summary>The hue shown in a colour group.</summary>
  internal double HueOf(int group) {
    return this.displayHues[group];
  }

  /// <summary>
  /// Chooses the next hue, far enough from the last one to be seen as a change.
  ///
  /// The best of the attempts rather than the last of them, which the scene did not do
  /// and which matters wherever the threshold cannot be met. <c>Ocean</c> is the palette
  /// that shows it: from six of its eight hues no candidate is 0.12 away, so all fifty
  /// attempts fail, and taking whichever one happened to be tried fiftieth can hand back
  /// a hue indistinguishable from the current one. Keeping the farthest guarantees the
  /// largest change the palette is capable of.
  ///
  /// Distance is measured around the wheel and not along the number line, which is the
  /// other departure: the scene read a hue at 0.98 as almost a full turn away from one
  /// at 0.02 rather than as its neighbour, and both of those are red.
  /// </summary>
  private double PickHue(LightPalette palette, ReadOnlySpan<double> away) {
    IReadOnlyList<int>? hues = LightPalettes.HuesOf(palette);

    double best = away.IsEmpty ? this.targetHues[0] : away[0];
    double bestDistance = -1;

    for(int attempt = 0; attempt < MaxHueAttempts; attempt++) {
      double candidate = hues is null
        ? this.random.Next(360) / 360.0
        : hues[this.random.Next(hues.Count)] / 360.0;

      // The nearest of the hues to stay away from, because a candidate is only as good
      // as its worst neighbour: one that sits comfortably opposite the first colour and
      // right on top of the second is not a third colour at all.
      double distance = double.PositiveInfinity;
      foreach(double other in away) {
        distance = Math.Min(distance, HueWheel.Separation(candidate, other));
      }

      if(distance >= MinHueSeparation) {
        return candidate;
      }

      if(distance > bestDistance) {
        best = candidate;
        bestDistance = distance;
      }
    }

    return best;
  }

  /// <summary>
  /// Chooses the whole set of hues the room is about to be in.
  ///
  /// The first is chosen against the one it replaces, which is the single-colour rule
  /// unchanged. Each one after it is chosen against the ones already picked in this same
  /// round and not against what those slots held before, because what makes two colours
  /// read as two colours is that they differ from each other now.
  /// </summary>
  internal void Pick(LightPalette palette, int count) {
    this.targetHues[0] = this.PickHue(palette, [this.targetHues[0]]);

    for(int index = 1; index < count; index++) {
      this.targetHues[index] = this.PickHue(palette, this.targetHues.AsSpan(0, index));
    }

    // Derived from the hue that was just chosen rather than drawn separately: a seeded
    // engine's colours are a fact its tests assert, and an extra draw here would move
    // every later one along for a value nothing about the colours depends on. The hue is
    // uniform over the wheel, so this is as well spread as a draw would have been, and it
    // changes exactly when the colours do - which is when the random layout reshuffles.
    this.colorRoll = (uint)(this.targetHues[0] * uint.MaxValue);
  }

  /// <summary>
  /// Brings the set of hues up to date with a changed colour count.
  ///
  /// Without this a room split from one colour into two shows one colour until the next
  /// scheduled change, which at sixteen bars is half a minute of a setting looking
  /// broken. The new groups start from the colour they are splitting out of and slide to
  /// their own, so the split is something the room does.
  /// </summary>
  internal void Split(int count, LightPalette palette) {
    if(count == this.activeColorCount) {
      return;
    }

    for(int index = this.activeColorCount; index < count; index++) {
      this.targetHues[index] = this.PickHue(palette, this.targetHues.AsSpan(0, index));
      this.displayHues[index] = this.displayHues[0];
    }

    this.activeColorCount = count;
  }

  /// <summary>Moves each displayed hue toward its target by this frame's share.</summary>
  internal void Slide(double elapsedSeconds, bool firstFrame, int count) {
    if(firstFrame) {
      // Nothing to interpolate from on the first frame. Starting at the target rather
      // than sliding to it from an arbitrary hue keeps the first colour the one that
      // was chosen.
      Array.Copy(this.targetHues, this.displayHues, this.targetHues.Length);
      return;
    }

    // Clamped, which the scene had no need to be at a steady 60 frames a second. A
    // frame that arrives late enough to make the rate exceed 1 would otherwise
    // overshoot the target and slide back, so a hiccup would read as a colour wobble.
    double rate = Math.Clamp(TransitionRatePerSecond * elapsedSeconds, 0, 1);

    for(int index = 0; index < count; index++) {
      // The short way round: a target 0.05 above a display of 0.98 is 0.07 away going
      // up through red, not 0.93 going down through everything else.
      double difference = this.targetHues[index] - this.displayHues[index];
      if(difference > 0.5) {
        difference -= 1;
      } else if(difference < -0.5) {
        difference += 1;
      }

      this.displayHues[index] = HueWheel.Wrap(this.displayHues[index] + (difference * rate));
    }
  }

  /// <summary>
  /// Which colour group a light belongs to, under the chosen layout.
  ///
  /// Everything here is a function of where the light sits on the frequency axis and of
  /// nothing else - not of its channel id, not of its position in the array it arrived
  /// in. That is what keeps the three layouts comparable: they divide the same room the
  /// same way round, and they differ only in how the divisions are handed out.
  /// </summary>
  /// <param name="at">Where the light listens, 0 to 1.</param>
  /// <param name="lights">How many lights the room has, which turns <paramref name="at"/> back into a rank.</param>
  /// <param name="count">How many colours to divide between.</param>
  /// <param name="roll">The number re-drawn at each colour change, for <see cref="LightColorLayout.Random"/>.</param>
  /// <param name="layout">How to divide them.</param>
  internal static int GroupOf(double at, int lights, int count, uint roll, LightColorLayout layout) {
    double position = Math.Clamp(at, 0, 1);

    if(count <= 1) {
      return 0;
    }

    // The rank the placement was built from, recovered rather than passed in: the engine
    // is handed a frequency per light and the placements are spread evenly over the
    // ranks, so this inverts that exactly.
    int rank = lights > 1 ? (int)Math.Round(position * (lights - 1)) : 0;

    return layout switch {
      // Equal spans of the axis rather than equal counts of lights: splitting it in two
      // puts the lower half of the spectrum in one colour and the upper half in the other
      // whatever the room's shape, while splitting by count would move the boundary every
      // time an area gained a bulb.
      LightColorLayout.Radial => Math.Clamp((int)(position * count), 0, count - 1),

      LightColorLayout.Alternating => rank % count,

      // A cheap integer hash rather than a stored assignment. Knuth's multiplicative
      // constant mixes the low bits of the rank up into the high ones, which matters at
      // two colours: without it the low bit survives into the result and "random" is
      // alternating with extra steps.
      LightColorLayout.Random => (int)((((uint)rank * 2654435761u) ^ roll) % (uint)count),

      // No default arm, deliberately: a layout added later must fail to compile here
      // rather than silently ship as whichever one the fallback happened to be.
      _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, "No grouping for this layout."),
    };
  }
}
