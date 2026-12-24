namespace StarshipTitanicAp;

/// <summary>The main window's red banner: what's wrong, then a line under it. That line is either the "Sync game to
/// slot" link, when syncing fixes it, or plain text saying what will.</summary>
internal sealed record Banner(string Text, string Detail, bool DetailIsSyncLink)
{
    public const string SyncLinkText = "Sync game to slot";

    public static Banner WithSyncLink(string text) => new(text, SyncLinkText, DetailIsSyncLink: true);

    public static Banner WithHint(string text, string hint) => new(text, hint, DetailIsSyncLink: false);
}
