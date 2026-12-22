using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Xunit;

namespace Flux.Hue.Tests;

/// <summary>The one part of the client that can be held against something other than a bridge.</summary>
public class HueApiBridgeClientTests {
  /// <summary>A router or a NAS that was given the address the bridge had.</summary>
  [Fact]
  public async Task AWebPageAtTheRememberedAddressIsNotABridge() {
    CancellationToken token = TestContext.Current.CancellationToken;
    using RSA key = RSA.Create(2048);
    using X509Certificate2 signed = new CertificateRequest("CN=router", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
      .CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));

    // Windows serves TLS only with a key it has loaded from a file.
    using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(signed.Export(X509ContentType.Pfx), null);
    using TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    Task serving = ServePageAsync(listener, certificate, token);

    HueApiBridgeClient client = new HueApiBridgeClient(Options.Create(new HueOptions()), NullLogger<HueApiBridgeClient>.Instance);
    HueBridge? found = await client.TryDescribeAsync($"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", token);

    Assert.Null(found);

    // It was asked and it answered, or the test above would pass on a listener nobody reached.
    await serving.WaitAsync(TimeSpan.FromSeconds(5), token);
  }

  private static async Task ServePageAsync(TcpListener listener, X509Certificate2 certificate, CancellationToken token) {
    const string Page = "<!doctype html><title>Router</title>";
    using TcpClient visitor = await listener.AcceptTcpClientAsync(token);
    await using SslStream secured = new SslStream(visitor.GetStream());
    await secured.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token);
    _ = await secured.ReadAsync(new byte[4096], token);
    await secured.WriteAsync(
      Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {Page.Length}\r\nConnection: close\r\n\r\n{Page}"),
      token);
  }
}
