using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Flux.Web.Server.Tests;

public sealed class PageKeyTests: IDisposable {
  private readonly string directory = Path.Combine(Path.GetTempPath(), "flux-key-" + Guid.NewGuid().ToString("N"));

  public void Dispose() {
    if(Directory.Exists(this.directory)) {
      Directory.Delete(this.directory, recursive: true);
    }
  }

  [Fact]
  public void MakesAKeyOfThirtyTwoRandomBytesInUrlSafeText() {
    string key = this.Open().Current;

    Assert.Equal(43, key.Length);
    Assert.Matches("^[A-Za-z0-9_-]{43}$", key);
    Assert.NotEqual(key, new PageKey(Path.Combine(this.directory, "other"), NullLogger<PageKey>.Instance).Current);
  }

  [Fact]
  public void KeepsTheSameKeyWhenFluxIsStartedAgain() {
    string first = this.Open().Current;

    Assert.Equal(first, this.Open().Current);
  }

  [Fact]
  public void WritesNothingUntilTheKeyIsNeeded() {
    this.Open();

    Assert.False(Directory.Exists(this.directory));
  }

  [Fact]
  public void ReplacesAFileThatIsNotAKey() {
    Directory.CreateDirectory(this.directory);
    File.WriteAllText(Path.Combine(this.directory, "page-key"), "hand edited");

    string key = this.Open().Current;

    Assert.Matches("^[A-Za-z0-9_-]{43}$", key);
    Assert.Equal(key, this.Open().Current);
  }

  [Fact]
  public void RotatingStoresANewKeyThatSurvivesAReload() {
    PageKey store = this.Open();
    string old = store.Current;

    string fresh = store.Rotate();

    Assert.NotEqual(old, fresh);
    Assert.Equal(fresh, store.Current);
    Assert.Equal(fresh, this.Open().Current);
    Assert.False(File.Exists(Path.Combine(this.directory, "page-key.tmp")));
  }

  [Fact]
  public void MatchesOnlyTheCurrentKey() {
    PageKey store = this.Open();
    string old = store.Current;

    Assert.True(store.Matches(old));
    Assert.False(store.Matches(null));
    Assert.False(store.Matches(string.Empty));
    Assert.False(store.Matches(old[..^1]));

    store.Rotate();
    Assert.False(store.Matches(old));
  }

  /// <summary>A key that only lived in memory would come back as the old one at the next launch.</summary>
  [Fact]
  public void KeepsTheOldKeyWhenTheNewOneCannotBeStored() {
    PageKey store = this.Open();
    string old = store.Current;

    File.Delete(Path.Combine(this.directory, "page-key"));
    Directory.CreateDirectory(Path.Combine(this.directory, "page-key"));

    Assert.ThrowsAny<Exception>(() => store.Rotate());
    Assert.Equal(old, store.Current);
  }

  private PageKey Open() {
    return new PageKey(this.directory, NullLogger<PageKey>.Instance);
  }
}
