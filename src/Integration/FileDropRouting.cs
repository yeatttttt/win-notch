namespace WinNotch.Integration;

// A drop is always a COPY intent, not authorization to send or open files.
// This type has no filesystem, network, discovery or UI dependencies.
internal static class FileDropRouting
{
    internal enum Zone { None, Shelf, ShelfAndPhone, Phone }
    internal enum PhoneAvailability { Unavailable, ChooseRecipient, SelectedRecipient, PrepareLocal }
    internal enum Route { Reject, ShelfOnly, ShelfPhonePending, PhonePending }
    internal enum Feedback { None, CopyToShelf, ShelfPhoneUnavailable, ChooseRecipient, ConfirmRecipient, ShelfBusy, PhoneUnavailable, PrepareLocalCopy }
    internal readonly record struct State(bool HasFileFormat, bool CopyAllowed, bool Blocked, bool ShelfBusy, PhoneAvailability Phone);
    internal readonly record struct Decision(Route Route, Feedback Feedback)
    {
        internal bool Accepted => Route != Route.Reject;
        internal bool SaveShelf => Route is Route.ShelfOnly or Route.ShelfPhonePending;
        internal bool RequiresPhoneConsent => Route is Route.ShelfPhonePending or Route.PhonePending;
    }

    // Called with actual hit zone, not previous hover. Admission is recomputed
    // when the drop occurs; stale preview never authorizes a transfer.
    internal static Decision Evaluate(State state, Zone zone)
    {
        if (!state.HasFileFormat || !state.CopyAllowed || state.Blocked) return default;
        if (zone is Zone.Shelf or Zone.ShelfAndPhone && state.ShelfBusy)
            return new(Route.Reject, Feedback.ShelfBusy);
        var phone = state.Phone switch
        {
            PhoneAvailability.ChooseRecipient => Feedback.ChooseRecipient,
            PhoneAvailability.SelectedRecipient => Feedback.ConfirmRecipient, PhoneAvailability.PrepareLocal => Feedback.PrepareLocalCopy,
            _ => Feedback.PhoneUnavailable
        };
        return zone switch
        {
            Zone.Shelf => new(Route.ShelfOnly, Feedback.CopyToShelf),
            Zone.ShelfAndPhone when phone == Feedback.PhoneUnavailable => new(Route.ShelfOnly, Feedback.ShelfPhoneUnavailable),
            Zone.ShelfAndPhone => new(Route.ShelfPhonePending, phone),
            Zone.Phone when phone == Feedback.PhoneUnavailable => new(Route.Reject, phone),
            Zone.Phone => new(Route.PhonePending, phone),
            _ => default
        };
    }

    // Pure check at the final drop boundary; no file metadata is read here.
    // Existing Shelf validation owns per-file failures. An empty payload is
    // not a successful copy or a pending phone offer.
    internal static Decision Commit(State current, Zone actualHit, int fileCount) =>
        fileCount > 0 ? Evaluate(current, actualHit) : default;
}
