using FluentAssertions;
using RimManager.Core.Github;
using Xunit;

namespace RimManager.Core.Tests.Github;

/// <summary>
/// What the app demands of a release asset before it will run one. The installer is
/// fetched and — with auto-install on — executed with no user interaction, so the two
/// checks that can be made without a signing certificate are made here.
/// </summary>
public sealed class ReleaseDownloadPolicyTests
{
    [Theory]
    [InlineData("https://github.com/SalehBusbait/RimManager/releases/download/v1/x.exe")]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/x")]
    [InlineData("https://GITHUB.COM/owner/repo/releases/download/v1/x.exe")]
    public void GitHub_download_urls_over_tls_are_trusted(string url) =>
        ReleaseDownloadPolicy.IsTrustedDownloadUrl(url).Should().BeTrue();

    [Theory]
    [InlineData("http://github.com/owner/repo/releases/download/v1/x.exe")]   // plaintext
    [InlineData("https://github.com.attacker.test/x.exe")]                    // suffix trick
    [InlineData("https://notgithub.com/x.exe")]
    [InlineData("https://example.test/x.exe")]
    [InlineData("file:///C:/Windows/Temp/x.exe")]
    [InlineData("not a url")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_else_is_refused(string? url) =>
        ReleaseDownloadPolicy.IsTrustedDownloadUrl(url).Should().BeFalse(
            "the installer is executed silently, so the URL it came from is part of the trust chain");

    [Fact]
    public void A_sums_file_yields_the_hash_for_a_named_asset()
    {
        const string text = """
            9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08  RimManager-linux-x64.tar.gz
            2c26b46b68ffc68ff99b453c1d30413413422d706483bfa0f98a5e886266e7ae *RimManager-Setup-1.0.0-beta.4.exe
            """;

        ReleaseDownloadPolicy.Sha256For(text, "RimManager-Setup-1.0.0-beta.4.exe")
            .Should().Be("2c26b46b68ffc68ff99b453c1d30413413422d706483bfa0f98a5e886266e7ae",
                "binary-mode lines (' *name') are what sha256sum writes for executables");

        ReleaseDownloadPolicy.Sha256For(text, "RimManager-linux-x64.tar.gz")
            .Should().Be("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08");
    }

    [Fact]
    public void An_asset_the_sums_file_does_not_mention_has_no_hash() =>
        ReleaseDownloadPolicy.Sha256For("abc  other.exe", "RimManager-Setup.exe")
            .Should().BeNull();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a checksums file at all")]
    [InlineData("zzzz  RimManager-Setup.exe")]          // not hex
    [InlineData("2c26b46b  RimManager-Setup.exe")]      // too short for sha256
    public void Junk_never_yields_a_hash_and_never_throws(string text) =>
        ReleaseDownloadPolicy.Sha256For(text, "RimManager-Setup.exe").Should().BeNull(
            "a malformed sums file must degrade to 'no hash published', not crash the update");

    [Fact]
    public void Hash_comparison_ignores_case_and_surrounding_space() =>
        ReleaseDownloadPolicy.HashesMatch(
                " 2C26B46B68FFC68FF99B453C1D30413413422D706483BFA0F98A5E886266E7AE ",
                "2c26b46b68ffc68ff99b453c1d30413413422d706483bfa0f98a5e886266e7ae")
            .Should().BeTrue();

    [Theory]
    [InlineData("2c26b46b68ffc68ff99b453c1d30413413422d706483bfa0f98a5e886266e7ae", "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08")]
    [InlineData(null, "2c26b46b68ffc68ff99b453c1d30413413422d706483bfa0f98a5e886266e7ae")]
    [InlineData("2c26b46b68ffc68ff99b453c1d30413413422d706483bfa0f98a5e886266e7ae", null)]
    public void A_missing_or_different_hash_never_matches(string? a, string? b) =>
        ReleaseDownloadPolicy.HashesMatch(a, b).Should().BeFalse();
}
