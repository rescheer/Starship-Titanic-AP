using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace StarshipTitanicAp.Tests;

public class SavelessStateTests
{
    /// <summary>Through JSON text, as a value is when the server stores it and sends it back.</summary>
    private static JToken ViaServer(JToken value) => JToken.Parse(value.ToString(Formatting.None));

    private static string Json(JToken value) => value.ToString(Formatting.None);

    private static readonly ItemPersistedState Delivered = new(ItemStage.Mail, CheckFired: true, ItemPulledFrom.None, ToolPlaced: true);

    private static readonly ItemPersistedState AllFlags =
        new(ItemStage.Restored, true, ItemPulledFrom.Installed, true, true, true, true);

    [Fact]
    public void MetaRoundTrips()
    {
        var meta = new SavelessMeta(Generation: 41, SeedTag: 15_999_999);
        JObject encoded = SavelessState.EncodeMeta(meta);

        Assert.Equal("""{"v":1,"generation":41,"seed_tag":15999999}""", Json(encoded));
        Assert.Equal(meta, SavelessState.DecodeMeta(ViaServer(encoded)));
        Assert.Equal(meta, SavelessState.DecodeMeta(encoded));
    }

    [Fact]
    public void ItemsRoundTrip()
    {
        var items = new Dictionary<string, StoredItem>
        {
            ["Photograph"] = new(ItemPlace.Inventory, new ItemPersistedState(ItemStage.Inventory, true, ItemPulledFrom.None)),
            ["Lemon"] = new(ItemPlace.Mail, Delivered, new StoredMail(Visible: false, Pending: false, 0, 838001)),
            ["Hose"] = new(ItemPlace.Hidden, new ItemPersistedState(ItemStage.Hidden, false, ItemPulledFrom.None)),
            ["Fuse"] = new(ItemPlace.Home, AllFlags),
        };
        JObject encoded = SavelessState.EncodeItems(items);

        string expected =
            """{"v":1,"items":{"Fuse":{"place":"Home","state":ALL},"Hose":{"place":"Hidden","state":1},"Lemon":"""
            + """{"place":"Mail","state":DELIVERED,"mail":{"visible":false,"pending":false,"dest":0,"room_flags":838001}},"Photograph":{"place":"Inventory","state":259}}}""";
        Assert.Equal(expected.Replace("ALL", $"{AllFlags.Encode()}").Replace("DELIVERED", $"{Delivered.Encode()}"), Json(encoded));
        Assert.Equal(items.OrderBy(i => i.Key), SavelessState.DecodeItems(ViaServer(encoded)).OrderBy(i => i.Key));
        Assert.Equal(items.OrderBy(i => i.Key), SavelessState.DecodeItems(encoded).OrderBy(i => i.Key));
    }

    [Fact]
    public void ItemsLeaveOutUntouchedItems()
    {
        var items = new Dictionary<string, StoredItem>
        {
            ["Lemon"] = StoredItem.Untouched,
            ["Hose"] = new(ItemPlace.Home, Delivered),
        };
        JObject encoded = SavelessState.EncodeItems(items);

        Assert.Equal(["Hose"], ((JObject)encoded["items"]!).Properties().Select(p => p.Name));
        Assert.False(SavelessState.DecodeItems(ViaServer(encoded)).ContainsKey("Lemon"));
    }

    [Fact]
    public void EveryItemRoundTrips()
    {
        var items = Items.All.Select((item, i) => (item.Name, Item: new StoredItem(
                (ItemPlace)(1 + i % 3),
                new ItemPersistedState((ItemStage)(i % 5), i % 2 == 0, (ItemPulledFrom)(i % 5), i % 3 == 0),
                1 + i % 3 == (int)ItemPlace.Mail ? new StoredMail(i % 2 == 0, i % 4 == 1, (uint)i * 0x0F0F0F0Fu, uint.MaxValue - (uint)i) : null)))
            .ToDictionary(p => p.Name, p => p.Item);

        Assert.Equal(items.OrderBy(i => i.Key), SavelessState.DecodeItems(ViaServer(SavelessState.EncodeItems(items))).OrderBy(i => i.Key));
    }

    [Fact]
    public void PositionRoundTrips()
    {
        var position = new StoredPosition(6, 1, 2, Floor: 20, Elevator: 1, RoomOnFloor: 3, Sublevel: 1, WellEntry: 1,
            LocationCode: 4_000_000_000, SecondClassExit: "2ndClassLobby.Node 5.S", FirstClassExit: "1stClassLobby.Node 2.E");
        JObject encoded = SavelessState.EncodePosition(position);

        Assert.Equal(
            """{"v":1,"room":6,"node":1,"view":2,"floor":20,"elevator":1,"room_on_floor":3,"sublevel":1,"well":1,"location_code":4000000000,"second_class_exit":"2ndClass"""
            + """Lobby.Node 5.S","first_class_exit":"1stClassLobby.Node 2.E"}""",
            Json(encoded));
        Assert.Equal(position, SavelessState.DecodePosition(ViaServer(encoded)));
    }

    [Fact]
    public void PositionLeavesOutExitsThatArentSet()
    {
        var position = new StoredPosition(2, 6, 3, 1, 0, 0, 1, 0, 838001);
        JObject encoded = SavelessState.EncodePosition(position);

        Assert.Null(encoded["second_class_exit"]);
        Assert.Null(encoded["first_class_exit"]);
        Assert.Equal(position, SavelessState.DecodePosition(ViaServer(encoded)));
    }

    /// <summary>A slot's first game: nothing is stored yet.</summary>
    [Fact]
    public void KeysNotStoredYetDecodeAsEmpty()
    {
        foreach (JToken? missing in new JToken?[] { null, JValue.CreateNull(), JValue.CreateUndefined() })
        {
            Assert.Null(SavelessState.DecodeMeta(missing));
            Assert.Empty(SavelessState.DecodeItems(missing));
            Assert.Null(SavelessState.DecodePosition(missing));
            Assert.Null(SavelessState.DecodeClass(missing));
            Assert.Null(SavelessState.DecodeStaterooms(missing));
        }
    }

    [Fact]
    public void ClassRoundTrips()
    {
        JObject encoded = SavelessState.EncodeClass(new StoredClass(CheckedIn: true));

        Assert.Equal("""{"v":1,"checked_in":true}""", Json(encoded));
        Assert.Equal(new StoredClass(true), SavelessState.DecodeClass(ViaServer(encoded)));
        Assert.Equal(new StoredClass(false), SavelessState.DecodeClass(ViaServer(SavelessState.EncodeClass(new StoredClass(false)))));
    }

    [Theory]
    [InlineData("""{"v":1}""")]
    [InlineData("""{"v":1,"checked_in":1}""")]
    [InlineData("""{"v":1,"checked_in":"true"}""")]
    public void RefusesMalformedClass(string json) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeClass(JToken.Parse(json)));

    /// <summary>Slot 2's glyphs: two staterooms assigned before, then the one assigned now.</summary>
    private static readonly StoredRoomGlyph[] SlotTwoRooms = [new(256018, 2), new(452104, 2), new(380930, 1)];

    [Fact]
    public void StateroomsRoundTripInOrder()
    {
        JObject encoded = SavelessState.EncodeStaterooms(SlotTwoRooms);

        Assert.Equal("""{"v":1,"rooms":[{"code":256018,"mode":2},{"code":452104,"mode":2},{"code":380930,"mode":1}]}""", Json(encoded));
        Assert.Equal(SlotTwoRooms, SavelessState.DecodeStaterooms(ViaServer(encoded)));
        Assert.Equal([new StoredRoomGlyph(uint.MaxValue, 0)], SavelessState.DecodeStaterooms(ViaServer(SavelessState.EncodeStaterooms([new(uint.MaxValue, 0)]))));
        Assert.Empty(SavelessState.DecodeStaterooms(ViaServer(SavelessState.EncodeStaterooms([])))!);
    }

    [Fact]
    public void RefusesToEncodeBadStaterooms()
    {
        Assert.Throws<ArgumentException>(() => SavelessState.EncodeStaterooms([new(1, 3)]));
        Assert.Throws<ArgumentException>(() => SavelessState.EncodeStaterooms(Enumerable.Repeat(new StoredRoomGlyph(1, 1), SavelessState.MaxRoomGlyphs + 1).ToList()));
    }

    [Theory]
    [InlineData("""{"v":1}""")]
    [InlineData("""{"v":1,"rooms":{}}""")]
    [InlineData("""{"v":1,"rooms":[1]}""")]
    [InlineData("""{"v":1,"rooms":[{"code":1}]}""")]
    [InlineData("""{"v":1,"rooms":[{"code":1,"mode":3}]}""")]
    [InlineData("""{"v":1,"rooms":[{"code":-1,"mode":1}]}""")]
    [InlineData("""{"v":1,"rooms":[{"code":4294967296,"mode":1}]}""")]
    [InlineData("""{"v":1,"rooms":[{"code":"1","mode":1}]}""")]
    public void RefusesMalformedStaterooms(string json) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeStaterooms(JToken.Parse(json)));

    [Fact]
    public void RefusesTooManyStaterooms()
    {
        var rooms = new JArray(Enumerable.Range(0, SavelessState.MaxRoomGlyphs + 1).Select(i => new JObject { ["code"] = i, ["mode"] = 0 }));
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeStaterooms(new JObject { ["v"] = 1, ["rooms"] = rooms }));
    }

    [Fact]
    public void SnapshotOfNothingStoredIsEmpty()
    {
        Assert.True(StoredSnapshot.Decode(new Dictionary<string, JToken?>()).IsEmpty);
        Assert.True(StoredSnapshot.Decode(SavelessState.RebuildKeys.ToDictionary(k => k, _ => (JToken?)null)).IsEmpty);
    }

    [Fact]
    public void SnapshotDecodesEveryKey()
    {
        var values = new Dictionary<string, JToken?>
        {
            [SavelessState.MetaKey] = ViaServer(SavelessState.EncodeMeta(new SavelessMeta(3, 7))),
            [SavelessState.ItemsKey] = ViaServer(SavelessState.EncodeItems(new Dictionary<string, StoredItem> { ["Lemon"] = new(ItemPlace.Hidden, Delivered) })),
            [SavelessState.PositionKey] = ViaServer(SavelessState.EncodePosition(new StoredPosition(1, 2, 3, 1, 1, 0, 1, 1, 838001))),
            [SavelessState.ClassKey] = ViaServer(SavelessState.EncodeClass(new StoredClass(true))),
            [SavelessState.StateroomsKey] = ViaServer(SavelessState.EncodeStaterooms(SlotTwoRooms)),
        };

        StoredSnapshot snapshot = StoredSnapshot.Decode(values);

        Assert.False(snapshot.IsEmpty);
        Assert.Equal(new SavelessMeta(3, 7), snapshot.Meta);
        Assert.Equal(new StoredItem(ItemPlace.Hidden, Delivered), snapshot.Items["Lemon"]);
        Assert.Equal(838001u, snapshot.Position?.LocationCode);
        Assert.Equal(new StoredClass(true), snapshot.Class);
        Assert.Equal(SlotTwoRooms, snapshot.Staterooms);
    }

    [Fact]
    public void SnapshotWithOnlyStateroomsIsNotEmpty() =>
        Assert.False(StoredSnapshot.Decode(new Dictionary<string, JToken?>
        {
            [SavelessState.StateroomsKey] = SavelessState.EncodeStaterooms([]),
        }).IsEmpty);

    [Fact]
    public void SnapshotDecodesTheSeasonAndFan()
    {
        StoredSnapshot snapshot = StoredSnapshot.Decode(new Dictionary<string, JToken?>
        {
            [SavelessState.SeasonKey] = ViaServer(SavelessState.EncodeSeason(StoredSeason.Spring)),
            [SavelessState.FanKey] = ViaServer(SavelessState.EncodeFan(StoredFan.Off)),
        });
        Assert.Equal((StoredSeason.Spring, StoredFan.Off), (snapshot.Season, snapshot.Fan));
        Assert.False(snapshot.IsEmpty);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public void RefusesASeasonTheGameCannotHave(int season) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeSeason(JObject.Parse($$"""{"v": 1, "season": {{season}}}""")));

    [Theory]
    [InlineData(-2)]
    [InlineData(3)]
    public void RefusesAFanSpeedTheGameCannotHave(int speed) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeFan(JObject.Parse($$"""{"v": 1, "speed": {{speed}}}""")));

    /// <summary>Each field on its own, so that no two can be swapped.</summary>
    [Theory]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, false, false, true)]
    public void SnapshotDecodesTheBarbot(bool lemon, bool television, bool puree, bool vodka, bool taken)
    {
        var barbot = new StoredBarbot(lemon, television, puree, vodka, taken);
        StoredSnapshot snapshot = StoredSnapshot.Decode(new Dictionary<string, JToken?>
        {
            [SavelessState.BarbotKey] = ViaServer(SavelessState.EncodeBarbot(barbot)),
        });
        Assert.Equal(barbot, snapshot.Barbot);
        Assert.False(snapshot.IsEmpty);
    }

    /// <summary>Any one key stored means the slot has had a game captured.</summary>
    [Fact]
    public void SnapshotWithOnlyTheClassIsNotEmpty() =>
        Assert.False(StoredSnapshot.Decode(new Dictionary<string, JToken?>
        {
            [SavelessState.ClassKey] = SavelessState.EncodeClass(new StoredClass(false)),
        }).IsEmpty);

    public static TheoryData<string> Keys => [.. SavelessState.RebuildKeys];

    private static void Decode(string key, JToken value)
    {
        switch (key)
        {
            case SavelessState.MetaKey: SavelessState.DecodeMeta(value); break;
            case SavelessState.ItemsKey: SavelessState.DecodeItems(value); break;
            case SavelessState.ClassKey: SavelessState.DecodeClass(value); break;
            case SavelessState.StateroomsKey: SavelessState.DecodeStaterooms(value); break;
            case SavelessState.FuseBoxKey: SavelessState.DecodeFuseBox(value); break;
            case SavelessState.TitaniaKey: SavelessState.DecodeTitania(value); break;
            case SavelessState.SeasonKey: SavelessState.DecodeSeason(value); break;
            case SavelessState.FanKey: SavelessState.DecodeFan(value); break;
            case SavelessState.BarbotKey: SavelessState.DecodeBarbot(value); break;
            default: SavelessState.DecodePosition(value); break;
        }
    }

    private static JObject Valid(string key) => key switch
    {
        SavelessState.MetaKey => SavelessState.EncodeMeta(new SavelessMeta(1, 1)),
        SavelessState.ItemsKey => SavelessState.EncodeItems(new Dictionary<string, StoredItem> { ["Lemon"] = new(ItemPlace.Hidden, Delivered) }),
        SavelessState.ClassKey => SavelessState.EncodeClass(new StoredClass(true)),
        SavelessState.StateroomsKey => SavelessState.EncodeStaterooms(SlotTwoRooms),
        SavelessState.FuseBoxKey => SavelessState.EncodeFuseBox(new StoredFuseBox(SavelessPuzzles.StartingSockets,
            SavelessPuzzles.Knobs.ToDictionary(k => k, _ => new StoredKnob(true, false)), 1)),
        SavelessState.TitaniaKey => SavelessState.EncodeTitania(new StoredTitania(new Dictionary<string, string> { ["NoseSlot"] = "Nose" }, false, true)),
        SavelessState.SeasonKey => SavelessState.EncodeSeason(StoredSeason.Winter),
        SavelessState.FanKey => SavelessState.EncodeFan(StoredFan.High),
        SavelessState.BarbotKey => SavelessState.EncodeBarbot(new StoredBarbot(true, false, true, false, false)),
        _ => SavelessState.EncodePosition(new StoredPosition(1, 1, 1, 1, 1, 1, 1, 1, 1)),
    };

    [Theory]
    [MemberData(nameof(Keys))]
    public void RefusesANewerVersion(string key)
    {
        JObject value = Valid(key);
        value["v"] = SavelessState.FormatVersion + 1;

        var e = Assert.Throws<SavelessFormatException>(() => Decode(key, ViaServer(value)));
        Assert.True(e.UnknownVersion);
        Assert.Equal(key, e.Key);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void RefusesAMissingOrBadVersion(string key)
    {
        foreach (JToken? version in new JToken?[] { null, 0, -1, "1", 1.0, JValue.CreateNull(), new JArray(1) })
        {
            JObject value = Valid(key);
            if (version is null)
                value.Remove("v");
            else
                value["v"] = version;

            var e = Assert.Throws<SavelessFormatException>(() => Decode(key, ViaServer(value)));
            Assert.False(e.UnknownVersion, $"version {version?.ToString() ?? "missing"}");
        }
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void RefusesAValueThatIsntAnObject(string key)
    {
        foreach (JToken value in new JToken[] { new JArray(), 1, "text", true })
            Assert.Throws<SavelessFormatException>(() => Decode(key, value));
    }

    [Theory]
    [InlineData("""{"v":1}""")]
    [InlineData("""{"v":1,"items":[]}""")]
    [InlineData("""{"v":1,"items":{"Lemon":3}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"state":1}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Elsewhere","state":1}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"mail","state":1}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"2","state":1}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Home, Mail","state":1}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":2,"state":1}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail"}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Hidden","state":"1"}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Hidden","state":1.5}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Hidden","state":2147483648}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Hidden","state":99999999999999999999999}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Hidden","state":7}}}""")]          // stage 7
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Hidden","state":327681}}}""")]     // pulled from 5
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Hidden","state":8193}}}""")]       // an unknown flag bit
    public void RefusesMalformedItems(string json)
    {
        var e = Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeItems(JToken.Parse(json)));
        Assert.False(e.UnknownVersion);
    }

    private const string MailFields = "\"mail\":{\"visible\":true,\"pending\":true,\"dest\":5,\"room_flags\":0}";

    [Fact]
    public void ReadsMailFields()
    {
        StoredItem lemon = SavelessState.DecodeItems(JToken.Parse("""{"v":1,"items":{"Lemon":{"place":"Mail","state":514,"""
            + MailFields + "}}}"))["Lemon"];
        Assert.Equal(new StoredMail(Visible: true, Pending: true, DestRoomFlags: 5, RoomFlags: 0), lemon.Mail);
    }

    [Theory]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":514}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Hidden","state":1,"mail":{"visible":true,"pending":true,"dest":5,"room_flags":0}}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":514,"mail":{"visible":1,"pending":true,"dest":5,"room_flags":0}}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":514,"mail":{"visible":true,"dest":5,"room_flags":0}}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":514,"mail":{"visible":true,"pending":true,"dest":-1,"room_flags":0}}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":514,"mail":{"visible":true,"pending":true,"dest":5,"room_flags":4294967296}}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":514,"mail":[]}}}""")]
    public void RefusesMalformedMailFields(string json) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeItems(JToken.Parse(json)));

    [Fact]
    public void RefusesToEncodeMailFieldsWithTheWrongPlace()
    {
        var mail = new StoredMail(true, false, 0, 1);
        Assert.Throws<ArgumentException>(() => SavelessState.EncodeItems(new Dictionary<string, StoredItem> { ["Lemon"] = new(ItemPlace.Mail, Delivered) }));
        Assert.Throws<ArgumentException>(() => SavelessState.EncodeItems(new Dictionary<string, StoredItem> { ["Lemon"] = new(ItemPlace.Inventory, Delivered, mail) }));
    }

    [Theory]
    [InlineData("""{"v":1,"generation":1}""")]
    [InlineData("""{"v":1,"generation":-1,"seed_tag":5}""")]
    [InlineData("""{"v":1,"generation":1,"seed_tag":0}""")]
    [InlineData("""{"v":1,"generation":"1","seed_tag":5}""")]
    public void RefusesMalformedMeta(string json) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeMeta(JToken.Parse(json)));

    [Theory]
    [InlineData("""{"v":1,"room":2,"node":6,"floor":1,"elevator":0,"room_on_floor":0,"sublevel":1,"well":0,"location_code":838001}""")]
    [InlineData("""{"v":1,"room":-2,"node":6,"view":3,"floor":1,"elevator":0,"room_on_floor":0,"sublevel":1,"well":0,"location_code":838001}""")]
    [InlineData("""{"v":1,"room":2,"node":6,"view":2147483648,"floor":1,"elevator":0,"room_on_floor":0,"sublevel":1,"well":0,"location_code":838001}""")]
    [InlineData("""{"v":1,"room":2,"node":null,"view":3,"floor":1,"elevator":0,"room_on_floor":0,"sublevel":1,"well":0,"location_code":838001}""")]
    [InlineData("""{"v":1,"room":2,"node":6,"view":3}""")]
    [InlineData("""{"v":1,"room":2,"node":6,"view":3,"floor":-1,"elevator":0,"room_on_floor":0,"sublevel":1,"well":0,"location_code":838001}""")]
    [InlineData("""{"v":1,"room":2,"node":6,"view":3,"floor":1,"elevator":0,"room_on_floor":0,"sublevel":1,"well":0,"location_code":4294967296}""")]
    [InlineData("""{"v":1,"room":2,"node":6,"view":3,"floor":1,"elevator":0,"room_on_floor":0,"sublevel":1,"well":0,"location_code":838001,"second_class_exit":5}""")]
    [InlineData("""{"v":1,"room":2,"node":6,"view":3,"floor":1,"elevator":0,"room_on_floor":0,"sublevel":1,"well":0,"location_code":838001,"first_class_exit":null}""")]
    public void RefusesMalformedPositions(string json) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodePosition(JToken.Parse(json)));
}
