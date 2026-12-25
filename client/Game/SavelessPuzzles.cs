namespace StarshipTitanicAp;

/// <summary>One of the Fuse Box's knobs (<c>CShipSettingButton</c>). <paramref name="Pressed"/> is whether its socket
/// holds the right fuse, as far as the knob knows: emptying a socket for an ungranted fuse leaves it set.
/// <paramref name="Enabled"/> is whether the player has it switched on.</summary>
internal readonly record struct StoredKnob(bool Pressed, bool Enabled);

/// <summary>The Fuse Box: the fuse in each socket that has one, by the socket's name, each knob by name, and the
/// chicken dispenser's <c>_dispenseMode</c>, which doesn't always follow its socket either.</summary>
internal sealed record StoredFuseBox(
    IReadOnlyDictionary<string, string> Sockets,
    IReadOnlyDictionary<string, StoredKnob> Knobs,
    int ChickenMode);

/// <summary>Titania's head: the part in each occupied slot, by the slot's name, whether she has been woken by the
/// repair, and whether her speech on first being seen is still to come.</summary>
internal sealed record StoredTitania(
    IReadOnlyDictionary<string, string> Slots,
    bool Woken,
    bool SpeechPending);

/// <summary>The Arboretum's season, as <c>CGameState::_seasonNum</c> numbers them.</summary>
internal enum StoredSeason
{
    Summer,
    Autumn,
    Winter,
    Spring,
}

/// <summary>The Promenade Deck fan's speed, as <c>CFanControl::_state</c> numbers them.</summary>
internal enum StoredFan
{
    Off = -1,
    Low,
    Medium,
    High,
}

/// <summary>How far the Barbot's drink has got. The game sets <c>_drunkFlag</c> with the vodka, so it isn't kept apart.</summary>
/// <param name="VisionCentreTaken">Whether the player has taken the Vision Center from him. One still on the counter, or
/// put away again, isn't taken: the rebuild goes back to before he brought it out.</param>
internal sealed record StoredBarbot(bool Lemon, bool CrushedTV, bool Puree, bool Vodka, bool VisionCentreTaken);

/// <summary>The names the Fuse Box and Titania's head are made of, shared by capture, storage and the rebuild, and the
/// live reads of every stored puzzle.</summary>
internal static class SavelessPuzzles
{
    /// <summary>A socket, the knob it switches and the object showing its fuse.</summary>
    public readonly record struct Socket(string Name, string Frame);

    public static readonly IReadOnlyList<Socket> Sockets =
    [
        new("BeamSetting", "BeamAnim"),
        new("ChickenSetting", "ChickenAnim"),
        new("FanSetting", "FanAnim"),
        new("SeasonSetting", "SeasonAnim"),
    ];

    /// <summary>Each fuse, with the frame a socket's display shows for it (<c>CShipSetting::EnterRoomMsg</c>).</summary>
    public static readonly IReadOnlyDictionary<string, int> FuseFrames = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["ChickenBridge"] = 1,
        ["FanBridge"] = 2,
        ["SeasonBridge"] = 3,
        ["BeamBridge"] = 4,
    };

    public static readonly IReadOnlyList<string> Knobs = ["BeamKnob", "ChickenKnob", "FanKnob", "SeasonKnob", "SUBKnob"];

    /// <summary>The sockets a new game starts with filled.</summary>
    public static readonly IReadOnlyDictionary<string, string> StartingSockets = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["BeamSetting"] = "BeamBridge",
        ["ChickenSetting"] = "ChickenBridge",
    };

    /// <summary>The highest <c>DispenseMode</c>: none, hot, cold.</summary>
    public const int MaxChickenMode = 2;

    /// <summary>Each head slot, with the only part it takes.</summary>
    public static readonly IReadOnlyDictionary<string, string> HeadSlots = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Eye1Slot"] = "Eye1",
        ["Eye2Slot"] = "Eye2",
        ["Ear1Slot"] = "Ear1",
        ["Ear2Slot"] = "Ear 2",
        ["MouthSlot"] = "Mouth",
        ["NoseSlot"] = "Nose",
    };

    public const string CoreSlot = "CentralCoreSlot";
    public const string Core = "CentralCore";

    /// <summary>Each brain card's own slot. Any of the four slots takes any of the four cards.</summary>
    public static readonly IReadOnlyDictionary<string, string> CardSlots = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["OlfactoryCentreSlot"] = "OlfactoryCentre",
        ["AuditoryCentreSlot"] = "AuditoryCentre",
        ["SpeechCentreSlot"] = "SpeechCentre",
        ["VisionCentreSlot"] = "VisionCentre",
    };

    /// <summary>The frame a brain slot shows for each card (<c>CBrainSlot::AddHeadPieceMsg</c>).</summary>
    public static readonly IReadOnlyDictionary<string, int> CardFrames = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["AuditoryCentre"] = 1,
        ["OlfactoryCentre"] = 2,
        ["SpeechCentre"] = 3,
        ["VisionCentre"] = 4,
    };

    public static bool IsSocket(string name) => Sockets.Any(s => s.Name == name);

    /// <summary>Whether <paramref name="slot"/> is one of Titania's and can hold <paramref name="part"/>.</summary>
    public static bool SlotTakes(string slot, string part) =>
        HeadSlots.TryGetValue(slot, out string? only) ? only == part
        : slot == CoreSlot ? part == Core
        : CardSlots.ContainsKey(slot) && CardFrames.ContainsKey(part);

    /// <summary>Whether an item is a fuse or a part of Titania's, which the game parks in the hidden room while it's in
    /// a socket or slot.</summary>
    public static bool IsInstallable(string item) =>
        FuseFrames.ContainsKey(item) || CardFrames.ContainsKey(item) || item == Core || HeadSlots.Values.Contains(item);

    /// <summary>Reads the running game's Fuse Box. Null if any of it can't be read, or holds something unexpected, so
    /// what's stored is kept.</summary>
    public static StoredFuseBox? ReadFuseBox(MemoryReader mem, long project)
    {
        if (GameState.FindFuseBoxView(mem, project) is not { } view)
            return null;

        var sockets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Socket socket in Sockets)
        {
            if (GameState.FindDescendant(mem, view, socket.Name, "CShipSetting") is not { } addr
                || GameState.ReadShipSettingItemName(mem, addr) is not { } fuse)
                return null;
            if (fuse == "NULL")
                continue;
            if (!FuseFrames.ContainsKey(fuse))
                return null;
            sockets[socket.Name] = fuse;
        }

        var knobs = new Dictionary<string, StoredKnob>(StringComparer.Ordinal);
        foreach (string knob in Knobs)
        {
            if (GameState.FindDescendant(mem, view, knob, "CShipSettingButton") is not { } addr
                || mem.ReadBytes(addr + GameOffsets.ShipSettingButtonPressedOffset, 2) is not [<= 1, <= 1] flags)
                return null;
            knobs[knob] = new StoredKnob(flags[0] != 0, flags[1] != 0);
        }

        return GameState.FindRoomByName(mem, project, "SgtLobby") is { } lobby
            && GameState.FindDescendant(mem, lobby, "ChickenDispenser", "CChickenDispensor") is { } dispenser
            && mem.ReadInt32(dispenser + GameOffsets.ChickenDispenserModeOffset) is { } mode and >= 0 and <= MaxChickenMode
                ? new StoredFuseBox(sockets, knobs, mode)
                : null;
    }

    /// <summary>Reads the running game's season. Null if it can't be read.</summary>
    public static StoredSeason? ReadSeason(MemoryReader mem, long gameManager) =>
        GameState.ReadSeason(mem, gameManager) is { } season && Enum.IsDefined((StoredSeason)season) ? (StoredSeason)season : null;

    /// <summary>Reads the running game's fan. Null if it can't be read.</summary>
    public static StoredFan? ReadFan(MemoryReader mem, long project) =>
        GameState.FindRoomByName(mem, project, "PromenadeDeck") is { } deck
        && GameState.FindDescendant(mem, deck, "FanController", "CFanControl") is { } control
        && mem.ReadInt32(control + GameOffsets.FanControlStateOffset) is { } state && Enum.IsDefined((StoredFan)state)
            ? (StoredFan)state
            : null;

    /// <summary>Reads what the running game's Barbot has been given. Null if it can't be read.</summary>
    public static StoredBarbot? ReadBarbot(MemoryReader mem, long project)
    {
        if (GameState.FindRoomByName(mem, project, "Bar") is not { } bar
            || GameState.FindDescendant(mem, bar, "Barbot", "CBarbot") is not { } barbot
            || mem.ReadInt32(barbot + GameOffsets.BarbotVisCentrePutAwayOffset) is not { } putAway)
            return null;

        bool? Flag(long offset) => mem.ReadBytes(barbot + offset, 1) is [<= 1] flag ? flag[0] != 0 : null;
        return Flag(GameOffsets.BarbotAddedLemonOffset) is { } lemon
            && Flag(GameOffsets.BarbotAddedTVOffset) is { } television
            && Flag(GameOffsets.BarbotAddedPuretOffset) is { } puree
            && Flag(GameOffsets.BarbotAddedVodkaOffset) is { } vodka
            && Flag(GameOffsets.BarbotGottenDrunkOffset) is { } broughtOut
            && Flag(GameOffsets.BarbotVisCentreOnCounterOffset) is { } onCounter
                ? new StoredBarbot(lemon, television, puree, vodka, broughtOut && !onCounter && putAway == 0)
                : null;
    }

    /// <summary>Reads the running game's Titania, with null as in <see cref="ReadFuseBox"/>.</summary>
    public static StoredTitania? ReadTitania(MemoryReader mem, long project)
    {
        if (GameState.FindRoomByName(mem, project, RoomNames.GetName(37)) is not { } room
            || GameState.FindTitaniaControl(mem, project) is not { } titania
            || mem.ReadBytes(titania + GameOffsets.TitaniaShowSpeechOffset, 1) is not [<= 1] speech
            || mem.ReadBytes(mem.ModuleBase + GameOffsets.BrainSlotWokenStatic, 1) is not [<= 1] woken)
            return null;

        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string slot in HeadSlots.Keys.Concat(CardSlots.Keys).Append(CoreSlot))
        {
            bool head = HeadSlots.ContainsKey(slot);
            if (GameState.FindDescendant(mem, room, slot, head ? "CHeadSlot" : "CBrainSlot") is not { } addr
                || mem.ReadBytes(addr + GameOffsets.TitaniaSlotOccupiedOffset, 1) is not [<= 1] occupied)
                return null;
            if (occupied[0] == 0)
                continue;
            string? part = GameState.ReadCString(mem, addr + (head ? GameOffsets.HeadSlotTargetOffset : GameOffsets.BrainSlotTargetOffset));
            if (part is null || !SlotTakes(slot, part))
                return null;
            slots[slot] = part;
        }
        return new StoredTitania(slots, woken[0] != 0, speech[0] != 0);
    }
}
