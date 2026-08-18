using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using RimManager.App.Services;
using RimManager.Core.Abstractions;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// The update check must tell the truth about its own failure. It did not: every
/// exception became <c>null</c>, which is also the value for "up to date", so
/// Help ▸ Check for updates answered a dead connection with the positive verdict
/// "You are up to date" — a check that never happened, reported as one that passed.
/// </summary>
public sealed class AppUpdateServiceTests
{
    private sealed class StubFetcher(Func<string, string> responder) : IHttpFetcher
    {
        public int Calls { get; private set; }

        public Task<string> GetStringAsync(string url, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(responder(url));
        }

        public Task<string> PostFormAsync(
            string url, IReadOnlyDictionary<string, string> form, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<byte[]> GetBytesAsync(string url, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private static string ReleasesJson(string tag, bool prerelease = true) => $$"""
        [{
          "tag_name": "{{tag}}",
          "name": "RimManager {{tag}}",
          "prerelease": {{(prerelease ? "true" : "false")}},
          "draft": false,
          "html_url": "https://github.com/SalehBusbait/RimManager/releases/tag/{{tag}}",
          "assets": [
            { "name": "RimManager-Setup-9.9.9.exe",
              "browser_download_url": "https://github.com/x/RimManager-Setup-9.9.9.exe",
              "size": 12345 }
          ]
        }]
        """;

    [Fact]
    public async Task A_check_that_could_not_reach_github_reports_failure_not_up_to_date()
    {
        var service = new AppUpdateService(
            new StubFetcher(_ => throw new HttpFetchException("https://api.github.com", 503, "down")),
            currentVersion: "1.0.0-beta.3");

        var check = await service.CheckAsync();

        check.Failed.Should().BeTrue(
            "an unreachable API is not evidence that the running version is current");
        check.Advice.Should().BeNull();
    }

    [Fact]
    public async Task A_newer_release_is_reported_as_available()
    {
        var service = new AppUpdateService(
            new StubFetcher(_ => ReleasesJson("v9.9.9", prerelease: false)),
            currentVersion: "1.0.0-beta.3");

        var check = await service.CheckAsync();

        check.Failed.Should().BeFalse();
        check.Advice!.Version.Should().Be("9.9.9");
    }

    [Fact]
    public async Task Nothing_newer_is_reported_as_up_to_date()
    {
        var service = new AppUpdateService(
            new StubFetcher(_ => ReleasesJson("v0.0.1", prerelease: false)),
            currentVersion: "1.0.0-beta.3");

        var check = await service.CheckAsync();

        check.Failed.Should().BeFalse("the check completed; it simply found nothing newer");
        check.Advice.Should().BeNull();
    }

    /// <summary>
    /// A response the parser cannot make sense of is a failed check, not an up-to-date
    /// verdict — the same distinction, one layer down.
    /// </summary>
    [Fact]
    public async Task A_response_that_is_not_releases_json_reports_failure()
    {
        var service = new AppUpdateService(
            new StubFetcher(_ => "<html>502 Bad Gateway</html>"),
            currentVersion: "1.0.0-beta.3");

        (await service.CheckAsync()).Failed.Should().BeTrue();
    }
}
