using Xunit;

namespace StarshipTitanicAp.Tests;

/// <summary>The rebuild applied to the Skip Intro save built from the game's newgame.st, copied to a temporary folder
/// first. Skips when the game can't be found (see <see cref="SaveTreeGameFileTests"/>).</summary>
public sealed class SavelessRebuildTests : IDisposable
{
    private const long SeedTag = 1234567;

    private static readonly StoredMail AtLobbyStation = new(Visible: false, Pending: false, DestRoomFlags: 0, RoomFlags: 838001);

    /// <summary>One item each in the inventory, the mail and the hidden room, a used one left at home with a state, and
    /// the player checked in to second class, in the second-class stateroom (a dynamic room).</summary>
    internal static readonly RebuildInput Scenario = new(
        new Dictionary<string, StoredItem>
        {
            ["Lemon"] = new(ItemPlace.Inventory, new ItemPersistedState(ItemStage.Inventory, true, ItemPulledFrom.None)),
            ["Napkin"] = new(ItemPlace.Mail, new ItemPersistedState(ItemStage.Mail, true, ItemPulledFrom.None, ToolPlaced: true), AtLobbyStation),
            ["Hose"] = new(ItemPlace.Hidden, new ItemPersistedState(ItemStage.Hidden, true, ItemPulledFrom.None)),
            ["Ear1"] = new(ItemPlace.Home, new ItemPersistedState(ItemStage.Restored, false, ItemPulledFrom.Mail)),
        },
        // As the game saved them when the player had walked into floor 20's room 1 from elevator 1.
        new StoredPosition(6, 1, 2, Floor: 20, Elevator: 1, RoomOnFloor: 3, Sublevel: 1, WellEntry: 1, LocationCode: 188418,
            SecondClassExit: "2ndClassLobby.Node 5.S", FirstClassExit: "1stClassLobby.Node 4.E"),
        PassengerClass: 2,
        PriorClass: 3);

    private readonly DirectoryInfo _copies = Directory.CreateTempSubdirectory("st-rebuild-");

    public void Dispose() => _copies.Delete(recursive: true);

    private byte[] NewGame()
    {
        string copy = Path.Combine(_copies.FullName, "newgame.st");
        File.Copy(Path.Combine(SaveTreeGameFileTests.GameDir(), "newgame.st"), copy, overwrite: true);
        byte[] newGame = File.ReadAllBytes(copy);
        Assert.SkipUnless(SkipIntroSave.FitsPatch(newGame), "This newgame.st isn't the one the Skip Intro patch fits");
        return newGame;
    }

    [Fact]
    public void EveryItemIsOneGameObject()
    {
        SaveTree tree = SaveTree.ReadFile(SkipIntroSave.Build(NewGame(), SeedTag));
        foreach (ItemDefinition item in Items.All)
            Assert.True(tree.FindAll(item.Name).Count(o => o.IsGameObject) == 1, $"{item.Name} isn't exactly one game object");
    }

    /// <summary>A slot's first game, as RebuildLoader builds it: nothing stored, not checked in, the prior class kept.</summary>
    [Fact]
    public void AnEmptyStateBuildsTheSkipIntroSave()
    {
        byte[] newGame = NewGame();
        var empty = new RebuildInput(new Dictionary<string, StoredItem>(), null, 4, PriorClass: null);

        (byte[] file, List<string> unknown) = SavelessRebuild.Build(newGame, SeedTag, empty);

        Assert.Empty(unknown);
        Assert.Equal(SaveTreeGameFileTests.Text(SkipIntroSave.Build(newGame, SeedTag)), SaveTreeGameFileTests.Text(file));
    }

    [Fact]
    public void AppliesTheScenario()
    {
        (byte[] file, List<string> unknown) = SavelessRebuild.Build(NewGame(), SeedTag, Scenario);
        Assert.Empty(unknown);

        SaveTree tree = SaveTree.ReadFile(file);
        SaveObject lemon = tree.Find("Lemon"), napkin = tree.Find("Napkin"), hose = tree.Find("Hose"), ear = tree.Find("Ear1");

        Assert.Equal("CPetControl", lemon.Parent?.ClassName);
        Assert.Equal(Scenario.Items["Lemon"].State.Encode(), lemon.Unused4);
        Assert.Equal(true, lemon.Visible);

        Assert.Equal("CMailMan", napkin.Parent?.ClassName);
        Assert.Equal(Scenario.Items["Napkin"].State.Encode(), napkin.Unused4);
        Assert.Equal((false, false, 0u, 838001u), (napkin.Visible!.Value, napkin.IsPendingMail!.Value, napkin.DestRoomFlags!.Value, napkin.RoomFlags!.Value));

        Assert.Equal("HiddenRoom", hose.Parent?.Name);
        Assert.Equal("Hose", tree.Find("HoseEnd").Parent?.Name);
        Assert.Equal(Scenario.Items["Hose"].State.Encode(), hose.Unused4);

        SaveTree skipIntro = SaveTree.ReadFile(SkipIntroSave.Build(NewGame(), SeedTag));
        Assert.Equal(skipIntro.Find("Ear1").Parent?.Name, ear.Parent?.Name);
        Assert.Equal(Scenario.Items["Ear1"].State.Encode(), ear.Unused4);

        Assert.Equal(new SaveGameState(408540, true, 2, 3, 0, 0, 0, 6, 1, 2, 1), tree.GameState);

        SaveObject pet = tree.Objects.Single(o => o.ClassName == "CPetControl");
        Assert.Equal([0, 188418, 0, 20, 1, 3, 1, 1], new[] { 12, 11, 10, 9, 8, 7, 6, 5 }.Select(pet.GetOwnNumber));
        Assert.Equal("2ndClassLobby.Node 5.S", tree.Find("SecClassRoomLeaver").GetOwnString(1));
        Assert.All(tree.Objects.Where(o => o.ClassName == "CEnterExitFirstClassState"), door => Assert.Equal("1stClassLobby.Node 4.E", door.GetOwnString(1)));
        Assert.Contains($"\t\t0.000000 \n\t\t0.000000 \n\t\t{SeedTag}.000000 \n", tree.Write());

        // The Python parser reads the same file the same way.
        string path = Path.Combine(_copies.FullName, "titanic-win.100");
        File.WriteAllBytes(path, file);
        Assert.Equal(tree.Dump(), SaveTreeGameFileTests.PythonDump(path));
    }

    [Fact]
    public void ChangesNothingElse()
    {
        byte[] newGame = NewGame();
        string before = SaveTree.ReadFile(SkipIntroSave.Build(newGame, SeedTag)).Dump();
        string after = SaveTree.ReadFile(SavelessRebuild.Build(newGame, SeedTag, Scenario).File).Dump();

        // Lemon, Napkin, Hose, HoseEnd (a level deeper now) and Ear1 change, and the state line.
        string[] a = before.Split('\n'), b = after.Split('\n');
        Assert.Equal(a.Length, b.Length);
        Assert.Equal(6, a.Except(b).Count());

        // In the PET's block, only its location fields change, and the exit is the leaver's only change.
        SaveTree baseTree = SaveTree.ReadFile(SkipIntroSave.Build(newGame, SeedTag));
        SaveTree rebuilt = SaveTree.ReadFile(SavelessRebuild.Build(newGame, SeedTag, Scenario).File);
        string Block(SaveTree t, string className, string? name = null) => BlockText(t.Objects.First(o => o.ClassName == className && (name is null || o.Name == name)));
        // Sublevel 1 is already 1 in the base save.
        Assert.Equal(5, SaveTreeTests.ChangedLines(Block(baseTree, "CPetControl"), Block(rebuilt, "CPetControl")).Count);
        Assert.Single(SaveTreeTests.ChangedLines(Block(baseTree, "CExitStateRoom", "SecClassRoomLeaver"), Block(rebuilt, "CExitStateRoom", "SecClassRoomLeaver")));
    }

    private static string BlockText(SaveObject item)
    {
        var output = new System.Text.StringBuilder();
        item.WriteTo(output);
        return output.ToString();
    }

    /// <summary>The glyphs go in the PET's block as <c>CPetRoomsGlyphs::saveGlyphs</c> writes them, between the count
    /// and the location code, laid out as in a real save with three rooms.</summary>
    [Fact]
    public void WritesTheStaterooms()
    {
        StoredRoomGlyph[] rooms = [new(256018, 2), new(452104, 2), new(380930, 1)];
        byte[] newGame = NewGame();
        (byte[] file, _) = SavelessRebuild.Build(newGame, SeedTag, Scenario with { Staterooms = rooms });

        SaveTree tree = SaveTree.ReadFile(file);
        SaveObject pet = tree.Objects.Single(o => o.ClassName == "CPetControl");
        Assert.Equal([3, 256018, 2, 452104, 2, 380930, 1, 188418, 0, 20, 1, 3, 1, 1],
            Enumerable.Range(5, 14).Reverse().Select(pet.GetOwnNumber));

        // Only those 6 lines are new, and the count changed. Nothing else in the file moved.
        SaveTree without = SaveTree.ReadFile(SavelessRebuild.Build(newGame, SeedTag, Scenario).File);
        SaveObject before = without.Objects.Single(o => o.ClassName == "CPetControl");
        string[] a = BlockText(before).Split('\n'), b = BlockText(pet).Split('\n');
        Assert.Equal(a.Length + 6, b.Length);
        Assert.Equal(without.Dump().Split('\n').Length, tree.Dump().Split('\n').Length);
        Assert.Equal(without.Find("Lemon").Unused4, tree.Find("Lemon").Unused4);

        string path = Path.Combine(_copies.FullName, "titanic-win.100");
        File.WriteAllBytes(path, file);
        Assert.Equal(tree.Dump(), SaveTreeGameFileTests.PythonDump(path));
    }

    [Fact]
    public void NoStateroomsKeepsTheBaseSaves()
    {
        byte[] newGame = NewGame();
        string plain = SaveTreeGameFileTests.Text(SavelessRebuild.Build(newGame, SeedTag, Scenario).File);
        Assert.Equal(plain, SaveTreeGameFileTests.Text(SavelessRebuild.Build(newGame, SeedTag, Scenario with { Staterooms = [] }).File));
    }

    [Fact]
    public void ReportsUnknownItemsAndSkipsThem()
    {
        var input = Scenario with
        {
            Items = new Dictionary<string, StoredItem>(Scenario.Items)
            {
                ["Teapot"] = new(ItemPlace.Inventory, new ItemPersistedState(ItemStage.Inventory, false, ItemPulledFrom.None)),
            },
        };
        Assert.Equal(["Teapot"], SavelessRebuild.Build(NewGame(), SeedTag, input).UnknownItems);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(5, 4)]
    [InlineData(3, 0)]
    public void RefusesAClassOutOfRange(int passengerClass, int priorClass)
    {
        byte[] newGame = NewGame();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SavelessRebuild.Build(newGame, SeedTag, Scenario with { PassengerClass = passengerClass, PriorClass = priorClass }));
    }
}
