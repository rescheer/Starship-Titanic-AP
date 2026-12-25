using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.MessageLog.Parts;

namespace StarshipTitanicAp;

/// <summary>The client engine: attaches to the game, polls it every tick, and keeps it in sync with the AP server.
/// Owns no UI - forms subscribe to its events and read its state. Events are always raised on the UI thread.</summary>
internal sealed partial class ClientSession : IDisposable, ISessionReporter
{
    private const string ProcessName = "scummvm";
    private const int RoomNodeViewIntervalMs = 50;   // ~20Hz
    internal const int InventoryIntervalTicks = 20;  // every 20 * 50ms = 1s
    private const int MailIntervalTicks = 20;        // every 20 * 50ms = 1s
    private const int AutoAttachIntervalTicks = 20;  // every 20 * 50ms = 1s

    private readonly MemoryReader _mem = new();
    private readonly ArchipelagoConnection _apConnection = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = RoomNodeViewIntervalMs };
    private readonly SessionContext _ctx;
    private readonly SaveSeedGuard _saveSeedGuard;
    private readonly ClassSync _classSync;
    private readonly ItemSync _itemSync;
    private readonly ParrotHuntSync _parrotHuntSync;
    private readonly RebuildLoader _rebuildLoader;
    private readonly SavelessSync _savelessSync;
    private readonly ClientCommands _commands;
    private readonly AutoAttach _autoAttach = new(AutoAttachIntervalTicks);

    private readonly SynchronizationContext _uiContext;
    private readonly int _uiThreadId;

    private RoomNodeView? _lastRoomNodeView;
    private uint? _lastRoomFlags;
    private int? _lastPassengerClass;
    private bool? _lastTitaniaRepaired;
    private bool? _lastStarlingsPureed;
    private int? _lastSeason;
    private int _lastHintPoints;

    /// <summary>Display-only cache of the last RNV reported through <see cref="RoomNodeViewChanged"/>, updated every
    /// tick regardless of the save/seed guard. <see cref="_lastRoomNodeView"/> only advances once the guard is Ok.</summary>
    private RoomNodeView? _lastDisplayedRnv;

    private List<GameState.MailItem>? _lastMailItems;

    /// <summary>The Music Room's console button while the player is in the Music Room, else null.</summary>
    private long? _musicConsoleAddr;
    private bool _musicConsoleWasActive;

    private readonly HashSet<string> _sentRoomVisitChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<RoomNodeView> _sentPointOfInterestChecks = new();
    private int _lastTableAccessItemsCount = -1;

    /// <summary>Set on each AP connection so the room the player is already standing in gets its checks sent - but
    /// only from OnTick, once the save/seed guard has verified the save against the new seed.</summary>
    private bool _currentLocationChecksPending;

    private bool _conversationsAddrShown;

    /// <summary>The running game is being captured for no slot and is past the point where connecting would swap it, as last seen
    /// while not connected (see <see cref="PollPlayingUnconnected"/>).</summary>
    private bool _playingUnconnected;

    /// <summary>A room assignment RoomAssignHook blocked before the seed was known to have vanilla staterooms, held
    /// until the PET is resolved so it can be applied.</summary>
    private int? _pendingVanillaRoomAssignmentClass;

    private bool _readyToPlayLogged;

    private const int HeldPetMessageAfterDeliveryTicks = 5;                     // 5 * 50ms = 250ms
    private const int HeldPetMessageMaxTicks = 2 * InventoryIntervalTicks + 5;  // spans at least one ReconcileTrackedItems pass

    /// <summary>AP "you received" messages whose PET display waits for the item's inventory delivery, which would
    /// otherwise overwrite them with the item's name (see ReleaseHeldPetMessages).</summary>
    private readonly List<(string Text, int HeldTick)> _heldPetMessages = new();

    /// <summary>Must be created on the UI thread, after the first control exists (so a WinForms
    /// SynchronizationContext is installed).</summary>
    public ClientSession()
    {
        _uiContext = SynchronizationContext.Current
            ?? throw new InvalidOperationException("ClientSession must be created on the UI thread");
        _uiThreadId = Environment.CurrentManagedThreadId;
        Connection = ConnectionSettings.Load();
        _ctx = new SessionContext(_mem, _apConnection, Options, this);
        _saveSeedGuard = new SaveSeedGuard(_ctx);
        _classSync = new ClassSync(_ctx);
        _itemSync = new ItemSync(_ctx, _classSync);
        _parrotHuntSync = new ParrotHuntSync(_ctx);
        _savelessSync = new SavelessSync(_ctx, _classSync);
        _rebuildLoader = new RebuildLoader(_ctx, _classSync, _savelessSync);
        _commands = new ClientCommands(_ctx, _saveSeedGuard, _itemSync, _rebuildLoader);

        _timer.Tick += (_, _) => OnTick();
        _apConnection.StateChanged += (state, message) => RunOnUiThread(() => OnApStateChanged(state, message));
        _apConnection.MessageReceived += message => RunOnUiThread(() => OnApMessageReceived(message));
        _apConnection.ItemReceived += _ => RunOnUiThread(() => ItemReceived?.Invoke());
        _apConnection.CheckedLocationsChanged += () => RunOnUiThread(() => CheckedLocationsChanged?.Invoke());
        _apConnection.HintsChanged += () => RunOnUiThread(() => HintsChanged?.Invoke());
        _apConnection.CheckQueued += name =>
        {
            if (_apConnection.State != ApConnectionState.Connected)
                AppendServerLog($"CLIENT: Location check queued: {name}");
        };
    }

    // --- State for the UI ---

    internal MemoryReader Memory => _mem;
    internal ArchipelagoConnection Ap => _apConnection;
    internal ClientOptions Options { get; } = new();

    /// <summary>The server/slot/password last connected with (or loaded from <see cref="ConnectionSettings"/>).</summary>
    internal ConnectionSettings.Data Connection { get; private set; }

    /// <summary>One-line description of the attach state, e.g. "Attached (PID 1234, base 0x...)".</summary>
    internal string AttachStatus { get; private set; } = "Not attached";

    internal long? GameManager => _ctx.GameManager;
    internal long? Project => _ctx.Project;
    internal long? InventoryRoom => _ctx.InventoryRoom;
    internal long? MailManRoom => _ctx.MailManRoom;
    internal string? CurrentRoomName => _ctx.CurrentRoomName;
    internal SaveSeedGuardState SaveSeedGuardState => _saveSeedGuard.State;

    /// <summary>The game's current PassengerClass value, or null until it's been read since attaching.</summary>
    internal int? GamePassengerClass => _lastPassengerClass;

    /// <summary>The PET's room flags for where the player is standing, or null until they've been read since attaching.</summary>
    internal uint? GameRoomFlags => _lastRoomFlags;

    /// <summary>Whether Titania has been repaired in the loaded game, or null until it's been read since attaching or
    /// while on the main menu.</summary>
    internal bool? GameTitaniaRepaired => _lastTitaniaRepaired;

    /// <summary>See <see cref="ItemSync.TitaniaPartsInHand"/>.</summary>
    internal IReadOnlySet<string>? TitaniaPartsInHand => _itemSync.TitaniaPartsInHand;

    // --- Events for the UI ---

    /// <summary>A user-facing action (or automatic sync step) finished: (succeeded, description).</summary>
    internal event Action<bool, string>? ActionReported;

    /// <summary>A PET talk command was captured by TextCommandHook (with how it was handled).</summary>
    internal event Action<string>? CommandCaptured;

    /// <summary>A line for the diagnostic log.</summary>
    internal event Action<string>? DebugLog;

    /// <summary>A line for the player-facing server log: (text, bold).</summary>
    internal event Action<string, bool>? ServerLog;

    /// <summary>An AP server message for the player-facing server log, split into its colored parts.</summary>
    internal event Action<MessagePart[]>? ServerLogMessage;

    /// <summary>An AP server message about an item sent to or from this slot, or a hint involving it.</summary>
    internal event Action<MessagePart[]>? ActivePlayerMessage;

    /// <summary>A tracked game address was resolved or cleared: (label, address or null).</summary>
    internal event Action<string, long?>? AddressChanged;

    /// <summary>Attached or detached (or an attach attempt failed); see <see cref="AttachStatus"/>.</summary>
    internal event Action? AttachChanged;

    internal event Action<ApConnectionState, string>? ApStateChanged;
    internal event Action? ItemReceived;
    internal event Action? CheckedLocationsChanged;

    /// <summary>The hints, the requests for them or the hint points changed.</summary>
    internal event Action? HintsChanged;

    internal event Action? PendingChecksChanged;
    internal event Action? TitaniaPartsChanged;

    /// <summary>Items were moved around in the game tree; any item listing is stale.</summary>
    internal event Action? ItemsChanged;

    /// <summary>A load replaced the game tree, so every item address read before it is freed memory. Nothing may be
    /// read from the tree yet: <see cref="ItemsChanged"/> follows once the new tree's PET is resolved.</summary>
    internal event Action? TreeReloaded;

    /// <summary>Set by a tree reload, until the new tree's PET is resolved and <see cref="ItemsChanged"/> raised.</summary>
    private bool _itemsRefreshPending;

    /// <summary>The mail system's contents changed. Null while CMailMan isn't resolved.</summary>
    internal event Action<List<GameState.MailItem>?>? MailChanged;

    /// <summary>The player's (Room, Node, View) changed, or null with a reason while it can't be read.</summary>
    internal event Action<RoomNodeView?, string?>? RoomNodeViewChanged;

    internal event Action<uint>? RoomFlagsChanged;
    internal event Action<int>? PassengerClassChanged;

    /// <summary>Raised once per tick that got far enough to evaluate the save/seed guard.</summary>
    internal event Action? Ticked;

    // --- Lifecycle ---

    /// <summary>Starts ticking and makes the first attach attempt. Subscribe to events first.</summary>
    internal void Start()
    {
        _timer.Start();
        Attach();
    }

    /// <summary>Handles a line typed in the client's chat box: runs it if it's a client command (see
    /// <see cref="ClientCommands"/>), otherwise sends it to the AP server unchanged. False if it couldn't be sent.</summary>
    internal bool SubmitChat(string text)
    {
        if (_commands.Find(text) is { } runCommand)
        {
            runCommand();
            return true;
        }
        return _apConnection.SendCommand(text);
    }

    /// <summary>The red banner, or null to hide it. The game's saves can't be protected, which only restarting the game
    /// fixes; or a game is being played without a connection; or, with the "Load this slot's save data" link, the last rebuild failed, the game isn't being captured, or it
    /// belongs to another seed or slot.</summary>
    internal Banner? SyncBanner =>
        _mem.IsAttached && !SaveLoadHook.IsInstalled
            ? Banner.WithHint("Couldn't protect your vanilla saves, so sync is disabled",
                "Restart the game. Your vanilla saves are safe.")
        : _playingUnconnected && _apConnection.SeedName is null
            ? Banner.WithHint("Not connected to AP, so progress in this game won't be kept",
                "Connect to load your slot's save data.")
        : _rebuildLoader.LastFailure is not null ? Banner.WithSyncLink("Couldn't load this slot's save data. See the log")
        : _savelessSync.Problem is not null ? Banner.WithSyncLink("Save data isn't being stored on the server. See the log")
        : Options.EnforceSaveSeedGuard && _saveSeedGuard.State == SaveSeedGuardState.Blocked
            ? Banner.WithSyncLink($"{_saveSeedGuard.BlockedSummary}. AP sync is paused")
        : null;

    /// <summary>The client's reload button and the banner's link: the same as /reload.</summary>
    internal void RequestReload()
    {
        string message = _rebuildLoader.RequestReload();
        AppendServerLog($"CLIENT: {message}");
    }

    internal void Connect(string server, string slot, string password)
    {
        Connection = new ConnectionSettings.Data { Server = server.Trim(), Slot = slot.Trim(), Password = password, HideConnectionInfo = Connection.HideConnectionInfo };
        _ = _apConnection.ConnectAsync(Connection.Server, Connection.Slot, Connection.Password);
    }

    /// <summary>Hides or shows the slot and server in the main window. Saves <see cref="Connection"/>, so it's only for
    /// while connected: a server/slot/password that hasn't connected yet shouldn't be saved.</summary>
    internal void ToggleConnectionInfoHidden()
    {
        Connection.HideConnectionInfo = !Connection.HideConnectionInfo;
        ConnectionSettings.Save(Connection);
    }

    public void Dispose()
    {
        UninstallHooks();
        _timer.Stop();
        _timer.Dispose();
        _mem.Dispose();
        _apConnection.Dispose();
    }

    /// <summary>Handles ArchipelagoConnection.StateChanged.</summary>
    private void OnApStateChanged(ApConnectionState state, string message)
    {
        ApStateChanged?.Invoke(state, message);

        switch (state)
        {
            case ApConnectionState.Connecting:
                _readyToPlayLogged = false;
                break;
            case ApConnectionState.Connected:
                _autoAttach.Resume();
                _sentRoomVisitChecks.Clear();
                _sentPointOfInterestChecks.Clear();
                _saveSeedGuard.Reset();
                _rebuildLoader.ClearFailure();
                _classSync.ResyncFromItems();
                _parrotHuntSync.ResyncFromItems();
                SyncRoomAssignHook();
                SyncTravelSkipHook();
                SyncBarbotVodkaPatch();
                SyncDeskBotClassHook();
                _lastTableAccessItemsCount = -1;
                _currentLocationChecksPending = true;
                NotifyPendingChecksChanged();
                ConnectionSettings.Save(Connection);
                AppendServerLog($"CLIENT: Connected to Archipelago ({message})");
                CheckReadyToPlay();
                break;
            case ApConnectionState.ConnectionFailed:
                _readyToPlayLogged = false;
                AppendServerLog($"CLIENT: Failed to connect to Archipelago: {message}");
                break;
            case ApConnectionState.Disconnected:
            default:
                _readyToPlayLogged = false;
                AppendServerLog($"CLIENT: Disconnected from Archipelago ({message})");
                break;
        }
    }

    /// <summary>Handles ArchipelagoConnection.MessageReceived.</summary>
    private void OnApMessageReceived(LogMessage message)
    {
        string text = message.ToString();
        AppendLog($"AP: {text}");
        ServerLogMessage?.Invoke(message.Parts);
        if (message is ItemSendLogMessage { IsRelatedToActivePlayer: true })
            ActivePlayerMessage?.Invoke(message.Parts);

        if (!_mem.IsAttached)
            return;

        if (message is ItemSendLogMessage itemSend and not HintItemSendLogMessage
            && itemSend.IsReceiverTheActivePlayer
            && _itemSync.DeliversToInventoryOnGrant(itemSend.Item.ItemName))
        {
            _heldPetMessages.Add((text, _ctx.TickCount));
            return;
        }

        DisplayApMessageInPet(text);
    }

    private void DisplayApMessageInPet(string text)
    {
        bool ok = _ctx.InventoryRoom is not null && GameActions.DisplayMessageSmart(_mem, _ctx.InventoryRoom.Value, text);

        if (!ok)
            ReportAction(false, $"Failed to display AP message: \"{text}\"");
    }

    /// <summary>Shows held AP messages once the inventory delivery they announce has had time to put the item's name
    /// in the PET, or once that delivery has had long enough to happen without it (e.g. the item was already
    /// in the inventory).</summary>
    private void ReleaseHeldPetMessages()
    {
        if (_heldPetMessages.Count == 0)
            return;

        int? lastDelivery = _itemSync.LastInventoryDeliveryTick;
        while (_heldPetMessages.Count > 0)
        {
            (string text, int heldTick) = _heldPetMessages[0];
            bool due = lastDelivery >= heldTick
                ? _ctx.TickCount >= lastDelivery + HeldPetMessageAfterDeliveryTicks
                : _ctx.TickCount >= heldTick + HeldPetMessageMaxTicks;
            if (!due)
                break;

            _heldPetMessages.RemoveAt(0);
            DisplayApMessageInPet(text);
        }
    }

    /// <summary>Logs "Ready to Play!" to the server log the moment both the game attach and the AP connection are simultaneously up.</summary>
    private void CheckReadyToPlay()
    {
        if (_readyToPlayLogged)
            return;
        if (!_mem.IsAttached || _apConnection.State != ApConnectionState.Connected)
            return;
        if (!SaveLoadHook.IsInstalled)
            return; // nothing syncs to a game whose saves can't be protected

        _readyToPlayLogged = true;
        AppendServerLog("Ready to Play!", bold: true);
    }

    // --- Raising events ---

    private void RunOnUiThread(Action action)
    {
        if (Environment.CurrentManagedThreadId == _uiThreadId)
            action();
        else
            _uiContext.Post(_ => action(), null);
    }

    private void ReportAction(bool ok, string what) => ActionReported?.Invoke(ok, what);

    private void ReportCapturedCommand(string command) => CommandCaptured?.Invoke(command);

    private void AppendLog(string line) => RunOnUiThread(() => DebugLog?.Invoke(line));

    private void AppendServerLog(string line, bool bold = false) => RunOnUiThread(() => ServerLog?.Invoke(line, bold));

    void ISessionReporter.ReportAction(bool ok, string what) => ReportAction(ok, what);
    void ISessionReporter.AppendLog(string line) => AppendLog(line);
    void ISessionReporter.AppendServerLog(string line, bool bold) => AppendServerLog(line, bold);
    void ISessionReporter.NotifyPendingChecksChanged() => NotifyPendingChecksChanged();
    void ISessionReporter.NotifyItemsChanged() => NotifyItemsChanged();
    void ISessionReporter.NotifyMailChanged() => InvalidateMail();
    void ISessionReporter.NotifyTitaniaPartsChanged() => TitaniaPartsChanged?.Invoke();

    private void ReportAddress(string label, long? value) => AddressChanged?.Invoke(label, value);

    private void NotifyPendingChecksChanged() => PendingChecksChanged?.Invoke();

    private void NotifyItemsChanged() => ItemsChanged?.Invoke();
}
