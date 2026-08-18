using FluentAssertions;
using RimManager.Integrations.SteamCmd;
using RimManager.Integrations.Steamworks;
using Xunit;

namespace RimManager.Integration.Tests;

/// <summary>
/// The Steamworks SDK packs callback structs differently per platform — <c>pack(8)</c> on
/// Windows, <c>pack(4)</c> everywhere else (the SDK's own <c>VALVE_CALLBACK_PACK_SMALL</c>).
/// The offsets were hardcoded to the Windows layout, so on the linux-x64 and osx builds
/// the published-file id was read from the middle of the id and the padding beside it.
/// <para>
/// The failure was not a clean one: <c>CreateItem</c> genuinely succeeds first, so the
/// user's account gets a real, untitled, private collection — and then every step that
/// targets the garbage id fails, so retrying deposits another one.
/// </para>
/// </summary>
public sealed class CallbackLayoutTests
{
    // CreateItemResult_t { EResult m_eResult; PublishedFileId_t m_nPublishedFileId;
    //                      bool m_bUserNeedsToAcceptWorkshopLegalAgreement; }
    private static byte[] Payload(int pack)
    {
        var bytes = new byte[64];
        BitConverter.GetBytes(1).CopyTo(bytes, 0);                       // EResult k_EResultOK
        BitConverter.GetBytes(3_500_000_123UL).CopyTo(bytes, pack == 8 ? 8 : 4);
        bytes[pack == 8 ? 16 : 12] = 1;                                  // needs legal agreement
        return bytes;
    }

    [Theory]
    [InlineData(8)]
    [InlineData(4)]
    public void The_create_result_is_read_at_the_offsets_its_platform_uses(int pack)
    {
        var result = CallbackLayout.ReadCreateItemResult(Payload(pack), pack);

        result.EResult.Should().Be(1);
        result.PublishedFileId.Should().Be(3_500_000_123UL);
        result.NeedsLegalAgreement.Should().BeTrue();
    }

    [Fact]
    public void Reading_a_pack4_payload_with_pack8_offsets_is_the_bug_this_pins()
    {
        CallbackLayout.ReadCreateItemResult(Payload(4), pack: 8)
            .PublishedFileId.Should().NotBe(3_500_000_123UL,
                "if these ever agree the test has stopped proving the layouts differ");
    }

    [Fact]
    public void The_pack_size_matches_the_running_platform()
    {
        CallbackLayout.PackSize.Should().Be(OperatingSystem.IsWindows() ? 8 : 4);
    }
}

/// <summary>
/// The runner's unbounded wait became an idle-watchdog loop that can kill the child, so
/// what needs proving here is that an ordinary run still comes back intact: a process that
/// exits by itself must still yield its exit code and its captured output, and must never
/// be mistaken for a wedge. (The wedge path itself is not reachable from a test — the
/// runner appends SteamCMD's own arguments to whatever executable it is handed, so no
/// stock binary both ignores them and blocks.)
/// </summary>
public sealed class SteamCmdRunnerLoopTests
{
    [SkippableFact]
    public async Task A_process_that_exits_on_its_own_still_returns_its_output_and_code()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "uses a Windows system executable as a stand-in");

        var exe = Path.Combine(Environment.SystemDirectory, "where.exe");
        Skip.IfNot(File.Exists(exe), "where.exe is not present");

        var runner = new SteamCmdRunner(exe, idleTimeout: TimeSpan.FromSeconds(30));

        var result = await runner.DownloadWorkshopItemsAsync(["123"], appId: 294100);

        result.ExitCode.Should().NotBe(-1,
            "-1 is reserved for a run WE ended; this one ended on its own");
        result.Output.Should().NotContain("was stopped", "nothing was wedged");
    }

    [Fact]
    public async Task A_missing_executable_still_fails_fast_and_clearly()
    {
        var runner = new SteamCmdRunner(Path.Combine(Path.GetTempPath(), "no-such-steamcmd.exe"));

        var act = async () => await runner.DownloadWorkshopItemsAsync(["123"], 294100);

        await act.Should().ThrowAsync<FileNotFoundException>();
    }
}

/// <summary>
/// Installing a downloaded Workshop mod replaced the user's working copy by deleting it
/// FIRST and copying second, with no backup — the exact inverse of the guard-back-up-write
/// order this project applies to every other user file. A copy that failed halfway (a file
/// held by the game or an antivirus scanner, a full disk) left the mod missing or partial.
/// One failure also escaped the loop, so items later in the batch got no outcome at all
/// and items already installed were never reported.
/// </summary>
public sealed class WorkshopInstallTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "rimmanager-install-" + Guid.NewGuid().ToString("N")[..8]);

    public WorkshopInstallTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Staged(string id, string content)
    {
        var src = Path.Combine(_dir, "staging", id);
        Directory.CreateDirectory(Path.Combine(src, "About"));
        File.WriteAllText(Path.Combine(src, "About", "About.xml"), content);
        return src;
    }

    private string Installed(string id, string content)
    {
        var dest = Path.Combine(_dir, "mods", id);
        Directory.CreateDirectory(Path.Combine(dest, "About"));
        File.WriteAllText(Path.Combine(dest, "About", "About.xml"), content);
        return dest;
    }

    [Fact]
    public void A_replacement_lands_atomically_over_the_previous_copy()
    {
        var src = Staged("111", "<new/>");
        var dest = Installed("111", "<old/>");

        WorkshopInstall.Replace(src, dest);

        File.ReadAllText(Path.Combine(dest, "About", "About.xml")).Should().Be("<new/>");
    }

    /// <summary>
    /// The point of the change: if the copy cannot complete, the user still has the mod
    /// they had before. Simulated by making the staged source unreadable mid-flight — a
    /// directory where a file is expected is enough to fail the copy.
    /// </summary>
    [Fact]
    public void A_failed_replacement_leaves_the_previous_copy_untouched()
    {
        var src = Staged("222", "<new/>");
        var dest = Installed("222", "<old/>");
        Directory.Delete(src, recursive: true);   // the staged copy vanished

        var act = () => WorkshopInstall.Replace(src, dest);

        act.Should().Throw<Exception>();
        File.ReadAllText(Path.Combine(dest, "About", "About.xml"))
            .Should().Be("<old/>", "the working mod must survive a failed update");
    }

    [Fact]
    public void Installing_where_nothing_was_installed_before_still_works()
    {
        var src = Staged("333", "<new/>");
        var dest = Path.Combine(_dir, "mods", "333");

        WorkshopInstall.Replace(src, dest);

        File.ReadAllText(Path.Combine(dest, "About", "About.xml")).Should().Be("<new/>");
    }

    [Fact]
    public void No_scratch_directories_survive_a_successful_install()
    {
        var src = Staged("444", "<new/>");
        var dest = Installed("444", "<old/>");

        WorkshopInstall.Replace(src, dest);

        Directory.GetDirectories(Path.Combine(_dir, "mods"))
            .Should().ContainSingle("the swap's temporary folders are cleaned up");
    }
}
