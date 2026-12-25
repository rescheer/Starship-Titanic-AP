using Newtonsoft.Json.Linq;

namespace StarshipTitanicAp;

/// <summary>Where the rebuild puts an item.</summary>
internal enum ItemPlace
{
    /// <summary>Where newgame.st has it.</summary>
    Home,
    Hidden,
    Mail,
    Inventory,
}

/// <summary>One tracked item as stored: its place, and its <see cref="ItemPersistedState"/>, which the rebuild writes
/// to the item's <c>_unused4</c>. <paramref name="Mail"/> is set for an item in the mail, and only then.</summary>
internal readonly record struct StoredItem(ItemPlace Place, ItemPersistedState State, StoredMail? Mail = null)
{
    /// <summary>An item still where newgame.st has it, with nothing recorded. Items like this aren't stored.</summary>
    public static readonly StoredItem Untouched = new(ItemPlace.Home, ItemPersistedState.None);
}

/// <summary>An item's mail fields. Mail waiting at a station has <see cref="Pending"/> off and the station's code in
/// <see cref="RoomFlags"/>, which is how the client delivers. Mail the player sends is pending, with its destination
/// in <see cref="DestRoomFlags"/> (<c>CMailMan::setMailDest</c>). <see cref="Visible"/> differs between mail items, so
/// it's kept too.</summary>
internal readonly record struct StoredMail(bool Visible, bool Pending, uint DestRoomFlags, uint RoomFlags);

/// <summary>The player's location: the room, node and view <c>CGameLocation::save</c> writes, and where the PET's
/// rooms area (<c>CPetRooms</c>) puts the player: the floor, elevator, room on the floor, sublevel and well, and the
/// current location's room code. Without those, the 2nd class lobby has no elevator or floor.
///
/// The exits are the way out of a stateroom, set as the player walks in: <c>SecClassRoomLeaver</c>'s destination
/// in second class, and <c>g_vm->_stateRoomExitView</c> in first. Null leaves the base save's.</summary>
internal readonly record struct StoredPosition(
    int Room,
    int Node,
    int View,
    int Floor,
    int Elevator,
    int RoomOnFloor,
    int Sublevel,
    int WellEntry,
    uint LocationCode,
    string? SecondClassExit = null,
    string? FirstClassExit = null);

/// <summary>What the stored state holds about the player's class: only whether they've checked in with the DeskBot,
/// which no check shows.</summary>
internal readonly record struct StoredClass(bool CheckedIn);

/// <summary>One of the PET's room glyphs (<c>CPetRoomsGlyph</c>): a room's code and its mode, 0 unassigned, 1 the
/// player's assigned stateroom, 2 one assigned before. <c>CPetRooms::save</c> writes them in the list's order.</summary>
internal readonly record struct StoredRoomGlyph(uint RoomFlags, int Mode);

/// <summary>The bookkeeping that goes with the stored state.</summary>
/// <param name="Generation">Goes up by one with each write. A client that finds a higher number stored than its own
/// has been overtaken by another, and stops writing.</param>
/// <param name="SeedTag">The <see cref="SaveSeedTag"/> of the slot the state belongs to.</param>
internal readonly record struct SavelessMeta(long Generation, long SeedTag);

/// <summary>Everything a rebuild reads, decoded. A slot's first game has none of it.</summary>
internal sealed record StoredSnapshot(
    SavelessMeta? Meta,
    IReadOnlyDictionary<string, StoredItem> Items,
    StoredPosition? Position,
    StoredClass? Class,
    IReadOnlyList<StoredRoomGlyph>? Staterooms = null,
    StoredFuseBox? FuseBox = null,
    StoredTitania? Titania = null,
    StoredSeason? Season = null,
    StoredFan? Fan = null,
    StoredBarbot? Barbot = null)
{
    /// <summary>Nothing stored yet: the slot hasn't had a game captured.</summary>
    public bool IsEmpty => Meta is null && Items.Count == 0 && Position is null && Class is null && Staterooms is null
        && FuseBox is null && Titania is null && Season is null && Fan is null && Barbot is null;

    /// <summary>Decodes the values of <see cref="SavelessState.RebuildKeys"/>; a key missing from
    /// <paramref name="values"/> reads as not stored. Throws <see cref="SavelessFormatException"/>.</summary>
    public static StoredSnapshot Decode(IReadOnlyDictionary<string, JToken?> values)
    {
        JToken? Get(string key) => values.TryGetValue(key, out JToken? value) ? value : null;
        return new StoredSnapshot(
            SavelessState.DecodeMeta(Get(SavelessState.MetaKey)),
            SavelessState.DecodeItems(Get(SavelessState.ItemsKey)),
            SavelessState.DecodePosition(Get(SavelessState.PositionKey)),
            SavelessState.DecodeClass(Get(SavelessState.ClassKey)),
            SavelessState.DecodeStaterooms(Get(SavelessState.StateroomsKey)),
            SavelessState.DecodeFuseBox(Get(SavelessState.FuseBoxKey)),
            SavelessState.DecodeTitania(Get(SavelessState.TitaniaKey)),
            SavelessState.DecodeSeason(Get(SavelessState.SeasonKey)),
            SavelessState.DecodeFan(Get(SavelessState.FanKey)),
            SavelessState.DecodeBarbot(Get(SavelessState.BarbotKey)));
    }
}

/// <summary>Thrown when a stored value can't be read: <see cref="UnknownVersion"/> if a newer client wrote it, or
/// otherwise because it's malformed.</summary>
internal sealed class SavelessFormatException(string key, string message, bool unknownVersion = false)
    : Exception($"{key}: {message}")
{
    public string Key { get; } = key;

    public bool UnknownVersion { get; } = unknownVersion;

    /// <summary>What to tell the player for an <see cref="UnknownVersion"/> value.</summary>
    public const string NewerClientMessage = "it was stored by a newer client. Update the client";
}

/// <summary>Turns the saveless state into the values kept in AP data storage, and back. There's one key per area, so a
/// later milestone adds keys rather than changing these. Each value is a JSON object carrying its own format version
/// in "v", since each key is written on its own. The keys are slot-scoped when they're read and written.
///
/// A key that isn't stored yet (a slot's first game) decodes as empty: no meta, no items moved, no position.</summary>
internal static class SavelessState
{
    /// <summary>The format version this client writes and reads. Raise it when a value's shape changes.</summary>
    public const int FormatVersion = 1;

    public const string MetaKey = "st_saveless_meta";
    public const string ItemsKey = "st_saveless_items";
    public const string PositionKey = "st_saveless_position";
    public const string ClassKey = "st_saveless_class";
    public const string StateroomsKey = "st_saveless_staterooms";

    public const string FuseBoxKey = "st_saveless_fuse_box";
    public const string TitaniaKey = "st_saveless_titania";
    public const string SeasonKey = "st_saveless_season";
    public const string FanKey = "st_saveless_fan";
    public const string BarbotKey = "st_saveless_barbot";

    /// <summary>Every key a rebuild reads.</summary>
    public static readonly IReadOnlyList<string> RebuildKeys =
        [MetaKey, ItemsKey, PositionKey, ClassKey, StateroomsKey, FuseBoxKey, TitaniaKey, SeasonKey, FanKey, BarbotKey];

    /// <summary>The most room glyphs a stored value may hold. <c>CPetRooms::addRoom</c> keeps at most 32.</summary>
    public const int MaxRoomGlyphs = 32;

    private const string VersionField = "v";

    // Meta: {"v": 1, "generation": 12, "seed_tag": 1234567}
    public static JObject EncodeMeta(SavelessMeta meta) => new()
    {
        [VersionField] = FormatVersion,
        ["generation"] = meta.Generation,
        ["seed_tag"] = meta.SeedTag,
    };

    public static SavelessMeta? DecodeMeta(JToken? value)
    {
        if (Open(MetaKey, value) is not JObject o)
            return null;
        return new SavelessMeta(
            ReadLong(MetaKey, o, "generation", min: 0),
            ReadLong(MetaKey, o, "seed_tag", min: 1));
    }

    // Items: {"v": 1, "items": {"Lemon": {"place": "Inventory", "state": 259}, ...}}, sorted by name, leaving out
    // items still at home with nothing recorded. A mail item adds
    // "mail": {"visible": true, "pending": false, "dest": 0, "room_flags": 838001}.
    /// <summary>Throws ArgumentException for a mail item without its mail fields, or another item with them.</summary>
    public static JObject EncodeItems(IReadOnlyDictionary<string, StoredItem> items)
    {
        var encoded = new JObject();
        foreach ((string name, StoredItem item) in items.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            if ((item.Place == ItemPlace.Mail) != (item.Mail is not null))
                throw new ArgumentException($"{name}: mail fields go with the Mail place, and only with it", nameof(items));
            if (item == StoredItem.Untouched)
                continue;
            var entry = new JObject
            {
                ["place"] = item.Place.ToString(),
                ["state"] = item.State.Encode(),
            };
            if (item.Mail is StoredMail mail)
            {
                entry["mail"] = new JObject
                {
                    ["visible"] = mail.Visible,
                    ["pending"] = mail.Pending,
                    ["dest"] = mail.DestRoomFlags,
                    ["room_flags"] = mail.RoomFlags,
                };
            }
            encoded[name] = entry;
        }
        return new JObject { [VersionField] = FormatVersion, ["items"] = encoded };
    }

    /// <summary>The stored items by name. An item that isn't listed is <see cref="StoredItem.Untouched"/>. Names aren't
    /// checked against <see cref="Items"/>, so the rebuild can report any it doesn't know.</summary>
    public static Dictionary<string, StoredItem> DecodeItems(JToken? value)
    {
        var items = new Dictionary<string, StoredItem>(StringComparer.Ordinal);
        if (Open(ItemsKey, value) is not JObject o)
            return items;
        if (o["items"] is not JObject list)
            throw new SavelessFormatException(ItemsKey, "\"items\" is missing or not an object");

        foreach ((string name, JToken? entry) in list)
        {
            if (entry is not JObject e)
                throw new SavelessFormatException(ItemsKey, $"{name} is not an object");
            // Matched by exact name: Enum.TryParse would also take numbers and comma lists.
            string? placeName = e["place"] is { Type: JTokenType.String } placeToken ? (string?)placeToken : null;
            if (placeName is null || !Enum.GetNames<ItemPlace>().Contains(placeName, StringComparer.Ordinal))
                throw new SavelessFormatException(ItemsKey, $"{name} has no known place");
            ItemPlace place = Enum.Parse<ItemPlace>(placeName);

            int raw = (int)ReadLong(ItemsKey, e, "state", min: int.MinValue, max: int.MaxValue, what: name);
            ItemPersistedState state = ItemPersistedState.Decode(raw);
            if (state.Encode() != raw || !Enum.IsDefined(state.Stage) || !Enum.IsDefined(state.PulledFrom))
                throw new SavelessFormatException(ItemsKey, $"{name}'s state {raw} isn't one this client knows");
            StoredMail? mail = null;
            if (place == ItemPlace.Mail)
            {
                if (e["mail"] is not JObject m)
                    throw new SavelessFormatException(ItemsKey, $"{name} is in the mail without its mail fields");
                mail = new StoredMail(
                    ReadBool(ItemsKey, m, "visible", name),
                    ReadBool(ItemsKey, m, "pending", name),
                    (uint)ReadLong(ItemsKey, m, "dest", min: 0, max: uint.MaxValue, what: name),
                    (uint)ReadLong(ItemsKey, m, "room_flags", min: 0, max: uint.MaxValue, what: name));
            }
            else if (e["mail"] is not null)
                throw new SavelessFormatException(ItemsKey, $"{name} has mail fields but isn't in the mail");
            items[name] = new StoredItem(place, state, mail);
        }
        return items;
    }

    // Position: {"v": 1, "room": 6, "node": 1, "view": 2, "floor": 20, "elevator": 1, "room_on_floor": 3,
    // "sublevel": 1, "well": 1, "location_code": 188418, "second_class_exit": "2ndClassLobby.Node 5.S"}, with each
    // exit left out when it's null.
    public static JObject EncodePosition(StoredPosition position)
    {
        var o = new JObject
        {
            [VersionField] = FormatVersion,
            ["room"] = position.Room,
            ["node"] = position.Node,
            ["view"] = position.View,
            ["floor"] = position.Floor,
            ["elevator"] = position.Elevator,
            ["room_on_floor"] = position.RoomOnFloor,
            ["sublevel"] = position.Sublevel,
            ["well"] = position.WellEntry,
            ["location_code"] = position.LocationCode,
        };
        if (position.SecondClassExit is string second)
            o["second_class_exit"] = second;
        if (position.FirstClassExit is string first)
            o["first_class_exit"] = first;
        return o;
    }

    public static StoredPosition? DecodePosition(JToken? value)
    {
        if (Open(PositionKey, value) is not JObject o)
            return null;
        int Number(string field) => (int)ReadLong(PositionKey, o, field, min: 0, max: int.MaxValue);
        return new StoredPosition(
            Number("room"), Number("node"), Number("view"),
            Number("floor"), Number("elevator"), Number("room_on_floor"), Number("sublevel"), Number("well"),
            (uint)ReadLong(PositionKey, o, "location_code", min: 0, max: uint.MaxValue),
            ReadOptionalString(PositionKey, o, "second_class_exit"),
            ReadOptionalString(PositionKey, o, "first_class_exit"));
    }

    // Class: {"v": 1, "checked_in": true}. Checks can't show check-in, which isn't a location. The class itself comes
    // from items or upgrade checks (ClassSync), so it isn't stored.
    public static JObject EncodeClass(StoredClass stored) => new()
    {
        [VersionField] = FormatVersion,
        ["checked_in"] = stored.CheckedIn,
    };

    public static StoredClass? DecodeClass(JToken? value) =>
        Open(ClassKey, value) is JObject o ? new StoredClass(ReadBool(ClassKey, o, "checked_in", "the class")) : null;

    // Staterooms: {"v": 1, "rooms": [{"code": 256018, "mode": 2}, {"code": 380930, "mode": 1}]}, the PET's room
    // glyphs in its order. The DeskBot rolls a vanilla seed's rooms, and AssignNextRoom rolls a multiworld seed's, so
    // without this each rebuild would roll them again.
    public static JObject EncodeStaterooms(IReadOnlyList<StoredRoomGlyph> rooms)
    {
        if (rooms.Count > MaxRoomGlyphs)
            throw new ArgumentException($"{rooms.Count} room glyphs, more than {MaxRoomGlyphs}", nameof(rooms));
        var list = new JArray();
        foreach (StoredRoomGlyph room in rooms)
        {
            if (room.Mode is < 0 or > 2)
                throw new ArgumentException($"Room {room.RoomFlags} has mode {room.Mode}", nameof(rooms));
            list.Add(new JObject { ["code"] = room.RoomFlags, ["mode"] = room.Mode });
        }
        return new JObject { [VersionField] = FormatVersion, ["rooms"] = list };
    }

    public static List<StoredRoomGlyph>? DecodeStaterooms(JToken? value)
    {
        if (Open(StateroomsKey, value) is not JObject o)
            return null;
        if (o["rooms"] is not JArray list)
            throw new SavelessFormatException(StateroomsKey, "\"rooms\" is missing or not a list");
        if (list.Count > MaxRoomGlyphs)
            throw new SavelessFormatException(StateroomsKey, $"{list.Count} rooms, more than {MaxRoomGlyphs}");
        var rooms = new List<StoredRoomGlyph>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is not JObject room)
                throw new SavelessFormatException(StateroomsKey, $"room {i} is not an object");
            string what = $"room {i}";
            rooms.Add(new StoredRoomGlyph(
                (uint)ReadLong(StateroomsKey, room, "code", min: 0, max: uint.MaxValue, what: what),
                (int)ReadLong(StateroomsKey, room, "mode", min: 0, max: 2, what: what)));
        }
        return rooms;
    }

    // Fuse Box: {"v": 1, "sockets": {"BeamSetting": "BeamBridge"}, "knobs": {"BeamKnob": {"pressed": true,
    // "enabled": false}, ...}, "chicken_mode": 1}. Empty sockets are left out, and every knob is there.
    public static JObject EncodeFuseBox(StoredFuseBox fuseBox)
    {
        var knobs = new JObject();
        foreach (string name in SavelessPuzzles.Knobs)
            knobs[name] = new JObject { ["pressed"] = fuseBox.Knobs[name].Pressed, ["enabled"] = fuseBox.Knobs[name].Enabled };
        return new JObject
        {
            [VersionField] = FormatVersion,
            ["sockets"] = EncodeHolders(fuseBox.Sockets),
            ["knobs"] = knobs,
            ["chicken_mode"] = fuseBox.ChickenMode,
        };
    }

    public static StoredFuseBox? DecodeFuseBox(JToken? value)
    {
        if (Open(FuseBoxKey, value) is not JObject o)
            return null;
        Dictionary<string, string> sockets = DecodeHolders(FuseBoxKey, o, "sockets",
            (socket, fuse) => SavelessPuzzles.IsSocket(socket) && SavelessPuzzles.FuseFrames.ContainsKey(fuse));
        if (o["knobs"] is not JObject list)
            throw new SavelessFormatException(FuseBoxKey, "\"knobs\" is missing or not an object");
        var knobs = new Dictionary<string, StoredKnob>(StringComparer.Ordinal);
        foreach (string name in SavelessPuzzles.Knobs)
        {
            if (list[name] is not JObject knob)
                throw new SavelessFormatException(FuseBoxKey, $"{name} is missing or not an object");
            knobs[name] = new StoredKnob(ReadBool(FuseBoxKey, knob, "pressed", name), ReadBool(FuseBoxKey, knob, "enabled", name));
        }
        return new StoredFuseBox(sockets, knobs,
            (int)ReadLong(FuseBoxKey, o, "chicken_mode", min: 0, max: SavelessPuzzles.MaxChickenMode));
    }

    // Titania: {"v": 1, "slots": {"Ear2Slot": "Ear 2", "SpeechCentreSlot": "AuditoryCentre"}, "woken": false,
    // "speech_pending": true}. Empty slots are left out. A card can be in another card's slot.
    public static JObject EncodeTitania(StoredTitania titania) => new()
    {
        [VersionField] = FormatVersion,
        ["slots"] = EncodeHolders(titania.Slots),
        ["woken"] = titania.Woken,
        ["speech_pending"] = titania.SpeechPending,
    };

    public static StoredTitania? DecodeTitania(JToken? value) =>
        Open(TitaniaKey, value) is JObject o
            ? new StoredTitania(DecodeHolders(TitaniaKey, o, "slots", SavelessPuzzles.SlotTakes),
                ReadBool(TitaniaKey, o, "woken", "Titania"), ReadBool(TitaniaKey, o, "speech_pending", "Titania"))
            : null;

    // Season: {"v": 1, "season": 2}. The checks can't show it: the seasons come round again after Spring.
    public static JObject EncodeSeason(StoredSeason season) => new() { [VersionField] = FormatVersion, ["season"] = (int)season };

    public static StoredSeason? DecodeSeason(JToken? value) =>
        Open(SeasonKey, value) is JObject o
            ? (StoredSeason)ReadLong(SeasonKey, o, "season", min: (int)StoredSeason.Summer, max: (int)StoredSeason.Spring)
            : null;

    // Fan: {"v": 1, "speed": 2}, with -1 for off.
    public static JObject EncodeFan(StoredFan fan) => new() { [VersionField] = FormatVersion, ["speed"] = (int)fan };

    public static StoredFan? DecodeFan(JToken? value) =>
        Open(FanKey, value) is JObject o
            ? (StoredFan)ReadLong(FanKey, o, "speed", min: (int)StoredFan.Off, max: (int)StoredFan.High)
            : null;

    // Barbot: {"v": 1, "lemon": true, "crushed_tv": true, "puree": false, "vodka": false, "vision_centre_taken": false}
    public static JObject EncodeBarbot(StoredBarbot barbot) => new()
    {
        [VersionField] = FormatVersion,
        ["lemon"] = barbot.Lemon,
        ["crushed_tv"] = barbot.CrushedTV,
        ["puree"] = barbot.Puree,
        ["vodka"] = barbot.Vodka,
        ["vision_centre_taken"] = barbot.VisionCentreTaken,
    };

    public static StoredBarbot? DecodeBarbot(JToken? value)
    {
        if (Open(BarbotKey, value) is not JObject o)
            return null;
        bool Read(string field) => ReadBool(BarbotKey, o, field, "the Barbot");
        return new StoredBarbot(Read("lemon"), Read("crushed_tv"), Read("puree"), Read("vodka"), Read("vision_centre_taken"));
    }

    /// <summary>What each socket or slot holds, sorted by name so the same state always encodes the same.</summary>
    private static JObject EncodeHolders(IReadOnlyDictionary<string, string> holders)
    {
        var encoded = new JObject();
        foreach ((string holder, string item) in holders.OrderBy(h => h.Key, StringComparer.Ordinal))
            encoded[holder] = item;
        return encoded;
    }

    private static Dictionary<string, string> DecodeHolders(string key, JObject o, string field, Func<string, string, bool> takes)
    {
        if (o[field] is not JObject list)
            throw new SavelessFormatException(key, $"\"{field}\" is missing or not an object");
        var holders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string holder, JToken? token) in list)
        {
            if (token is not JValue { Type: JTokenType.String } || (string?)token is not { } item || !takes(holder, item))
                throw new SavelessFormatException(key, $"{holder} can't hold {token}");
            if (holders.ContainsValue(item))
                throw new SavelessFormatException(key, $"{item} is in two places");
            holders[holder] = item;
        }
        return holders;
    }

    /// <summary>Null for a key that isn't stored. Otherwise the value as an object, once its version is known.</summary>
    private static JObject? Open(string key, JToken? value)
    {
        if (value is null || value.Type is JTokenType.Null or JTokenType.Undefined)
            return null;
        if (value is not JObject o)
            throw new SavelessFormatException(key, $"expected an object, found {value.Type}");
        if (!TryGetLong(o[VersionField], out long v))
            throw new SavelessFormatException(key, "the format version is missing");
        if (v > FormatVersion)
            throw new SavelessFormatException(key, $"format version {v} is newer than this client's ({FormatVersion}); update the client", unknownVersion: true);
        if (v < 1)
            throw new SavelessFormatException(key, $"format version {v} isn't valid");
        return o;
    }

    private static long ReadLong(string key, JObject o, string field, long min = long.MinValue, long max = long.MaxValue, string? what = null)
    {
        string where = what is null ? field : $"{what}'s {field}";
        if (o[field] is not JValue { Type: JTokenType.Integer } token)
            throw new SavelessFormatException(key, $"{where} is missing or not a whole number");
        if (!TryGetLong(token, out long value) || value < min || value > max)
            throw new SavelessFormatException(key, $"{where} is out of range ({token})");
        return value;
    }

    private static string? ReadOptionalString(string key, JObject o, string field) => o[field] switch
    {
        null => null,
        JValue { Type: JTokenType.String } token => (string?)token,
        _ => throw new SavelessFormatException(key, $"{field} is not a string"),
    };

    private static bool ReadBool(string key, JObject o, string field, string what) =>
        o[field] is JValue { Type: JTokenType.Boolean } token
            ? (bool)token
            : throw new SavelessFormatException(key, $"{what}'s {field} is missing or not true or false");

    /// <summary>An integer that fits a long. Parsed JSON holds longs, values built in code may hold ints, and
    /// Newtonsoft reads integers beyond a long as BigInteger.</summary>
    private static bool TryGetLong(JToken? token, out long value)
    {
        switch (token is JValue { Type: JTokenType.Integer } v ? v.Value : null)
        {
            case long l:
                value = l;
                return true;
            case int i:
                value = i;
                return true;
            default:
                value = 0;
                return false;
        }
    }
}
