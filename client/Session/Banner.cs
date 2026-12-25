namespace StarshipTitanicAp;

/// <summary>The main window's red banner: what's wrong, then a line under it. That line is either the "Load this slot's
/// save data" link, when syncing fixes it, or plain text saying what will.</summary>
internal sealed record Banner(string Text, string Detail, bool DetailIsSyncLink)
{
    public const string SyncLinkText = "Load this slot's save data";

    public static Banner WithSyncLink(string text) => new(text, SyncLinkText, DetailIsSyncLink: true);

    public static Banner WithHint(string text, string hint) => new(text, hint, DetailIsSyncLink: false);
}
