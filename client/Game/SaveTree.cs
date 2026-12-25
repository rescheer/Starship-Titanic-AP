using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace StarshipTitanicAp;

/// <summary>A decompressed save, parsed into its object tree so that objects can be moved and their fields changed,
/// and written back. Text the editor doesn't touch is written back byte for byte.
///
/// The layout comes from <c>CProjectItem::saveData</c>: each object's block is followed by an <c>ALONG</c> block, or by
/// a <c>DOWN</c> block, its children and an <c>UP</c> block. The root is the only object at the top level, and the
/// game manager's data (the game state, timers, TrueTalk, sound) follows its last <c>UP</c>. Saves also start with a
/// binary header that newgame.st doesn't have. See "Saved Game Files.md" in docs/other.</summary>
internal sealed class SaveTree
{
    private const string TreeStart = "\n{\n\t\"CProjectItem\"";
    private const string Down = "\n{\n\"DOWN\" \n}\n";
    private const string Up = "\n{\n\"UP\" \n}\n";
    private const string Along = "\n{\n\"ALONG\" \n}\n";

    /// <summary>The numbers <c>CGameManager::save</c> writes before the timers.</summary>
    private const int GameStateNumberCount = 11;

    private string _tail;

    private SaveTree(string header, SaveObject root, string tail)
    {
        Header = header;
        Root = root;
        _tail = tail;
    }

    /// <summary>The binary header, as Latin-1 text. Empty for newgame.st.</summary>
    public string Header { get; }

    public SaveObject Root { get; }

    /// <summary>The game manager's data after the tree.</summary>
    public string Tail => _tail;

    /// <summary>Every object, parents before their children, in file order.</summary>
    public IEnumerable<SaveObject> Objects => Root.SelfAndDescendants();

    /// <summary>Reads a save file (gzip) or newgame.st (zlib).</summary>
    public static SaveTree ReadFile(byte[] file) => Parse(Encoding.Latin1.GetString(Decompress(file)));

    /// <summary>The tree as a save file, compressed with gzip as ScummVM writes it.</summary>
    public byte[] ToSaveFile()
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(Encoding.Latin1.GetBytes(Write()));
        return output.ToArray();
    }

    /// <summary>Throws InvalidDataException if <paramref name="text"/> isn't a whole save.</summary>
    public static SaveTree Parse(string text)
    {
        int start = text.IndexOf(TreeStart, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidDataException("No object tree found");

        int position = start;
        var root = new SaveObject(ReadBlock(text, ref position));
        string marker = ReadBlock(text, ref position);
        if (marker == Down)
            ReadChildren(text, ref position, root);
        else if (marker != Along)
            throw new InvalidDataException($"Expected DOWN or ALONG after the root, at {position}");

        return new SaveTree(text[..start], root, text[position..]);
    }

    /// <summary>Reads objects under <paramref name="parent"/> until the <c>UP</c> that ends them.</summary>
    private static void ReadChildren(string text, ref int position, SaveObject parent)
    {
        while (true)
        {
            string block = ReadBlock(text, ref position);
            if (block == Up)
                return;
            if (block == Down || block == Along)
                throw new InvalidDataException($"Expected an object or UP, at {position}");

            var item = new SaveObject(block);
            parent.AddChild(item);

            string marker = ReadBlock(text, ref position);
            if (marker == Down)
                ReadChildren(text, ref position, item);
            else if (marker != Along)
                throw new InvalidDataException($"Expected DOWN or ALONG after {item.ClassName}, at {position}");
        }
    }

    /// <summary>Reads one "\n{ ... }\n" block, braces within it included. Strings escape their quotes and braces
    /// with a backslash (<c>SimpleFile::writeString</c>), so braces inside them are skipped.</summary>
    private static string ReadBlock(string text, ref int position)
    {
        int start = position;
        if (string.CompareOrdinal(text, start, "\n{", 0, 2) != 0)
            throw new InvalidDataException($"Expected a block at {start}");

        int depth = 0;
        bool inString = false;
        for (int i = start + 1; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (c == '\\')
                    i++;
                else if (c == '"')
                    inString = false;
            }
            else if (c == '"')
                inString = true;
            else if (c == '{')
                depth++;
            else if (c == '}' && --depth == 0)
            {
                if (i + 1 >= text.Length || text[i + 1] != '\n')
                    throw new InvalidDataException($"Expected a newline after the block ending at {i}");
                position = i + 2;
                return text[start..position];
            }
        }
        throw new InvalidDataException($"The block at {start} doesn't end");
    }

    public string Write()
    {
        var output = new StringBuilder(Header, Header.Length + 1_100_000);
        WriteObject(output, Root);
        output.Append(_tail);
        return output.ToString();
    }

    private static void WriteObject(StringBuilder output, SaveObject item)
    {
        item.WriteTo(output);
        if (item.Children.Count == 0)
        {
            output.Append(Along);
            return;
        }
        output.Append(Down);
        foreach (SaveObject child in item.Children)
            WriteObject(output, child);
        output.Append(Up);
    }

    /// <summary>Every object with this name, and this class if one is given.</summary>
    public List<SaveObject> FindAll(string name, string? className = null) =>
        Objects.Where(o => o.Name == name && (className is null || o.ClassName == className)).ToList();

    /// <summary>The one object with this name (and class). Throws InvalidDataException if there are none or several.</summary>
    public SaveObject Find(string name, string? className = null)
    {
        List<SaveObject> found = FindAll(name, className);
        string what = className is null ? name : $"{className} {name}";
        return found.Count switch
        {
            1 => found[0],
            0 => throw new InvalidDataException($"No {what} in the save"),
            _ => throw new InvalidDataException($"{found.Count} objects named {what} in the save"),
        };
    }

    /// <summary>The first numbers of the game manager's data. Throws InvalidDataException if they can't be read.</summary>
    public SaveGameState GameState
    {
        get
        {
            int[] n = GameStateTokens().Select(t => int.Parse(_tail.AsSpan(t.Start, t.Length), CultureInfo.InvariantCulture)).ToArray();
            return new SaveGameState(n[0], n[1] != 0, n[2], n[3], n[4], n[5], n[6], n[7], n[8], n[9], n[10]);
        }
        set
        {
            int[] n =
            [
                value.LastDiskTicks, value.PetActive ? 1 : 0, value.PassengerClass, value.PriorClass, value.Season,
                value.ParrotMet, value.ParrotResponseIndex, value.Room, value.Node, value.View, value.SoundMakerAllowed,
            ];
            // Each number is replaced where it stands, so the spacing between them (which differs between
            // newgame.st and ScummVM's saves) is kept.
            var tokens = GameStateTokens();
            var output = new StringBuilder(_tail.Length + 32);
            int position = 0;
            for (int i = 0; i < tokens.Count; i++)
            {
                output.Append(_tail, position, tokens[i].Start - position).Append(n[i].ToString(CultureInfo.InvariantCulture));
                position = tokens[i].Start + tokens[i].Length;
            }
            _tail = output.Append(_tail, position, _tail.Length - position).ToString();
        }
    }

    private List<(int Start, int Length)> GameStateTokens()
    {
        var tokens = new List<(int, int)>(GameStateNumberCount);
        int i = 0;
        while (tokens.Count < GameStateNumberCount)
        {
            while (i < _tail.Length && char.IsWhiteSpace(_tail[i]))
                i++;
            int start = i;
            if (i < _tail.Length && _tail[i] == '-')
                i++;
            while (i < _tail.Length && char.IsAsciiDigit(_tail[i]))
                i++;
            if (i == start || (i < _tail.Length && !char.IsWhiteSpace(_tail[i])) || !int.TryParse(_tail.AsSpan(start, i - start), CultureInfo.InvariantCulture, out _))
                throw new InvalidDataException($"Game state number {tokens.Count + 1} is missing");
            tokens.Add((start, i - start));
        }
        return tokens;
    }

    /// <summary>One line per object, as tools/save_tree_dump.py prints them, so the two parsers can be compared:
    /// "depth|class|name|parent|unused4|visible|pending|dest|roomflags", with "-" for what an object doesn't have,
    /// then the game state.</summary>
    public string Dump()
    {
        var output = new StringBuilder();
        DumpObject(output, Root, 0);
        SaveGameState s = GameState;
        output.Append($"state|{s.LastDiskTicks} {(s.PetActive ? 1 : 0)} {s.PassengerClass} {s.PriorClass} {s.Season} ")
            .Append($"{s.ParrotMet} {s.ParrotResponseIndex} {s.Room} {s.Node} {s.View} {s.SoundMakerAllowed}\n");
        return output.ToString();
    }

    private static string? Flag(bool? value) => value is bool b ? (b ? "1" : "0") : null;

    private static void DumpObject(StringBuilder output, SaveObject item, int depth)
    {
        string Or(string? value) => value ?? "-";
        output.Append($"{depth}|{item.ClassName}|{Or(item.RawName)}|{Or(item.Parent?.RawName)}|")
            .Append($"{Or(item.Unused4?.ToString())}|{Or(Flag(item.Visible))}|{Or(Flag(item.IsPendingMail))}|")
            .Append($"{Or(item.DestRoomFlags?.ToString())}|{Or(item.RoomFlags?.ToString())}\n");
        foreach (SaveObject child in item.Children)
            DumpObject(output, child, depth + 1);
    }

    private static byte[] Decompress(byte[] file)
    {
        using var input = new MemoryStream(file);
        using Stream stream = file.Length >= 2 && file[0] == 0x1F && file[1] == 0x8B
            ? new GZipStream(input, CompressionMode.Decompress)
            : new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }
}

/// <summary>What <c>CGameManager::save</c> writes before the timers: the last disk ticks, then
/// <c>CGameState::save</c>.</summary>
internal readonly record struct SaveGameState(
    int LastDiskTicks,
    bool PetActive,
    int PassengerClass,
    int PriorClass,
    int Season,
    int ParrotMet,
    int ParrotResponseIndex,
    int Room,
    int Node,
    int View,
    int SoundMakerAllowed);

/// <summary>One object in a <see cref="SaveTree"/>: its own block, as lines, and its children.</summary>
internal sealed class SaveObject
{
    private const string ResourceKeyLine = "\"Resource Key...\" ";

    // The block split on '\n'. It starts "\n{\n" and ends "}\n", so the first line and the last are empty.
    private string[] _lines;
    private readonly List<SaveObject> _children = [];

    internal SaveObject(string block)
    {
        _lines = block.Split('\n');
        if (_lines.Length < 5 || _lines[1] != "{" || _lines[^2] != "}" || ReadQuoted(_lines[2]) is not string className)
            throw new InvalidDataException("Not an object block");
        ClassName = className;

        // CNamedItem::save writes the name, then CTreeItem and CMessageTarget write a 0 each, then one more 0.
        RawName = _lines.Length >= 7 ? ReadQuoted(_lines[^6]) : null;
        GameObjectFieldsLine = FindGameObjectFields();
        GameObjectStartLine = FindGameObjectStart();
    }

    public string ClassName { get; }

    /// <summary>The name as written, with the game's escapes. Null for the few objects that have none.</summary>
    public string? RawName { get; }

    public string? Name => RawName is null ? null : Unescape(RawName);

    public SaveObject? Parent { get; private set; }

    public IReadOnlyList<SaveObject> Children => _children;

    /// <summary>Whether the block has <c>CGameObject::save</c>'s fields, so <see cref="Unused4"/> and
    /// <see cref="Visible"/> can be used.</summary>
    public bool IsGameObject => GameObjectFieldsLine >= 0;

    /// <summary>Line where <c>CGameObject::save</c> starts, or -1 if this isn't a game object. A class saves its own
    /// fields before its parent's, so a game object's own fields are the lines just before this one.</summary>
    private int GameObjectStartLine { get; set; }

    /// <summary>A number its class saved <paramref name="linesBefore"/> lines before <c>CGameObject::save</c>'s.
    /// Throws InvalidOperationException if this isn't a game object, or the line isn't a number.</summary>
    public int GetOwnNumber(int linesBefore) =>
        ReadNumber(OwnLine(linesBefore)) ?? throw new InvalidOperationException($"{this}: line {linesBefore} before its game object fields isn't a number");

    public void SetOwnNumber(int linesBefore, int value)
    {
        GetOwnNumber(linesBefore);
        int i = GameObjectStartLine - linesBefore;
        _lines[i] = Indent(_lines[i]) + value.ToString(CultureInfo.InvariantCulture) + " ";
    }

    /// <summary>A string its class saved <paramref name="linesBefore"/> lines before <c>CGameObject::save</c>'s,
    /// unescaped. Throws InvalidOperationException if this isn't a game object, or the line isn't a string.</summary>
    public string GetOwnString(int linesBefore) =>
        ReadQuoted(OwnLine(linesBefore)) is string raw
            ? Unescape(raw)
            : throw new InvalidOperationException($"{this}: line {linesBefore} before its game object fields isn't a string");

    public void SetOwnString(int linesBefore, string value)
    {
        GetOwnString(linesBefore);
        int i = GameObjectStartLine - linesBefore;
        _lines[i] = Indent(_lines[i]) + "\"" + Escape(value) + "\" ";
    }

    /// <summary>Inserts number lines just after the one its class saved <paramref name="linesBefore"/> lines before
    /// <c>CGameObject::save</c>'s, at that line's indent, so that line is then
    /// <paramref name="linesBefore"/> + the count lines before. Throws as <see cref="GetOwnNumber"/> does.</summary>
    public void InsertOwnNumbers(int linesBefore, IReadOnlyList<int> values)
    {
        GetOwnNumber(linesBefore);
        int i = GameObjectStartLine - linesBefore;
        string indent = Indent(_lines[i]);
        var lines = new List<string>(_lines);
        lines.InsertRange(i + 1, values.Select(v => indent + v.ToString(CultureInfo.InvariantCulture) + " "));
        _lines = lines.ToArray();
        GameObjectStartLine += values.Count;
        GameObjectFieldsLine += values.Count;
    }

    /// <summary>The frame shown when the save loads (<c>getMovieFrame()</c>). Can't be used on an object saved with
    /// movie ranges, which come before it; none of newgame.st's puzzle objects have any.</summary>
    public int Frame
    {
        get => ReadNumber(_lines[AfterMovieRanges(0)])!.Value;
        set => SetNumberLine(AfterMovieRanges(0), value);
    }

    /// <summary><c>CGameObject::_cursorId</c>, with the same limit as <see cref="Frame"/>.</summary>
    public int CursorId
    {
        get => ReadNumber(_lines[AfterMovieRanges(1)])!.Value;
        set => SetNumberLine(AfterMovieRanges(1), value);
    }

    /// <summary>A line after <c>CGameObject::save</c>'s version and its empty movie range list: 7, 0, "L", 0.</summary>
    private int AfterMovieRanges(int offset)
    {
        int i = GameObjectStartLine + 4 + offset;
        if (GameObjectStartLine < 0 || _lines[GameObjectStartLine + 3] != "\t0 " || ReadNumber(_lines[i]) is null)
            throw new InvalidOperationException($"{this} isn't a game object with no movie ranges");
        return i;
    }

    private void SetNumberLine(int i, int value) =>
        _lines[i] = Indent(_lines[i]) + value.ToString(CultureInfo.InvariantCulture) + " ";

    private string OwnLine(int linesBefore)
    {
        if (GameObjectStartLine < 0)
            throw new InvalidOperationException($"{this} isn't a game object");
        int i = GameObjectStartLine - linesBefore;
        // Line 2 is the class name.
        if (linesBefore < 1 || i < 3)
            throw new ArgumentOutOfRangeException(nameof(linesBefore), $"{this} has no line {linesBefore} before its game object fields");
        return _lines[i];
    }

    /// <summary>Line of the last "Resource Key..." label, which <c>CGameObject::save</c> writes after its own numbers,
    /// or -1 if this isn't a game object.</summary>
    private int GameObjectFieldsLine { get; set; }

    /// <summary><c>CGameObject::_unused4</c>, where the client keeps <see cref="ItemPersistedState"/>. Null if this
    /// isn't a game object.</summary>
    public int? Unused4
    {
        get => IsGameObject ? ReadNumber(_lines[GameObjectFieldsLine - 6]) : null;
        set => WriteGameObjectNumber(6, value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary><c>CGameObject::_visible</c>. Null if this isn't a game object.</summary>
    public bool? Visible
    {
        get => IsGameObject ? ReadNumber(_lines[GameObjectFieldsLine - 5]) != 0 : null;
        set
        {
            bool visible = value ?? throw new ArgumentNullException(nameof(value));
            WriteGameObjectNumber(5, visible ? 1 : 0);
        }
    }

    /// <summary>The size of <c>CGameObject::_bounds</c>, saved as "width height" after its position. Throws
    /// InvalidOperationException if this isn't a game object, or the line isn't a point.</summary>
    public (int Width, int Height) Size
    {
        get
        {
            string[] parts = IsGameObject ? _lines[GameObjectFieldsLine - 13].Trim().Split(' ') : [];
            return parts.Length == 2 && int.TryParse(parts[0], CultureInfo.InvariantCulture, out int width)
                && int.TryParse(parts[1], CultureInfo.InvariantCulture, out int height)
                    ? (width, height)
                    : throw new InvalidOperationException($"{this} has no bounds size");
        }
    }

    public void SetSize(int width, int height)
    {
        _ = Size;
        int i = GameObjectFieldsLine - 13;
        _lines[i] = Indent(_lines[i]) + string.Create(CultureInfo.InvariantCulture, $"{width} {height} ");
    }

    /// <summary><c>CGameObject::_isPendingMail</c>: mail on its way to <see cref="DestRoomFlags"/>. Null if this
    /// isn't a game object.</summary>
    public bool? IsPendingMail
    {
        get => IsGameObject ? ReadNumber(_lines[GameObjectFieldsLine - 4]) != 0 : null;
        set
        {
            bool pending = value ?? throw new ArgumentNullException(nameof(value));
            WriteGameObjectNumber(4, pending ? 1 : 0);
        }
    }

    /// <summary><c>CGameObject::_destRoomFlags</c>, saved as a signed number. Null if this isn't a game object.</summary>
    public uint? DestRoomFlags
    {
        get => IsGameObject ? unchecked((uint)ReadNumber(_lines[GameObjectFieldsLine - 3])!.Value) : null;
        set => WriteGameObjectNumber(3, unchecked((int)(value ?? throw new ArgumentNullException(nameof(value)))));
    }

    /// <summary><c>CGameObject::_roomFlags</c>: for mail, the station it waits at. Saved as a signed number. Null if
    /// this isn't a game object.</summary>
    public uint? RoomFlags
    {
        get => IsGameObject ? unchecked((uint)ReadNumber(_lines[GameObjectFieldsLine - 2])!.Value) : null;
        set => WriteGameObjectNumber(2, unchecked((int)(value ?? throw new ArgumentNullException(nameof(value)))));
    }

    /// <summary>This object and everything under it, parents first.</summary>
    public IEnumerable<SaveObject> SelfAndDescendants()
    {
        var stack = new Stack<SaveObject>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            SaveObject item = stack.Pop();
            yield return item;
            for (int i = item._children.Count - 1; i >= 0; i--)
                stack.Push(item._children[i]);
        }
    }

    /// <summary>Moves this object, with everything under it, to be the last child of <paramref name="newParent"/>,
    /// as <c>CTreeItem::addUnder</c> does in the game.</summary>
    public void MoveTo(SaveObject newParent)
    {
        if (Parent is null)
            throw new InvalidOperationException("The root can't be moved");
        for (SaveObject? p = newParent; p is not null; p = p.Parent)
        {
            if (p == this)
                throw new InvalidOperationException($"{Name} can't be moved under itself");
        }
        Parent._children.Remove(this);
        newParent.AddChild(this);
    }

    internal void AddChild(SaveObject child)
    {
        child.Parent = this;
        _children.Add(child);
    }

    internal void WriteTo(StringBuilder output)
    {
        output.Append(_lines[0]);
        for (int i = 1; i < _lines.Length; i++)
            output.Append('\n').Append(_lines[i]);
    }

    public override string ToString() => $"{ClassName} {Name}";

    /// <summary><c>CGameObject::save</c> ends with three floats (<c>_unused1</c> to <c>_unused3</c>), nine numbers
    /// (the toggle colours, <c>_unused4</c>, <c>_visible</c>, <c>_isPendingMail</c>, the room flags, the resource
    /// key's version) and its resource key. Classes save their own fields before their parent's, so this is the last
    /// resource key in the block. Other classes with resource keys, such as rooms, don't have this shape.</summary>
    private int FindGameObjectFields()
    {
        int k = Array.FindLastIndex(_lines, line => line.TrimStart('\t') == ResourceKeyLine);
        if (k < 12)
            return -1;
        for (int n = 1; n <= 9; n++)
        {
            if (ReadNumber(_lines[k - n]) is null)
                return -1;
        }
        for (int n = 10; n <= 12; n++)
        {
            if (!IsFloatLine(_lines[k - n]))
                return -1;
        }
        return k;
    }

    /// <summary><c>CGameObject::save</c> starts with its version, 7, then its movie range list's version, 0, and the
    /// list's "L", all at the object's own indent. Its own fields follow, so the last such start before
    /// <see cref="GameObjectFieldsLine"/> is the one.</summary>
    private int FindGameObjectStart()
    {
        if (GameObjectFieldsLine < 0)
            return -1;
        for (int i = GameObjectFieldsLine - 3; i >= 3; i--)
        {
            if (_lines[i] == "\t7 " && _lines[i + 1] == "\t0 " && _lines[i + 2] == "\t\"L\" ")
                return i;
        }
        return -1;
    }

    private static string Indent(string line) => line[..(line.Length - line.TrimStart('\t').Length)];

    /// <summary>As <c>SimpleFile::writeString</c> escapes.</summary>
    private static string Escape(string value)
    {
        var output = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            output.Append(c switch
            {
                '\r' => "\\r",
                '\n' => "\\n",
                '\t' => "\\t",
                '"' => "\\\"",
                '\\' => "\\\\",
                '{' => "\\{",
                '}' => "\\}",
                _ => c.ToString(),
            });
        }
        return output.ToString();
    }

    private void WriteGameObjectNumber(int linesBefore, int value)
    {
        if (!IsGameObject)
            throw new InvalidOperationException($"{this} isn't a game object");
        int i = GameObjectFieldsLine - linesBefore;
        string line = _lines[i];
        _lines[i] = string.Concat(line.AsSpan(0, line.Length - line.TrimStart('\t').Length), value.ToString(CultureInfo.InvariantCulture), " ");
    }

    /// <summary>A <c>writeNumberLine</c> line: tabs, the number, a space.</summary>
    private static int? ReadNumber(string line)
    {
        ReadOnlySpan<char> s = line.AsSpan().TrimStart('\t');
        if (s.Length < 2 || s[^1] != ' ')
            return null;
        s = s[..^1];
        foreach (char c in s[(s[0] == '-' ? 1 : 0)..])
        {
            if (!char.IsAsciiDigit(c))
                return null;
        }
        return int.TryParse(s, CultureInfo.InvariantCulture, out int value) ? value : null;
    }

    /// <summary>A <c>writeFloatLine</c> line: tabs, a "%f" number, a space.</summary>
    private static bool IsFloatLine(string line)
    {
        ReadOnlySpan<char> s = line.AsSpan().TrimStart('\t');
        int dot = s.IndexOf('.');
        return dot > 0 && s.Length == dot + 8 && s[^1] == ' '
            && double.TryParse(s[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    /// <summary>A <c>writeQuotedLine</c> line: tabs, the escaped string in quotes, a space.</summary>
    private static string? ReadQuoted(string line)
    {
        ReadOnlySpan<char> s = line.AsSpan().TrimStart('\t');
        if (s.Length < 3 || s[0] != '"' || s[^2] != '"' || s[^1] != ' ')
            return null;
        s = s[1..^2];
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\')
                i++;
            else if (s[i] == '"')
                return null;
        }
        return s.ToString();
    }

    private static string Unescape(string raw)
    {
        if (!raw.Contains('\\'))
            return raw;
        var output = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '\\' && i + 1 < raw.Length)
            {
                c = raw[++i] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', var other => other };
            }
            output.Append(c);
        }
        return output.ToString();
    }
}
