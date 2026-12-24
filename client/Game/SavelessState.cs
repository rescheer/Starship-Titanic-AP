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
/// to the item's <c>_unused4</c>.</summary>
internal readonly record struct StoredItem(ItemPlace Place, ItemPersistedState State)
{
    /// <summary>An item still where newgame.st has it, with nothing recorded. Items like this aren't stored.</summary>
    public static readonly StoredItem Untouched = new(ItemPlace.Home, ItemPersistedState.None);
}

/// <summary>The player's location, as <c>CGameLocation::save</c> writes it.</summary>
internal readonly record struct StoredPosition(int Room, int Node, int View);

/// <summary>The bookkeeping that goes with the stored state.</summary>
/// <param name="Generation">Goes up by one with each write. A client that finds a higher number stored than its own
/// has been overtaken by another, and stops writing.</param>
/// <param name="SeedTag">The <see cref="SaveSeedTag"/> of the slot the state belongs to.</param>
internal readonly record struct SavelessMeta(long Generation, long SeedTag);

/// <summary>Thrown when a stored value can't be read: <see cref="UnknownVersion"/> if a newer client wrote it, or
/// otherwise because it's malformed.</summary>
internal sealed class SavelessFormatException(string key, string message, bool unknownVersion = false)
    : Exception($"{key}: {message}")
{
    public string Key { get; } = key;

    public bool UnknownVersion { get; } = unknownVersion;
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
    // items still at home with nothing recorded.
    public static JObject EncodeItems(IReadOnlyDictionary<string, StoredItem> items)
    {
        var encoded = new JObject();
        foreach ((string name, StoredItem item) in items.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            if (item == StoredItem.Untouched)
                continue;
            encoded[name] = new JObject
            {
                ["place"] = item.Place.ToString(),
                ["state"] = item.State.Encode(),
            };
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
            items[name] = new StoredItem(place, state);
        }
        return items;
    }

    // Position: {"v": 1, "room": 2, "node": 6, "view": 3}
    public static JObject EncodePosition(StoredPosition position) => new()
    {
        [VersionField] = FormatVersion,
        ["room"] = position.Room,
        ["node"] = position.Node,
        ["view"] = position.View,
    };

    public static StoredPosition? DecodePosition(JToken? value)
    {
        if (Open(PositionKey, value) is not JObject o)
            return null;
        return new StoredPosition(
            (int)ReadLong(PositionKey, o, "room", min: 0, max: int.MaxValue),
            (int)ReadLong(PositionKey, o, "node", min: 0, max: int.MaxValue),
            (int)ReadLong(PositionKey, o, "view", min: 0, max: int.MaxValue));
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
