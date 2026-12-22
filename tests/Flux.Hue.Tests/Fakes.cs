namespace Flux.Hue.Tests;

/// <summary>
/// A bridge that does whatever a test needs, including the two things a real one
/// cannot be asked to do on demand: refuse to register because nobody has pressed a
/// button yet, and then stop refusing.
/// </summary>
internal sealed class FakeHueBridgeClient: IHueBridgeClient {
  private TaskCompletionSource? _pressed;

  /// <summary>What discovery answers with.</summary>
  public List<HueBridge> Bridges { get; set; } = [];

  /// <summary>What the bridge reports when asked for its areas.</summary>
  public List<HueArea> Areas { get; set; } = [];

  /// <summary>
  /// Answers to successive pairing attempts. A null is "the link button has not been
  /// pressed"; running out means it never is.
  /// </summary>
  public Queue<HueCredentials?> PairAnswers { get; } = new Queue<HueCredentials?>();

  public Exception? DiscoverThrows { get; set; }

  /// <summary>Hands out the answer to a search, for one that arrives when the test says so.</summary>
  public Func<Task<IReadOnlyList<HueBridge>>>? DiscoverAnswer { get; set; }

  public Exception? AreasThrows { get; set; }

  /// <summary>A question that is never answered, which is what a bridge that lost its network does.</summary>
  public bool AreasHang { get; set; }

  /// <summary>The only address the bridge answers at, or null for whichever is asked: one that has moved.</summary>
  public string? LivesAt { get; set; }

  /// <summary>Hands out the answer to the coming reads, for one that arrives when the test says so.</summary>
  public Func<Task<IReadOnlyList<HueArea>>>? AreasAnswer { get; set; }

  /// <summary>Runs inside every read of the areas, for what happens while the bridge is being asked.</summary>
  public Action? AreasAsked { get; set; }

  /// <summary>Answers for the coming reads, one each, before <see cref="Areas"/> applies again.</summary>
  public System.Collections.Concurrent.ConcurrentQueue<List<HueArea>> NextAreas { get; } = new();

  public int PairAttempts { get; private set; }

  public int DiscoverCalls { get; private set; }

  public int AreaCalls { get; private set; }

  public Task<IReadOnlyList<HueBridge>> DiscoverAsync(TimeSpan timeout, CancellationToken cancellationToken) {
    DiscoverCalls++;

    if(DiscoverAnswer is { } answer) {
      return answer();
    }

    return DiscoverThrows is not null
      ? Task.FromException<IReadOnlyList<HueBridge>>(DiscoverThrows)
      : Task.FromResult<IReadOnlyList<HueBridge>>([.. Bridges]);
  }

  /// <summary>
  /// Holds the next attempt open until <see cref="ReleaseTheLinkButton"/>, so a test can
  /// decide the exact moment somebody presses it. The counter is raised before the wait,
  /// so a test can tell that an attempt is in flight.
  /// </summary>
  public void HoldTheLinkButton() {
    _pressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  }

  public void ReleaseTheLinkButton() {
    _pressed?.TrySetResult();
  }

  public async Task<HueCredentials?> TryPairAsync(HueBridge bridge, CancellationToken cancellationToken) {
    PairAttempts++;

    if(_pressed is { } pressed) {
      await pressed.Task.ConfigureAwait(false);
    }

    return PairAnswers.Count > 0 ? PairAnswers.Dequeue() : null;
  }

  /// <summary>What answers at an address, for the remembered address tried around discovery.</summary>
  public Dictionary<string, HueBridge> AtAddress { get; } = [];

  public int DescribeCalls { get; private set; }

  /// <summary>
  /// A bridge that answers at an address only from the given call on, counted across
  /// all addresses: an address that was not reachable yet the first time it was asked.
  /// </summary>
  public Dictionary<string, (int FromCall, HueBridge Bridge)> AnswersFromDescribeCall { get; } = [];

  public Task<HueBridge?> TryDescribeAsync(string address, CancellationToken cancellationToken) {
    DescribeCalls++;

    if(AnswersFromDescribeCall.TryGetValue(address, out (int FromCall, HueBridge Bridge) late)) {
      return Task.FromResult<HueBridge?>(DescribeCalls >= late.FromCall ? late.Bridge : null);
    }

    return Task.FromResult(AtAddress.GetValueOrDefault(address));
  }

  public Task<IReadOnlyList<HueArea>> GetAreasAsync(HueBridge bridge, HueCredentials credentials, CancellationToken cancellationToken) {
    AreaCalls++;
    AreasAsked?.Invoke();

    if(LivesAt is { } home && bridge.Address != home) {
      return Task.FromException<IReadOnlyList<HueArea>>(new HueBridgeException("Nothing answered there."));
    }

    if(AreasAnswer is { } answer) {
      return answer();
    }

    if(AreasHang) {
      // Deliberately ignores the token, exactly as the real one does.
      return new TaskCompletionSource<IReadOnlyList<HueArea>>().Task;
    }

    if(NextAreas.TryDequeue(out List<HueArea>? next)) {
      return Task.FromResult<IReadOnlyList<HueArea>>([.. next]);
    }

    return AreasThrows is not null
      ? Task.FromException<IReadOnlyList<HueArea>>(AreasThrows)
      : Task.FromResult<IReadOnlyList<HueArea>>([.. Areas]);
  }
}

/// <summary>The credential store without the encryption or the disk.</summary>
internal sealed class InMemoryCredentialStore: ICredentialStore {
  public HueCredentials? Stored { get; set; }

  public HueCredentials? Load() => Stored;

  public void Save(HueCredentials credentials) => Stored = credentials;

  public void Clear() => Stored = null;
}

/// <summary>The settings store without the disk.</summary>
internal sealed class InMemorySettingsStore: IHueSettingsStore {
  public HueSettings Stored { get; set; } = HueSettings.Empty;

  /// <summary>A disk that is full, or a file another program holds.</summary>
  public Exception? SaveThrows { get; set; }

  public HueSettings Load() => Stored;

  public void Save(HueSettings settings) => Stored = SaveThrows is null ? settings : throw SaveThrows;
}
