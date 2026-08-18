namespace RimManager.Core.Github;

/// <summary>
/// What a release asset must satisfy before the app will fetch it and — with the
/// auto-install preference on — run it with no user interaction.
/// <para>
/// <b>What this is and is not.</b> The published checksum is an <b>integrity</b> check,
/// not an <b>authenticity</b> one: it is served from the same release, over the same
/// connection, as the installer it describes, so anyone able to rewrite the asset could
/// rewrite the sums file beside it. What it does catch is the failure that actually
/// happens — a truncated or corrupted download completing as if it were whole, and an
/// asset that is not the file the release meant to publish. Authenticity needs an
/// Authenticode signature, which this project does not have (README tells users to expect
/// the SmartScreen warning); if signing ever ships, verify it HERE and treat the hash as
/// the second line rather than the first.
/// </para>
/// <para>
/// The URL check earns its place independently: <c>browser_download_url</c> arrives as a
/// string in an API response, and the one thing that must never follow from a surprising
/// value there is a silent execution of something fetched from an arbitrary host.
/// </para>
/// </summary>
public static class ReleaseDownloadPolicy
{
    /// <summary>
    /// Registrable domains GitHub serves releases from. <c>github.com</c> issues the
    /// redirect; the bytes come from <c>objects.githubusercontent.com</c> (and, since the
    /// 2024 rollout, <c>release-assets.githubusercontent.com</c>) — so the check is on the
    /// domain and its subdomains, never a prefix.
    /// </summary>
    private static readonly string[] TrustedDomains = ["github.com", "githubusercontent.com"];

    /// <summary>
    /// True when <paramref name="url"/> is an absolute HTTPS URL on a GitHub domain.
    /// Matching is exact-or-subdomain: <c>github.com.example.test</c> is not GitHub, and a
    /// plaintext <c>http://</c> URL is refused outright rather than silently upgraded.
    /// </summary>
    public static bool IsTrustedDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        return TrustedDomains.Any(domain =>
            string.Equals(uri.Host, domain, StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith('.' + domain, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The SHA-256 recorded for <paramref name="assetName"/> in a <c>sha256sum</c>-format
    /// file, or null when the file does not mention it. Accepts both the text
    /// (<c>hash  name</c>) and binary (<c>hash *name</c>) forms, since the release
    /// workflow's <c>sha256sum</c> writes the binary form for executables.
    /// </summary>
    /// <remarks>
    /// Tolerant by design, in the manner of every other parser in Core: junk yields "no
    /// hash published", which downgrades to the size check, rather than throwing into an
    /// update path whose whole job is to be unobtrusive.
    /// </remarks>
    public static string? Sha256For(string? sumsFile, string? assetName)
    {
        if (string.IsNullOrWhiteSpace(sumsFile) || string.IsNullOrWhiteSpace(assetName))
            return null;

        foreach (var raw in sumsFile.Split('\n'))
        {
            var line = raw.Trim();

            var space = line.IndexOf(' ');
            if (space < 0) continue;

            var hash = line[..space];
            if (!IsSha256Hex(hash)) continue;

            // Both forms leave the separator on the front of the remainder: the text form
            // a second space, the binary form an asterisk.
            var name = line[(space + 1)..].TrimStart(' ', '*');
            if (string.Equals(name, assetName, StringComparison.Ordinal))
                return hash.ToLowerInvariant();
        }

        return null;
    }

    /// <summary>
    /// True when both hashes are present and equal, compared case-insensitively — the
    /// tool that wrote the file and the runtime that computed the digest disagree about
    /// case, and neither is wrong. A missing hash on either side is never a match: "we
    /// could not check" must not read as "it checked out".
    /// </summary>
    public static bool HashesMatch(string? expected, string? actual) =>
        !string.IsNullOrWhiteSpace(expected)
        && !string.IsNullOrWhiteSpace(actual)
        && string.Equals(expected.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool IsSha256Hex(string text) =>
        text.Length == 64 && text.All(char.IsAsciiHexDigit);
}
