using System.Linq;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Models;
using Archipelago.MultiClient.Net.Packets;
using Newtonsoft.Json.Linq;

namespace StarshipTitanicAp;

public enum ApConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    ConnectionFailed,
}

/// <summary>Thin wrapper around an Archipelago.MultiClient.Net session, owning the connect/disconnect lifecycle.</summary>
public sealed class ArchipelagoConnection : IDisposable
{
    private const string GameName = "Starship Titanic";

    private const int SendTimeoutMs = 5000;

    private ArchipelagoSession? _session;
    private readonly LocationCheckQueue _checkQueue = new();

    public ApConnectionState State { get; private set; } = ApConnectionState.Disconnected;
    public string StatusMessage { get; private set; } = "Not connected";
    public ArchipelagoSession? Session => _session;
    public bool IsConnected => _session is not null;
    public int PendingCheckCount => _checkQueue.Count;

    /// <summary>Snapshot of every location name currently queued but not yet confirmed sent.</summary>
    public string[] GetPendingCheckNames() => _checkQueue.Snapshot().Select(c => c.LocationName).ToArray();

    /// <summary>Resolves an AP location name to its numeric id via the connected session's data package.</summary>
    public long? ResolveLocationId(string locationName)
    {
        if (_session is not { } session)
            return null;

        long id = session.Locations.GetLocationIdFromName(GameName, locationName);
        return id == -1 ? null : id;
    }

    /// <summary>Checked/total location counts for this slot.</summary>
    public (int Checked, int Total)? GetLocationCheckSummary()
    {
        if (_session is not { } session)
            return null;

        return (session.Locations.AllLocationsChecked.Count, session.Locations.AllLocations.Count);
    }

    /// <summary>The name of every location in this slot, checked or not.</summary>
    public string[] GetAllLocationNames()
    {
        if (_session is not { } session)
            return Array.Empty<string>();

        return session.Locations.AllLocations
            .Select(id => session.Locations.GetLocationNameFromId(id, GameName))
            .Where(name => name is not null)
            .ToArray()!;
    }

    /// <summary>Checked/total location counts for this slot, scoped to the given location names.</summary>
    public (int Checked, int Total)? GetLocationCheckSummary(IReadOnlyCollection<string> locationNames)
    {
        if (_session is not { } session)
            return null;

        var checkedIds = session.Locations.AllLocationsChecked;
        int total = 0;
        int checkedCount = 0;
        foreach (string name in locationNames)
        {
            long id = session.Locations.GetLocationIdFromName(GameName, name);
            if (id == -1)
                continue;
            total++;
            if (checkedIds.Contains(id))
                checkedCount++;
        }
        return (checkedCount, total);
    }

    /// <summary>Whether the server already has this location marked checked for this slot.</summary>
    public bool IsLocationChecked(string locationName)
    {
        if (_session is not { } session)
            return false;

        long id = session.Locations.GetLocationIdFromName(GameName, locationName);
        return id != -1 && session.Locations.AllLocationsChecked.Contains(id);
    }

    /// <summary>Whether this location is checked on the server, or queued for the current (or last connected) seed
    /// and just not sent yet - e.g. checked while offline.</summary>
    public bool IsLocationCheckedOrQueued(string locationName)
    {
        if (IsLocationChecked(locationName))
            return true;

        string? seedName = SeedName ?? _lastSeedName;
        return seedName is not null && _checkQueue.Contains(locationName, seedName);
    }

    /// <summary>Whether this slot's goal is complete: the server says so (which also covers a goal completed in an
    /// earlier session), it's been sent this session, or it's queued to be sent.</summary>
    public bool IsGoalComplete => _goalComplete || IsLocationCheckedOrQueued(LocationChecks.GoalLocationName);

    private volatile bool _goalComplete;

    /// <summary>Drops every queued-but-unsent location check without sending it.</summary>
    public void ClearPendingChecks() => _checkQueue.Clear();

    /// <summary>The slot data the server sent back on login.</summary>
    public IReadOnlyDictionary<string, object>? SlotData { get; private set; }

    /// <summary><see cref="SlotData"/>, or while disconnected the slot data of the most recent login - for the slot
    /// options the client must keep honouring offline.</summary>
    public IReadOnlyDictionary<string, object>? KnownSlotData => SlotData ?? _lastSlotData;

    private IReadOnlyDictionary<string, object>? _lastSlotData;

    /// <summary>The server's seed_name, captured once login succeeds.</summary>
    public string? SeedName { get; private set; }

    /// <summary>The server's canonical name for the logged-in slot, captured alongside <see cref="SeedName"/>.</summary>
    public string? SlotName { get; private set; }

    /// <summary>The seed_name of the most recent successful login, kept across disconnects so checks made offline
    /// are still tagged (and flushed) for the seed the save was verified against.</summary>
    private string? _lastSeedName;

    private bool _pendingChecksFlushedThisSession;

    private readonly object _itemsLock = new();
    private readonly List<string> _receivedItemNames = new();

    /// <summary>How many of the server's received items (in its order) have been taken in this connection.</summary>
    private int _itemsTaken;

    /// <summary>Snapshot of every item name received so far this connection, in order.</summary>
    public string[] GetReceivedItemNames()
    {
        lock (_itemsLock)
            return _receivedItemNames.ToArray();
    }

    /// <summary>The slot's hints. Empty while not connected.</summary>
    public HintTracker Hints { get; } = new();

    /// <summary>What a hint costs this slot, or 0 if they're free. 0 while not connected.</summary>
    public int HintCost => _session?.RoomState.HintCost ?? 0;

    /// <summary>The slot's current hint points. 0 while not connected.</summary>
    public int HintPoints => _session?.RoomState.HintPoints ?? 0;

    public event Action<ApConnectionState, string>? StateChanged;

    /// <summary>Fires for every server log-line the AP client library surfaces, with its colored parts.</summary>
    public event Action<LogMessage>? MessageReceived;

    /// <summary>Fires once per item as it's received.</summary>
    public event Action<string>? ItemReceived;

    /// <summary>Fires when the server reports more of this slot's locations as checked, whoever checked them, or the
    /// slot's goal as complete.</summary>
    public event Action? CheckedLocationsChanged;

    /// <summary>Fires when the server sends a new list of the slot's hints.</summary>
    public event Action? HintsChanged;

    /// <summary>Fires when a location check is newly added to the pending-check queue.</summary>
    public event Action<string>? CheckQueued;

    public async Task ConnectAsync(string server, string slot, string password)
    {
        if (string.IsNullOrWhiteSpace(server))
        {
            RaiseState(ApConnectionState.ConnectionFailed, "Server address is required");
            return;
        }
        if (string.IsNullOrWhiteSpace(slot))
        {
            RaiseState(ApConnectionState.ConnectionFailed, "Slot name is required");
            return;
        }

        DisconnectInternal();
        lock (_itemsLock)
        {
            _receivedItemNames.Clear();
            _itemsTaken = 0;
        }
        _goalComplete = false;
        Hints.Clear();

        RaiseState(ApConnectionState.Connecting, $"Connecting to {server}...");

        ArchipelagoSession session;
        try
        {
            session = ArchipelagoSessionFactory.CreateSession(server);
        }
        catch (Exception ex)
        {
            RaiseState(ApConnectionState.ConnectionFailed, $"Invalid server address: {ex.Message}");
            return;
        }

        session.Socket.SocketClosed += reason =>
        {
            if (ReferenceEquals(_session, session))
            {
                _session = null;
                SlotData = null;
                SeedName = null;
                SlotName = null;
                _pendingChecksFlushedThisSession = false;
                Hints.Clear();
                RaiseState(ApConnectionState.Disconnected, $"Disconnected: {reason}");
            }
        };

        session.Items.ItemReceived += helper =>
        {
            // Only drains the library's queue: items are taken by their place in the server's list instead, as
            // neither (item, location) nor (item, location, sender) tells copies apart - location ids are per game,
            // and every starting-inventory copy has location -2.
            helper.DequeueItem();

            var newNames = new List<string>();
            lock (_itemsLock)
            {
                var all = helper.AllItemsReceived;
                for (; _itemsTaken < all.Count; _itemsTaken++)
                {
                    if (all[_itemsTaken]?.ItemName is { } name)
                    {
                        _receivedItemNames.Add(name);
                        newNames.Add(name);
                    }
                }
            }
            foreach (string name in newNames)
                ItemReceived?.Invoke(name);
        };

        session.Locations.CheckedLocationsUpdated += _ => CheckedLocationsChanged?.Invoke();

        LoginResult result;
        try
        {
            result = await Task.Run(() => session.TryConnectAndLogin(
                GameName,
                slot,
                ItemsHandlingFlags.AllItems,
                password: string.IsNullOrEmpty(password) ? null : password));
        }
        catch (Exception ex)
        {
            result = new LoginFailure(ex.GetBaseException().Message);
        }

        if (result is LoginSuccessful refused && SavelessSeed.Refusal(refused.SlotData) is { } refusal)
        {
            try { await session.Socket.DisconnectAsync(); } catch { /* best-effort cleanup */ }
            RaiseState(ApConnectionState.ConnectionFailed, refusal);
            return;
        }

        if (result is LoginSuccessful success)
        {
            _session = session;
            SlotData = success.SlotData;
            SeedName = session.RoomState.Seed;
            SlotName = session.Players.GetPlayerName(success.Slot) ?? slot;
            _lastSeedName = SeedName;
            _lastSlotData = SlotData;
            session.MessageLog.OnMessageReceived += message => MessageReceived?.Invoke(message);
            session.DataStorage.TrackClientStatus(status =>
            {
                if (status != ArchipelagoClientState.ClientGoal || !ReferenceEquals(_session, session))
                    return;
                _goalComplete = true;
                CheckedLocationsChanged?.Invoke();
            });
            session.Hints.TrackHints(hints =>
            {
                if (!ReferenceEquals(_session, session))
                    return;
                Hints.Update((hints ?? Array.Empty<Hint>()).Select(hint => ResolveHint(session, hint)).ToArray());
                HintsChanged?.Invoke();
            });

            RaiseState(ApConnectionState.Connected, $"Connected as {slot}");
        }
        else
        {
            var failure = (LoginFailure)result;
            string detail = failure.Errors.Any()
                ? string.Join("; ", failure.Errors)
                : string.Join("; ", failure.ErrorCodes);
            if (string.IsNullOrEmpty(detail))
                detail = "Login failed";

            try { await session.Socket.DisconnectAsync(); } catch { /* best-effort cleanup */ }
            RaiseState(ApConnectionState.ConnectionFailed, detail);
        }
    }

    /// <summary>Reads slot-scoped data storage keys, as one snapshot of this connection. Null if not connected, or if
    /// the connection closed or changed slot before every key arrived (the values would mix two slots). A key that
    /// isn't stored reads as a null token.</summary>
    public async Task<Dictionary<string, JToken?>?> ReadSlotStorageAsync(IReadOnlyList<string> keys)
    {
        if (_session is not { } session)
            return null;

        var values = new Dictionary<string, JToken?>(StringComparer.Ordinal);
        try
        {
            foreach (string key in keys)
            {
                Task<JToken> read = session.DataStorage[Scope.Slot, key].GetAsync();
                if (await Task.WhenAny(read, Task.Delay(SendTimeoutMs)) != read)
                    return null;
                values[key] = await read;
            }
        }
        catch (Exception)
        {
            return null; // the socket closed mid-read
        }
        return ReferenceEquals(_session, session) ? values : null;
    }

    /// <summary>Replaces slot-scoped data storage keys, one Set each, sent in the order given, so a caller can put the
    /// key that commits the others last. A send that fails part way leaves the earlier keys sent and the later ones
    /// not. False if not connected to <paramref name="seedName"/> and <paramref name="slotName"/>, or the socket
    /// refused a send. The server doesn't confirm, so true means sent.</summary>
    public bool WriteSlotStorage(string seedName, string slotName, IReadOnlyList<KeyValuePair<string, JToken>> values)
    {
        if (_session is not { } session || SeedName != seedName || SlotName != slotName)
            return false;
        try
        {
            foreach ((string key, JToken value) in values)
                session.DataStorage[Scope.Slot, key] = value;
            return true;
        }
        catch (Exception)
        {
            return false; // the socket closed mid-send
        }
    }

    /// <summary>Sends a chat message to the server as a SayPacket.</summary>
    public bool SendCommand(string commandText)
    {
        if (_session is not { } session)
            return false;

        _ = TrySendAsync(session, () => session.Socket.SendPacket(new SayPacket { Text = commandText }));
        return true;
    }

    /// <summary>Asks the server to reveal a copy of one of this slot's items.</summary>
    public bool RequestItemHint(string itemName)
    {
        if (_session is null)
            return false;

        Hints.AddItemRequest(itemName);
        return SendCommand($"!hint {itemName}");
    }

    /// <summary>Asks the server to reveal what's in one of this slot's locations.</summary>
    public bool RequestLocationHint(string locationName)
    {
        if (_session is null)
            return false;

        Hints.AddLocationRequest(locationName);
        return SendCommand($"!hint_location {locationName}");
    }

    /// <summary>A name that can't be resolved shows as unknown rather than dropping the hint, which still counts.</summary>
    private static HintInfo ResolveHint(ArchipelagoSession session, Hint hint)
    {
        const string unknown = "Unknown";
        PlayerInfo self = session.Players.ActivePlayer;
        PlayerInfo? receiving = session.Players.GetPlayerInfo(hint.ReceivingPlayer);
        string? findingGame = session.Players.GetPlayerInfo(hint.FindingPlayer)?.Game;

        return new HintInfo(
            (receiving is null ? null : session.Items.GetItemName(hint.ItemId, receiving.Game)) ?? unknown,
            session.Players.GetPlayerAlias(hint.ReceivingPlayer) ?? unknown,
            receiving is not null && self.IsRelatedTo(receiving),
            (findingGame is null ? null : session.Locations.GetLocationNameFromId(hint.LocationId, findingGame)) ?? unknown,
            session.Players.GetPlayerAlias(hint.FindingPlayer) ?? unknown,
            hint.FindingPlayer == self.Slot,
            hint.FindingPlayer,
            hint.LocationId,
            hint.ItemFlags,
            hint.Found,
            hint.Entrance ?? "",
            hint.Status);
    }

    /// <summary>
    /// Reports a completed location check to the server, identified by its AP location name.
    /// "The End - Return Home" (<see cref="LocationChecks.GoalLocationName"/>), an event location with no
    /// network id, is routed to <see cref="ArchipelagoSession.SetGoalAchieved"/> instead.
    /// </summary>
    public bool SendLocationCheck(string locationName)
    {
        if (_checkQueue.Enqueue(locationName, SeedName ?? _lastSeedName))
            CheckQueued?.Invoke(locationName);

        if (_session is not { } session)
            return false;

        _ = SendLocationCheckAsync(session, locationName);
        return true;
    }

    private async Task SendLocationCheckAsync(ArchipelagoSession session, string locationName)
    {
        bool ok;
        if (string.Equals(locationName, LocationChecks.GoalLocationName, StringComparison.Ordinal))
            ok = await TrySendGoalAsync(session);
        else
        {
            long? locationId = ResolveLocationId(locationName);
            if (locationId is null)
                return;
            ok = await TrySendAsync(session, () => session.Locations.CompleteLocationChecks(locationId.Value));
        }

        if (ok)
            _checkQueue.Remove(locationName);
    }

    /// <summary>Tells this connection it's now safe to replay pending checks against the currently connected seed.</summary>
    public void NotifyGameVerifiedForSeed()
    {
        if (_session is not { } session)
            return;
        if (_pendingChecksFlushedThisSession)
            return;
        _pendingChecksFlushedThisSession = true;

        _ = FlushPendingChecksAsync(session);
    }

    /// <summary>Attempts to send every queued check tagged for the currently connected seed.</summary>
    private async Task FlushPendingChecksAsync(ArchipelagoSession session)
    {
        foreach (PendingCheck check in _checkQueue.Snapshot())
        {
            if (!ReferenceEquals(_session, session))
                return;

            // Only sends checks tagged with the currently connected seed; untagged (null) checks are skipped.
            if (check.SeedName is null || !string.Equals(check.SeedName, SeedName, StringComparison.Ordinal))
                continue;

            bool ok;
            if (string.Equals(check.LocationName, LocationChecks.GoalLocationName, StringComparison.Ordinal))
                ok = await TrySendGoalAsync(session);
            else
            {
                long id = session.Locations.GetLocationIdFromName(GameName, check.LocationName);
                if (id == -1)
                    continue;
                ok = await TrySendAsync(session, () => session.Locations.CompleteLocationChecks(id));
            }

            if (!ok)
                return;

            _checkQueue.Remove(check.LocationName);
        }
    }

    private async Task<bool> TrySendGoalAsync(ArchipelagoSession session)
    {
        bool ok = await TrySendAsync(session, () => session.SetGoalAchieved());
        if (ok)
            _goalComplete = true; // set before it leaves the queue, so IsGoalComplete doesn't wait on the server's reply
        return ok;
    }

    /// <summary>Runs a blocking send on a background thread with a bounded timeout.</summary>
    private async Task<bool> TrySendAsync(ArchipelagoSession session, Action send)
    {
        if (!ReferenceEquals(_session, session))
            return false;

        try
        {
            Task sendTask = Task.Run(send);
            Task finished = await Task.WhenAny(sendTask, Task.Delay(SendTimeoutMs));

            if (finished != sendTask)
            {
                HandleDeadConnection(session, "Connection lost (server not responding)");
                return false;
            }

            await sendTask;
            return true;
        }
        catch
        {
            HandleDeadConnection(session, "Connection lost (failed to reach server)");
            return false;
        }
    }

    private void HandleDeadConnection(ArchipelagoSession session, string message)
    {
        if (!ReferenceEquals(_session, session))
            return;

        _session = null;
        SlotData = null;
        SeedName = null;
        SlotName = null;
        _pendingChecksFlushedThisSession = false;
        Hints.Clear();
        RaiseState(ApConnectionState.Disconnected, message);

#pragma warning disable CS4014
        try { session.Socket.DisconnectAsync(); } catch { /* best-effort */ }
#pragma warning restore CS4014
    }

    public void Disconnect()
    {
        bool wasConnected = _session is not null;
        DisconnectInternal();
        if (wasConnected)
            RaiseState(ApConnectionState.Disconnected, "Disconnected");
    }

    private void DisconnectInternal()
    {
        if (_session is { } session)
        {
            _session = null;
            SlotData = null;
            SeedName = null;
            SlotName = null;
            _pendingChecksFlushedThisSession = false;
            Hints.Clear();

#pragma warning disable CS4014
            try { session.Socket.DisconnectAsync(); } catch { /* best-effort */ }
#pragma warning restore CS4014
        }
    }

    private void RaiseState(ApConnectionState state, string message)
    {
        State = state;
        StatusMessage = message;
        StateChanged?.Invoke(state, message);
    }

    public void Dispose() => DisconnectInternal();
}
