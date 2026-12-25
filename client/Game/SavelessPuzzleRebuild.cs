namespace StarshipTitanicAp;

/// <summary>Writes the Fuse Box, Titania's head, the Arboretum's season, the fan and the Barbot's drink into a rebuild.
/// Only what checks can't show is stored; the rest is worked out here the way the game's own messages would have set it, as a load during play sends none of them.</summary>
internal static class SavelessPuzzleRebuild
{
    // CursorId
    private const int CursorArrow = 1;
    private const int CursorHand = 8;

    // Lines before CGameObject::save. CBackground::save writes 6, CCharacter::save 5, CTrueTalkNPC::save 12 more.
    private const int SocketItemName = 8;
    private const int KnobEnabled = 1;
    private const int KnobPressed = 2;
    private const int DispenserMode = 8;
    private const int DispenserDisabled = 9;
    private const int SmasherEnabled = 9;
    private const int FanEnabled = 4;
    private const int SeasonEnabled = 7;
    private const int SuccUBusFuseBoxOn = 20;

    private const int HeadWoken = 2;
    private const int HeadLastFrame = 3;
    private const int HeadEmptyFrame = 6;
    private const int HeadTarget = 8;
    private const int HeadSense = 9;
    private const int HeadOccupied = 10;
    private const int BrainWoken = 1;
    private const int BrainNumAdded = 2;
    private const int BrainTarget = 3;
    private const int BrainOccupied = 4;
    private const int TitaniaShowSpeech = 6;

    // CCarry::save writes 17 lines, and CHeadPiece::save and CBrain::save their own before those.
    private const int CarryCanTake = 12;
    private const int BrainPieceAdded = 19;
    private const int HeadPieceFlag = 20;

    private const int FilledCoreFrame = 21;

    private const int BackgroundSeason = 10;
    private const int BackgroundSpeechTaken = 9;
    private const int BackgroundDefaultFrame = 8;
    private const int BarrelStartFrame = 7;
    private const int NoisesSeason = 18;
    private const int GateSeason = 37;
    private const int GateSpeechTaken = 36;
    private const int ExitSeason = 5;
    private const int SpeechCentreSeason = 23;
    private const int SpeechDispenserFallen = 11;
    private const int SpeechDispenserSeason = 7;
    private const int LemonIsSummer = 13;
    private const int LemonDropped = 12;
    private const int TelevisionSeasonFrame = 16;
    private const int UpLighterIsSpring = 17;
    private const int PelleratorIsWinter = 1;

    private const int FanControlState = 5;
    private const int FanControlOn = 2;
    private const int FanState = 2;
    private const int FanNoisesState = 7;
    private const int FanControlStarlings = 3;
    private const int StarlingsDead = 6;
    private const int DispenserStarlingsDead = 11;
    private const int BirdSongStopped = 13;
    private const int PureeMovieLastFrame = 253;

    private const int BarbotLemon = 38;
    private const int BarbotTV = 37;
    private const int BarbotPuree = 36;
    private const int BarbotVodka = 31;
    private const int BarbotGottenDrunk = 30;
    private const int BarbotDrunk = 19;
    private const int BarbotTVGiven = 18;

    /// <summary>What each season looks like: the background's frame with the Speech Center on the tree and with it
    /// taken (<c>CSeasonBackground</c>), the televisions' Arboretum picture, the shut gate's first frame for both cases,
    /// as the line <c>CArboretumGate</c> saves it on, and the music player's flag and volume lines. A new game's Summer
    /// is frame 46. The game uses 45 once the seasons have come round.</summary>
    private static readonly Dictionary<StoredSeason, (int OnTree, int Taken, int Television, int GateLine, int GateTakenLine, int MusicOn, int MusicVolume)> SeasonLooks = new()
    {
        [StoredSeason.Summer] = (46, 45, 531, 29, 29, 13, 9),
        [StoredSeason.Autumn] = (91, 278, 545, 27, 25, 12, 8),
        [StoredSeason.Winter] = (139, 326, 503, 23, 21, 11, 7),
        [StoredSeason.Spring] = (228, 417, 517, 31, 31, 14, 10),
    };

    // VolumeMode
    private const int VolumeQuiet = -2;
    private const int VolumeMute = -4;

    /// <summary>CTitania's flag for each part, in lines before CGameObject::save.</summary>
    private static readonly Dictionary<string, int> TitaniaFlags = new(StringComparer.Ordinal)
    {
        ["Mouth"] = 7,
        ["Nose"] = 8,
        ["Ear 2"] = 9,
        ["Ear1"] = 10,
        ["Eye2"] = 11,
        ["Eye1"] = 12,
        ["VisionCentre"] = 13,
        ["CentralCore"] = 14,
        ["AuditoryCentre"] = 15,
        ["OlfactoryCentre"] = 16,
        ["SpeechCentre"] = 17,
    };

    /// <summary>Makes the items, sockets and slots agree, so that no fuse or part is lost or comes back twice:
    /// <list type="bullet">
    /// <item>A socket or slot keeps its item only if the item is stored where an installed one is: the hidden room, or
    /// never moved from a starting socket. An item stored in the inventory or mail is there, and nowhere else.</item>
    /// <item>With no Fuse Box stored, a starting fuse counts as installed only if it was never moved.</item>
    /// <item>An item in the hidden room that was in the player's hands (stage Inventory) can only be there by being
    /// installed. With nothing holding it, it goes to the inventory, as ItemSync wouldn't deliver it again.</item>
    /// <item>A Lemon or Crushed TV the Barbot has been given is used up. Capture stores a used item as in the inventory,
    /// so it goes to the hidden room instead, at stage Inventory, where ItemSync leaves it.</item>
    /// <item>The Vision Center counts as taken from him only once its pickup check has been sent, so a game stored
    /// mid-drag can't lose the check.</item>
    /// </list></summary>
    public static RebuildInput Reconcile(RebuildInput input)
    {
        StoredItem Stored(string name) => input.Items.TryGetValue(name, out StoredItem stored) ? stored : StoredItem.Untouched;

        StoredFuseBox? fuseBox = input.FuseBox;
        if (fuseBox is null)
        {
            var untouched = SavelessPuzzles.StartingSockets.Where(s => Stored(s.Value).Place == ItemPlace.Home).ToList();
            if (untouched.Count < SavelessPuzzles.StartingSockets.Count)
                // As a new game has it, less the fuses that have gone.
                fuseBox = new StoredFuseBox(untouched.ToDictionary(StringComparer.Ordinal),
                    SavelessPuzzles.Knobs.ToDictionary(k => k, k => new StoredKnob(k is not ("FanKnob" or "SeasonKnob"), false), StringComparer.Ordinal),
                    ChickenMode: 1);
        }
        else
        {
            fuseBox = fuseBox with
            {
                Sockets = fuseBox.Sockets
                    .Where(s => Stored(s.Value).Place == ItemPlace.Hidden
                        || (Stored(s.Value).Place == ItemPlace.Home && SavelessPuzzles.StartingSockets.GetValueOrDefault(s.Key) == s.Value))
                    .ToDictionary(StringComparer.Ordinal),
            };
        }

        StoredTitania? titania = input.Titania is { } t
            ? t with { Slots = t.Slots.Where(s => Stored(s.Value).Place == ItemPlace.Hidden).ToDictionary(StringComparer.Ordinal) }
            : null;

        var held = new HashSet<string>(StringComparer.Ordinal);
        held.UnionWith(fuseBox?.Sockets.Values ?? []);
        held.UnionWith(titania?.Slots.Values ?? []);
        bool UsedUp(string name) => input.Barbot is { } b && (name == "Lemon" && b.Lemon || name == "CrushedTV" && b.CrushedTV);
        var items = input.Items.ToDictionary(i => i.Key, i =>
            i.Value is { Place: ItemPlace.Inventory, State.Stage: ItemStage.Inventory } && UsedUp(i.Key)
                ? i.Value with { Place = ItemPlace.Hidden }
            : i.Value is { Place: ItemPlace.Hidden, State.Stage: ItemStage.Inventory }
                && SavelessPuzzles.IsInstallable(i.Key) && !held.Contains(i.Key)
                ? i.Value with { Place = ItemPlace.Inventory }
                : i.Value, StringComparer.Ordinal);

        StoredBarbot? barbot = input.Barbot is { } given
            ? given with { VisionCentreTaken = given.VisionCentreTaken && Stored("VisionCentre").State.CheckFired }
            : null;

        return input with { Items = items, FuseBox = fuseBox, Titania = titania, Barbot = barbot };
    }

    /// <summary>Applies a Fuse Box that <see cref="Reconcile"/> has been over.</summary>
    public static void Apply(SaveTree tree, StoredFuseBox fuseBox)
    {
        foreach (SavelessPuzzles.Socket socket in SavelessPuzzles.Sockets)
        {
            string? fuse = fuseBox.Sockets.GetValueOrDefault(socket.Name);
            SaveObject setting = tree.Find(socket.Name, "CShipSetting");
            setting.SetOwnString(SocketItemName, fuse ?? "NULL");
            setting.CursorId = fuse is null ? CursorArrow : CursorHand;
            tree.Find(socket.Frame, "CBackground").Frame = fuse is null ? 0 : SavelessPuzzles.FuseFrames[fuse];
        }

        foreach (string name in SavelessPuzzles.Knobs)
        {
            StoredKnob knob = fuseBox.Knobs[name];
            SaveObject button = tree.Find(name, "CShipSettingButton");
            button.SetOwnNumber(KnobPressed, knob.Pressed ? 1 : 0);
            button.SetOwnNumber(KnobEnabled, knob.Enabled ? 1 : 0);
            button.Frame = knob.Enabled ? 8 : 16;
        }

        int On(string knob) => fuseBox.Knobs[knob].Enabled ? 1 : 0;
        tree.Find("HeadSmasher", "CHeadSmashLever").SetOwnNumber(SmasherEnabled, On("BeamKnob"));
        tree.Find("FanController", "CFanControl").SetOwnNumber(FanEnabled, On("FanKnob"));
        tree.Find("SeasonalAdjust", "CSeasonalAdjustment").SetOwnNumber(SeasonEnabled, On("SeasonKnob"));
        SaveObject dispenser = tree.Find("ChickenDispenser", "CChickenDispensor");
        dispenser.SetOwnNumber(DispenserDisabled, 1 - On("ChickenKnob"));
        dispenser.SetOwnNumber(DispenserMode, fuseBox.ChickenMode);
        // CSuccUBus::_fuseboxOn is a static, saved in every Succ-U-Bus and read back from whichever loads last.
        foreach (SaveObject bus in tree.Objects.Where(o => o.ClassName is "CSuccUBus" or "CBilgeSuccUBus" or "CParrotSuccUBus"))
            bus.SetOwnNumber(SuccUBusFuseBoxOn, On("SUBKnob"));

        foreach (string fuse in fuseBox.Sockets.Values)
            tree.Find(fuse).Visible = false;
    }

    /// <summary>Applies the season, and what has been taken from the tree. <c>ChangeSeasonMsg</c> has each of its
    /// listeners keep its own copy of the season, so all of them are written here; the game state's number is the
    /// caller's. Whether the Speech Center and the Lemon have left the tree comes from their pickup checks having been
    /// sent by this game: one knocked down but never picked up goes back on the tree, where it can be knocked down again,
    /// and one another slot collected is still there.</summary>
    public static void ApplyArboretum(SaveTree tree, RebuildInput input)
    {
        bool Taken(string item) => input.Items.TryGetValue(item, out StoredItem stored) && stored.State.CheckFired;
        bool speechTaken = Taken("SpeechCentre"), lemonTaken = Taken("Lemon");
        if (input.Season is null && !speechTaken && !lemonTaken)
            return;

        StoredSeason season = input.Season ?? StoredSeason.Summer;
        var look = SeasonLooks[season];
        int number = (int)season;

        SaveObject background = tree.Find("SeasonBackground", "CSeasonBackground");
        background.SetOwnNumber(BackgroundSeason, number);
        background.SetOwnNumber(BackgroundSpeechTaken, speechTaken ? 1 : 0);
        background.SetOwnNumber(BackgroundDefaultFrame, speechTaken ? look.Taken : look.OnTree);
        background.Frame = speechTaken ? look.Taken : look.OnTree;

        // Seven frames a season, starting from Summer's 7.
        SaveObject barrel = tree.Find("SeasonBarrel", "CSeasonBarrel");
        barrel.SetOwnNumber(BarrelStartFrame, 7 * (number + 1));
        barrel.Frame = 7 * (number + 1);

        tree.Find("SeasonNoises", "CSeasonNoises").SetOwnNumber(NoisesSeason, number);
        tree.Find("LeftPanExit", "CExitArboretum").SetOwnNumber(ExitSeason, number);
        tree.Find("RightPanExit", "CExitArboretum").SetOwnNumber(ExitSeason, number);
        tree.Find("SpeechCentre", "CSpeechCentre").SetOwnString(SpeechCentreSeason, season.ToString());
        tree.Find("UpLighterWithNose", "CUpLighter").SetOwnNumber(UpLighterIsSpring, season == StoredSeason.Spring ? 1 : 0);

        // The gate comes back shut. Its frame is only loaded on entering its view, which a load during play doesn't do.
        foreach (SaveObject gate in tree.Objects.Where(o => o.ClassName == "CArboretumGate"))
        {
            gate.SetOwnNumber(GateSeason, number);
            gate.SetOwnNumber(GateSpeechTaken, speechTaken ? 1 : 0);
            gate.Frame = gate.GetOwnNumber(speechTaken ? look.GateTakenLine : look.GateLine);
        }
        // Taking the Speech Center hides this: it's sent CVisibleMsg(true), but CBackground::VisibleMsg toggles.
        tree.Find("SpCtrOverlay", "CBackground").Visible = !speechTaken;

        SaveObject speechDispenser = tree.Find("PickUpSpeechCentre", "CSpeechDispensor");
        speechDispenser.SetOwnNumber(SpeechDispenserSeason, number);
        speechDispenser.SetOwnNumber(SpeechDispenserFallen, speechTaken ? 1 : 0);

        SaveObject music = tree.Find("ArboretumMusicPlayer", "CSeasonalMusicPlayer");
        foreach (var other in SeasonLooks.Values)
        {
            music.SetOwnNumber(other.MusicOn, other == look ? 1 : 0);
            music.SetOwnNumber(other.MusicVolume, other == look ? VolumeQuiet : VolumeMute);
        }

        // Statics, saved in every object of their class and read back from whichever loads last.
        foreach (SaveObject lemon in tree.Objects.Where(o => o.ClassName == "CLemonDispensor"))
        {
            lemon.SetOwnNumber(LemonIsSummer, season == StoredSeason.Summer ? 1 : 0);
            lemon.SetOwnNumber(LemonDropped, lemonTaken ? 1 : 0);
        }
        foreach (SaveObject television in tree.Objects.Where(o => o.ClassName == "CTelevision"))
            television.SetOwnNumber(TelevisionSeasonFrame, look.Television);
        foreach (SaveObject exit in tree.Objects.Where(o => o.ClassName == "CExitPellerator"))
            exit.SetOwnNumber(PelleratorIsWinter, season == StoredSeason.Winter ? 1 : 0);
    }

    /// <summary>Applies the fan's speed. The controls, the fan and its sound each keep a copy.</summary>
    public static void Apply(SaveTree tree, StoredFan fan)
    {
        SaveObject control = tree.Find("FanController", "CFanControl");
        control.SetOwnNumber(FanControlState, (int)fan);
        control.SetOwnNumber(FanControlOn, fan == StoredFan.Off ? 0 : 1);
        // As CFanControl::EnterViewMsg and CFan::EnterViewMsg pick them.
        control.Frame = fan switch { StoredFan.Low => 4, StoredFan.Medium => 0, StoredFan.High => 18, _ => 6 };

        // A new game has the fan and its sound at 0, and switching the fan off leaves them at -1. Both mean stopped.
        int state = Math.Max((int)fan, 0);
        SaveObject blades = tree.Find("RightFan", "CFan");
        blades.SetOwnNumber(FanState, state);
        blades.Frame = fan switch { StoredFan.Medium => 24, StoredFan.High => 63, _ => 0 };
        tree.Find("PromDeckFanNoises", "CFanNoises").SetOwnNumber(FanNoisesState, state);
    }

    /// <summary>Writes what pureeing the starlings leaves behind. The dispenser's flag is the one that matters: without
    /// it there's no puree for the Barbot's drink. The check is sent as the puree movie starts and the dispenser is only
    /// told as it ends, so a game reloaded in between comes back with all of it done.</summary>
    public static void PureeStarlings(SaveTree tree)
    {
        tree.Find("BirdSauceDisp", "CSauceDispensor").SetOwnNumber(DispenserStarlingsDead, 1);
        tree.Find("FanController", "CFanControl").SetOwnNumber(FanControlStarlings, 0);
        tree.Find("PromDeckStarlings", "CBirdSong").SetOwnNumber(BirdSongStopped, 1);
        tree.Find("StarlingPuret", "CStarlingPuret").Frame = PureeMovieLastFrame;
        // The flag is a static, saved in each flock and read back from whichever loads last. They hide on entering their
        // view, which a load during play doesn't do.
        foreach (SaveObject flock in tree.Objects.Where(o => o.ClassName == "CStarlings"))
        {
            flock.SetOwnNumber(StarlingsDead, 1);
            flock.Visible = false;
        }
    }

    /// <summary>Applies a Barbot that <see cref="Reconcile"/> has been over. Until the Vision Center is taken it's back
    /// on his shelf, and asking a drunk Barbot for it has him bring it out again. That sends the message that lets it be
    /// picked up, which fetching one he'd put away doesn't.</summary>
    public static void Apply(SaveTree tree, StoredBarbot given)
    {
        SaveObject barbot = tree.Find("Barbot", "CBarbot");
        barbot.SetOwnNumber(BarbotLemon, given.Lemon ? 1 : 0);
        barbot.SetOwnNumber(BarbotTV, given.CrushedTV ? 1 : 0);
        barbot.SetOwnNumber(BarbotTVGiven, given.CrushedTV ? 1 : 0);
        barbot.SetOwnNumber(BarbotPuree, given.Puree ? 1 : 0);
        barbot.SetOwnNumber(BarbotVodka, given.Vodka ? 1 : 0);
        barbot.SetOwnNumber(BarbotDrunk, given.Vodka ? 1 : 0);
        barbot.SetOwnNumber(BarbotGottenDrunk, given.VisionCentreTaken ? 1 : 0);
        tree.Find("BarShelfVisCentre", "CBarShelfVisCentre").Visible = !given.VisionCentreTaken;
    }

    /// <summary>Applies a Titania that <see cref="Reconcile"/> has been over.</summary>
    public static void Apply(SaveTree tree, StoredTitania titania)
    {
        // A card counts only in its own slot (CBrainSlot::AddHeadPieceMsg).
        var working = titania.Slots
            .Where(s => !SavelessPuzzles.CardSlots.TryGetValue(s.Key, out string? own) || own == s.Value)
            .Select(s => s.Value).ToHashSet(StringComparer.Ordinal);

        // As CTitania::ActMsg("CheckHead") tells the slots.
        string Sense(string card, params string[] parts) =>
            !parts.All(working.Contains) ? "Not Working" : working.Contains(card) ? "Working" : "Random";
        string eyes = Sense("VisionCentre", "Eye1", "Eye2");
        string ears = Sense("AuditoryCentre", "Ear1", "Ear 2");

        foreach ((string name, string part) in SavelessPuzzles.HeadSlots)
        {
            bool occupied = titania.Slots.ContainsKey(name);
            SaveObject slot = tree.Find(name, "CHeadSlot");
            slot.SetOwnNumber(HeadOccupied, occupied ? 1 : 0);
            slot.SetOwnString(HeadTarget, occupied ? part : "NULL");
            slot.SetOwnString(HeadSense, name switch
            {
                "Eye1Slot" or "Eye2Slot" => eyes,
                "Ear1Slot" or "Ear2Slot" => ears,
                "MouthSlot" => Sense("SpeechCentre", "Mouth"),
                _ => Sense("OlfactoryCentre", "Nose"),
            });
            slot.CursorId = occupied && !titania.Woken ? CursorHand : CursorArrow;
            slot.Frame = slot.GetOwnNumber(occupied ? HeadLastFrame : HeadEmptyFrame);
        }

        foreach (string name in SavelessPuzzles.CardSlots.Keys.Append(SavelessPuzzles.CoreSlot))
        {
            string? part = titania.Slots.GetValueOrDefault(name);
            SaveObject slot = tree.Find(name, "CBrainSlot");
            slot.SetOwnNumber(BrainOccupied, part is null ? 0 : 1);
            if (part is not null)
                slot.SetOwnString(BrainTarget, part);
            slot.CursorId = part is not null && !titania.Woken ? CursorHand : CursorArrow;
            slot.Frame = part is null ? 0 : name == SavelessPuzzles.CoreSlot ? FilledCoreFrame : SavelessPuzzles.CardFrames[part];
        }

        // Statics, saved in every slot and read back from whichever loads last.
        int brainParts = titania.Slots.Keys.Count(s => !SavelessPuzzles.HeadSlots.ContainsKey(s));
        foreach (SaveObject slot in tree.Objects.Where(o => o.ClassName == "CBrainSlot"))
        {
            slot.SetOwnNumber(BrainNumAdded, brainParts);
            slot.SetOwnNumber(BrainWoken, titania.Woken ? 1 : 0);
        }
        foreach (SaveObject slot in tree.Objects.Where(o => o.ClassName == "CHeadSlot"))
            slot.SetOwnNumber(HeadWoken, titania.Woken ? 1 : 0);

        SaveObject control = tree.Find("TitaniaControl", "CTitania");
        foreach ((string part, int line) in TitaniaFlags)
            control.SetOwnNumber(line, working.Contains(part) ? 1 : 0);
        control.SetOwnNumber(TitaniaShowSpeech, titania.SpeechPending ? 1 : 0);

        foreach (string part in titania.Slots.Values)
        {
            SaveObject item = tree.Find(part);
            // Only the ears, the mouth and the brain parts hide themselves on being installed.
            item.Visible = part is "Eye1" or "Eye2" or "Nose";
            // A new game has it off for two of the parts, and one can't be taken back out of its slot like that.
            item.SetOwnNumber(CarryCanTake, 1);
            if (SavelessPuzzles.CardFrames.ContainsKey(part))
                item.SetOwnNumber(BrainPieceAdded, 1);
            else if (part is "Eye1" or "Eye2" or "Mouth")
                item.SetOwnNumber(HeadPieceFlag, 1);
        }
    }
}
