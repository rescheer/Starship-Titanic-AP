using Newtonsoft.Json.Linq;
using Xunit;

namespace StarshipTitanicAp.Tests;

/// <summary>The Fuse Box and Titania's head: storage, and the rebuild checked against saves the game itself wrote.
/// The game-file tests work on copies, and skip when the game can't be found.</summary>
public sealed class SavelessPuzzleTests : IDisposable
{
    private const long SeedTag = 1234567;

    private static readonly ItemPersistedState Used = new(ItemStage.Inventory, true, ItemPulledFrom.None);
    private static readonly StoredItem Installed = new(ItemPlace.Hidden, Used);

    private readonly DirectoryInfo _copies = Directory.CreateTempSubdirectory("st-puzzles-");

    public void Dispose() => _copies.Delete(recursive: true);

    private static StoredFuseBox FuseBox(Dictionary<string, string> sockets, int chickenMode = 1, params string[] on) =>
        new(sockets, SavelessPuzzles.Knobs.ToDictionary(k => k, k => new StoredKnob(true, on.Contains(k))), chickenMode);

    private static RebuildInput Input(Dictionary<string, StoredItem> items, StoredFuseBox? fuseBox = null, StoredTitania? titania = null) =>
        new(items, null, PassengerClass: 3, PriorClass: null, FuseBox: fuseBox, Titania: titania);

    private byte[] NewGame()
    {
        string copy = Path.Combine(_copies.FullName, "newgame.st");
        File.Copy(Path.Combine(SaveTreeGameFileTests.GameDir(), "newgame.st"), copy, overwrite: true);
        byte[] newGame = File.ReadAllBytes(copy);
        Assert.SkipUnless(SkipIntroSave.FitsPatch(newGame), "This newgame.st isn't the one the Skip Intro patch fits");
        return newGame;
    }

    /// <summary>An item loaded into the inventory never gets the messages picking it up sends, so the rebuild has to
    /// write what they and ItemSync.MoveIntoInventory do. Without it the PET won't let go of it.</summary>
    [Fact]
    public void InventoryItemsCanBeDraggedOut()
    {
        byte[] newGame = NewGame();
        var held = Items.All.ToDictionary(i => i.Name, _ => new StoredItem(ItemPlace.Inventory, Used));
        SaveTree tree = SaveTree.ReadFile(SavelessRebuild.Build(newGame, SeedTag, Input(held)).File);
        foreach (ItemDefinition definition in Items.All)
        {
            SaveObject item = tree.Find(definition.Name);
            int visibleFrame = item.GetOwnNumber(1);
            Assert.True(visibleFrame == -1 || item.Frame == visibleFrame, definition.Name);
            Assert.Equal(1, item.GetOwnNumber(2));
            if (definition.RequiresCanTakeOverride || definition.RequiresCanTakeRestoreToggle)
                Assert.Equal(1, item.GetOwnNumber(12));
        }
        Assert.Equal((80, 80), tree.Find("Nose").Size);
        Assert.Equal([1, 1, 1, 1, 1, 2],
            new[] { "Nose", "Eye1", "Eye2", "Ear1", "Ear 2", "Mouth" }.Select(n => tree.Find(n).GetOwnNumber(1)));
    }

    [Theory]
    [InlineData(12, false, 5)]
    [InlineData(11, true, 0)]
    public void TheFuseBoxDoorIsOpenOnlyInItsView(int node, bool doorShown, int frame)
    {
        RebuildInput input = Input([]) with { Position = new StoredPosition(37, node, 1, 1, 1, 0, 1, 1, 566167) };
        SaveTree tree = SaveTree.ReadFile(SavelessRebuild.Build(NewGame(), SeedTag, input).File);
        SaveObject door = tree.Find("BridgePanelDoor");
        Assert.Equal((doorShown, frame), (door.Visible, door.Frame));
    }

    [Fact]
    public void AnInstalledPartComesOutWithItsPickedUpFrame()
    {
        var titania = new StoredTitania(new Dictionary<string, string> { ["Ear2Slot"] = "Ear 2" }, false, false);
        SaveTree tree = SaveTree.ReadFile(SavelessRebuild.Build(NewGame(), SeedTag, Input(new() { ["Ear 2"] = Installed }, titania: titania)).File);
        Assert.Equal((1, 1), (tree.Find("Ear 2").GetOwnNumber(1), tree.Find("Ear 2").GetOwnNumber(12)));
    }

    [Fact]
    public void TheFuseBoxSurvivesEncoding()
    {
        StoredFuseBox fuseBox = FuseBox(new() { ["SeasonSetting"] = "BeamBridge", ["FanSetting"] = "FanBridge" }, 2, "FanKnob", "SUBKnob");
        JObject json = SavelessState.EncodeFuseBox(fuseBox);
        StoredFuseBox back = SavelessState.DecodeFuseBox(JObject.Parse(json.ToString()))!;
        Assert.Equal(fuseBox.Sockets, back.Sockets);
        Assert.Equal(fuseBox.Knobs, back.Knobs);
        Assert.Equal(2, back.ChickenMode);
        Assert.Null(SavelessState.DecodeFuseBox(null));
    }

    [Fact]
    public void TitaniaSurvivesEncoding()
    {
        var titania = new StoredTitania(new Dictionary<string, string> { ["SpeechCentreSlot"] = "AuditoryCentre", ["Ear2Slot"] = "Ear 2" }, true, false);
        StoredTitania back = SavelessState.DecodeTitania(JObject.Parse(SavelessState.EncodeTitania(titania).ToString()))!;
        Assert.Equal(titania.Slots, back.Slots);
        Assert.Equal((true, false), (back.Woken, back.SpeechPending));
        Assert.Null(SavelessState.DecodeTitania(null));
    }

    [Theory]
    [InlineData("""{"Eye1Slot": "Eye2"}""")]
    [InlineData("""{"CentralCoreSlot": "VisionCentre"}""")]
    [InlineData("""{"SpeechCentreSlot": "CentralCore"}""")]
    [InlineData("""{"TeapotSlot": "Eye1"}""")]
    [InlineData("""{"SpeechCentreSlot": "VisionCentre", "VisionCentreSlot": "VisionCentre"}""")]
    [InlineData("""{"Eye1Slot": 1}""")]
    public void RefusesSlotsTheGameCannotHave(string slots) =>
        Assert.Throws<SavelessFormatException>(() => SavelessState.DecodeTitania(
            JObject.Parse($$"""{"v": 1, "slots": {{slots}}, "woken": false, "speech_pending": true}""")));

    [Fact]
    public void APartNothingHoldsComesBackToTheInventory()
    {
        // As stored before the slots were, when an installed part was lost.
        var items = new Dictionary<string, StoredItem> { ["Nose"] = Installed, ["SeasonBridge"] = Installed, ["Chicken"] = Installed };
        RebuildInput result = SavelessPuzzleRebuild.Reconcile(Input(items));
        Assert.Equal(ItemPlace.Inventory, result.Items["Nose"].Place);
        Assert.Equal(ItemPlace.Inventory, result.Items["SeasonBridge"].Place);
        Assert.Equal(ItemPlace.Hidden, result.Items["Chicken"].Place);
    }

    [Fact]
    public void AHeldPartStaysInItsSlot()
    {
        var items = new Dictionary<string, StoredItem> { ["Nose"] = Installed, ["SeasonBridge"] = Installed };
        RebuildInput result = SavelessPuzzleRebuild.Reconcile(Input(items, FuseBox(new() { ["SeasonSetting"] = "SeasonBridge" }),
            new StoredTitania(new Dictionary<string, string> { ["NoseSlot"] = "Nose" }, false, false)));
        Assert.All(result.Items.Values, i => Assert.Equal(ItemPlace.Hidden, i.Place));
        Assert.Single(result.FuseBox!.Sockets);
        Assert.Single(result.Titania!.Slots);
    }

    [Fact]
    public void AnItemInHandIsNotAlsoInASlot()
    {
        var items = new Dictionary<string, StoredItem> { ["Nose"] = new(ItemPlace.Inventory, Used), ["SeasonBridge"] = new(ItemPlace.Inventory, Used) };
        RebuildInput result = SavelessPuzzleRebuild.Reconcile(Input(items, FuseBox(new() { ["SeasonSetting"] = "SeasonBridge" }),
            new StoredTitania(new Dictionary<string, string> { ["NoseSlot"] = "Nose" }, false, false)));
        Assert.Empty(result.FuseBox!.Sockets);
        Assert.Empty(result.Titania!.Slots);
    }

    /// <summary>An ungranted starting fuse is in the hidden room. Its socket must be empty, or it's free to use and
    /// ItemSync, taking it as installed, never delivers it.</summary>
    [Fact]
    public void WithNoFuseBoxStoredAStartingFuseThatHasGoneLeavesItsSocketEmpty()
    {
        var items = new Dictionary<string, StoredItem> { ["BeamBridge"] = new(ItemPlace.Hidden, ItemPersistedState.None) };
        SaveTree tree = SaveTree.ReadFile(SavelessRebuild.Build(NewGame(), SeedTag, Input(items)).File);
        Assert.Equal("NULL", tree.Find("BeamSetting").GetOwnString(8));
        Assert.Equal("ChickenBridge", tree.Find("ChickenSetting").GetOwnString(8));
        Assert.Equal((0, 1, 1), (tree.Find("BeamAnim").Frame, tree.Find("ChickenAnim").Frame, tree.Find("ChickenDispenser").GetOwnNumber(9)));
    }

    /// <summary>Reads each of the game's saves' Fuse Box and Titania, rebuilds from only that, and compares every field
    /// the rebuild writes with what the game had written.</summary>
    [Fact]
    public void RebuildsWhatTheGameSaved()
    {
        byte[] newGame = NewGame();
        string saves = Path.Combine(SaveTreeGameFileTests.GameDir(), "Saves");
        string[] files = Directory.Exists(saves) ? Directory.GetFiles(saves, "titanic-win.0??") : [];
        Assert.SkipWhen(files.Length == 0, "No saves to compare with");
        foreach (string file in files)
        {
            string copy = Path.Combine(_copies.FullName, Path.GetFileName(file));
            File.Copy(file, copy, overwrite: true);
            SaveTree real = SaveTree.ReadFile(File.ReadAllBytes(copy));

            var sockets = SavelessPuzzles.Sockets.Select(s => (s.Name, Fuse: real.Find(s.Name).GetOwnString(8)))
                .Where(s => s.Fuse != "NULL").ToDictionary(s => s.Name, s => s.Fuse);
            var fuseBox = new StoredFuseBox(sockets, SavelessPuzzles.Knobs.ToDictionary(k => k,
                k => new StoredKnob(real.Find(k).GetOwnNumber(2) != 0, real.Find(k).GetOwnNumber(1) != 0)), real.Find("ChickenDispenser").GetOwnNumber(8));
            var slots = SavelessPuzzles.HeadSlots.Keys.Where(s => real.Find(s).GetOwnNumber(10) != 0).ToDictionary(s => s, s => real.Find(s).GetOwnString(8));
            foreach (string s in SavelessPuzzles.CardSlots.Keys.Append(SavelessPuzzles.CoreSlot).Where(s => real.Find(s).GetOwnNumber(4) != 0))
                slots[s] = real.Find(s).GetOwnString(3);
            var titania = new StoredTitania(slots, real.Find("Eye1Slot").GetOwnNumber(2) != 0, real.Find("TitaniaControl").GetOwnNumber(6) != 0);
            var items = sockets.Values.Concat(slots.Values).ToDictionary(i => i, _ => Installed);

            SaveTree rebuilt = SaveTree.ReadFile(SavelessRebuild.Build(newGame, SeedTag, Input(items, fuseBox, titania)).File);

            string where = Path.GetFileName(file);
            void Same(string name, params int[] lines)
            {
                foreach (int line in lines)
                    Assert.True(real.Find(name).GetOwnNumber(line) == rebuilt.Find(name).GetOwnNumber(line), $"{where}: {name} line {line}");
            }
            foreach (SavelessPuzzles.Socket s in SavelessPuzzles.Sockets)
            {
                Assert.Equal(real.Find(s.Name).GetOwnString(8), rebuilt.Find(s.Name).GetOwnString(8));
                Assert.True(real.Find(s.Name).CursorId == rebuilt.Find(s.Name).CursorId, $"{where}: {s.Name} cursor");
            }
            foreach (string knob in SavelessPuzzles.Knobs)
                Same(knob, 1, 2);
            Same("HeadSmasher", 9);
            Same("FanController", 4);
            Same("SeasonalAdjust", 7);
            Same("ChickenDispenser", 8, 9);
            Same("Titania_sub", 20);
            Same("BilgeSuccUBus", 20);
            Same("SubWithNoCover", 20);
            Same("TitaniaControl", [.. Enumerable.Range(6, 12)]);
            foreach (string s in SavelessPuzzles.HeadSlots.Keys)
            {
                Same(s, 2, 10);
                Assert.Equal(real.Find(s).GetOwnString(8), rebuilt.Find(s).GetOwnString(8));
                // Never having been told reads "NotWorking", which the game treats as "Not Working".
                Assert.True(real.Find(s).GetOwnString(9).Replace(" ", "") == rebuilt.Find(s).GetOwnString(9).Replace(" ", ""), $"{where}: {s} sense");
            }
            foreach (string s in SavelessPuzzles.CardSlots.Keys.Append(SavelessPuzzles.CoreSlot))
                Same(s, 1, 2, 4);
            foreach (string part in slots.Values)
            {
                Assert.True(real.Find(part).Visible == rebuilt.Find(part).Visible, $"{where}: {part} visible");
                Same(part, 12);
                if (SavelessPuzzles.CardFrames.ContainsKey(part))
                    Same(part, 19);
                else if (part != SavelessPuzzles.Core)
                    Same(part, 20);
            }
        }
    }
}
