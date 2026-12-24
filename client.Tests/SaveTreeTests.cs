using System.Text;
using Xunit;

namespace StarshipTitanicAp.Tests;

/// <summary>SaveTree on small saves written here in the game's format. No game files needed.</summary>
public class SaveTreeTests
{
    private const string Header = "TNIC\0\u0001Slot name\0THMB\u00ff\u0080\0";
    private const string Tail = "27611967 \r\n\r\n0 4 4 0 0 0 3 1 4 0 \r\n0 \n\"L\" \n0 \n";

    /// <summary>A block as <c>writeClassStart</c>, the class's own fields, <c>CNamedItem::save</c> and
    /// <c>writeClassEnd</c> write it.</summary>
    internal static string Block(string className, string name, string fields = "") =>
        $"\n{{\n\t\"{className}\" \n{fields}\t0 \n\t\"{name}\" \n\t0 \n\t0 \n\t0 \n}}\n";

    /// <summary>The fields <c>CGameObject::save</c> writes (its version, an empty movie range list, the frame and cursor,
    /// then a movie clip list holding one entry), as in a real save.</summary>
    internal static string GameObjectFields(int unused4, int visible) =>
        "\t7 \n\t0 \n\t\"L\" \n\t0 \n\t\t0 \n\t\t0 \n\t\t0 \n\t\t\"L\" \n\t\t1 \n\n\t\t{\n\t\t\t\"CMovieClip\" \n\t\t\t\"clip \\} \\\"x\\\"\" \n\t\t}\n" +
        "\t\t0 \n\t\t1 \n\t\t\"z\\{.avi\" \n\t\t0 0 \n\t\t15 15 \n\t\t0.000000 \n\t\t0.000000 \n\t\t12345.000000 \n" +
        $"\t\t240 \n\t\t240 \n\t\t255 \n\t\t{unused4} \n\t\t{visible} \n\t\t0 \n\t\t0 \n\t\t0 \n" +
        "\t1 \n\t\"Resource Key...\" \n\t\"\" \n\t0 \n\t\t0 \n";

    /// <summary>Rooms save resource keys too, but not with a game object's numbers before them.</summary>
    private const string RoomFields =
        "\t1 \n\t\"Room Number\" \n\t5 \n\t1 \n\t\"Resource Key...\" \n\t\"room.avi\" \n\t0 \n";

    private const string Down = "\n{\n\"DOWN\" \n}\n";
    private const string Up = "\n{\n\"UP\" \n}\n";
    private const string Along = "\n{\n\"ALONG\" \n}\n";

    private static readonly string Root =
        "\n{\n\t\"CProjectItem\" \n\t6 \n\t\"L\" \n\t1 \n\n\t{\n\t\t\"CFileListItem\" \n\t\t0 \n\t\t\"Room\\{2\\}.txt\" \n\t}\n" +
        "\t0 \n\t0 \n\t0 \n}\n";

    /// <summary>root / Room1 (Key (KeyChild), Lemon) / HiddenRoom.</summary>
    private static readonly string Text =
        Header + Root + Down +
            Block("CRoomItem", "Room1", RoomFields) + Down +
                Block("CCarry", "Key", GameObjectFields(5, 1)) + Down +
                    Block("CCarry", "KeyChild", GameObjectFields(0, 1)) + Along +
                Up +
                Block("CFruit", "Lemon", GameObjectFields(0, 0)) + Along +
            Up +
            Block("CRoomItem", "HiddenRoom", RoomFields) + Along +
        Up + Tail;

    [Fact]
    public void RoundTripsByteForByte() => Assert.Equal(Text, SaveTree.Parse(Text).Write());

    [Fact]
    public void ReadsTheTree()
    {
        SaveTree tree = SaveTree.Parse(Text);

        Assert.Equal(Header, tree.Header);
        Assert.Equal(Tail, tree.Tail);
        Assert.Equal("CProjectItem", tree.Root.ClassName);
        Assert.Null(tree.Root.Name);
        Assert.Equal(["Room1", "Key", "KeyChild", "Lemon", "HiddenRoom"], tree.Objects.Skip(1).Select(o => o.Name));
        Assert.Equal("Key", tree.Find("KeyChild").Parent?.Name);
        Assert.Equal("Room1", tree.Find("Lemon", "CFruit").Parent?.Name);
        Assert.Same(tree.Root, tree.Find("HiddenRoom").Parent);
    }

    [Fact]
    public void ReadsGameObjectFields()
    {
        SaveTree tree = SaveTree.Parse(Text);

        Assert.False(tree.Find("Room1").IsGameObject);
        Assert.Null(tree.Find("Room1").Unused4);
        Assert.Null(tree.Find("Room1").Visible);
        Assert.Equal(5, tree.Find("Key").Unused4);
        Assert.Equal(true, tree.Find("Key").Visible);
        Assert.Equal(false, tree.Find("Lemon").Visible);
    }

    [Fact]
    public void WritesGameObjectFieldsInPlace()
    {
        SaveTree tree = SaveTree.Parse(Text);
        tree.Find("Key").Unused4 = -1234567;
        tree.Find("Lemon").Visible = true;
        string written = tree.Write();

        SaveTree reread = SaveTree.Parse(written);
        Assert.Equal(-1234567, reread.Find("Key").Unused4);
        Assert.Equal(true, reread.Find("Lemon").Visible);
        Assert.Equal(["\t\t5 ", "\t\t0 "], ChangedLines(Text, written).Select(c => c.Before));
        Assert.Equal(["\t\t-1234567 ", "\t\t1 "], ChangedLines(Text, written).Select(c => c.After));
    }

    [Fact]
    public void ReadsAndWritesMailFields()
    {
        SaveTree tree = SaveTree.Parse(Text);
        SaveObject key = tree.Find("Key");
        Assert.Equal(false, key.IsPendingMail);
        Assert.Equal(0u, key.DestRoomFlags);
        Assert.Equal(0u, key.RoomFlags);

        key.IsPendingMail = true;
        key.DestRoomFlags = 0x80000001;
        key.RoomFlags = 838001;
        string written = tree.Write();

        // The game writes the flags with %d, so a high bit reads back as a negative number in the file.
        Assert.Equal(["\t\t1 ", "\t\t-2147483647 ", "\t\t838001 "], ChangedLines(Text, written).Select(c => c.After));
        SaveObject reread = SaveTree.Parse(written).Find("Key");
        Assert.Equal(true, reread.IsPendingMail);
        Assert.Equal(0x80000001u, reread.DestRoomFlags);
        Assert.Equal(838001u, reread.RoomFlags);
        Assert.Null(tree.Find("Room1").RoomFlags);
    }

    [Fact]
    public void ReadsAndWritesOwnFields()
    {
        // A class's own fields come before CGameObject::save's: Leaver saves a version, a destination and a number.
        string text = Text.Replace(Block("CFruit", "Lemon", GameObjectFields(0, 0)),
            Block("CExitStateRoom", "Leaver", "\t1 \n\t\"0\" \n\t-5 \n" + GameObjectFields(0, 0)));
        SaveTree tree = SaveTree.Parse(text);
        SaveObject leaver = tree.Find("Leaver");

        Assert.Equal(-5, leaver.GetOwnNumber(1));
        Assert.Equal("0", leaver.GetOwnString(2));
        Assert.Equal(1, leaver.GetOwnNumber(3));

        leaver.SetOwnString(2, "2ndClassLobby.Node 5.S {\"quoted\"}");
        leaver.SetOwnNumber(1, 20);
        string written = tree.Write();

        Assert.Equal(["\t\"2ndClassLobby.Node 5.S \\{\\\"quoted\\\"\\}\" ", "\t20 "], ChangedLines(text, written).Select(c => c.After));
        SaveObject reread = SaveTree.Parse(written).Find("Leaver");
        Assert.Equal("2ndClassLobby.Node 5.S {\"quoted\"}", reread.GetOwnString(2));
        Assert.Equal(20, reread.GetOwnNumber(1));
    }

    [Fact]
    public void RefusesOwnFieldsOfTheWrongKind()
    {
        string text = Text.Replace(Block("CFruit", "Lemon", GameObjectFields(0, 0)),
            Block("CExitStateRoom", "Leaver", "\t1 \n\t\"0\" \n" + GameObjectFields(0, 0)));
        SaveTree tree = SaveTree.Parse(text);
        SaveObject leaver = tree.Find("Leaver");

        Assert.Throws<InvalidOperationException>(() => tree.Find("Room1").GetOwnNumber(1));
        Assert.Throws<InvalidOperationException>(() => leaver.GetOwnNumber(1));
        Assert.Throws<InvalidOperationException>(() => leaver.GetOwnString(2));
        Assert.Throws<InvalidOperationException>(() => leaver.SetOwnNumber(1, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => leaver.GetOwnNumber(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => leaver.GetOwnNumber(3));
        // Key has no fields of its own.
        Assert.Throws<ArgumentOutOfRangeException>(() => tree.Find("Key").GetOwnNumber(1));
        Assert.Equal(text, tree.Write());
    }

    [Fact]
    public void RefusesGameObjectFieldsOnOtherObjects()
    {
        SaveTree tree = SaveTree.Parse(Text);
        Assert.Throws<InvalidOperationException>(() => tree.Find("Room1").Unused4 = 1);
        Assert.Throws<InvalidOperationException>(() => tree.Find("Room1").Visible = true);
    }

    [Fact]
    public void MovesAnObjectWithItsChildren()
    {
        SaveTree tree = SaveTree.Parse(Text);
        tree.Find("Key").MoveTo(tree.Find("HiddenRoom"));
        string written = tree.Write();

        string expected =
            Header + Root + Down +
                Block("CRoomItem", "Room1", RoomFields) + Down +
                    Block("CFruit", "Lemon", GameObjectFields(0, 0)) + Along +
                Up +
                Block("CRoomItem", "HiddenRoom", RoomFields) + Down +
                    Block("CCarry", "Key", GameObjectFields(5, 1)) + Down +
                        Block("CCarry", "KeyChild", GameObjectFields(0, 1)) + Along +
                    Up +
                Up +
            Up + Tail;
        Assert.Equal(expected, written);
        Assert.Equal("HiddenRoom", SaveTree.Parse(written).Find("Key").Parent?.Name);
        Assert.Equal("Key", SaveTree.Parse(written).Find("KeyChild").Parent?.Name);
    }

    [Fact]
    public void MovesToTheEndOfTheNewParentsChildren()
    {
        SaveTree tree = SaveTree.Parse(Text);
        tree.Find("Key").MoveTo(tree.Find("Room1"));
        Assert.Equal(["Lemon", "Key"], tree.Find("Room1").Children.Select(c => c.Name));
    }

    [Fact]
    public void WritesAlongForAnObjectWhoseChildrenAllMoved()
    {
        SaveTree tree = SaveTree.Parse(Text);
        tree.Find("KeyChild").MoveTo(tree.Find("HiddenRoom"));
        string written = tree.Write();

        Assert.Contains(Block("CCarry", "Key", GameObjectFields(5, 1)) + Along, written);
        Assert.Equal(["Room1", "Key", "Lemon", "HiddenRoom", "KeyChild"], SaveTree.Parse(written).Objects.Skip(1).Select(o => o.Name));
    }

    [Fact]
    public void RefusesMovesThatBreakTheTree()
    {
        SaveTree tree = SaveTree.Parse(Text);
        Assert.Throws<InvalidOperationException>(() => tree.Root.MoveTo(tree.Find("Room1")));
        Assert.Throws<InvalidOperationException>(() => tree.Find("Key").MoveTo(tree.Find("Key")));
        Assert.Throws<InvalidOperationException>(() => tree.Find("Key").MoveTo(tree.Find("KeyChild")));
        Assert.Equal(Text, tree.Write());
    }

    [Fact]
    public void FindRefusesMissingAndAmbiguousNames()
    {
        string twoLemons = Text.Replace("\"KeyChild\"", "\"Lemon\"");
        SaveTree tree = SaveTree.Parse(twoLemons);

        Assert.Throws<InvalidDataException>(() => tree.Find("Nothing"));
        Assert.Throws<InvalidDataException>(() => tree.Find("Lemon"));
        Assert.Equal("Room1", tree.Find("Lemon", "CFruit").Parent?.Name);
        Assert.Equal(2, tree.FindAll("Lemon").Count);
    }

    [Fact]
    public void ReadsTheGameState()
    {
        SaveGameState state = SaveTree.Parse(Text).GameState;
        Assert.Equal(new SaveGameState(27611967, false, 4, 4, 0, 0, 0, 3, 1, 4, 0), state);
    }

    [Fact]
    public void WritesTheGameStateKeepingItsSpacing()
    {
        SaveTree tree = SaveTree.Parse(Text);
        tree.GameState = tree.GameState with { PetActive = true, PassengerClass = 3, Room = 37, Node = 12, View = -1 };

        Assert.Equal("27611967 \r\n\r\n1 3 4 0 0 0 37 12 -1 0 \r\n0 \n\"L\" \n0 \n", tree.Tail);
        Assert.Equal(new SaveGameState(27611967, true, 3, 4, 0, 0, 0, 37, 12, -1, 0), SaveTree.Parse(tree.Write()).GameState);
    }

    [Fact]
    public void ReadsTheGameStateOnOneLine()
    {
        // ScummVM writes the ticks and the state on one line, where newgame.st has them on two.
        string text = Text.Replace(Tail, "79464 1 2 4 0 1 6 2 6 2 1 0 \n\"L\" \n0 \n");
        Assert.Equal(new SaveGameState(79464, true, 2, 4, 0, 1, 6, 2, 6, 2, 1), SaveTree.Parse(text).GameState);
    }

    [Theory]
    [InlineData("1 2 3 \n\"L\" \n")]
    [InlineData("1 2 3 4 5 6 7 8 9 10 x1 \n")]
    [InlineData("")]
    public void RefusesAShortGameState(string tail)
    {
        SaveTree tree = SaveTree.Parse(Text.Replace(Tail, tail));
        Assert.Throws<InvalidDataException>(() => tree.GameState);
    }

    [Fact]
    public void ReadsEscapedNames()
    {
        SaveTree tree = SaveTree.Parse(Text.Replace("\"Lemon\"", "\"Le\\\"m\\{on\\}\""));
        Assert.Equal("Le\"m{on}", tree.Find("Le\"m{on}").Name);
        Assert.Equal("Le\\\"m\\{on\\}", tree.Find("Le\"m{on}").RawName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(400)]
    public void RefusesATruncatedTree(int cut)
    {
        int treeEnd = Text.Length - Tail.Length;
        Assert.Throws<InvalidDataException>(() => SaveTree.Parse(Text[..(treeEnd - 1 - cut)]));
    }

    [Fact]
    public void RefusesTextWithNoTree() =>
        Assert.Throws<InvalidDataException>(() => SaveTree.Parse("TNIC\0 nothing here"));

    [Fact]
    public void RefusesAMissingMarker() =>
        Assert.Throws<InvalidDataException>(() => SaveTree.Parse(Text.Replace(Block("CFruit", "Lemon", GameObjectFields(0, 0)) + Along, Block("CFruit", "Lemon", GameObjectFields(0, 0)))));

    [Fact]
    public void ReadsAndWritesCompressedFiles()
    {
        SaveTree tree = SaveTree.Parse(Text);
        byte[] file = tree.ToSaveFile();
        Assert.Equal([0x1F, 0x8B], file[..2]);
        Assert.Equal(Text, SaveTree.ReadFile(file).Write());

        using var zlib = new MemoryStream();
        using (var stream = new System.IO.Compression.ZLibStream(zlib, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            stream.Write(Encoding.Latin1.GetBytes(Text));
        Assert.Equal(Text, SaveTree.ReadFile(zlib.ToArray()).Write());
    }

    internal static List<(string Before, string After)> ChangedLines(string before, string after)
    {
        string[] a = before.Split('\n'), b = after.Split('\n');
        Assert.Equal(a.Length, b.Length);
        return a.Zip(b).Where(p => p.First != p.Second).Select(p => (p.First, p.Second)).ToList();
    }
}
