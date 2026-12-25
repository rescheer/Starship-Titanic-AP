using Xunit;

namespace StarshipTitanicAp.Tests;

/// <summary>The season, the fan and the starlings in a rebuild, checked against saves the game itself wrote. Works on copies, and skips
/// when the game can't be found.</summary>
public sealed class SavelessArboretumTests : IDisposable
{
    private const long SeedTag = 1234567;

    private static readonly StoredItem PickedUp = new(ItemPlace.Inventory, new ItemPersistedState(ItemStage.Inventory, true, ItemPulledFrom.None));

    private readonly DirectoryInfo _copies = Directory.CreateTempSubdirectory("st-arboretum-");

    public void Dispose() => _copies.Delete(recursive: true);

    private static RebuildInput Input(StoredSeason? season = null, StoredFan? fan = null, Dictionary<string, StoredItem>? items = null) =>
        new(items ?? [], null, PassengerClass: 3, PriorClass: null, Season: season, Fan: fan);

    private byte[] NewGame()
    {
        string copy = Path.Combine(_copies.FullName, "newgame.st");
        File.Copy(Path.Combine(SaveTreeGameFileTests.GameDir(), "newgame.st"), copy, overwrite: true);
        byte[] newGame = File.ReadAllBytes(copy);
        Assert.SkipUnless(SkipIntroSave.FitsPatch(newGame), "This newgame.st isn't the one the Skip Intro patch fits");
        return newGame;
    }

    private static SaveTree Rebuild(byte[] newGame, RebuildInput input) =>
        SaveTree.ReadFile(SavelessRebuild.Build(newGame, SeedTag, input).File);

    /// <summary>Each class that handles <c>ChangeSeasonMsg</c> and keeps something from it, with the lines it's on.
    /// The PET's translation, the Nose and the Cheat Room's button keep nothing.</summary>
    private static readonly (string ClassName, int[] Numbers)[] SeasonFields =
    [
        ("CSeasonBackground", [10, 9, 8]),
        ("CSeasonBarrel", [7]),
        ("CSeasonNoises", [18]),
        ("CArboretumGate", [37, 36, 34]),
        ("CExitArboretum", [5, 3]),
        ("CSpeechDispensor", [11, 7]),
        ("CLemonDispensor", [13, 12]),
        ("CSeasonalMusicPlayer", [14, 13, 12, 11, 10, 9, 8, 7]),
        ("CTelevision", [16]),
        ("CUpLighter", [17]),
        ("CExitPellerator", [1]),
    ];

    /// <summary>Reads each of the game's saves' season, fan and tree, rebuilds from only that, and compares every field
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
            string where = Path.GetFileName(file);
            string copy = Path.Combine(_copies.FullName, where);
            File.Copy(file, copy, overwrite: true);
            SaveTree real = SaveTree.ReadFile(File.ReadAllBytes(copy));

            var items = new Dictionary<string, StoredItem>();
            if (real.Find("PickUpSpeechCentre").GetOwnNumber(11) != 0)
                items["SpeechCentre"] = PickedUp;
            if (real.Find("LemonDrop1").GetOwnNumber(12) != 0)
                items["Lemon"] = PickedUp;
            var fan = (StoredFan)real.Find("FanController").GetOwnNumber(5);
            SaveTree rebuilt = Rebuild(newGame, Input((StoredSeason)real.GameState.Season, fan, items));

            Assert.Equal(real.GameState.Season, rebuilt.GameState.Season);
            foreach ((string className, int[] lines) in SeasonFields)
            {
                var pairs = real.Objects.Where(o => o.ClassName == className).OrderBy(o => o.Name, StringComparer.Ordinal)
                    .Zip(rebuilt.Objects.Where(o => o.ClassName == className).OrderBy(o => o.Name, StringComparer.Ordinal)).ToList();
                Assert.NotEmpty(pairs);
                foreach ((SaveObject was, SaveObject now) in pairs)
                {
                    foreach (int line in lines)
                        Assert.True(was.GetOwnNumber(line) == now.GetOwnNumber(line),
                            $"{where}: {was} line {line}: {was.GetOwnNumber(line)}, rebuilt {now.GetOwnNumber(line)}");
                }
            }
            Assert.Equal(real.Find("SpeechCentre").GetOwnString(23), rebuilt.Find("SpeechCentre").GetOwnString(23));
            Assert.Equal(real.Find("SpCtrOverlay").Visible, rebuilt.Find("SpCtrOverlay").Visible);

            foreach (int line in new[] { 5, 2 })
                Assert.True(real.Find("FanController").GetOwnNumber(line) == rebuilt.Find("FanController").GetOwnNumber(line), $"{where}: fan line {line}");
            // Stopped is 0 or -1.
            Assert.Equal(Math.Max(real.Find("RightFan").GetOwnNumber(2), 0), rebuilt.Find("RightFan").GetOwnNumber(2));
            Assert.Equal(Math.Max(real.Find("PromDeckFanNoises").GetOwnNumber(7), 0), rebuilt.Find("PromDeckFanNoises").GetOwnNumber(7));
        }
    }

    [Theory]
    [InlineData(StoredSeason.Summer, false, 46, 7, 122)]
    [InlineData(StoredSeason.Autumn, false, 91, 14, 183)]
    [InlineData(StoredSeason.Winter, false, 139, 21, 61)]
    [InlineData(StoredSeason.Spring, false, 228, 28, 244)]
    [InlineData(StoredSeason.Summer, true, 45, 7, 122)]
    [InlineData(StoredSeason.Autumn, true, 278, 14, 665)]
    [InlineData(StoredSeason.Winter, true, 326, 21, 0)]
    [InlineData(StoredSeason.Spring, true, 417, 28, 244)]
    internal void EachSeasonShowsItsOwnFrames(StoredSeason season, bool speechTaken, int background, int barrel, int gate)
    {
        var items = speechTaken ? new Dictionary<string, StoredItem> { ["SpeechCentre"] = PickedUp } : [];
        SaveTree tree = Rebuild(NewGame(), Input(season, items: items));
        Assert.Equal((background, barrel, gate, gate),
            (tree.Find("SeasonBackground").Frame, tree.Find("SeasonBarrel").Frame, tree.Find("ArbGate").Frame, tree.Find("FrozArbGate").Frame));
        Assert.Equal(season == StoredSeason.Winter ? 1 : 0, tree.Find("ExitPellerator").GetOwnNumber(1));
    }

    /// <summary>An item the player holds must not still be on the tree: knocking it down would move the held one.
    /// State stored before the season was has no season, and still needs this.</summary>
    [Fact]
    public void WithNoSeasonStoredWhatWasTakenIsStillOffTheTree()
    {
        SaveTree tree = Rebuild(NewGame(), Input(items: new() { ["SpeechCentre"] = PickedUp, ["Lemon"] = PickedUp }));
        Assert.Equal((0, 1, 1), (tree.GameState.Season, tree.Find("PickUpSpeechCentre").GetOwnNumber(11), tree.Find("LemonDrop9").GetOwnNumber(12)));
    }

    /// <summary>Granted before being found: the pickup is still to be done, so the item stays on the tree.</summary>
    [Fact]
    public void AGrantedItemNotYetPickedUpStaysOnTheTree()
    {
        var granted = new StoredItem(ItemPlace.Inventory, new ItemPersistedState(ItemStage.Inventory, false, ItemPulledFrom.None));
        SaveTree tree = Rebuild(NewGame(), Input(StoredSeason.Autumn, items: new() { ["SpeechCentre"] = granted, ["Lemon"] = granted }));
        Assert.Equal((0, 0), (tree.Find("PickUpSpeechCentre").GetOwnNumber(11), tree.Find("LemonDrop1").GetOwnNumber(12)));
        Assert.Equal(true, tree.Find("SpCtrOverlay").Visible);
    }

    /// <summary>Compares the starlings with every save the game wrote, whether pureed or not.</summary>
    [Fact]
    public void TheStarlingsMatchWhatTheGameSaved()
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
            bool pureed = real.Find("StarlingLoop01").GetOwnNumber(6) != 0;
            SaveTree rebuilt = Rebuild(newGame, Input() with { StarlingsPureed = pureed });
            foreach ((string name, int line) in new[]
            {
                ("BirdSauceDisp", 11), ("TomatoSauceDisp", 11), ("FanController", 3), ("FanController", 1), ("PromDeckStarlings", 13),
                ("StarlingPuret", 1), ("StarlingLoop01", 6), ("StarlingLoop02", 6), ("StarlingLoop03", 6),
            })
                Assert.True(real.Find(name).GetOwnNumber(line) == rebuilt.Find(name).GetOwnNumber(line), $"{Path.GetFileName(file)}: {name} line {line}");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PureedStarlingsAreHiddenWhateverTheFanIsAt(bool pureed)
    {
        SaveTree tree = Rebuild(NewGame(), Input(fan: StoredFan.High) with { StarlingsPureed = pureed });
        Assert.All(tree.Objects.Where(o => o.ClassName == "CStarlings"), f => Assert.Equal(!pureed, f.Visible));
        Assert.Equal((pureed ? 1 : 0, pureed ? 0 : 1), (tree.Find("BirdSauceDisp").GetOwnNumber(11), tree.Find("FanController").GetOwnNumber(3)));
    }

    [Theory]
    [InlineData(StoredFan.Off, 0, 6, 0)]
    [InlineData(StoredFan.Low, 1, 4, 0)]
    [InlineData(StoredFan.Medium, 1, 0, 24)]
    [InlineData(StoredFan.High, 1, 18, 63)]
    internal void EachFanSpeedShowsItsOwnFrames(StoredFan fan, int on, int control, int blades)
    {
        SaveTree tree = Rebuild(NewGame(), Input(fan: fan));
        Assert.Equal((on, control, blades), (tree.Find("FanController").GetOwnNumber(2), tree.Find("FanController").Frame, tree.Find("RightFan").Frame));
    }
}
