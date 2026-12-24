using System.Diagnostics;
using System.Text;
using Xunit;

namespace StarshipTitanicAp.Tests;

/// <summary>SaveTree on the game's own newgame.st and on the saves in its Saves folder. The files are copied to a
/// temporary folder first and only the copies are read, so nothing in the game folder can change. Set ST_GAME_DIR to
/// the game folder if it isn't the default Steam one; the tests skip when it can't be found. The comparisons with
/// tools/save_tree_dump.py also skip when Python can't be run.</summary>
public sealed class SaveTreeGameFileTests : IDisposable
{
    private const string DefaultGameDir = @"E:\SteamLibrary\steamapps\common\Starship Titanic";

    private readonly DirectoryInfo _copies = Directory.CreateTempSubdirectory("st-savetree-");

    public void Dispose() => _copies.Delete(recursive: true);

    [Fact]
    public void EveryFileRoundTripsByteForByte()
    {
        foreach (string file in CopyGameFiles())
        {
            string text = Text(File.ReadAllBytes(file));
            Assert.True(text == SaveTree.Parse(text).Write(), $"{Path.GetFileName(file)} changed on the round trip");
        }
    }

    [Fact]
    public void TheSkipIntroSaveRoundTripsByteForByte()
    {
        byte[] newGame = File.ReadAllBytes(CopyNewGame());
        Assert.SkipUnless(SkipIntroSave.FitsPatch(newGame), "This newgame.st isn't the one the Skip Intro patch fits");

        string text = Text(SkipIntroSave.Build(newGame, 1234567));
        SaveTree tree = SaveTree.Parse(text);
        Assert.Equal(text, tree.Write());
        Assert.Equal(new SaveGameState(408540, true, 4, 4, 0, 0, 0, 2, 6, 3, 1), tree.GameState);
    }

    [Fact]
    public void EveryFileReadsAsThePythonParserReadsIt()
    {
        foreach (string file in CopyGameFiles())
        {
            string python = PythonDump(file);
            Assert.True(python == SaveTree.ReadFile(File.ReadAllBytes(file)).Dump(), $"The parsers disagree on {Path.GetFileName(file)}");
        }
    }

    [Fact]
    public void TheNewGameHasTheExpectedShape()
    {
        SaveTree tree = SaveTree.ReadFile(File.ReadAllBytes(CopyNewGame()));

        Assert.Equal(3942, tree.Objects.Count());
        Assert.Equal("Titania", tree.Find("BeamBridge").Parent?.Parent?.Parent?.Name);
        Assert.Equal("Hose", tree.Find("HoseEnd").Parent?.Name);
        Assert.Equal(true, tree.Find("Photograph").Visible);
        Assert.Equal(new SaveGameState(27611967, false, 4, 4, 0, 0, 0, 3, 1, 4, 0), tree.GameState);
    }

    /// <summary>Edits newgame.st, writes it, and has the Python parser read the result back.</summary>
    [Fact]
    public void ThePythonParserReadsAnEditedSave()
    {
        string newGame = CopyNewGame();
        SaveTree tree = SaveTree.ReadFile(File.ReadAllBytes(newGame));
        SaveObject hiddenRoom = tree.Find("HiddenRoom", "CRoomItem");
        SaveObject hose = tree.Find("Hose", "CHose");
        SaveObject lemon = tree.Find("Lemon", "CFruit");
        SaveObject photograph = tree.Find("Photograph", "CPhotograph");

        hose.MoveTo(hiddenRoom);
        lemon.MoveTo(hiddenRoom);
        lemon.Unused4 = 0x00C0FFEE;
        photograph.Visible = false;
        photograph.IsPendingMail = true;
        photograph.DestRoomFlags = 0xFFFFFFFE;
        photograph.RoomFlags = 13290186;
        tree.GameState = tree.GameState with { PetActive = true, PassengerClass = 3, Room = 37, Node = 1, View = 3 };

        string edited = Path.Combine(_copies.FullName, "edited.000");
        File.WriteAllBytes(edited, tree.ToSaveFile());
        string[] python = PythonDump(edited).Split('\n');

        Assert.Contains("3|CHose|Hose|HiddenRoom|0|0|0|0|0", python);
        Assert.Contains("4|CHoseEnd|HoseEnd|Hose|0|0|0|0|0", python);
        Assert.Contains($"3|CFruit|Lemon|HiddenRoom|{0x00C0FFEE}|0|0|0|0", python);
        Assert.Contains($"5|CPhotograph|Photograph|E|0|0|1|{0xFFFFFFFE}|13290186", python);
        Assert.Contains("state|27611967 1 3 4 0 0 0 37 1 3 0", python);
        Assert.Equal(tree.Dump(), string.Join('\n', python));

        // Nothing else moved or changed.
        string[] before = PythonDump(newGame).Split('\n');
        Assert.Equal(before.Length, python.Length);
        Assert.Equal(5, before.Except(python).Count());
        Assert.Equal(5, python.Except(before).Count());
    }

    internal static string Text(byte[] file)
    {
        using var input = new MemoryStream(file);
        using Stream stream = file[0] == 0x1F
            ? new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress)
            : new System.IO.Compression.ZLibStream(input, System.IO.Compression.CompressionMode.Decompress);
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return Encoding.Latin1.GetString(output.ToArray());
    }

    internal static string GameDir()
    {
        string dir = Environment.GetEnvironmentVariable("ST_GAME_DIR") is { Length: > 0 } set ? set : DefaultGameDir;
        Assert.SkipUnless(File.Exists(Path.Combine(dir, "newgame.st")), $"No game found at {dir}; set ST_GAME_DIR");
        return dir;
    }

    private string CopyNewGame()
    {
        string copy = Path.Combine(_copies.FullName, "newgame.st");
        if (!File.Exists(copy))
            File.Copy(Path.Combine(GameDir(), "newgame.st"), copy);
        return copy;
    }

    /// <summary>newgame.st and every titanic-win.NNN save, copied.</summary>
    private List<string> CopyGameFiles()
    {
        var copies = new List<string> { CopyNewGame() };
        string saves = Path.Combine(GameDir(), "Saves");
        if (Directory.Exists(saves))
        {
            foreach (string save in Directory.GetFiles(saves, "titanic-win.???"))
            {
                string copy = Path.Combine(_copies.FullName, Path.GetFileName(save));
                File.Copy(save, copy);
                copies.Add(copy);
            }
        }
        return copies;
    }

    internal static string PythonDump(string file)
    {
        string script = FindScript();
        var start = new ProcessStartInfo("python", ["-I", script, file])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.Latin1,
        };
        Process? process = null;
        try
        {
            process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        Assert.SkipWhen(process is null, "Python can't be run");
        using (process)
        {
            Task<string> output = process!.StandardOutput.ReadToEndAsync();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, $"save_tree_dump.py failed on {Path.GetFileName(file)}: {error}");
            return output.Result.Replace("\r\n", "\n");
        }
    }

    private static string FindScript()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string script = Path.Combine(dir.FullName, "client", "tools", "save_tree_dump.py");
            if (File.Exists(script))
                return script;
        }
        throw new FileNotFoundException("client/tools/save_tree_dump.py not found above the test folder");
    }
}
