namespace StarshipTitanicAp;

internal sealed partial class ClientSession
{
    /// <summary>Address rows reported by the session, cleared on detach.</summary>
    private static readonly string[] AddressLabels =
    {
        "Module base", "gameManager", "_project",
        "Player Inventory (CPetControl)", "Mail Inventory (CMailMan)", "PassengerClass field",
        "Conversations (CPetConversations)",
    };

    /// <summary>The player's Attach, and the attempt when the client starts.</summary>
    internal void Attach()
    {
        _autoAttach.Resume();
        TryAttach(automatic: false);
    }

    /// <summary>The player's Detach. The client doesn't attach by itself again until the player attaches or
    /// reconnects.</summary>
    internal void DetachByPlayer()
    {
        _autoAttach.Pause();
        Detach();
    }

    /// <summary>An automatic attempt only reports what <see cref="AutoAttach.ShouldReport"/> says to, as it repeats
    /// about once a second.</summary>
    private void TryAttach(bool automatic)
    {
        AttachResult result = _mem.Attach(ProcessName, GameThreadHook.HasOtherClient);
        if (automatic && !_autoAttach.ShouldReport(result))
            return;

        if (result == AttachResult.Attached)
        {
            AttachStatus = $"Attached (PID {_mem.ProcessId}, base 0x{_mem.ModuleBase:X})";
            AppendServerLog($"CLIENT: Attached to Starship Titanic (PID {_mem.ProcessId})");
            ReportAddress("Module base", _mem.ModuleBase);
            ResetCachedState();
            InstallHooks();
            CheckReadyToPlay(); // after the hooks, as it needs SaveLoadHook

            long? gameManager = GameState.ResolveGameManager(_mem);
            _ctx.GameManager = gameManager;
            if (gameManager is not null)
            {
                _ctx.Project = GameState.ResolveProject(_mem, gameManager.Value);
                // The guard waits for the first tick, which gives RebuildLoader the first look at a new game.
                if (_ctx.Project is not null)
                    NotifyItemsChanged();
            }
        }
        else if (result == AttachResult.AllTaken)
        {
            AttachStatus = "Not attached: the game already has a client";
            _readyToPlayLogged = false;
            AppendServerLog(_apConnection.State == ApConnectionState.Connected
                ? "CLIENT: Starship Titanic already has another client attached. This one attaches once that client closes. If that client crashed, restart the game."
                : "CLIENT: Starship Titanic already has another client attached. Close that client, then click Attach. If it crashed, restart the game first.");
        }
        else if (result == AttachResult.NotRunning)
        {
            AttachStatus = "Not attached: the game isn't running";
            _readyToPlayLogged = false;
            AppendServerLog("CLIENT: Starship Titanic isn't running yet. Once you're connected to Archipelago, the client attaches when the game starts");
        }
        else
        {
            AttachStatus = $"Could not find/attach to \"{ProcessName}\"";
            _readyToPlayLogged = false;
            AppendServerLog($"CLIENT: Failed to attach to \"{ProcessName}\". If the game is running as administrator, restart it normally");
        }

        AttachChanged?.Invoke();
    }

    private void Detach()
    {
        UninstallHooks();

        _mem.Detach();
        AttachStatus = "Not attached";
        _readyToPlayLogged = false;
        _heldPetMessages.Clear();
        _pendingRefusalMessage = null;
        ResetCachedState();

        foreach (string key in AddressLabels)
        {
            ReportAddress(key, null);
        }

        AttachChanged?.Invoke();
    }

    private void InstallHooks()
    {
        bool gameThreadHookOk = GameThreadHook.Install(_mem);
        ReportAction(gameThreadHookOk, "Install game thread call hook");
        if (!gameThreadHookOk)
            AppendLog("GameThreadHook: install failed (unexpected scummvm.exe build?) - calls into the game will run on a remote thread alongside the game, which can crash it");

        ReportAction(TextCommandHook.Install(_mem), "Install PET command hook");
        ReportAction(ClassUpgradeHook.Install(_mem), "Install class upgrade lock");
        ReportAction(MaitreDHook.Install(_mem), "Install Maitre'D table lock");
        ReportAction(GetLiftEye2GateHook.Install(_mem), "Install broken-elevator Eye gate");
        SyncRoomAssignHook();
        ReportAction(RoomGateHook.Install(_mem), "Install room key gate");
        SyncTravelSkipHook();
        SyncBarbotVodkaPatch();
        ReportAction(BarbotPureePatch.Install(_mem), "Install Barbot puret answer fix");
        SyncDeskBotClassHook();

        bool saveLoadHookOk = SaveLoadHook.Install(_mem, out bool adopted);
        ReportAction(saveLoadHookOk, adopted
            ? "Take over the save-load hook an earlier client left"
            : "Install save-load hook");
        if (!saveLoadHookOk)
            AppendServerLog("CLIENT: Couldn't protect your vanilla saves, so sync is disabled. Restart the game. If this happens again, check you're running ScummVM 2.9.1");
    }

    /// <summary>Installs the room assignment lock unless the seed leaves staterooms vanilla. Re-run once slot data
    /// arrives, since the game can be attached before connecting - and so before the client knows the option.</summary>
    private void SyncRoomAssignHook()
    {
        if (!_mem.IsAttached)
            return;

        bool vanilla = StateroomAssignTracker.IsVanilla(_apConnection.KnownSlotData);
        if (!vanilla && !RoomAssignHook.IsInstalled)
        {
            ReportAction(RoomAssignHook.Install(_mem), "Install room assignment lock");
        }
        else if (vanilla && RoomAssignHook.IsInstalled)
        {
            // Uninstalling frees the mailbox, so first take any assignment blocked before the option was known.
            // Uninstalls right away even without the PET resolved: left installed, the DeskBot's check-in would be
            // blocked too, and the room it then reads back for its dialogue would be unassigned.
            if (RoomAssignHook.PollAttemptedClass(_mem) is { } attemptedClass)
                _pendingVanillaRoomAssignmentClass = attemptedClass;

            ReportAction(RoomAssignHook.Uninstall(_mem), "Uninstall room assignment lock (vanilla staterooms)");
        }

        TryApplyPendingRoomAssignment();
    }

    /// <summary>Installs the travel skip if the seed has Quick Elevator or Quick Pellerator on, with only those halves
    /// enabled. Re-run once slot data arrives; until then the hook is left as it is.</summary>
    private void SyncTravelSkipHook()
    {
        if (!_mem.IsAttached || _apConnection.KnownSlotData is not { } slotData)
            return;

        bool lift = SlotDataFlag(slotData, "quick_elevator");
        bool pellerator = SlotDataFlag(slotData, "quick_pellerator");
        TravelSkipHook.SetEnabled(lift, pellerator);
        if ((lift || pellerator) && !TravelSkipHook.IsInstalled)
            ReportAction(TravelSkipHook.Install(_mem), "Install quick elevator/pellerator hook");
        else if (!lift && !pellerator && TravelSkipHook.IsInstalled)
            ReportAction(TravelSkipHook.Uninstall(_mem), "Uninstall quick elevator/pellerator hook (options off)");
    }

    /// <summary>Applies the Barbot vodka patch if the seed has Quick Barbot Freakout on. Re-run once slot data
    /// arrives; until then the patch is left as it is.</summary>
    private void SyncBarbotVodkaPatch()
    {
        if (!_mem.IsAttached || _apConnection.KnownSlotData is not { } slotData)
            return;

        bool enabled = SlotDataFlag(slotData, "quick_barbot_freakout");
        if (enabled && !BarbotVodkaPatch.IsInstalled)
            ReportAction(BarbotVodkaPatch.Install(_mem), "Install quick Barbot freakout patch");
        else if (!enabled && BarbotVodkaPatch.IsInstalled)
            ReportAction(BarbotVodkaPatch.Uninstall(_mem), "Uninstall quick Barbot freakout patch (option off)");
    }

    /// <summary>Installs the DeskBot class hook if the seed has item-gated class upgrades; under vanilla ones the real
    /// class is already what the DeskBot's upgrades need. Re-run once slot data arrives; until then the hook is left as
    /// it is.</summary>
    private void SyncDeskBotClassHook()
    {
        if (!_mem.IsAttached || _apConnection.KnownSlotData is not { } slotData)
            return;

        bool wanted = !ClassUpgradeTracker.IsVanilla(slotData);
        if (wanted && !DeskBotClassHook.IsInstalled)
            ReportAction(DeskBotClassHook.Install(_mem), "Install DeskBot class hook");
        else if (!wanted && DeskBotClassHook.IsInstalled)
            ReportAction(DeskBotClassHook.Uninstall(_mem), "Uninstall DeskBot class hook (vanilla class upgrades)");
    }

    /// <summary>A boolean slot data key. False when missing (older seeds) or malformed.</summary>
    private static bool SlotDataFlag(IReadOnlyDictionary<string, object> slotData, string key)
    {
        if (!slotData.TryGetValue(key, out object? raw))
            return false;
        try
        {
            return Convert.ToBoolean(raw);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Performs a room assignment RoomAssignHook blocked, for seeds with vanilla stateroom assignment, once
    /// the PET is resolved.</summary>
    private void TryApplyPendingRoomAssignment()
    {
        if (_pendingVanillaRoomAssignmentClass is not { } attemptedClass)
            return;
        if (_ctx.GameManager is not { } gameManager || _ctx.InventoryRoom is not { } petControlAddr)
            return;

        _pendingVanillaRoomAssignmentClass = null;
        bool ok = GameActions.AssignNextRoom(_mem, gameManager, petControlAddr, attemptedClass);
        ReportAction(ok, $"Stateroom assignment ({PassengerClassNames.GetName(attemptedClass)}) applied (vanilla staterooms)");
    }

    private void UninstallHooks()
    {
        if (TextCommandHook.IsInstalled)
        {
            TextCommandHook.Uninstall(_mem);
        }
        if (ClassUpgradeHook.IsInstalled)
        {
            ClassUpgradeHook.Uninstall(_mem);
        }
        if (MaitreDHook.IsInstalled)
        {
            MaitreDHook.Uninstall(_mem);
        }
        if (GetLiftEye2GateHook.IsInstalled)
        {
            GetLiftEye2GateHook.Uninstall(_mem);
        }
        if (RoomAssignHook.IsInstalled)
        {
            RoomAssignHook.Uninstall(_mem);
        }
        if (RoomGateHook.IsInstalled)
        {
            RoomGateHook.Uninstall(_mem);
        }
        if (TravelSkipHook.IsInstalled)
        {
            TravelSkipHook.Uninstall(_mem);
        }
        if (BarbotVodkaPatch.IsInstalled)
        {
            BarbotVodkaPatch.Uninstall(_mem);
        }
        if (BarbotPureePatch.IsInstalled)
        {
            BarbotPureePatch.Uninstall(_mem);
        }
        if (DeskBotMagazinePatch.IsInstalled)
        {
            DeskBotMagazinePatch.Uninstall(_mem);
        }
        if (DeskBotClassHook.IsInstalled)
        {
            DeskBotClassHook.Uninstall(_mem);
        }
        if (SaveLoadHook.IsInstalled)
        {
            ReleaseSaveLoadHook();
        }
        if (GameThreadHook.IsInstalled) // last: the PET message above may need it
        {
            GameThreadHook.Uninstall(_mem);
        }
    }

    /// <summary>Uninstalls <see cref="SaveLoadHook"/>, unless the game in the window is the slot's (being captured, or
    /// about to load the rebuild). Saved, it would land in the player's own slots, and ScummVM's autosave would
    /// overwrite theirs with it. So the hook stays, refusing saves until a load replaces the slot's game, and the next
    /// client takes it over.</summary>
    private void ReleaseSaveLoadHook()
    {
        bool slotsGame = _savelessSync.IsCapturing || _rebuildLoader.IsLoadRequested;
        if (!slotsGame || _mem.HasProcessExited())
        {
            SaveLoadHook.Uninstall(_mem);
            return;
        }

        if (SaveLoadHook.Hold(_mem))
        {
            AppendLog("SaveLoadHook: left installed, so saving stays disabled until another save is loaded");
            _ctx.ShowPetMessage("AP: Client detached. Saving stays disabled until you load another save or restart the game.");
        }
        else
        {
            AppendLog("SaveLoadHook: couldn't leave the hook to the game, so loading and saving stay disabled until the game restarts");
        }
    }

    private void ResetCachedState()
    {
        _lastRoomNodeView = null;
        _lastRoomFlags = null;
        _lastPassengerClass = null;
        _lastTitaniaRepaired = null;
        _lastMailItems = null;
        _playingUnconnected = false;
        _ctx.GameManager = null;
        _ctx.Project = null;
        _ctx.InventoryRoom = null;
        _ctx.MailManRoom = null;
        _ctx.CurrentRoomName = null;
        _movers = null;
        _conversationsAddrShown = false;
        _pendingVanillaRoomAssignmentClass = null;
        _itemsRefreshPending = false;
        _parrotHuntSync.Reset();
        _rebuildLoader.Reset(detaching: true);
        _savelessSync.Stop("the client detached");
        _itemSync.ClearTitaniaPartsInHand();
        _saveSeedGuard.Reset();
        GameState.ClearClassNameCache();
    }
}
