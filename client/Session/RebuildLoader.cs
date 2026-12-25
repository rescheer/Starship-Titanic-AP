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

    /// <summary>10 s of the startup screens able to take a requested load.</summary>
    private const int StartupLoadTimeoutTicks = 10 * 20;

    /// <summary>A running game takes a requested load on its next draw, but some movies (the intro's among them) play in
    /// a loop of their own that runs the hook and never draws, with the game still in interactive mode. So after 3 s
    /// the player is told why nothing has happened, and only after 5 minutes, longer than any movie, is it given up.</summary>
    private const int LoadSlowTicks = 3 * 20;
    private const int LoadTimeoutTicks = 5 * 60 * 20;

    /// <summary>Ticks in a row a request has to look lost before it's given up.</summary>
    private const int LoadLostTicks = 3;

    private const int HomeRoom = 3;
    private const string HomeRoomName = "Home";
    private const string CdRomTrayName = "newTray";
    private const string CdRomTrayClass = "CCDROMTray";
    private const string NoCd = "None";

    private enum Trigger { Startup, NewGame, Reload }

    private readonly SessionContext _ctx;
    private readonly ClassSync _classSync;
    private readonly SavelessSync _saveless;

    /// <summary>Whether the new-game check has run for this tree.</summary>
    private bool _newGameDecided;

    /// <summary>Whether the startup load has been tried since the last reset.</summary>
    private bool _startupDecided;

    /// <summary>Set once the game has been asked to load the rebuild, until the tree is rebuilt or the request is
    /// given up (see <see cref="CheckLoadRequest"/>). <see cref="_loadAtStartup"/>: asked through
    /// <c>g_vm->_loadSaveSlot</c> rather than the pending-load path.</summary>
    private bool _loadRequested;
    private bool _loadAtStartup;

    /// <summary>Ticks the request has waited with the game able to take it, and ticks in a row it has looked lost.</summary>
    private int _loadWaitTicks;
    private int _loadLostTicks;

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

    public RebuildLoader(SessionContext ctx, ClassSync classSync, SavelessSync saveless)
    {
        _ctx = ctx;
        _classSync = classSync;
        _saveless = saveless;
    }

    /// <summary>Whether the game has been asked to load a rebuild, so the next tree it builds is one.</summary>
    public bool IsLoadRequested => _loadRequested;

    /// <summary>Forgets everything tied to the current game tree. Call when the tree is rebuilt (save load) or the
    /// client detaches. A read still in flight is dropped, as its result was meant for the old tree. A failure is kept
    /// for the banner until the client detaches (<paramref name="detaching"/>), connects again or the next rebuild starts.</summary>
    public void Reset(bool detaching = false)
    {
        if (detaching)
            LastFailure = null;
        _newGameDecided = false;
        _startupDecided = false;
        _loadRequested = false;
        _loadWaitTicks = 0;
        _loadLostTicks = 0;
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
            return "Not connected to an AP server.";
        if (!SaveLoadHook.IsInstalled)
            return "Can't reload, as the client couldn't hook save loading.";
        if (_loadRequested || _read is not null)
            return "Already loading.";

        _reloadRequested = true;
        _reloadWaitReported = false;
        return "Loading this slot's save data...";
    }

    /// <summary>Moves any rebuild along. True while a new game waits to be judged or is being swapped, until the tree
    /// is rebuilt (see <see cref="Reset"/>): nothing else may walk a tree the game is about to replace, and the guard,
    /// which blocks an untagged game, mustn't tell the player it isn't the slot's. A /reload doesn't hold the game up
    /// while it reads the stored state.</summary>
    public bool Update(long gameManager, RoomNodeView? rnv)
    {
        if (_loadRequested)
            return CheckLoadRequest(gameManager);

        if (_read is not null && _readTrigger == Trigger.Startup)
        {
            // The game started before the stored state came back: the player picked a new game or a save, or there
            // were no saves. The checks below take it from here.
            _ctx.Report.AppendLog("Rebuild: the game started before the stored save data arrived, so the startup load was dropped");
            _read = null;
            _readFor = null;
        }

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

        if (_newGameDecided || !SaveLoadHook.IsInstalled || _ctx.Ap.SeedName is null || !IsNewGameInHome(gameManager, rnv))
            return false;
        if (!IsUntouchedNewGame(gameManager, rnv, out bool sure))
            return true; // held until it can be judged: interactive, with the project known
        _newGameDecided = true;
        return sure && StartRead(Trigger.NewGame);
    }

    /// <summary>Moves the startup load along. Call on the ticks there's no game yet. While the copyright screen or the
    /// startup save dialog shows, reads the stored state and has the game load the rebuild in place of what it would
    /// have done. Waits for the connection and slot data, so a client that connects late still gets the chance.</summary>
    public void UpdateStartup()
    {
        if (_loadRequested)
        {
            CheckStartupLoadRequest();
            return;
        }
        if (!SaveLoadHook.IsInstalled)
            return;

        if (_read is not null)
        {
            if (_readTrigger != Trigger.Startup || !_read.IsCompleted)
                return;
            Dictionary<string, JToken?>? values = _read.Status == TaskStatus.RanToCompletion ? _read.Result : null;
            (string Seed, string Slot)? readFor = _readFor;
            _read = null;
            _readFor = null;
            FinishRebuild(Trigger.Startup, readFor, values, gameManager: null, rnv: null);
            return;
        }

        if (_startupDecided || _ctx.Ap.SeedName is null || _ctx.Ap.SlotData is null || StartupSlotAddress() is null)
            return;
        _startupDecided = true;
        StartRead(Trigger.Startup);
    }

    /// <summary>Where <c>g_vm->_loadSaveSlot</c> is, while the game is at its startup screens with no load pending:
    /// the engine and its window exist, the window has no game manager yet, and the slot is still -1.</summary>
    private long? StartupSlotAddress() =>
        StartupScreensSlotAddress() is { } slot && _ctx.Mem.ReadInt32(slot) == -1 ? slot : null;

    /// <summary>Where <c>g_vm->_loadSaveSlot</c> is, while the engine and its window exist and the window has no game
    /// manager yet, whatever the slot holds.</summary>
    private long? StartupScreensSlotAddress()
    {
        long? vm = _ctx.Mem.ReadInt64(_ctx.Mem.ModuleBase + GameOffsets.Step1);
        long? window = vm is null or 0 ? null : _ctx.Mem.ReadInt64(vm.Value + GameOffsets.Step2);
        if (window is null or 0 || _ctx.Mem.ReadInt64(window.Value + GameOffsets.GameManager) is not 0)
            return null;
        return vm!.Value + GameOffsets.LoadSaveSlot;
    }

    /// <summary>While a requested load hasn't arrived, with a game running. The tick returns before this while a load
    /// runs, and the tree reload that ends one resets the request, so a call here means it hasn't started. Gives up,
    /// keeping the running game, when the request is lost: the game took it out of pending-load mode without loading
    /// slot 100 (the PET's Load overwrote the slot, and the hook refused that load), or the game started without the
    /// startup load. Or when it has waited <see cref="LoadTimeoutTicks"/> of the game loop running, which leaves out
    /// time in ScummVM's menu: then the request is taken back first, so the load can't land later unexpected. True
    /// while it still waits, holding the game as <see cref="Update"/> does.</summary>
    private bool CheckLoadRequest(long gameManager)
    {
        bool pending = !_loadAtStartup
            && _ctx.Mem.ReadInt32(gameManager + GameOffsets.GameMode) == GameOffsets.GameModePendingLoad;
        if (!pending)
        {
            // A tick can land between the game leaving pending-load mode, or creating its game manager, and the load
            // starting, so this has to hold for a few ticks.
            if (++_loadLostTicks < LoadLostTicks)
                return true;
            GiveUpLoad(_loadAtStartup ? "the game started without loading it" : "the game dropped the load");
            return false;
        }
        _loadLostTicks = 0;

        if (!GameThreadHook.IsPumping(_ctx.Mem))
            return true;
        _loadWaitTicks++;
        if (_loadWaitTicks == LoadSlowTicks)
            _ctx.Report.AppendServerLog("CLIENT: The game is busy, probably playing a movie. This slot's save data loads when it's done");
        if (_loadWaitTicks >= LoadTimeoutTicks)
        {
            // Back to how RequestLoad found it, if the game still hasn't taken it.
            if (_ctx.Mem.ReadInt32(gameManager + GameOffsets.GameMode) == GameOffsets.GameModePendingLoad)
                _ctx.Mem.WriteInt32(gameManager + GameOffsets.GameMode, GameOffsets.GameModeInteractive);
            GiveUpLoad("the game didn't start loading it in time");
            return false;
        }
        return true;
    }

    /// <summary>While a requested startup load hasn't arrived, on the ticks with no game yet. The copyright screen and
    /// the save dialog check the slot several times a second, so a slot still set after
    /// <see cref="StartupLoadTimeoutTicks"/> is put back and the request given up. A slot the game has taken is left to
    /// arrive: <see cref="CheckLoadRequest"/> sees it if the game starts without it.</summary>
    private void CheckStartupLoadRequest()
    {
        if (StartupScreensSlotAddress() is not { } slot || _ctx.Mem.ReadInt32(slot) != SaveSlot)
            return;
        if (++_loadWaitTicks < StartupLoadTimeoutTicks)
            return;
        _ctx.Mem.WriteInt32(slot, -1);
        GiveUpLoad("the game's startup screens didn't load it in time");
    }

    private void GiveUpLoad(string why)
    {
        _loadRequested = false;
        _loadWaitTicks = 0;
        _loadLostTicks = 0;
        _saveless.CancelExpectedRebuild();
        Fail(why);
    }

    /// <summary>A new game in Home with the PET off, in interactive mode, the intro not started. <paramref name="sure"/>
    /// is false when it looks like one, but the CD tray says the intro may have started, or the tray can't be found.
    /// False and not sure before connecting, as the tree can't be judged without the project.</summary>
    private bool IsUntouchedNewGame(long gameManager, RoomNodeView? rnv, out bool sure)
    {
        sure = false;
        if (!IsNewGameInHome(gameManager, rnv))
            return false;
        if (!IsInteractive(gameManager))
            return false;
        if (_ctx.Project is not { } project || _ctx.Ap.SeedName is null)
            return false;

        // Searched from the room, as the tree holds more objects than FindDescendant visits and Home is late in it.
        if (GameState.FindRoomByName(_ctx.Mem, project, HomeRoomName) is not { } home
            || GameState.FindDescendant(_ctx.Mem, home, CdRomTrayName, CdRomTrayClass) is not { } tray)
        {
            Fail("couldn't check whether the intro had started");
            return true;
        }
        string? insertedCd = GameState.ReadCString(_ctx.Mem, tray + GameOffsets.CdRomTrayInsertedCdOffset);
        if (insertedCd != NoCd)
        {
            _ctx.Report.AppendLog($"Rebuild: leaving the new game alone, as the CD tray holds \"{insertedCd}\" so the intro may have started");
            return true;
        }
        sure = true;
        return true;
    }

    /// <summary>Whether the game is a new one whose intro hasn't started, so connecting would still swap it. Doesn't
    /// need a connection.</summary>
    public bool IsIntroUnstarted(long gameManager, RoomNodeView? rnv) =>
        IsNewGameInHome(gameManager, rnv)
        && _ctx.Project is { } project
        && GameState.FindRoomByName(_ctx.Mem, project, HomeRoomName) is { } home
        && GameState.FindDescendant(_ctx.Mem, home, CdRomTrayName, CdRomTrayClass) is { } tray
        && GameState.ReadCString(_ctx.Mem, tray + GameOffsets.CdRomTrayInsertedCdOffset) == NoCd;

    /// <summary>In Home with the PET off, which only newgame.st has, as the game refuses to save with the PET off.</summary>
    private bool IsNewGameInHome(long gameManager, RoomNodeView? rnv) =>
        rnv?.Room == HomeRoom && GameState.ReadPetActive(_ctx.Mem, gameManager) == false;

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
        _ctx.Report.AppendLog($"Rebuild: reading the stored save data for {trigger switch { Trigger.Startup => "startup", Trigger.NewGame => "a new game", _ => "/reload" }}");
        return trigger == Trigger.NewGame;
    }

    private bool FinishRebuild(Trigger trigger, (string Seed, string Slot)? readFor,
        Dictionary<string, JToken?>? values, long? gameManager, RoomNodeView? rnv)
    {
        if (values is null || readFor is not { } slot
            || _ctx.Ap.SeedName != slot.Seed || _ctx.Ap.SlotName != slot.Slot)
        {
            Fail("reading it from the AP server failed");
            return false;
        }

        StoredSnapshot stored;
        try
        {
            stored = StoredSnapshot.Decode(values);
        }
        catch (SavelessFormatException ex)
        {
            Fail(ex.UnknownVersion ? SavelessFormatException.NewerClientMessage : $"it's malformed: {ex.Message}");
            return false;
        }

        long seedTag = SaveSeedTag.ComputeSeedTag(slot.Seed, slot.Slot);
        if (stored.Meta is { } meta && meta.SeedTag != seedTag)
        {
            Fail("it belongs to another seed or slot");
            return false;
        }

        // The game may have moved on while the read was out: past its startup screens, a new game into the intro, or
        // a reload's game out of interactive mode, where asking for a load isn't safe.
        switch (trigger)
        {
            case Trigger.Startup when StartupSlotAddress() is null:
                return false;
            case Trigger.NewGame when gameManager is not { } newGame || !IsUntouchedNewGame(newGame, rnv, out bool sure) || !sure:
                return false;
            case Trigger.Reload when gameManager is not { } running || !IsInteractive(running):
                _reloadRequested = true; // try again once the game accepts a load
                return false;
        }
        var target = new CaptureTarget(slot.Seed, slot.Slot, seedTag, stored.Meta?.Generation ?? 0);
        if (trigger != Trigger.Reload && stored.IsEmpty && !IsSkipIntroEnabled(_ctx.Ap.SlotData))
        {
            _ctx.Report.AppendLog(trigger == Trigger.Startup
                ? "Rebuild: nothing is stored yet and Skip Intro is disabled, so the startup screens are left alone"
                : "Rebuild: nothing is stored yet and Skip Intro is disabled, so the intro plays");
            if (trigger == Trigger.NewGame)
            {
                // The one game the client keeps rather than builds, so it's tagged here, where it's known to be this
                // slot's: the guard tags nothing.
                if (!TagForSlot(target.SeedTag))
                {
                    Fail("couldn't tag the new game for this slot");
                    return false;
                }
                _saveless.StartAfterIntro(target);
            }
            return false;
        }

        if (_classSync.ClassForRebuild(stored.Class?.CheckedIn ?? false) is not { } passengerClass)
        {
            Fail("the seed's options haven't arrived from the AP server yet");
            return false;
        }

        return BuildAndLoad(gameManager, target, new RebuildInput(stored.Items, stored.Position, passengerClass, PriorClass: null, stored.Staterooms,
                stored.FuseBox, stored.Titania, stored.Season, stored.Fan, stored.Barbot,
                StarlingsPureed: _ctx.Ap.IsLocationCheckedOrQueued(ClientSession.PureedStarlingsLocation)),
            stored.IsEmpty);
    }

    /// <summary>Writes the slot's seed tag on the running game's BeamBridge, so the save/seed guard accepts it.</summary>
    private bool TagForSlot(long seedTag) =>
        _ctx.Project is { } project
        && SaveSeedTag.FindBeamBridgeAddress(_ctx.Mem, project) is { } beamBridge
        && SaveSeedTag.WriteSeedTag(_ctx.Mem, beamBridge, seedTag);

    /// <summary>Writes the rebuild to slot 100 and has the game load it: through the pending-load path while a game
    /// runs, or at startup (<paramref name="gameManager"/> null) through <c>g_vm->_loadSaveSlot</c>.</summary>
    private bool BuildAndLoad(long? gameManager, CaptureTarget target, RebuildInput input, bool firstGame)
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

            (byte[] save, unknownItems) = SavelessRebuild.Build(newGame, target.SeedTag, input);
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
        if (gameManager is { } running ? !RequestLoad(running) : !RequestStartupLoad())
        {
            Fail("couldn't ask the game to load it");
            return false;
        }

        _loadRequested = true;
        _loadAtStartup = gameManager is null;
        _loadWaitTicks = 0;
        _loadLostTicks = 0;
        _saveless.ExpectRebuild(target);
        string what = firstGame ? "new save data at the Embarkation Lobby" : $"this slot's save data with {input.Items.Count} stored items";
        _ctx.Report.ReportAction(true, gameManager is null ? $"Rebuild: loading {what} at startup" : $"Rebuild: loading {what}");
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

    /// <summary>At startup the game waits for <c>g_vm->_loadSaveSlot</c> on the copyright screen and in the save
    /// dialog, and loads the slot it names. Checked again here, as the game may have moved on since.</summary>
    private bool RequestStartupLoad() =>
        StartupSlotAddress() is { } slot && _ctx.Mem.WriteInt32(slot, SaveSlot);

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
        string message = $"Couldn't load this slot's save data: {reason}. Use /reload to try again.";
        _ctx.Report.ReportAction(false, message);
        _ctx.Report.AppendServerLog($"CLIENT: {message}", bold: true);
        _ctx.ShowPetMessage($"AP: {message}");
    }
}
