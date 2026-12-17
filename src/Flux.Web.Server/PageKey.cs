using Microsoft.Extensions.Logging;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Flux.Web.Server;

/// <summary>
/// The secret a device other than this PC presents to be served the page and its socket.
///
/// Persistent rather than minted per launch, so a phone's bookmark and its cookie keep
/// working across restarts: a key that changed every time Flux started would send everyone
/// back to the QR code before every set. "Forget phones" is the way to end that trust, and
/// it is the only one. The key lives beside the other settings, in the folder the dev
/// edition already keeps apart, and is written as a whole file and moved into place, so a
/// crash mid-write leaves the old key rather than half of a new one.
///
/// Created on first need rather than at install, which keeps a loopback-only machine from
/// ever writing one.
/// </summary>
public sealed class PageKey {
  private const string FileName = "page-key";
  private const int KeyBytes = 32;

  private readonly string directory;
  private readonly ILogger<PageKey> log;
  private readonly object gate = new();
  private string? current;
  private int generation;

  public PageKey(string directory, ILogger<PageKey> log) {
    ArgumentException.ThrowIfNullOrWhiteSpace(directory);
    ArgumentNullException.ThrowIfNull(log);

    this.directory = directory;
    this.log = log;
  }

  private string Path => System.IO.Path.Combine(this.directory, FileName);

  /// <summary>The key as stored, made and stored first if there is none.</summary>
  public string Current {
    get {
      lock(this.gate) {
        return this.current ??= this.LoadOrCreate();
      }
    }
  }

  /// <summary>
  /// Counts the keys that have been replaced. A connection that was let in under an older
  /// number held a key that has since been forgotten, however late it finished arriving.
  /// </summary>
  public int Generation => Volatile.Read(ref this.generation);

  /// <summary>Whether a presented value is the key, compared without stopping at the first difference.</summary>
  public bool Matches(string? candidate) {
    if(string.IsNullOrEmpty(candidate)) {
      return false;
    }

    return CryptographicOperations.FixedTimeEquals(
      Encoding.UTF8.GetBytes(candidate),
      Encoding.UTF8.GetBytes(this.Current));
  }

  /// <summary>
  /// Replaces the key, so every device that held the old one is refused from now on.
  /// The old key stays in force when the new one cannot be stored, because a key that
  /// only exists in memory would come back as the old one at the next launch.
  /// </summary>
  /// <exception cref="IOException">The new key could not be written.</exception>
  public string Rotate() {
    lock(this.gate) {
      string fresh = NewKey();
      this.Store(fresh);
      this.current = fresh;
      Interlocked.Increment(ref this.generation);
      return fresh;
    }
  }

  private static string NewKey() {
    return Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(KeyBytes));
  }

  private static bool IsWellFormed(string text) {
    return text.Length == Base64Url.GetEncodedLength(KeyBytes) && Base64Url.IsValid(text);
  }

  private string LoadOrCreate() {
    try {
      if(File.Exists(this.Path) && File.ReadAllText(this.Path).Trim() is { } stored && IsWellFormed(stored)) {
        return stored;
      }
    } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
      // Replaced below: a key nobody can read is one nobody can present either.
      this.log.LogWarning(e, "The page key at {Path} could not be read. Making a new one.", this.Path);
    }

    string fresh = NewKey();
    try {
      this.Store(fresh);
    } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
      // Kept for this run: the phones that scan the code now can use it, and the cost of
      // not storing it is one more scan after the next launch.
      this.log.LogWarning(e, "The page key could not be remembered in {Path}.", this.Path);
    }

    return fresh;
  }

  private void Store(string key) {
    Directory.CreateDirectory(this.directory);

    string temporary = this.Path + ".tmp";
    File.WriteAllText(temporary, key);
    File.Move(temporary, this.Path, overwrite: true);
  }
}
