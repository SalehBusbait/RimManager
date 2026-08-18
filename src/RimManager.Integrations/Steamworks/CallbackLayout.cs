namespace RimManager.Integrations.Steamworks;

/// <summary>The fields of <c>CreateItemResult_t</c> we act on.</summary>
public readonly record struct CreateItemResult(int EResult, ulong PublishedFileId, bool NeedsLegalAgreement);

/// <summary>
/// Where a Steamworks callback struct's fields actually sit in the bytes the client hands
/// back — which is <b>not the same on every platform</b>.
/// <para>
/// The SDK packs callback structs with <c>#pragma pack(8)</c> on Windows and
/// <c>pack(4)</c> on Linux and macOS (its own <c>VALVE_CALLBACK_PACK_SMALL</c>; it is why
/// Steamworks.NET carries a <c>Packsize</c> constant rather than a single layout). Since
/// this app binds the flat API by hand, nothing computes the offsets for us and hardcoding
/// one platform's is a silent, data-dependent misread on the other three RIDs we ship.
/// </para>
/// <para>
/// The specific cost, because it is not a clean failure: <c>CreateItem</c> succeeds before
/// anything is misread, so the user's Workshop account really does gain an untitled,
/// private collection. Only the steps that follow — naming it, making it visible, adding
/// members — target the garbage id and fail. Every retry leaves another stray behind.
/// </para>
/// </summary>
public static class CallbackLayout
{
    /// <summary>The SDK's pack size for this platform.</summary>
    public static int PackSize => OperatingSystem.IsWindows() ? 8 : 4;

    /// <summary>
    /// Reads <c>CreateItemResult_t { EResult; PublishedFileId_t; bool; }</c>.
    /// <para>
    /// With <c>pack(8)</c> the 4-byte EResult is followed by four bytes of padding so the
    /// 8-byte id can start on an 8-byte boundary; with <c>pack(4)</c> there is no padding
    /// and every field shifts down by four.
    /// </para>
    /// </summary>
    public static CreateItemResult ReadCreateItemResult(ReadOnlySpan<byte> payload, int pack)
    {
        var idOffset = pack >= 8 ? 8 : 4;
        var flagOffset = idOffset + sizeof(ulong);

        return new CreateItemResult(
            BitConverter.ToInt32(payload[..sizeof(int)]),
            BitConverter.ToUInt64(payload.Slice(idOffset, sizeof(ulong))),
            payload[flagOffset] != 0);
    }

    /// <summary>Reads it using the running platform's layout.</summary>
    public static CreateItemResult ReadCreateItemResult(ReadOnlySpan<byte> payload) =>
        ReadCreateItemResult(payload, PackSize);
}
