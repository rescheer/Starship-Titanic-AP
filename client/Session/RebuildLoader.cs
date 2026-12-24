using Newtonsoft.Json.Linq;

namespace StarshipTitanicAp;

/// <summary>Swaps the game for the one the client builds from the slot's stored state (<see cref="SavelessRebuild"/>):
/// when the player starts a new game while connected, and when they ask for it with /reload or the client's button.
///
/// Each rebuild reads the stored state from the AP server first, which takes a moment, so it runs over several ticks.
/// Only an untouched new game takes the new-game swap, so this can't replace a game the player chose to load: the
/// game refuses to save with the PET off, which leaves newgame.st as the only way to have it off in Home, and the tray
/// check rules out the intro having started.</summary>
internal sealed class RebuildLoader
{
    /// <summary>No list the player sees reaches it: ScummVM's lists stop at 99, and the PET has 5 slots.</summary>
    public const int SaveSlot = 100;

    private const int HomeRoom = 3;
    private const string HomeRoomName = "Home";
    private const string CdRomTrayName = "newTray";
    private const string CdRomTrayClass = "CCDROMTray";
    private const string NoCd = "None";

    private enum Trigger { NewGame, Reload }

    private readonly SessionContext _ctx;
    private readonly ClassSync _classSync;

    /// <summary>Whether the new-game check has run for this tree.</summary>
    private bool _newGameDecided;

    /// <summary>Set once the game has been asked to load the rebuild, until the tree is rebuilt.</summary>
    private bool _loadRequested;

    /// <summary>A /reload waiting for the game to be in a state it can load in.</summary>
    private bool _reloadRequested;
    private bool _reloadWaitReported;

    /// <summary>The stored-state read in flight, the trigger it's for, and the slot it was started for.</summary>
    private Task<Dictionary<string, JToken?>?>? _read;
    private Trigger _readTrigger;
    private (string Seed, string Slot)? _readFor;

    /// <summary>Why the last rebuild failed, until the next one starts, the client detaches or it connects again. Null if
    /// it didn't.</summary>
    public string? LastFailure { get; private set; }

    public RebuildLoader(SessionContext ctx, ClassSync classSync)
    {
        _ctx = ctx;
        _classSync = classSync;
    }

    /// <summary>Forgets everything tied to the current game tree. Call when the tree is rebuilt (save load) or the
    /// client detaches. A read still in flight is dropped, as its result was meant for the old tree. A failure is kept
    /// for the banner until the client detaches (<paramref name="detaching"/>), connects again or the next rebuild starts.</summary>
    public void Reset(bool detaching = false)
    {
        if (detaching)
            LastFailure = null;
        _newGameDecided = false;
        _loadRequested = false;
        _reloadRequested = false;
        _reloadWaitReported = false;
        _read = null;
        _readFor = null;
    }

    /// <summary>Drops the last failure, as when connecting again: it was about the old connection's slot. Leaves a
    /// load in flight alone.</summary>
    public void ClearFailure() => LastFailure = null;

    /// <summary>Whether the seed has the Skip Intro option on. False for seeds without the slot data key.</summary>
    public static bool IsSkipIntroEnabled(IReadOnlyDictionary<string, object>? slotData)
    {
        if (slotData is null || !slotData.TryGetValue("skip_intro", out object? raw))
            return false;
        try
        {
            return Convert.ToBoolean(raw);
        }
        catch
        {
            return false; // malformed slot data, treat as missing
        }
    }

    /// <summary>/reload and the client's button. Returns a line for the player saying what happens next.</summary>
    public string RequestReload()
    {
        if (!_ctx.Mem.IsAttached)
            return "Not attached to the game.";
        if (_ctx.Ap.SeedName is null)
            return "Not connected to an AP server, so there's no stored state to load.";
        if (!SaveLoadHook.IsInstalled)
            return "Can't reload: the client couldn't hook the game's save loading.";
        if (_loadRequested || _read is not null)
            return "Already loading.";

        _reloadRequested = true;
        _reloadWaitReported = false;
        return "Reloading this slot's game...";
    }

    /// <summary>Moves any rebuild along. True while a new game is being swapped, from the first tick it qualifies
    /// until the tree is rebuilt (see <see cref="Reset"/>), when nothing else may walk a tree the game is about to
    /// replace or tag it for the seed. A /reload doesn't hold the game up while it reads the stored state.</summary>
    public bool Update(long gameManager, RoomNodeView? rnv)
    {
        if (_loadRequested)
            return true;

        if (_read is not null)
        {
            if (!_read.IsCompleted)
                return _readTrigger == Trigger.NewGame;
            Dictionary<string, JToken?>? values = _read.Status == TaskStatus.RanToCompletion ? _read.Result : null;
            Trigger trigger = _readTrigger;
            (string Seed, string Slot)? readFor = _readFor;
            _read = null;
            _readFor = null;
            return FinishRebuild(trigger, readFor, values, gameManager, rnv);
        }

        if (_reloadRequested)
        {
            if (!IsInteractive(gameManager))
            {
                if (!_reloadWaitReported)
                {
                    _reloadWaitReported = true;
                    _ctx.Report.AppendLog("Rebuild: /reload is waiting for the game to accept a load");
                }
                return false;
            }
            _reloadRequested = false;
            return StartRead(Trigger.Reload);
        }

        if (!_newGameDecided && SaveLoadHook.IsInstalled && IsUntouchedNewGame(gameManager, rnv, out bool sure))
        {
            _newGameDecided = true;
            return sure && StartRead(Trigger.NewGame);
        }
        return false;
    }

    /// <summary>A new game in Home with the PET off, in interactive mode, the intro not started. <paramref name="sure"/>
    /// is false when it looks like one, but the CD tray says the intro may have started, or the tray can't be found.
    /// False and not sure before connecting, as the tree can't be judged without the project.</summary>
    private bool IsUntouchedNewGame(long gameManager, RoomNodeView? rnv, out bool sure)
    {
        sure = false;
        if (rnv?.Room != HomeRoom || GameState.ReadPetActive(_ctx.Mem, gameManager) != false)
            return false;
        if (!IsInteractive(gameManager))
            return false;
        if (_ctx.Project is not { } project || _ctx.Ap.SeedName is null)
            return false;

        // Searched from the room, as the tree holds more objects than FindDescendant visits and Home is late in it.
        if (GameState.FindRoomByName(_ctx.Mem, project, HomeRoomName) is not { } home
            || GameState.FindDescendant(_ctx.Mem, home, CdRomTrayName, CdRomTrayClass) is not { } tray)
        {
            Fail("the CD tray wasn't found");
            return true;
        }
        string? insertedCd = GameState.ReadCString(_ctx.Mem, tray + GameOffsets.CdRomTrayInsertedCdOffset);
        if (insertedCd != NoCd)
        {
            _ctx.Report.AppendLog($"Rebuild: new game skipped, as the CD tray holds \"{insertedCd}\" and the intro may have started");
            return true;
        }
        sure = true;
        return true;
    }

    private bool IsInteractive(long gameManager) =>
        _ctx.Mem.ReadInt32(gameManager + GameOffsets.GameMode) == GameOffsets.GameModeInteractive;

    private bool StartRead(Trigger trigger)
    {
        if (_ctx.Ap.SeedName is not { } seedName || _ctx.Ap.SlotName is not { } slotName)
        {
            Fail("not connected to an AP server");
            return false;
        }
        LastFailure = null;
        _readTrigger = trigger;
        _readFor = (seedName, slotName);
        _read = _ctx.Ap.ReadSlotStorageAsync(SavelessState.RebuildKeys);
        _ctx.Report.AppendLog($"Rebuild: reading the stored state ({(trigger == Trigger.NewGame ? "new game" : "/reload")})");
        return trigger == Trigger.NewGame;
    }

    private bool FinishRebuild(Trigger trigger, (string Seed, string Slot)? readFor,
        Dictionary<string, JToken?>? values, long gameManager, RoomNodeView? rnv)
    {
        if (values is null || readFor is not { } slot
            || _ctx.Ap.SeedName != slot.Seed || _ctx.Ap.SlotName != slot.Slot)
        {
            Fail("couldn't read the stored state from the AP server");
            return false;
        }

        StoredSnapshot stored;
        try
        {
            stored = StoredSnapshot.Decode(values);
        }
        catch (SavelessFormatException ex)
        {
            Fail(ex.UnknownVersion ? ex.Message : $"the stored state can't be read ({ex.Message})");
            return false;
        }

        long seedTag = SaveSeedTag.ComputeSeedTag(slot.Seed, slot.Slot);
        if (stored.Meta is { } meta && meta.SeedTag != seedTag)
        {
            Fail("the stored state belongs to another seed or slot");
            return false;
        }

        // The game may have moved on while the read was out: a new game into the intro, or a reload's game out of
        // interactive mode, where asking for a load isn't safe.
        if (trigger == Trigger.NewGame)
        {
            if (!IsUntouchedNewGame(gameManager, rnv, out bool sure) || !sure)
                return false;
            if (stored.IsEmpty && !IsSkipIntroEnabled(_ctx.Ap.SlotData))
            {
                _ctx.Report.AppendLog("Rebuild: this slot's first game, and Skip Intro is off - playing the intro");
                return false;
            }
        }
        else if (!IsInteractive(gameManager))
        {
            _reloadRequested = true; // try again once the game accepts a load
            return false;
        }

        if (_classSync.ClassForRebuild(stored.Class?.CheckedIn ?? false) is not { } passengerClass)
        {
            Fail("the seed's slot data isn't known yet");
            return false;
        }

        return BuildAndLoad(gameManager, seedTag, new RebuildInput(stored.Items, stored.Position, passengerClass, PriorClass: null),
            stored.IsEmpty);
    }

    private bool BuildAndLoad(long gameManager, long seedTag, RebuildInput input, bool firstGame)
    {
        GameInstall? install = GameInstall.Find(_ctx.Mem.ProcessId, out string failureReason);
        if (install is null)
        {
            Fail(failureReason);
            return false;
        }

        List<string> unknownItems;
        try
        {
            byte[] newGame = File.ReadAllBytes(install.NewGamePath);
            if (!SkipIntroSave.FitsPatch(newGame))
            {
                Fail("this copy of the game's newgame.st isn't supported");
                return false;
            }

            (byte[] save, unknownItems) = SavelessRebuild.Build(newGame, seedTag, input);
            string savePath = install.SavePath(SaveSlot);
            string tempPath = savePath + ".tmp";
            File.WriteAllBytes(tempPath, save);
            File.Move(tempPath, savePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or FormatException or ArgumentException)
        {
            Fail(ex.Message);
            return false;
        }

        if (unknownItems.Count > 0)
            _ctx.Report.AppendLog($"Rebuild: skipped stored items this client doesn't know: {string.Join(", ", unknownItems)}");

        if (!RefreshSaveList())
        {
            Fail("couldn't update the game's list of saves");
            return false;
        }
        if (!RequestLoad(gameManager))
        {
            Fail("couldn't ask the game to load the save");
            return false;
        }

        _loadRequested = true;
        _ctx.Report.ReportAction(true, firstGame
            ? "Rebuild: loading a new game at the Embarkation Lobby"
            : $"Rebuild: loading this slot's game ({input.Items.Count} stored items)");
        return true;
    }

    /// <summary>ScummVM only opens saves on the list it made when it first looked in the folder, and the game aborts on
    /// one it can't open, so a save new since then has to be listed first. Clears the cached folder path the way
    /// DefaultSaveFileManager::updateSavefilesList does, which rebuilds the list the next time a save is opened.</summary>
    private bool RefreshSaveList()
    {
        long? systemRef = _ctx.Mem.ReadInt64(_ctx.Mem.ModuleBase + GameOffsets.SystemPointerRef);
        long? system = systemRef is null or 0 ? null : _ctx.Mem.ReadInt64(systemRef.Value);
        long? manager = system is null or 0 ? null : _ctx.Mem.ReadInt64(system.Value + GameOffsets.SaveFileManager);
        if (manager is null or 0
            || _ctx.Mem.ReadInt64(manager.Value) != _ctx.Mem.ModuleBase + GameOffsets.SaveFileManagerVtable)
            return false;

        long directory = manager.Value + GameOffsets.CachedSaveDirectory;
        long? text = _ctx.Mem.ReadInt64(directory + GameOffsets.CStringDataPtrOffset);
        return text is not null && GameState.LooksLikeHeapPointer(text.Value)
            && _ctx.Mem.WriteInt32(directory + GameOffsets.CStringSizeOffset, 0)
            && _ctx.Mem.WriteByte(text.Value, 0);
    }

    /// <summary>What CMainGameWindow::loadGame does, in the same order. The game picks it up on its own thread the next
    /// time it draws, which it only does once something on screen has changed, so the screen is marked as changed too.
    /// Called only in interactive mode, where setMode just sets the value.</summary>
    private bool RequestLoad(long gameManager)
    {
        long? step1 = _ctx.Mem.ReadInt64(_ctx.Mem.ModuleBase + GameOffsets.Step1);
        long? window = step1 is null or 0 ? null : _ctx.Mem.ReadInt64(step1.Value + GameOffsets.Step2);
        if (window is null or 0
            || !_ctx.Mem.WriteInt32(window.Value + GameOffsets.PendingLoadSlot, SaveSlot)
            || !_ctx.Mem.WriteInt32(gameManager + GameOffsets.GameMode, GameOffsets.GameModePendingLoad))
            return false;

        // The load is requested now whatever this returns: without it, the next change on screen starts it instead.
        GameActions.MarkAllDirty(_ctx.Mem, gameManager);
        return true;
    }

    private void Fail(string reason)
    {
        LastFailure = reason;
        string message = $"Couldn't rebuild the game: {reason}. Use /reload to try again.";
        _ctx.Report.ReportAction(false, message);
        _ctx.Report.AppendServerLog($"CLIENT: {message}", bold: true);
        _ctx.ShowPetMessage($"AP: {message}");
    }
}
