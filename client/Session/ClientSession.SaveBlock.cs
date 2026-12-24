namespace StarshipTitanicAp;

/// <summary>Telling the player about the loads and saves <see cref="SaveLoadHook"/> refused. Their own saved games stay
/// out of reach while the client is attached: the game in the window belongs to the slot, which keeps it on the AP
/// server.</summary>
internal sealed partial class ClientSession
{
    // The PET shows about two lines, so these stay short.
    private const string LoadRefusedMessage = "Loading saved games is off while the Archipelago client is attached.";
    private const string SaveRefusedMessage = "Saving is off while the Archipelago client is attached.";

    /// <summary>A refusal's PET message, held until there's a game to show it in.</summary>
    private string? _pendingRefusalMessage;

    private void ReportRefusals(SaveLoadHook.Refusals refusals)
    {
        if (!refusals.Any)
            return;

        if (refusals.StartupLoadsReplaced > 0)
        {
            AppendServerLog(_apConnection.SeedName is null
                ? "CLIENT: Loading saved games is off while the client is attached, so the game started a new one instead"
                : "CLIENT: Loading saved games is off while the client is attached, so the game started a new one, which the client swaps for this slot's game");
            _pendingRefusalMessage = LoadRefusedMessage;
        }
        if (refusals.LoadsRefused > 0)
        {
            AppendServerLog(_apConnection.SeedName is null
                ? "CLIENT: Loading saved games is off while the client is attached"
                : "CLIENT: Loading saved games is off while the client is attached. Use /reload to load this slot's game");
            _pendingRefusalMessage = LoadRefusedMessage;
        }
        if (refusals.SavesRefused > 0)
        {
            if (refusals.SavesRefused == 1 && refusals.LastSaveWasAutosave)
            {
                AppendLog("SaveLoadHook: refused ScummVM's autosave");
            }
            else
            {
                bool connected = _apConnection.SeedName is not null;
                AppendServerLog(connected
                    ? "CLIENT: Saving is off while the client is attached. The client keeps this slot's game on the AP server"
                    : "CLIENT: Saving is off while the client is attached");
                _pendingRefusalMessage = SaveRefusedMessage;
            }
        }
    }

    /// <summary>Call once the game is settled: not mid-load and not being swapped for a rebuild. Waits while the game
    /// isn't running its loop: ScummVM's menu save is refused with the menu still open, and a PET call then never runs.</summary>
    private void ShowPendingRefusalMessage()
    {
        if (_pendingRefusalMessage is not { } text || _ctx.InventoryRoom is null || !GameThreadHook.IsPumping(_mem))
            return;
        // Kept if the loop stopped during the call, so it's tried again once it runs.
        if (_ctx.ShowPetMessage(text) || GameThreadHook.IsPumping(_mem))
            _pendingRefusalMessage = null;
    }
}
