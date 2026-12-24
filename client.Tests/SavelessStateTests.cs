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
            ["Lemon"] = new(ItemPlace.Mail, Delivered),
            ["Hose"] = new(ItemPlace.Hidden, new ItemPersistedState(ItemStage.Hidden, false, ItemPulledFrom.None)),
            ["Fuse"] = new(ItemPlace.Home, AllFlags),
        };
        JObject encoded = SavelessState.EncodeItems(items);

        string expected =
            """{"v":1,"items":{"Fuse":{"place":"Home","state":ALL},"Hose":{"place":"Hidden","state":1},"Lemon":"""
            + """{"place":"Mail","state":DELIVERED},"Photograph":{"place":"Inventory","state":259}}}""";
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
                new ItemPersistedState((ItemStage)(i % 5), i % 2 == 0, (ItemPulledFrom)(i % 5), i % 3 == 0))))
            .ToDictionary(p => p.Name, p => p.Item);

        Assert.Equal(items.OrderBy(i => i.Key), SavelessState.DecodeItems(ViaServer(SavelessState.EncodeItems(items))).OrderBy(i => i.Key));
    }

    [Fact]
    public void PositionRoundTrips()
    {
        var position = new StoredPosition(Room: 37, Node: 12, View: 3);
        JObject encoded = SavelessState.EncodePosition(position);

        Assert.Equal("""{"v":1,"room":37,"node":12,"view":3}""", Json(encoded));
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
        }
    }

    public static TheoryData<string> Keys => [SavelessState.MetaKey, SavelessState.ItemsKey, SavelessState.PositionKey];

    private static void Decode(string key, JToken value)
    {
        switch (key)
        {
            case SavelessState.MetaKey: SavelessState.DecodeMeta(value); break;
            case SavelessState.ItemsKey: SavelessState.DecodeItems(value); break;
            default: SavelessState.DecodePosition(value); break;
        }
    }

    private static JObject Valid(string key) => key switch
    {
        SavelessState.MetaKey => SavelessState.EncodeMeta(new SavelessMeta(1, 1)),
        SavelessState.ItemsKey => SavelessState.EncodeItems(new Dictionary<string, StoredItem> { ["Lemon"] = new(ItemPlace.Mail, Delivered) }),
        _ => SavelessState.EncodePosition(new StoredPosition(1, 1, 1)),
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
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":"1"}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":1.5}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":2147483648}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":99999999999999999999999}}}""")]
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":7}}}""")]          // stage 7
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":327681}}}""")]     // pulled from 5
    [InlineData("""{"v":1,"items":{"Lemon":{"place":"Mail","state":8193}}}""")]       // an unknown flag bit
    public void RefusesMalformedItems(string json)
    {
        var e = Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeItems(JToken.Parse(json)));
        Assert.False(e.UnknownVersion);
    }

    [Theory]
    [InlineData("""{"v":1,"generation":1}""")]
    [InlineData("""{"v":1,"generation":-1,"seed_tag":5}""")]
    [InlineData("""{"v":1,"generation":1,"seed_tag":0}""")]
    [InlineData("""{"v":1,"generation":"1","seed_tag":5}""")]
    public void RefusesMalformedMeta(string json) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeMeta(JToken.Parse(json)));

    [Theory]
    [InlineData("""{"v":1,"room":2,"node":6}""")]
    [InlineData("""{"v":1,"room":-2,"node":6,"view":3}""")]
    [InlineData("""{"v":1,"room":2,"node":6,"view":2147483648}""")]
    [InlineData("""{"v":1,"room":2,"node":null,"view":3}""")]
    public void RefusesMalformedPositions(string json) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodePosition(JToken.Parse(json)));
}
