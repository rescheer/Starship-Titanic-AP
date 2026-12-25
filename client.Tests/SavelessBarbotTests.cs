using Xunit;

namespace StarshipTitanicAp.Tests;

/// <summary>What the Barbot has been given, in a rebuild. Works on a copy of newgame.st, and skips when the game can't
/// be found.</summary>
public sealed class SavelessBarbotTests : IDisposable
{
    private static readonly StoredItem Held = new(ItemPlace.Inventory, new ItemPersistedState(ItemStage.Inventory, true, ItemPulledFrom.None));
    private static readonly StoredBarbot Nothing = new(false, false, false, false, false);

    // CBarbot's own fields, in lines before CGameObject::save.
    private const int Lemon = 38, TV = 37, Puree = 36, OnCounter = 33, Vodka = 31, GottenDrunk = 30, PutAway = 29, Volume = 26, Drunk = 19, TVGiven = 18;

    private readonly DirectoryInfo _copies = Directory.CreateTempSubdirectory("st-barbot-");

    public void Dispose() => _copies.Delete(recursive: true);

    private SaveTree Rebuild(StoredBarbot? barbot, Dictionary<string, StoredItem>? items = null)
    {
        string copy = Path.Combine(_copies.FullName, "newgame.st");
        File.Copy(Path.Combine(SaveTreeGameFileTests.GameDir(), "newgame.st"), copy, overwrite: true);
        byte[] newGame = File.ReadAllBytes(copy);
        Assert.SkipUnless(SkipIntroSave.FitsPatch(newGame), "This newgame.st isn't the one the Skip Intro patch fits");
        var input = new RebuildInput(items ?? [], null, PassengerClass: 3, PriorClass: null, Barbot: barbot);
        return SaveTree.ReadFile(SavelessRebuild.Build(newGame, 1234567, input).File);
    }

    private static int[] Flags(SaveTree tree) =>
        new[] { Lemon, TV, TVGiven, Puree, Vodka, Drunk, GottenDrunk }.Select(tree.Find("Barbot", "CBarbot").GetOwnNumber).ToArray();

    [Fact]
    public void TheFieldsAreWhereTheRebuildWritesThem()
    {
        // The volume is the one field a new game has that nothing else near it could be mistaken for.
        Assert.Equal(30, Rebuild(null).Find("Barbot", "CBarbot").GetOwnNumber(Volume));
        Assert.Equal([0, 0, 0, 0, 0, 0, 0], Flags(Rebuild(null)));
    }

    [Fact]
    public void EachIngredientSetsOnlyItsOwnFlags()
    {
        Assert.Equal([1, 0, 0, 0, 0, 0, 0], Flags(Rebuild(Nothing with { Lemon = true })));
        Assert.Equal([0, 1, 1, 0, 0, 0, 0], Flags(Rebuild(Nothing with { CrushedTV = true })));
        Assert.Equal([0, 0, 0, 1, 0, 0, 0], Flags(Rebuild(Nothing with { Puree = true })));
        Assert.Equal([0, 0, 0, 0, 1, 1, 0], Flags(Rebuild(Nothing with { Vodka = true })));
    }

    [Fact]
    public void GivenItemsDoNotComeBackToTheInventory()
    {
        var items = new Dictionary<string, StoredItem> { ["Lemon"] = Held, ["CrushedTV"] = Held };

        SaveTree tree = Rebuild(Nothing with { Lemon = true }, items);
        Assert.Equal(("HiddenRoom", "CPetControl"), (tree.Find("Lemon").Parent?.Name, tree.Find("CrushedTV").Parent?.ClassName));
        // At stage Inventory, so ItemSync doesn't deliver it again.
        Assert.Equal(Held.State.Encode(), tree.Find("Lemon").Unused4);

        tree = Rebuild(Nothing with { CrushedTV = true }, items);
        Assert.Equal(("CPetControl", "HiddenRoom"), (tree.Find("Lemon").Parent?.ClassName, tree.Find("CrushedTV").Parent?.Name));
    }

    /// <summary>Capture stores the used item in the hidden room after a rebuild, and the next rebuild keeps it there.</summary>
    [Fact]
    public void AGivenItemStaysUsedUpOverASecondRebuild()
    {
        StoredItem captured = SavelessCapture.Classify(LiveItemParent.HiddenRoom, Held.State, default);
        SaveTree tree = Rebuild(Nothing with { Lemon = true }, new() { ["Lemon"] = captured });
        Assert.Equal("HiddenRoom", tree.Find("Lemon").Parent?.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheVisionCenterIsOnlyGoneOnceItsCheckWasSent(bool checkSent)
    {
        var items = checkSent ? new Dictionary<string, StoredItem> { ["VisionCentre"] = Held } : [];
        SaveTree tree = Rebuild(new StoredBarbot(true, true, true, true, true), items);
        Assert.Equal([1, 1, 1, 1, 1, 1, checkSent ? 1 : 0], Flags(tree));
        Assert.Equal(!checkSent, tree.Find("BarShelfVisCentre").Visible);
        SaveObject barbot = tree.Find("Barbot", "CBarbot");
        Assert.Equal((0, 0), (barbot.GetOwnNumber(OnCounter), barbot.GetOwnNumber(PutAway)));
    }
}
