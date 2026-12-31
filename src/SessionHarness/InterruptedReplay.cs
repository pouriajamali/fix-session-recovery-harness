using System.Globalization;
using QuickFix.Fields;

namespace SessionHarness;

internal sealed record StoreSequence(ulong NextSender, ulong NextTarget);
internal sealed record ReplayRange(ulong Begin, ulong End);
internal sealed record InterruptedReplayReceipt(
    StoreSequence AfterDisconnect, StoreSequence AfterResume, ReplayRange OriginalRequest, ReplayRange ResumedRequest,
    int FramesBeforeReconnect, string[] ExpectedNews, string[] MissingAtDisconnect, string[] Delivered,
    string[] MissingAfterResume, string[] DuplicateEffects, bool PrefixObserved, bool PhaseTwoObserved,
    int AdministrativeGapFillFrom, int AdministrativeGapFillTo);

internal static class InterruptedReplay
{
    public const string Name = "interrupted-resend";
    public const string PrefixBarrier = "RECOVERY_PREFIX_APPLIED";
    private static readonly string[] ExpectedPrefix = ["RECOVERY2"];
    private static readonly string[] ExpectedAfterResume = ["RECOVERY5", "RECOVERY6", "RECOVERY7"];

    public static bool IsHeadline(string headline) =>
        headline is "RECOVERY2" or "RECOVERY5" or "RECOVERY6" or "RECOVERY7";

    public static StoreSequence ReadStore(string folder, string nonce)
    {
        string store = Path.Combine(folder, "store");
        Safe.StoreClosed(store);
        string filename = $"FIX.4.4-{Contract.Engine(nonce)}-{Contract.Peer(nonce)}.seqnums";
        string path = Path.Combine(store, filename);
        Safe.NoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        if (stream.Length != 45)
            throw new Problem("INTERRUPTED_REPLAY_STORE_FORMAT");
        using var reader = new StreamReader(stream);
        return ParseStore(reader.ReadToEnd());
    }

    public static StoreSequence ParseStore(string text)
    {
        // Pinned QuickFIX/n FileStore writes two zero-padded 20-digit counters.
        if (text.Length != 45 || text.AsSpan(20, 3) is not " : " || text.AsSpan(43) is not "  " ||
            !ulong.TryParse(text.AsSpan(0, 20), NumberStyles.None, CultureInfo.InvariantCulture, out ulong sender) ||
            !ulong.TryParse(text.AsSpan(23, 20), NumberStyles.None, CultureInfo.InvariantCulture, out ulong target) ||
            sender is < 1 or > 100 || target is < 1 or > 100)
            throw new Problem("INTERRUPTED_REPLAY_STORE_FORMAT");
        return new(sender, target);
    }

    public static InterruptedReplayReceipt Compare(StoreSequence checkpoint, StoreSequence final,
        ReplayRange originalRange, ReplayRange resumedRange, int split, WorkerReceipt first, WorkerReceipt second)
    {
        string[] expected = [.. ExpectedPrefix, .. ExpectedAfterResume];
        string[] delivered = [.. first.Delivered, .. second.Delivered];
        return new(checkpoint, final, originalRange, resumedRange, split, expected,
            expected.Except(first.Delivered).ToArray(), delivered,
            expected.Except(delivered).ToArray(),
            delivered.GroupBy(id => id).Where(group => group.Count() > 1).Select(group => group.Key).ToArray(),
            first.GapRequestDeliveryCount == 0 && first.Delivered.SequenceEqual(ExpectedPrefix),
            second.GapRequestDeliveryCount == 0 && second.Delivered.SequenceEqual(ExpectedAfterResume), 4, 5);
    }
}

internal static partial class Scenarios
{
    private static async Task<ReplayRange> RecoveryRequest(Wire wire, ulong begin, ulong covers,
        CancellationToken token)
    {
        var request = await wire.Need("2", token);
        ulong from = request.GetULong(Tags.BeginSeqNo), end = request.GetULong(Tags.EndSeqNo);
        Require(from == begin && (end == 0 || end >= covers), "INTERRUPTED_REPLAY_RANGE_MISMATCH");
        return new(from, end);
    }

    private static DateTime RecoveryOriginalTime => new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static async Task<(ReplayRange Request, DateTime OriginalFive)> InterruptReplay(
        Wire wire, string nonce, CancellationToken token)
    {
        var future = News(nonce, 5, "RECOVERY5");
        await wire.Send(future, token);
        var request = await RecoveryRequest(wire, 2, 4, token);
        await wire.Send(News(nonce, 2, "RECOVERY2", RecoveryOriginalTime), token);
        await wire.Need("1", token, InterruptedReplay.PrefixBarrier);
        // Close with the requested interval still outstanding. Sequence 3 is assigned to
        // the next connection's Logon and 4 is a separate administrative slot.
        return (request, future.Header.GetDateTime(Tags.SendingTime));
    }

    private static async Task<ReplayRange> ResumeReplay(Wire wire, string nonce, DateTime originalFive,
        CancellationToken token)
    {
        await wire.Send(News(nonce, 7, "RECOVERY7"), token);
        var request = await RecoveryRequest(wire, 4, 6, token);
        await wire.Send(News(nonce, 2, "RECOVERY2", RecoveryOriginalTime), token);
        var fill = Wire.Message("4", 4, nonce);
        fill.SetField(new GapFillFlag(true));
        fill.SetField(new NewSeqNo(5));
        fill.Header.SetField(new PossDupFlag(true));
        fill.Header.SetField(new OrigSendingTime(RecoveryOriginalTime));
        await wire.Send(fill, token);
        await wire.Send(News(nonce, 5, "RECOVERY5", originalFive), token);
        await wire.Send(News(nonce, 6, "RECOVERY6", RecoveryOriginalTime), token);
        await Barrier(wire, nonce, 8, "AFTER_INTERRUPTED_REPLAY", token);
        await Logout(wire, nonce, 9, token);
        return request;
    }
}
