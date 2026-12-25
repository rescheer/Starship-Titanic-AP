using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StarshipTitanicAp;

/// <summary>The slot a rebuilt game belongs to, and the stored generation it was built from.</summary>
internal readonly record struct CaptureTarget(string Seed, string Slot, long SeedTag, long Generation);

/// <summary>Captures the running game's state into the slot's data storage keys (<see cref="SavelessState"/>), so the
/// next rebuild comes back to it. Only a game the client built for the slot is captured: one loaded from
/// <see cref="RebuildLoader"/>'s slot 100, or, for a slot's first game with Skip Intro off, the new game once its intro
/// reaches the Embarkation Lobby. Any other game would overwrite the slot's state with something unrelated.
///
/// A capture is taken when an item or check-in changes (polled), when the room changes, and on a timer, then written
/// once things have settled for a moment. Only keys whose value changed are sent, with the meta key and its next
/// generation. Each write reads the meta key first: if another client has written since, this one stops writing.
/// While disconnected, the latest capture waits and is written on reconnecting to the same slot.
///
/// The generation is also kept in the game's memory (<see cref="SaveSeedTag.ReadCaptureGeneration"/>), so a client
/// that attaches to a game another client was capturing, such as after a client restart, carries on from it. A game
/// of the slot's with no generation there isn't captured, and the player is told to /reload it.</summary>
internal sealed class SavelessSync
{
    private const int ItemPollTicks = 2 * ClientSession.InventoryIntervalTicks; // 2s
    private const int BackstopTicks = 30 * 20;      // 30s: catches a view change within a room
    private const int DebounceTicks = 20;           // 1s with no new change
    private const int MaxDelayTicks = 5 * 20;       // 5s from the first change, however busy
    private const int MinWriteGapTicks = 2 * 20;    // 2s between writes
    // The Embarkation Lobby, and its version before the opening credits, where the game first allows saving.
    private const int EmbarkationLobby = 2;
    private const int MoonEmbarkationLobby = 5;
    private const string SecondClassStateroom = "secClassState";
    private const string SecondClassLeaver = "SecClassRoomLeaver";

    // Declared before RebuildOutside, which copies them: static fields initialise in order.
    private static readonly RoomNodeView SgtLobbyView = new(11, 1, 2);
    private static readonly RoomNodeView SecondClassLobbyView = new(34, 8, 2);

    /// <summary>Rooms a rebuild mustn't put the player in, each with the lobby view it uses instead. A load during
    /// play sends no enter-room messages, and these rooms set state as the player walks in: the SGT stateroom's doors
    /// and way out (<c>CSGTDoors</c>, <c>CSGTNavigation</c>), and the little lifts' floors. Views picked in game.</summary>
    private static readonly Dictionary<string, RoomNodeView> RebuildOutside = new(StringComparer.Ordinal)
    {
        ["SGTState"] = SgtLobbyView,
        ["SGTLittleLift"] = SgtLobbyView,
        ["SecClassLittleLift"] = SecondClassLobbyView,
    };

    private readonly SessionContext _ctx;
    private readonly ClassSync _classSync;

    /// <summary>The rebuild <see cref="RebuildLoader"/> asked the game to load, until the tree is rebuilt.</summary>
    private CaptureTarget? _expected;

    /// <summary>The slot this game is captured for, or null when it isn't a game to capture.</summary>
    private CaptureTarget? _target;

    /// <summary>The project the target belongs to. Null straight after a rebuild loads, until the next tick sees its
    /// project.</summary>
    private long? _boundProject;

    /// <summary>A first game with Skip Intro off, its intro not yet over.</summary>
    private bool _waitingForLobby;

    /// <summary>The stored generation as this client last read or wrote it.</summary>
    private long _generation;

    /// <summary>The values last sent, as compact JSON, by key.</summary>
    private readonly Dictionary<string, string> _written = new(StringComparer.Ordinal);

    private int? _dirtySince;
    private int _lastDirty;
    private string? _dirtyCause;
    private int _lastWrite = int.MinValue / 2;
    private int _lastItemPoll;
    private int _lastBackstop;
    private int? _lastRoom;
    private bool _holdReported;

    /// <summary>The meta read before a write, and the values it's for.</summary>
    private Task<Dictionary<string, JToken?>?>? _metaRead;
    private Dictionary<string, JObject>? _writeValues;
    private string? _writeCause;

    private long? _leaverAddr;

    /// <summary>BeamBridge in the bound project, where the generation is kept, and whether it's there yet.</summary>
    private long? _beamBridgeAddr;
    private bool _generationMarked;

    /// <summary>The seed tag of the slot this tree was last checked against for a generation left by an earlier
    /// client, so connecting to another slot checks it again. Null until checked.</summary>
    private long? _resumeCheckedFor;

    public SavelessSync(SessionContext ctx, ClassSync classSync)
    {
        _ctx = ctx;
        _classSync = classSync;
    }

    /// <summary>Why capture stopped for good on this game, for the banner. Null while it's fine.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether this game is being captured (or will be, once its intro ends).</summary>
    public bool IsCapturing => _target is not null;

    /// <summary>Called by <see cref="RebuildLoader"/> when it asks the game to load a rebuild.</summary>
    public void ExpectRebuild(CaptureTarget target) => _expected = target;

    /// <summary>Called by <see cref="RebuildLoader"/> when it gives up on a requested load. The game that's running
    /// carries on being captured, or not, as before.</summary>
    public void CancelExpectedRebuild() => _expected = null;

    /// <summary>Called by <see cref="RebuildLoader"/> for a slot's first game with Skip Intro off: the running game is
    /// captured from the moment the intro reaches the Embarkation Lobby.</summary>
    public void StartAfterIntro(CaptureTarget target)
    {
        Start(target, _ctx.Project);
        _waitingForLobby = true;
        _ctx.Report.AppendLog("Saveless: capture starts once the intro reaches the Embarkation Lobby");
    }

    /// <summary>The game finished a load, or the client saw its project change. <paramref name="rebuildLoaded"/>:
    /// whether <see cref="RebuildLoader"/> had asked for a load, so this tree is the rebuild. Any other tree stops
    /// capture: the target belonged to the game it replaced.</summary>
    public void OnTreeReloaded(bool rebuildLoaded)
    {
        ForgetTreeAddresses();
        if (rebuildLoaded && _expected is { } expected)
        {
            _expected = null;
            Start(expected, project: null);
            _ctx.Report.AppendLog($"Saveless: capturing save data for slot {expected.Slot} from stored generation {expected.Generation}");
            return;
        }
        _expected = null;
        Stop(_target is null ? null : "another save was loaded");
    }

    /// <summary>The client found the game's project for the first time since attaching, as on the tick after a
    /// startup rebuild loads. Nothing was loaded by this, so the target and a pending rebuild both stay.</summary>
    public void OnProjectFound() => ForgetTreeAddresses();

    private void ForgetTreeAddresses()
    {
        _leaverAddr = null;
        _beamBridgeAddr = null;
        _generationMarked = false;
        _resumeCheckedFor = null;
        _lastRoom = null;
    }

    /// <summary>Stops capturing, as on detaching.</summary>
    public void Stop(string? why = null)
    {
        if (_target is not null && why is not null)
            _ctx.Report.AppendLog($"Saveless: stopped capturing, as {why}");
        _target = null;
        _expected = null;
        _boundProject = null;
        _waitingForLobby = false;
        _metaRead = null;
        _writeValues = null;
        _dirtySince = null;
        _dirtyCause = null;
        _holdReported = false;
        _written.Clear();
        _leaverAddr = null;
        _lastRoom = null;
        _beamBridgeAddr = null;
        _generationMarked = false;
        _resumeCheckedFor = null;
        Problem = null;
    }

    private void Start(CaptureTarget target, long? project)
    {
        Stop();
        _target = target;
        _boundProject = project;
        _generation = target.Generation;
        _lastItemPoll = _ctx.TickCount;
        _lastBackstop = _ctx.TickCount;
    }

    /// <summary>Runs each tick once the save/seed guard is Ok.</summary>
    public void Update(long gameManager, RoomNodeView? rnv)
    {
        if (_target is null && Problem is null)
            TryResume(gameManager);
        if (_target is not { } target || Problem is not null || _ctx.Project is not { } project)
            return;
        if (_boundProject is null)
            _boundProject = project;
        else if (_boundProject != project)
        {
            Stop("the game's object tree changed");
            return;
        }

        if (_metaRead is not null)
        {
            if (_metaRead.IsCompleted)
                FinishWrite(target);
            return;
        }

        if (!IsSafeToRead(gameManager) || rnv is not { } here)
            return;

        if (!_generationMarked)
        {
            MarkGeneration(project);
            _generationMarked = true; // once a failure is logged, it's only tried again after each write
        }

        if (_waitingForLobby)
        {
            if (here.Room is not (EmbarkationLobby or MoonEmbarkationLobby)
                || GameState.ReadPetActive(_ctx.Mem, gameManager) != true)
                return;
            _waitingForLobby = false;
            _ctx.Report.AppendLog("Saveless: the intro reached the Embarkation Lobby, so capture starts");
        }

        if (_written.Count == 0 && _dirtyCause is null)
            MarkDirty("capture started");
        if (here.Room != _lastRoom)
        {
            if (_lastRoom is not null)
                MarkDirty("room change");
            _lastRoom = here.Room;
        }
        if (_ctx.TickCount - _lastItemPoll >= ItemPollTicks)
        {
            _lastItemPoll = _ctx.TickCount;
            if (CaptureItems() is { } items && Changed(SavelessState.ItemsKey, SavelessState.EncodeItems(items)))
                MarkDirty("items");
            if (CaptureClass(gameManager) is { } stored && Changed(SavelessState.ClassKey, SavelessState.EncodeClass(stored)))
                MarkDirty("check-in");
            if (CaptureStaterooms() is { } rooms && Changed(SavelessState.StateroomsKey, SavelessState.EncodeStaterooms(rooms)))
                MarkDirty("staterooms");
            if (SavelessPuzzles.ReadFuseBox(_ctx.Mem, project) is { } fuseBox && Changed(SavelessState.FuseBoxKey, SavelessState.EncodeFuseBox(fuseBox)))
                MarkDirty("fuse box");
            if (SavelessPuzzles.ReadTitania(_ctx.Mem, project) is { } titania && Changed(SavelessState.TitaniaKey, SavelessState.EncodeTitania(titania)))
                MarkDirty("Titania");
            if (SavelessPuzzles.ReadSeason(_ctx.Mem, gameManager) is { } season && Changed(SavelessState.SeasonKey, SavelessState.EncodeSeason(season)))
                MarkDirty("season");
            if (SavelessPuzzles.ReadFan(_ctx.Mem, project) is { } fan && Changed(SavelessState.FanKey, SavelessState.EncodeFan(fan)))
                MarkDirty("fan");
            if (SavelessPuzzles.ReadBarbot(_ctx.Mem, project) is { } barbot && Changed(SavelessState.BarbotKey, SavelessState.EncodeBarbot(barbot)))
                MarkDirty("Barbot");
        }
        if (_ctx.TickCount - _lastBackstop >= BackstopTicks)
        {
            _lastBackstop = _ctx.TickCount;
            MarkDirty("timer");
        }

        if (_dirtySince is not { } since
            || (_ctx.TickCount - _lastDirty < DebounceTicks && _ctx.TickCount - since < MaxDelayTicks)
            || _ctx.TickCount - _lastWrite < MinWriteGapTicks)
            return;

        if (_ctx.Ap.SeedName != target.Seed || _ctx.Ap.SlotName != target.Slot)
        {
            if (!_holdReported)
            {
                _holdReported = true;
                _ctx.Report.AppendLog(_ctx.Ap.SeedName is null
                    ? "Saveless: not connected, so save data is held until the client reconnects"
                    : "Saveless: connected to another slot, so save data is held for its own slot");
            }
            return;
        }
        _holdReported = false;

        Dictionary<string, JObject> changed = CaptureChanged(gameManager, here);
        string cause = _dirtyCause ?? "timer";
        _dirtySince = null;
        _dirtyCause = null;
        if (changed.Count == 0)
            return;

        _writeValues = changed;
        _writeCause = cause;
        _metaRead = _ctx.Ap.ReadSlotStorageAsync([SavelessState.MetaKey]);
    }

    /// <summary>The game is running its loop in interactive mode, so the tree isn't mid-change for a cutscene or a
    /// load, and the PET and mail man are known.</summary>
    private bool IsSafeToRead(long gameManager) =>
        _ctx.InventoryRoom is not null && _ctx.MailManRoom is not null
        && GameThreadHook.IsPumping(_ctx.Mem)
        && _ctx.Mem.ReadInt32(gameManager + GameOffsets.GameMode) == GameOffsets.GameModeInteractive;

    private void MarkDirty(string cause)
    {
        _dirtySince ??= _ctx.TickCount;
        _lastDirty = _ctx.TickCount;
        _dirtyCause = _dirtyCause is null ? cause : _dirtyCause.Contains(cause) ? _dirtyCause : $"{_dirtyCause}, {cause}";
    }

    private bool Changed(string key, JObject value) =>
        !_written.TryGetValue(key, out string? last) || last != value.ToString(Formatting.None);

    /// <summary>Every key whose captured value differs from what was last written. A part that can't be read now is
    /// left out, keeping what's stored.</summary>
    private Dictionary<string, JObject> CaptureChanged(long gameManager, RoomNodeView here)
    {
        var values = new Dictionary<string, JObject>(StringComparer.Ordinal);
        if (CaptureItems() is { } items)
            values[SavelessState.ItemsKey] = SavelessState.EncodeItems(items);
        if (CapturePosition(here) is { } position)
            values[SavelessState.PositionKey] = SavelessState.EncodePosition(position);
        if (CaptureClass(gameManager) is { } stored)
            values[SavelessState.ClassKey] = SavelessState.EncodeClass(stored);
        if (CaptureStaterooms() is { } rooms)
            values[SavelessState.StateroomsKey] = SavelessState.EncodeStaterooms(rooms);
        if (SavelessPuzzles.ReadSeason(_ctx.Mem, gameManager) is { } season)
            values[SavelessState.SeasonKey] = SavelessState.EncodeSeason(season);
        if (_ctx.Project is { } project)
        {
            if (SavelessPuzzles.ReadFuseBox(_ctx.Mem, project) is { } fuseBox)
                values[SavelessState.FuseBoxKey] = SavelessState.EncodeFuseBox(fuseBox);
            if (SavelessPuzzles.ReadTitania(_ctx.Mem, project) is { } titania)
                values[SavelessState.TitaniaKey] = SavelessState.EncodeTitania(titania);
            if (SavelessPuzzles.ReadFan(_ctx.Mem, project) is { } fan)
                values[SavelessState.FanKey] = SavelessState.EncodeFan(fan);
            if (SavelessPuzzles.ReadBarbot(_ctx.Mem, project) is { } barbot)
                values[SavelessState.BarbotKey] = SavelessState.EncodeBarbot(barbot);
        }
        return values.Where(v => Changed(v.Key, v.Value)).ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
    }

    private void FinishWrite(CaptureTarget target)
    {
        Task<Dictionary<string, JToken?>?> read = _metaRead!;
        Dictionary<string, JObject> values = _writeValues!;
        string cause = _writeCause ?? "";
        _metaRead = null;
        _writeValues = null;

        Dictionary<string, JToken?>? result = read.Status == TaskStatus.RanToCompletion ? read.Result : null;
        if (result is null || _ctx.Ap.SeedName != target.Seed || _ctx.Ap.SlotName != target.Slot)
        {
            // Lost the connection mid-read: try again later with a fresh capture.
            _ctx.Report.AppendLog("Saveless: couldn't read the stored generation, will try again");
            MarkDirty(cause);
            return;
        }

        SavelessMeta? meta;
        try
        {
            meta = SavelessState.DecodeMeta(result.GetValueOrDefault(SavelessState.MetaKey));
        }
        catch (SavelessFormatException ex)
        {
            Fail(ex.UnknownVersion ? SavelessFormatException.NewerClientMessage : $"the stored save data is malformed: {ex.Message}");
            return;
        }

        long stored = meta?.Generation ?? 0;
        if (meta is { } m && m.SeedTag != target.SeedTag)
        {
            Fail("the stored save data now belongs to another seed or slot");
            return;
        }
        if (stored != _generation)
        {
            Fail($"another client has since stored save data for this slot, generation {stored} where {_generation} was expected");
            return;
        }

        long next = _generation + 1;
        // The meta key goes last: it's what says the other keys are this generation's. Should the send break part
        // way, the stored generation stays this client's, and the retry writes them again. Sent first, a broken send
        // would raise the stored generation without this client's, which reads as another game having saved and
        // stops capture.
        var send = new List<KeyValuePair<string, JToken>>(values.Count + 1);
        foreach ((string key, JObject value) in values)
            send.Add(new(key, value));
        send.Add(new(SavelessState.MetaKey, SavelessState.EncodeMeta(new SavelessMeta(next, target.SeedTag))));
        if (!_ctx.Ap.WriteSlotStorage(target.Seed, target.Slot, send))
        {
            _ctx.Report.AppendLog("Saveless: the write couldn't be sent, will try again");
            MarkDirty(cause);
            return;
        }

        _generation = next;
        _lastWrite = _ctx.TickCount;
        if (_ctx.Project is { } project)
            MarkGeneration(project);
        int bytes = 0;
        foreach ((string key, JToken value) in send)
        {
            string json = value.ToString(Formatting.None);
            bytes += json.Length;
            _written[key] = json;
        }
        string keys = string.Join(", ", values.Keys.Select(k => k.Replace("st_saveless_", "")));
        _ctx.Report.AppendLog($"Saveless: wrote generation {next} for {cause}: {keys}, {bytes} bytes");
    }

    /// <summary>For a game this client didn't load, which the guard has found to be the connected slot's: carries on
    /// capturing it from the generation an earlier client left in it. Without one, the game isn't captured, and the
    /// player is told so once. A game whose seed tag isn't the slot's is left alone, as the generation in it counts
    /// another slot's writes: the guard normally blocks it first, but not with its enforcement turned off.</summary>
    private void TryResume(long gameManager)
    {
        if (_expected is not null || _ctx.Project is not { } project
            || _ctx.Ap.SeedName is not { } seed || _ctx.Ap.SlotName is not { } slot)
            return;
        long seedTag = SaveSeedTag.ComputeSeedTag(seed, slot);
        if (_resumeCheckedFor == seedTag || !IsSafeToRead(gameManager))
            return;
        _resumeCheckedFor = seedTag;

        long? beamBridge = SaveSeedTag.FindBeamBridgeAddress(_ctx.Mem, project);
        if (beamBridge is not null && SaveSeedTag.ReadStoredSeedTag(_ctx.Mem, beamBridge.Value) != seedTag)
        {
            _ctx.Report.AppendLog($"Saveless: not resuming capture for slot {slot}, as the save data doesn't carry the slot's seed tag");
            return;
        }
        if (beamBridge is null || SaveSeedTag.ReadCaptureGeneration(_ctx.Mem, beamBridge.Value) is not { } generation)
        {
            Problem = "the client didn't build it";
            string message = "Save data isn't being stored on the server, as the client didn't build it. " +
                "Use /reload to load this slot's save data.";
            _ctx.Report.ReportAction(false, message);
            _ctx.Report.AppendServerLog($"CLIENT: {message}", bold: true);
            _ctx.ShowPetMessage($"AP: {message}");
            return;
        }

        Start(new CaptureTarget(seed, slot, seedTag, generation), project);
        _beamBridgeAddr = beamBridge;
        _generationMarked = true;
        _resumeCheckedFor = seedTag; // Start cleared it
        // A first game with Skip Intro off whose intro hasn't reached the lobby yet.
        _waitingForLobby = generation == 0 && GameState.ReadPetActive(_ctx.Mem, gameManager) != true;
        _ctx.Report.AppendLog($"Saveless: resuming capture for slot {slot} from generation {generation}, left by an earlier client");
    }

    /// <summary>Keeps the generation in the game, for a client that attaches later.</summary>
    private void MarkGeneration(long project)
    {
        _beamBridgeAddr ??= SaveSeedTag.FindBeamBridgeAddress(_ctx.Mem, project);
        if (_beamBridgeAddr is { } addr && SaveSeedTag.WriteCaptureGeneration(_ctx.Mem, addr, _generation))
            return;
        if (_generationMarked)
            return; // already said
        _ctx.Report.AppendLog("Saveless: couldn't write the generation to the save data, so a client that attaches later " +
            "won't resume capture");
    }

    private void Fail(string reason)
    {
        Problem = reason;
        string message = $"Save data stopped being stored on the server: {reason}. Use /reload to load the latest stored save data.";
        _ctx.Report.ReportAction(false, message);
        _ctx.Report.AppendServerLog($"CLIENT: {message}", bold: true);
        _ctx.ShowPetMessage($"AP: {message}");
    }

    /// <summary>Every tracked item's stored entry, or null if the tree couldn't be read whole.</summary>
    private Dictionary<string, StoredItem>? CaptureItems()
    {
        if (_ctx.Project is not { } project || _ctx.InventoryRoom is not { } pet || _ctx.MailManRoom is not { } mailMan)
            return null;

        var byName = new Dictionary<string, CarryItemLocation>(StringComparer.Ordinal);
        foreach (CarryItemLocation found in GameState.FindAllCarryItems(_ctx.Mem, project))
            byName.TryAdd(found.Name, found);

        var items = new Dictionary<string, StoredItem>(StringComparer.Ordinal);
        foreach (ItemDefinition definition in Items.All)
        {
            // Every item is in every game; one missing means the walk missed part of the tree.
            if (!byName.TryGetValue(definition.Name, out CarryItemLocation item))
                return null;

            LiveItemParent parent = item.ParentAddress == pet ? LiveItemParent.Inventory
                : item.ParentAddress == mailMan ? LiveItemParent.Mail
                : item.IsInHiddenRoom ? LiveItemParent.HiddenRoom
                : LiveItemParent.Elsewhere;
            ItemPersistedState state = GameActions.ReadItemPersistedState(_ctx.Mem, item.Address);
            StoredMail mail = parent == LiveItemParent.Mail ? ReadMail(item.Address) : default;
            StoredItem stored = SavelessCapture.Classify(parent, state, mail);
            if (stored != StoredItem.Untouched)
                items[definition.Name] = stored;
        }
        return items;
    }

    private StoredMail ReadMail(long item) => new(
        GameActions.IsItemVisible(_ctx.Mem, item),
        _ctx.Mem.ReadBytes(item + GameOffsets.ItemIsPendingMail, 1) is [not 0],
        unchecked((uint)(_ctx.Mem.ReadInt32(item + GameOffsets.ItemDestRoomFlags) ?? 0)),
        unchecked((uint)(_ctx.Mem.ReadInt32(item + GameOffsets.ItemRoomFlags) ?? 0)));

    private StoredPosition? CapturePosition(RoomNodeView here)
    {
        if (_ctx.InventoryRoom is not { } pet
            || GameState.ReadCurrentRoomFlags(_ctx.Mem, pet, _ctx.CurrentRoomName) is not { } locationCode
            || _ctx.Mem.ReadInt32(pet + GameOffsets.PetControlRoomsFloorNum) is not { } floor
            || _ctx.Mem.ReadInt32(pet + GameOffsets.PetControlRoomsElevatorNum) is not { } elevator
            || _ctx.Mem.ReadInt32(pet + GameOffsets.PetControlRoomsRoomNum) is not { } roomOnFloor
            || _ctx.Mem.ReadInt32(pet + GameOffsets.PetControlRoomsSublevel) is not { } sublevel
            || _ctx.Mem.ReadInt32(pet + GameOffsets.PetControlRoomsWellEntry) is not { } well)
            return null;
        if (_ctx.CurrentRoomName is { } roomName && RebuildOutside.TryGetValue(roomName, out RoomNodeView lobby))
        {
            // Both little lifts let the player out only on their ground floor, so in the lobby the sublevel is 1.
            here = lobby;
            sublevel = 1;
            locationCode = GameState.RoomFlagsAt(floor, elevator, roomOnFloor, sublevel);
        }
        // Rooms, nodes and views number from 1; anything less would load the engine's fallback, Home.
        if (here.Room < 1 || here.Node < 1 || here.View < 1 || floor < 0 || elevator < 0 || roomOnFloor < 0
            || sublevel < 0 || well < 0)
            return null;

        return new StoredPosition(here.Room, here.Node, here.View, floor, elevator, roomOnFloor, sublevel, well,
            locationCode, ReadSecondClassExit(), ReadFirstClassExit());
    }

    /// <summary><c>SecClassRoomLeaver</c>'s destination, which walking into a second-class stateroom sets.</summary>
    private string? ReadSecondClassExit()
    {
        if (_leaverAddr is null && _ctx.Project is { } project
            && GameState.FindRoomByName(_ctx.Mem, project, SecondClassStateroom) is { } room)
            _leaverAddr = GameState.FindDescendantByName(_ctx.Mem, room, SecondClassLeaver);
        return _leaverAddr is { } leaver ? ReadView(leaver + GameOffsets.MovePlayerToDestinationOffset) : null;
    }

    /// <summary><c>g_vm->_stateRoomExitView</c>, the first-class stateroom's way out.</summary>
    private string? ReadFirstClassExit()
    {
        long? vm = _ctx.Mem.ReadInt64(_ctx.Mem.ModuleBase + GameOffsets.Step1);
        return vm is null or 0 ? null : ReadView(vm.Value + GameOffsets.StateRoomExitView);
    }

    /// <summary>A "Room.Node N.Dir" view name, or null if the field doesn't hold one.</summary>
    private string? ReadView(long field) =>
        GameState.ReadCString(_ctx.Mem, field) is { } view && view.Count(c => c == '.') == 2 ? view : null;

    private StoredClass? CaptureClass(long gameManager) =>
        _classSync.IsCheckedIn(gameManager) is { } checkedIn ? new StoredClass(checkedIn) : null;

    /// <summary>The PET's room glyphs, with any glyph <see cref="ClassSync"/> is spoofing at its true mode. Null if the
    /// list can't be read whole, or holds a mode this client doesn't know, keeping what's stored.</summary>
    private List<StoredRoomGlyph>? CaptureStaterooms()
    {
        if (_ctx.InventoryRoom is not { } pet
            || GameActions.ReadAllGlyphs(_ctx.Mem, pet, SavelessState.MaxRoomGlyphs) is not { } glyphs)
            return null;
        var rooms = glyphs.Select(g => new StoredRoomGlyph(g.RoomFlags, _classSync.TrueGlyphMode(g.GlyphAddr, g.Mode))).ToList();
        return rooms.All(r => r.Mode is >= 0 and <= 2) ? rooms : null;
    }
}
