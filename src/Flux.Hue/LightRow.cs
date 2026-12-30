namespace Flux.Hue;

/// <summary>
/// Each light's place from left to right, so lights chosen by it are spread over the room
/// however the bridge lists them. Lights that share a spot keep the order they came in.
/// </summary>
internal sealed class LightRow {
  private double[] across = [];
  private int[] places = [];

  internal int Count => this.places.Length;

  internal int PlaceOf(int light) {
    return this.places[light];
  }

  /// <summary>Works the row out again when the lights are not where they were, and answers whether it did.</summary>
  internal bool Resize(ReadOnlySpan<LightPlacement> lights) {
    bool same = lights.Length == this.across.Length;
    for(int index = 0; same && index < lights.Length; index++) {
      same = lights[index].Position.X.Equals(this.across[index]);
    }

    if(same) {
      return false;
    }

    this.across = new double[lights.Length];
    this.places = new int[lights.Length];
    for(int index = 0; index < lights.Length; index++) {
      this.across[index] = lights[index].Position.X;
    }

    int place = 0;
    foreach(int light in Enumerable.Range(0, lights.Length).OrderBy(index => this.across[index])) {
      this.places[light] = place++;
    }

    return true;
  }
}
