namespace StarshipTitanicAp;

/// <summary>Writes the Fuse Box and Titania's head into a rebuild. Only what checks can't show is stored; the rest is
/// worked out here the way the game's own messages would have set it, as a load during play sends none of them.</summary>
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
        var items = input.Items.ToDictionary(i => i.Key, i =>
            i.Value is { Place: ItemPlace.Hidden, State.Stage: ItemStage.Inventory }
                && SavelessPuzzles.IsInstallable(i.Key) && !held.Contains(i.Key)
                ? i.Value with { Place = ItemPlace.Inventory }
                : i.Value, StringComparer.Ordinal);

        return input with { Items = items, FuseBox = fuseBox, Titania = titania };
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
