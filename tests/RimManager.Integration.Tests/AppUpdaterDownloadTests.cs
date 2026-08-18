using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using RimManager.Integrations.Updates;
using Xunit;

namespace RimManager.Integration.Tests;

/// <summary>
/// The installer download, verified. With the auto-install preference on, the file this
/// method returns is executed silently, so "the download completed" is not enough: the
/// bytes must be the ones the release published, and a download that fails verification
/// must leave nothing behind that a later run could mistake for an installer.
/// <para>
/// Local I/O only — the transport is a stub handler, so this runs on CI.
/// </para>
/// </summary>
public sealed class AppUpdaterDownloadTests
{
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("MZ this is an installer");

    private static string PayloadSha256 => Convert.ToHexString(SHA256.HashData(Payload)).ToLowerInvariant();

    private const string Url = "https://github.com/o/r/releases/download/v1/RimManager-Setup-9.exe";
    private const string FileName = "RimManager-Setup-9.exe";

    private sealed class StubHandler(byte[] body, HttpStatusCode status = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }

    /// <summary>Temp files this download could have left, by the name it builds them from.</summary>
    private static string[] Residue() =>
        Directory.GetFiles(Path.GetTempPath(), "RimManager-Setup-9-*.exe");

    private static (AppUpdater Updater, StubHandler Handler) Build(byte[]? body = null)
    {
        var handler = new StubHandler(body ?? Payload);
        return (new AppUpdater(new HttpClient(handler)), handler);
    }

    [Fact]
    public async Task A_verified_download_returns_the_file()
    {
        foreach (var stale in Residue()) File.Delete(stale);
        var (updater, _) = Build();

        var path = await updater.DownloadAsync(Url, FileName, Payload.Length, PayloadSha256);

        try
        {
            File.ReadAllBytes(path).Should().Equal(Payload);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_truncated_download_is_refused_and_leaves_nothing_behind()
    {
        foreach (var stale in Residue()) File.Delete(stale);
        var (updater, _) = Build(Payload[..5]);

        var act = () => updater.DownloadAsync(Url, FileName, Payload.Length, PayloadSha256);

        await act.Should().ThrowAsync<InvalidDataException>(
            "a short read that completes cleanly is exactly the corruption the size check exists for");
        Residue().Should().BeEmpty("a partial installer must never survive to be run later");
    }

    [Fact]
    public async Task Bytes_that_do_not_match_the_published_hash_are_refused()
    {
        foreach (var stale in Residue()) File.Delete(stale);
        var other = Encoding.UTF8.GetBytes("MZ something else entirely");
        var (updater, _) = Build(other);

        var act = () => updater.DownloadAsync(Url, FileName, other.Length, PayloadSha256);

        await act.Should().ThrowAsync<InvalidDataException>();
        Residue().Should().BeEmpty();
    }

    [Fact]
    public async Task A_release_with_no_published_hash_still_downloads_on_the_size_check()
    {
        foreach (var stale in Residue()) File.Delete(stale);
        var (updater, _) = Build();

        var path = await updater.DownloadAsync(Url, FileName, Payload.Length, expectedSha256: null);

        try
        {
            File.Exists(path).Should().BeTrue(
                "releases up to beta.3 publish no sums file and must remain updatable");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task An_untrusted_url_is_refused_before_a_single_byte_is_fetched()
    {
        var (updater, handler) = Build();

        var act = () => updater.DownloadAsync(
            "https://github.com.attacker.test/x.exe", FileName, Payload.Length, PayloadSha256);

        await act.Should().ThrowAsync<InvalidOperationException>();
        handler.Requests.Should().Be(0, "the URL is checked before the request, not after");
    }
}
