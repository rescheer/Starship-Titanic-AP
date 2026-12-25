namespace StarshipTitanicAp;

public enum SaveSeedGuardState
{
    /// <summary>Not enough information yet - treated as "don't act" by callers, same as Blocked.</summary>
    Unverified,
    Ok,
    Blocked,
}

/// <summary>Decides whether it's safe to sync the attached save with the connected AP seed, by checking the seed tag
/// stored on the save's BeamBridge item (see <see cref="SaveSeedTag"/>). Anything that doesn't match, an untagged
/// game included, blocks AP syncing until /reload replaces the game with the slot's.</summary>
internal sealed class SaveSeedGuard
{
    private const int BeamBridgeMissLimit = 100; // 100 * 50ms = 5s
    // 5 * 50ms = 250ms of consecutive mismatched reads before blocking. Covers the race where a read lands at the start of
    // a save load, before SaveLoadHook.Poll reports Loading, and sees a half-rebuilt tree.
    private const int TagMismatchLimit = 5;
    private const int RecheckIntervalTicks = 40; // every 40 * 50ms = 2s, once verified
    private const string ReloadHint = "Type /reload to replace it with the slot's game.";

    private readonly SessionContext _ctx;
    private int _beamBridgeMisses;
    private int _tagMismatches;

    public SaveSeedGuard(SessionContext ctx)
    {
        _ctx = ctx;
    }

    public SaveSeedGuardState State { get; private set; } = SaveSeedGuardState.Unverified;

    /// <summary>Forgets any verdict, e.g. after a save load or a new AP connection.</summary>
    public void Reset()
    {
        State = SaveSeedGuardState.Unverified;
        _beamBridgeMisses = 0;
        _tagMismatches = 0;
    }

    /// <summary>Computes and caches whether it's safe to act on the currently attached save under the currently connected AP seed,
    /// re-verifying periodically once a verdict is reached.</summary>
    public void Evaluate()
    {
        // A mismatch seen on an Ok save is confirmed tick by tick, not at the recheck interval, so TagMismatchLimit
        // counts ticks in every state.
        bool confirmingMismatch = State == SaveSeedGuardState.Ok && _tagMismatches > 0;
        if (State != SaveSeedGuardState.Unverified
            && !confirmingMismatch
            && _ctx.TickCount % RecheckIntervalTicks != 0)
            return;
        if (_ctx.Ap.SeedName is not { } seedName || _ctx.Ap.SlotName is not { } slotName)
            return;
        if (_ctx.Project is not { } project)
            return;

        long? beamBridgeAddr = SaveSeedTag.FindBeamBridgeAddress(_ctx.Mem, project);
        if (beamBridgeAddr is null)
        {
            _beamBridgeMisses++;
            if (_beamBridgeMisses > BeamBridgeMissLimit)
            {
                Block("Save/seed guard: couldn't find the BeamBridge item to check which slot this game belongs to, so AP sync is paused.");
            }
            return;
        }
        _beamBridgeMisses = 0;

        long tag = SaveSeedTag.ComputeSeedTag(seedName, slotName);
        long? stored = SaveSeedTag.ReadStoredSeedTag(_ctx.Mem, beamBridgeAddr.Value);

        if (stored is null)
        {
            Block("Save/seed guard: couldn't read which slot this game belongs to, so AP sync is paused.");
            return;
        }

        if (stored.Value == tag)
        {
            _tagMismatches = 0;
            State = SaveSeedGuardState.Ok;
            return;
        }

        if (stored.Value == 0)
        {
            // Only a game the client built or kept for a slot carries a tag (RebuildLoader tags the one new game it
            // keeps), so an untagged game was started without it.
            _tagMismatches = 0;
            Block("Save/seed guard: this game wasn't built by the client for any slot (started without the client?), so AP sync is paused.");
            return;
        }

        // Requires several consecutive mismatched reads before blocking.
        _tagMismatches++;
        if (_tagMismatches < TagMismatchLimit)
            return;

        Block("Save/seed guard: this game belongs to another AP seed or slot, so AP sync is paused.");
    }

    /// <summary>Common landing spot for every way <see cref="Evaluate"/> can end up Blocked.</summary>
    private void Block(string reason)
    {
        bool alreadyBlocked = State == SaveSeedGuardState.Blocked;
        State = SaveSeedGuardState.Blocked;
        if (alreadyBlocked)
            return;

        string message = $"{reason} {ReloadHint}";
        _ctx.Report.ReportAction(false, message);
        _ctx.Report.AppendServerLog($"CLIENT: {message}", bold: true);
        _ctx.ShowPetMessage($"AP: This game isn't this slot's, so AP sync is paused. {ReloadHint}");
    }
}
