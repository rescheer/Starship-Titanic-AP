namespace StarshipTitanicAp;

/// <summary>What a rebuild is made from: the stored state, plus the class, which isn't stored because
/// <see cref="ClassSync"/> works it out from items and checks.</summary>
/// <param name="Position">Where the player starts. Null keeps the Skip Intro save's, the Embarkation Lobby.</param>
/// <param name="PriorClass">Null keeps the Skip Intro save's.</param>
/// <param name="Staterooms">The PET's room glyphs. Null or empty keeps the Skip Intro save's, which has none.</param>
/// <param name="FuseBox">Null keeps a new game's, less any starting fuse that's stored elsewhere.</param>
/// <param name="Titania">Null keeps a new game's, with nothing installed.</param>
/// <param name="Season">Null keeps a new game's, Summer.</param>
/// <param name="Fan">Null keeps a new game's, off.</param>
/// <param name="Barbot">Null keeps a new game's, given nothing.</param>
/// <param name="StarlingsPureed">Whether their check is done, by this game or collected. It isn't stored.</param>
internal sealed record RebuildInput(
    IReadOnlyDictionary<string, StoredItem> Items,
    StoredPosition? Position,
    int PassengerClass,
    int? PriorClass,
    IReadOnlyList<StoredRoomGlyph>? Staterooms = null,
    StoredFuseBox? FuseBox = null,
    StoredTitania? Titania = null,
    StoredSeason? Season = null,
    StoredFan? Fan = null,
    StoredBarbot? Barbot = null,
    bool StarlingsPureed = false);

/// <summary>Builds the save a connected game runs: the Skip Intro save, with the stored state applied.</summary>
internal static class SavelessRebuild
{
    /// <summary>Returns the save file, and the names of stored items this client doesn't know, which are skipped.
    /// Throws InvalidDataException if newgame.st doesn't have the shape the rebuild expects.</summary>
    public static (byte[] File, List<string> UnknownItems) Build(byte[] newGameFile, long seedTag, RebuildInput input)
    {
        SaveTree tree = SaveTree.ReadFile(SkipIntroSave.Build(newGameFile, seedTag));
        List<string> unknown = Apply(tree, input);
        return (tree.ToSaveFile(), unknown);
    }

    /// <summary>Applies <paramref name="input"/> to a Skip Intro save's tree, and returns the names of stored items
    /// this client doesn't know.</summary>
    public static List<string> Apply(SaveTree tree, RebuildInput input)
    {
        if (input.PassengerClass is < 1 or > 4 || input.PriorClass is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(input), $"Class {input.PassengerClass}, prior {input.PriorClass}");

        input = SavelessPuzzleRebuild.Reconcile(input);

        // The parents the client's moves use live: CPetControl::addToInventory, CMailMan::addMail and
        // CPetControl::moveToHiddenRoom. Loading rebuilds the PET's glyphs from CPetControl's children
        // (CPetInventory::postLoad), so an item moved here shows in the PET.
        SaveObject inventory = FindOnly(tree, "CPetControl");
        SaveObject mail = FindOnly(tree, "CMailMan");
        SaveObject hidden = tree.Find("HiddenRoom", "CRoomItem");

        var unknown = input.Items.Keys.Where(name => !Items.TryGet(name, out _)).Order(StringComparer.Ordinal).ToList();

        var installed = new HashSet<string>(input.Titania?.Slots.Values ?? [], StringComparer.Ordinal);

        // In the registry's order, so a rebuild comes out the same whatever order the stored items are in. Moves don't
        // depend on order: each goes to one of the three fixed parents above, never under another item.
        foreach (ItemDefinition definition in Items.All)
        {
            if (!input.Items.TryGetValue(definition.Name, out StoredItem stored) || stored == StoredItem.Untouched)
                continue;

            SaveObject item = FindItem(tree, definition.Name);
            SaveObject? parent = stored.Place switch
            {
                ItemPlace.Inventory => inventory,
                ItemPlace.Mail => mail,
                ItemPlace.Hidden => hidden,
                _ => null,
            };
            if (parent is not null && item.Parent != parent)
                item.MoveTo(parent);

            item.Unused4 = stored.State.Encode();
            if (stored.Place == ItemPlace.Inventory)
            {
                item.Visible = true;
                MakeHeld(item, definition);
            }
            else if (installed.Contains(definition.Name))
                MakeHeld(item, definition);
            else if (stored.Place == ItemPlace.Mail && definition.RequiresCanTakeOverride)
                item.SetOwnNumber(CarryCanTake, 1);
            if (stored.Mail is StoredMail m)
            {
                item.Visible = m.Visible;
                item.IsPendingMail = m.Pending;
                item.DestRoomFlags = m.DestRoomFlags;
                item.RoomFlags = m.RoomFlags;
            }
        }

        if (input.FuseBox is { } fuseBox)
            SavelessPuzzleRebuild.Apply(tree, fuseBox);
        if (input.Titania is { } titania)
            SavelessPuzzleRebuild.Apply(tree, titania);
        SavelessPuzzleRebuild.ApplyArboretum(tree, input);
        if (input.Fan is { } fan)
            SavelessPuzzleRebuild.Apply(tree, fan);
        if (input.Barbot is { } barbot)
            SavelessPuzzleRebuild.Apply(tree, barbot);
        if (input.StarlingsPureed)
            SavelessPuzzleRebuild.PureeStarlings(tree);

        SaveGameState state = tree.GameState with
        {
            PetActive = true,
            PassengerClass = input.PassengerClass,
            PriorClass = input.PriorClass ?? tree.GameState.PriorClass,
            Season = (int?)input.Season ?? tree.GameState.Season,
        };
        if (input.Position is StoredPosition p)
        {
            state = state with { Room = p.Room, Node = p.Node, View = p.View };
            WritePetLocation(inventory, p);
            // The panel door (CEnterExitView) plays its opening and hides on the enter-view message, which a load during
            // play doesn't send. The frame matters as much as hiding it: drops test the pixels of hidden objects too, so
            // on its shut frame it would take every fuse. Leaving the view shows it again.
            if ((p.Room, p.Node, p.View) == FuseBoxView)
            {
                SaveObject door = tree.Find("BridgePanelDoor", "CEnterExitView");
                door.Visible = false;
                door.Frame = door.GetOwnNumber(EnterEndFrame);
            }
            if (p.SecondClassExit is string second)
                tree.Find("SecClassRoomLeaver", "CExitStateRoom").SetOwnString(MovePlayerToDestination, second);
            if (p.FirstClassExit is string first)
            {
                // A global, saved in each of these objects and read back from whichever loads last.
                foreach (SaveObject door in tree.Objects.Where(o => o.ClassName == "CEnterExitFirstClassState"))
                    door.SetOwnString(FirstClassExitView, first);
            }
        }
        // After the location fields, which are counted back past the glyphs.
        if (input.Staterooms is { Count: > 0 } rooms)
            WriteRoomGlyphs(inventory, rooms);
        tree.GameState = state;

        return unknown;
    }

    private static readonly (int Room, int Node, int View) FuseBoxView = (37, 12, 1);

    // CEnterExitView::_enterEndFrame, in lines before CGameObject::save.
    private const int EnterEndFrame = 3;

    // CCarry's own fields, in lines before CGameObject::save.
    private const int CarryVisibleFrame = 1;
    private const int CarryEnterFrameSet = 2;
    private const int CarryCanTake = 12;

    /// <summary>What being picked up does to an item, beyond moving it, as in ItemSync.MoveIntoInventory. Without it
    /// the item can't be dragged back out of the PET: _canTake may be off, and the game tests the pixel under the
    /// mouse in the item's current frame, centred by its bounds.</summary>
    private static void MakeHeld(SaveObject item, ItemDefinition definition)
    {
        if (definition.PickedUpVisibleFrame is { } pickedUp)
            item.SetOwnNumber(CarryVisibleFrame, pickedUp);
        if (item.GetOwnNumber(CarryVisibleFrame) is var frame and not -1)
            item.Frame = frame;
        item.SetOwnNumber(CarryEnterFrameSet, 1);
        if (definition.RequiresCanTakeOverride || definition.RequiresCanTakeRestoreToggle)
            item.SetOwnNumber(CarryCanTake, 1);
        if (definition.InventoryBoundsSize is { } size)
            item.SetSize(size.Width, size.Height);
    }

    // CMovePlayerTo::save: version, _destination, then CGameObject::save. CExitStateRoom adds only a version before.
    private const int MovePlayerToDestination = 1;

    // CEnterExitFirstClassState::save: version, g_vm->_stateRoomExitView, then CGameObject::save.
    private const int FirstClassExitView = 1;

    // CPetControl's own fields end with CPetRooms::save's (the room glyphs: a count, then a code and mode each; then
    // _glyphItem's code and mode, _floorNum, _elevatorNum, _roomNum, _sublevel, _wellEntry, _elevatorBroken), then
    // CPetInventory's _titaniaBitFlags and CPetStarfield's _photoOn and _hasReference. Lines before CGameObject::save:
    private const int PetRoomGlyphCount = 12;
    private const int PetLocationCode = 11;
    private const int PetFloor = 9;
    private const int PetElevator = 8;
    private const int PetRoomOnFloor = 7;
    private const int PetSublevel = 6;
    private const int PetWellEntry = 5;

    private static void WritePetLocation(SaveObject pet, StoredPosition p)
    {
        // The glyph count can't be told from the conversation numbers before it in every save, but the Skip Intro save
        // has no glyphs, so this checks the lines are where they should be.
        if (pet.GetOwnNumber(PetRoomGlyphCount) != 0)
            throw new InvalidDataException("The PET's rooms area isn't where the rebuild expects it");
        pet.SetOwnNumber(PetLocationCode, unchecked((int)p.LocationCode));
        pet.SetOwnNumber(PetFloor, p.Floor);
        pet.SetOwnNumber(PetElevator, p.Elevator);
        pet.SetOwnNumber(PetRoomOnFloor, p.RoomOnFloor);
        pet.SetOwnNumber(PetSublevel, p.Sublevel);
        pet.SetOwnNumber(PetWellEntry, p.WellEntry);
    }

    private static void WriteRoomGlyphs(SaveObject pet, IReadOnlyList<StoredRoomGlyph> rooms)
    {
        if (pet.GetOwnNumber(PetRoomGlyphCount) != 0)
            throw new InvalidDataException("The PET's rooms area isn't where the rebuild expects it");
        if (rooms.Count > SavelessState.MaxRoomGlyphs)
            throw new ArgumentOutOfRangeException(nameof(rooms), $"{rooms.Count} room glyphs");
        // CPetRoomsGlyphs::saveGlyphs: the count, then each glyph's _roomFlags and _mode.
        pet.SetOwnNumber(PetRoomGlyphCount, rooms.Count);
        pet.InsertOwnNumbers(PetRoomGlyphCount, rooms.SelectMany(r => new[] { unchecked((int)r.RoomFlags), r.Mode }).ToList());
    }

    /// <summary>The one game object with an item's name. Names alone are how the live client finds items.</summary>
    private static SaveObject FindItem(SaveTree tree, string name)
    {
        List<SaveObject> found = tree.FindAll(name).Where(o => o.IsGameObject).ToList();
        return found.Count == 1
            ? found[0]
            : throw new InvalidDataException($"{found.Count} game objects named {name} in the save");
    }

    private static SaveObject FindOnly(SaveTree tree, string className)
    {
        List<SaveObject> found = tree.Objects.Where(o => o.ClassName == className).ToList();
        return found.Count == 1
            ? found[0]
            : throw new InvalidDataException($"{found.Count} {className} objects in the save");
    }
}
