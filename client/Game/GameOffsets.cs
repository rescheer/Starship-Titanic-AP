namespace StarshipTitanicAp;

public static class GameOffsets
{
    // --- Root chain: base -> step1 -> step2 -> CGameManager ---
    public const long Step1 = 0x5F30C58;
    public const long Step2 = 0xD0;
    public const long GameManager = 0x28;

    // TitanicEngine::_loadSaveSlot, relative to step1 (g_vm; step2 is its _window). The copyright screen's wait and the
    // startup CContinueSaveDialog both stop for it, and the game then loads that slot (CMainGameWindow::selectSavegame).
    // From CProjectItem::loadGame, which sets it to -1: mov dword [g_vm + 0x190], -1.
    public const long LoadSaveSlot = 0x190;

    // TitanicEngine::_stateRoomExitView, relative to step1 (g_vm): a CString, the view a first-class stateroom's door
    // leads back to (CEnterExitFirstClassState saves and loads it). The field just before _loadSaveSlot.
    public const long StateRoomExitView = 0x168;

    // CMainGameWindow::_pendingLoadSlot, relative to step2 (the window)
    public const long PendingLoadSlot = 0x10;

    // --- Save file manager: base -> &g_system -> g_system -> DefaultSaveFileManager ---
    public const long SystemPointerRef = 0x53D9450;
    public const long SaveFileManager = 0x20;
    public const long SaveFileManagerVtable = 0x55095A0; // module-relative, to confirm what was found
    // DefaultSaveFileManager::_cachedDirectory, a Common::Path laid out as a CString
    public const long CachedSaveDirectory = 0x348;

    // --- Room/node/view, relative to CGameManager ---
    private const long NodeViewBase = 0xE728 + 0x8;
    public const long RoomFromGameManager = NodeViewBase + 0x10;
    public const long NodeFromGameManager = NodeViewBase + 0x14;
    public const long ViewFromGameManager = NodeViewBase + 0x18;

    // --- Passenger class, relative to CGameManager ---
    // 1=First, 2=Second, 3=Third, 4=None
    public const long PassengerClass = 0xE770;
    // CGameState::_priorClass - setPassengerClass() saves the old class here; the PET keeps its 1st Class look
    // after Titania's repair (class 4) only while this is 1
    public const long PriorClass = 0xE774;

    // --- CGameState::_mode, relative to CGameManager ---
    public const long GameMode = 0xE778;
    public const int GameModeInteractive = 1;
    public const int GameModePendingLoad = 6;

    // --- CGameState::_seasonNum, relative to CGameManager ---
    // 0=Summer, 1=Autumn, 2=Winter, 3=Spring. Directly after _mode; CGameState::changeSeason() steps it on by one.
    public const long SeasonNum = 0xE77C;

    // --- PET active flag, relative to CGameManager ---
    public const long PetActive = 0xE780;

    // CCDROMTray::_insertedCD, a CString
    public const long CdRomTrayInsertedCdOffset = 0x128;

    // --- Inventory tree, relative to CGameManager ---
    public const long Project = 0xE718;

    // --- Function offsets (module-relative, for remote calls) ---
    public const long MoveItemFunc = 0x242AA30;    // CTreeItem detach()+attach() wrapper

    // CGameObject::loadFrame(int frameNumber)
    public const long LoadFrameFunc = 0x239EBE0;
    public const long MarkAllDirtyFunc = 0x246C840; // CGameManager::markAllDirty()
    public const long GetPetControlFunc = 0x23A1E30; // CGameObject::getPetControl()
    public const long PetControlResetFunc = 0x2429D10; // CPetControl::reset()
    public const long InventoryItemsChangedFunc = 0x242F890; // CPetInventory::itemsChanged()
    public const long PetInventoryFieldOffset = 0x6D8; // CPetControl::_inventory member offset

    // CPetControl::_conversations member offset
    public const long PetConversationsFieldOffset = 0x168;
    public const long SetAreaFunc = 0x242A150; // CPetControl::setArea()
    public const long DisplayMessageTextFunc = 0x242A730; // CPetControl::displayMessage(const CString&, int)

    // CPetControl's own current-area field - which tab is visibly active
    // (Inventory/Conversation/Controller/Chevron/Save-Load)
    public const long PetControlCurrentAreaOffset = 0x1928;

    // CPetControl area codes (tabs)
    public const int PetAreaInventory = 0;
    public const int PetAreaConversation = 1;

    // CGameObject::setPassengerClass() - the DeskBot's own vanilla class-upgrade trigger
    public const long SetPassengerClassFunc = 0x23A2740;

    // CGameObject::petReassignRoom() - called by the DeskBot right after setPassengerClass();
    // rcx = this/gameManager, edx = class number. A wrapper: calls getPetControl() on rcx, computes
    // CPetRooms* = result+PetRoomsOffset, then tail-jumps into ReassignRoomBodyFunc. Hooked by RoomAssignHook.
    public const long PetReassignRoomFunc = 0x23A3230;

    // CPetRooms::reassignRoom(PassengerClass) - the real body PetReassignRoomFunc's wrapper tail-jumps into.
    // Call with rcx = petControlAddr + PetRoomsOffset (CPetRooms* this), edx = class number.
    public const long ReassignRoomBodyFunc = 0x2437440;

    // CNamedItem::_name field offset, relative to the object's own base
    public const long NamedItemNameOffset = 0x30;

    // CString(const char*) constructor (BaseString<char>'s)
    public const long CStringCharPtrCtorFunc = 0x3783980;

    // --- CPetConversations::displayMessage(const CString&) ---
    public const long PetConversationsDisplayMessageFunc = 0x242C700;

    // CGameObject::_resource field offset (a CString), relative to the object's own base.
    // STRICTLY READ-ONLY.
    public const long GameObjectResourceOffset = 0xD8;

    // --- Full CGameObject field layout, in declared order ---
    //   Offset   Size   Field                  Notes
    //   0x30     0x28   _name                  CNamedItem's CString - see NamedItemNameOffset
    //   0x58     0x8    _unused1               double, unused
    //   0x60     0x8    _unused2               double, unused
    //   0x68     0x8    _unused3               double, unused (see GameObjectUnused3Offset below)
    //   0x70     0x1    _nonvisual             packed with the 3 toggle bytes below (dword 00 F0 F0 FF)
    //   0x71     0x1    _toggleR               0xF0
    //   0x72     0x1    _toggleG               0xF0
    //   0x73     0x1    _toggleB               0xFF
    //   0x78     0x18   _movieClips            funcptr@0x78, self-ptr pair@0x80/0x88 (empty intrusive list)
    //   0x90     0x4    _initialFrame          int, 0
    //   0x94     0x4    (padding)
    //   0x98     0x18   _movieRangeInfoList    same shape as _movieClips
    //   0xB0     0x4    _frameNumber           int, -1
    //   0xB4     0x4    (padding)
    //   0xB8     0x8    _text                  pointer, null
    //   0xC0     0x4    _textBorder            uint, 0
    //   0xC4     0x4    _textBorderRight       uint, 0
    //   0xC8     0x4    _savedPos              Common::Point - single dword store implies packed int16 x/y
    //   0xCC     0x4    (padding)
    //   0xD0     0x8    _surface               pointer, null - see GameObjectResourceOffset
    //   0xD8     0x28   _resource              CString - see GameObjectResourceOffset
    //   0x100    0x4    _unused4               int, 0
    //   0x104    0x8    _bounds                Rect - left/top@0x104 (0,0), right/bottom@0x108 (packed F000F = 15,15)
    //   0x10C    0x1    _isPendingMail         bool, false - see ItemIsPendingMail
    //   0x110    0x4    _destRoomFlags         uint, 0 - see ItemDestRoomFlags
    //   0x114    0x4    _roomFlags             uint, 0 - see ItemRoomFlags
    //   0x118    0x1    _handleMouseFlag       bool, false
    //   0x11C    0x4    _cursorId              CURSOR_ARROW = 1
    //   0x120    0x1    _visible               bool, true
    //
    // _unused4 is this app's own per-item state storage (see ItemPersistedState.cs).
    // _unused3 is used by SaveSeedTag.cs, but only on the BeamBridge (Red Fuse) item.
    // _unused2 is this app's Music Room puzzle solved marker, but only on Ear 2 (see GameActions.MarkItemMusicSolved),
    // the count of Progressive Clues announced so far, but only on CarryParrot (see GameActions.ReadCluesAnnounced),
    // and the capture generation, in memory only, but only on BeamBridge (see SaveSeedTag.ReadCaptureGeneration).
    public const long GameObjectUnused1Offset = 0x58;
    public const long GameObjectUnused2Offset = 0x60;
    public const long GameObjectUnused3Offset = 0x68;
    public const long GameObjectSurfaceOffset = 0xD0;
    public const long GameObjectUnused4Offset = 0x100;
    public const long GameObjectBoundsOffset = 0x104;
    public const long GameObjectCursorIdOffset = 0x11C;
    public const long GameObjectVisibleOffset = 0x120;

    // CCarry::_enterFrame - frame CCarry::EnterViewMsg loads (the item's in-scene look), once only, gated by
    // _enterFrameSet (@ 0x1B4). Followed by _centroid (@ 0x1B8), then _visibleFrame, per carry.h's declaration order.
    public const long CarryEnterFrameOffset = 0x1B0;
    public const long CarryEnterFrameSetOffset = 0x1B4;

    // CCarry::_visibleFrame - frame loaded by CCarry::PassOnDragStartMsg/VisibleMsg (skipped when -1). Directly
    // before _npcUse (CString @ 0x1C0), which is directly before _canTake.
    public const long CarryVisibleFrameOffset = 0x1BC;

    // CCarry::_canTake - gates whether the item can be picked up at all, independent of _visible/_cursorId.
    public const long CarryCanTakeOffset = 0x1E8;

    // CPhonographEar::_replacementEar - true until the ear's first CPETGainedObjectMsg, which clears it and shows the
    // "Replacement Phonograph Ear" (CReplacementEar) on the Phonograph, once only. Follows CHeadPiece's fields
    // (_flag@0x218, _string6@0x220, _field13C@0x248).
    public const long PhonographEarReplacementEarOffset = 0x249;

    // CReplacementEar::VisibleMsg(CVisibleMsg*) - setVisible(true), playMovie(MOVIE_WAIT_FOR_FINISH) of the ear
    // growing into the Phonograph, then its sound. Never reads the message, so it's safe to call with rdx = 0. Found
    // through CReplacementEar's message map (its only entry), which its getMessageMap() fills in at 0x23EE960.
    public const long ReplacementEarVisibleMsgFunc = 0x23EE8E0;

    // CTelevision::_channel4Glyph (titanic/game/television.h) - a STATIC bool, so a module-relative global
    // (add mem.ModuleBase), not a field on the CTelevision object. Gates the channel-4 picture in
    // CTelevision::PETActivateMsg (`_channelNum == 4 && _channel4Glyph`); CEye clears it once Eye1 is taken.
    // Saved/loaded with each CTelevision, and reset to true by CTelevision::init().
    public const long TelevisionChannel4GlyphStatic = 0x5F32601;

    // CTrueTalkManager::_v11[41] (titanic/true_talk/true_talk_manager.h) - a STATIC int array, so a module-relative
    // global. The script flags setFlags() writes for indexes 0 and 7..40 (the default case of CTrueTalkManager::setFlags
    // at 0x2460F70: `lea rax,[rip+...]; mov [rax+rcx*4],edx`). MaitreDScript keeps its state here: flag 8 is set once
    // the correct music pacifies him (script event 110), and while it's set his prod and fight handling never run.
    public const long TrueTalkFlagsStatic = 0x5F338C0;
    public const int MaitreDPacifiedFlagIndex = 8;

    // CParrot::_state (titanic/npcs/parrot.h) - a STATIC ParrotState (int), so a module-relative global. Found from
    // CParrot::save/load (vtable slots 3/4, module + 0x2421080/0x24211E0), which reference it in source order between
    // _eatOffsetX and _coreReplaced (0x5F32DE0). Saved and loaded with CParrot. PARROT_MAILED keeps the parrot out of
    // its cage and quiet, and makes CCarryParrot::PassOnDragStartMsg release it from a Succ-U-Bus tray.
    public const long ParrotStateStatic = 0x5F32DE4;
    public const int ParrotStateMailed = 3;

    // CBrainSlot::_woken (titanic/game/brain_slot.h) - a STATIC bool, so a module-relative global. Set by "Woken", which
    // CTitania::ActMsg sends the moment all of her parts are in, just before setPassengerClass(UNCHECKED). Nothing but
    // a load clears it, and it's saved and loaded with each CBrainSlot, so unlike the AP check for the repair, which a
    // collect or release can mark, it means the repair really happened in this save. Found from "Woken"'s reference in
    // CBrainSlot::ActMsg (module + 0x23D69D8).
    public const long BrainSlotWokenStatic = 0x5F31FD0;

    // CStarlings::_dead (titanic/npcs/starlings.h) - a STATIC bool, so a module-relative global. Set by the
    // StatusChangeMsg CStarlingPuret sends as the puree movie starts, after the fan's been turned up to high speed.
    // Saved and loaded with each CStarlings, and nothing else clears it. Found from CStarlings::save/load (vtable
    // slots 3/4, module + 0x2424580/0x24245D0), whose vtable the constructor (module + 0x2424780) sets.
    public const long StarlingsDeadStatic = 0x5F32E20;

    // CParrotLobbyController::ActMsg(CActMsg*) (titanic/game/parrot/parrot_lobby_controller.cpp) - the only entry in
    // the controller's message map (module + 0x4F225A0). "LoseParrot" clears _haveParrot, recalculates _flags, and
    // sends "Refresh" to the Parrot Lobby objects and ParrotLobbyUpdater_TOW, which hides the parrot in the lobby's
    // views and movement videos. Reads only the message's CActMsg::_action (a CString at +8).
    public const long ParrotLobbyControllerActMsgFunc = 0x23FAFE0;
    public const long ActMsgActionOffset = 0x8;
    public const int ActMsgSize = 0x40;

    // CGetLiftEye2::_destObject (titanic/game/get_lift_eye2.h) - a STATIC `CString *`, so this module-relative
    // global holds a pointer to a heap-allocated CString (allocated once by CGetLiftEye2::init()), not the string
    // itself. Holds the name of the eye placed into the broken lift ("Eye1"/"Eye2") - set by CGetLiftEye2::ActMsg,
    // reset to "NULL" by MouseDragStartMsg when that eye is taken back out. CTelevision::PETActivateMsg only shows
    // channel 5 (`loadFrame(393 + _eyeFloorNum)`) while it's != "NULL".
    public const long GetLiftEye2DestObjectPtrStatic = 0x5F322B0;

    // CString (ScummVM Common::String) layout: _size (uint32) @ +0, _str (char*) @ +8, inline _storage @ +0x10 - _str points at the inline buffer for short
    // strings, or at a separately-allocated (possibly refcount-shared) buffer for long ones.
    public const long CStringSizeOffset = 0x0;
    public const long CStringDataPtrOffset = 0x8;
    public const long CStringInlineStorageOffset = 0x10;
    public const int CStringInlineCapacity = 0x28 - 0x10;

    // CGetLiftEye2::MouseDragStartMsg (the broken elevator's "take the Eye" hotspot):
    // `bool result = checkPoint(msg->_mousePos, false, true); if (result) {...} return result;`, with one shared
    // epilogue for both paths.
    //   0x...4000: prologue, calls checkPoint(), `jne` to Body.
    //   0x...4031: shared epilogue - `mov eax, r12d` (r12d holds checkPoint's bool result) then pop/ret.
    //   0x...4050: Body - the "checkPoint succeeded" side effects (sets own _cursorId/_visible, forwards a
    //     CPassOnDragStartMsg to the real Eye2 item without consulting its _canTake).
    // GetLiftEye2GateHook hooks Body's entry.
    public const long GetLiftEye2MouseDragBodyFunc = 0x23E4050;

    // The shared epilogue above. Jumping here with r12d=0 returns false, with no vanilla message.
    public const long GetLiftEye2MouseDragEpilogueFunc = 0x23E4031;

    // CScraliontisTable::MaitreDDefeatedMsg(CMaitreDDefeatedMsg*) - defeating the MaitreD. Writes _cursorId=4
    // (CURSOR_MOVE_FORWARD) and _fieldEC=true, then returns true. Both fields gate whether the table can be entered.
    public const long MaitreDDefeatedMsgFunc = 0x2416CD0;
    public const long ScraliontisTableFieldECOffset = 0x1AC;
    public const int ScraliontisTableEnterableCursorId = 4; // CURSOR_MOVE_FORWARD

    // CGameObject::petMoveToHiddenRoom() - stashes an item under the hidden room
    public const long PetMoveToHiddenRoomFunc = 0x23A31D0;

    // CGameObject::petAddToInventory() - asserts the object is a CCarry (a failed assert aborts the game), then tail-calls
    // CPetControl::addToInventory() (0x242A8C0): reparents the item under the PET, rebuilds the inventory glyphs,
    // switches the PET to the Inventory area and sends the item CPETGainedObjectMsg. A natural pickup and a Succ-U-Bus
    // tray hand-off both end in this call.
    public const long PetAddToInventoryFunc = 0x23A2E40;

    // CShipSetting (titanic/game/ship_setting.h) - a Fuse Box socket (room 37/node 12/view 1). _itemName holds the
    // installed CBridgePiece's name (e.g. "BeamBridge"), or "NULL" when empty. EnterRoomMsg picks the socket's
    // displayed frame purely off this field.
    public const long ShipSettingItemNameOffset = 0x1B8; // CString: size (int32) @ +0, data ptr (int64) @ +8

    // CShipSetting._frameTarget - name of the movie/graphic object (e.g. "BeamAnim") whose displayed frame
    // shows the installed fuse's icon. AddHeadPieceMsg/MouseDragStartMsg execute a CSetFrameMsg against this
    // named object directly.
    public const long ShipSettingFrameTargetOffset = 0x1E0; // CString: size (int32) @ +0, data ptr (int64) @ +8
    public const int CursorArrow = 1;

    // CShipSettingButton (titanic/game/ship_setting_button.h) - a Fuse Box knob: _pressed then _enabled, two bools
    // after CGameObject's fields and _target (a CString at 0x128). From the class's save in the disassembly.
    public const long ShipSettingButtonPressedOffset = 0x150;

    // CFanControl::_state (titanic/game/fan_control.h), an int directly after CGameObject's _visible: -1 off, then 0 to 2.
    public const long FanControlStateOffset = 0x124;

    // CBarbot (titanic/npcs/barbot.h) - what he's been given for the drink, and how far the Vision Center has got. All
    // bools but _field134, an int. From CBarbot::load (0x2417650 on) and TrueTalkGetStateValueMsg (0x2417380 on).
    public const long BarbotAddedLemonOffset = 0x1CC;
    public const long BarbotAddedTVOffset = 0x1CD;
    public const long BarbotAddedPuretOffset = 0x1CE;
    public const long BarbotVisCentreOnCounterOffset = 0x1D8;
    public const long BarbotAddedVodkaOffset = 0x1D9;
    public const long BarbotGottenDrunkOffset = 0x1DA; // set as he puts the Vision Center on the counter
    public const long BarbotVisCentrePutAwayOffset = 0x1DC; // _field134

    // CChickenDispensor::_dispenseMode (titanic/game/chicken_dispensor.h), an int after _disabled (0x181).
    public const long ChickenDispenserModeOffset = 0x184;

    // CHeadSlot / CBrainSlot (titanic/game/head_slot.h, brain_slot.h) - Titania's sockets for her head pieces and brain
    // parts. _occupied directly follows CGameObject's _visible (CHeadSlot::AddHeadPieceMsg writes it at 0x23E4B2E) and
    // _target holds the installed part's name. Taking a part out clears _occupied, but only CHeadSlot resets _target.
    public const long TitaniaSlotOccupiedOffset = 0x121;
    public const long HeadSlotTargetOffset = 0x150;  // CString, after _senseState
    public const long BrainSlotTargetOffset = 0x128; // CString

    // CHeadPiece::_flag / CBrain::_pieceAdded (titanic/carry/head_piece.h, brain.h) - set on the part itself by some
    // Titania installs (the Eyes, the Mouth, the four brain cards; CBrain::UseWithOtherMsg writes it at 0x247222B).
    // While it's set, taking the part sends TitaniaControl a CTakeHeadPieceMsg, as if it were pulled out of its slot.
    public const long HeadPieceFlagOffset = 0x218;
    public const long BrainPieceAddedOffset = 0x21C; // after _pos1 (Point, two int16s)

    // CTitania (titanic/npcs/titania.h, the "TitaniaControl" object) - one bool per part, set by AddHeadPieceMsg and
    // cleared by TakeHeadPieceMsg (module + 0x2427A80 / 0x2427CA0), keyed by the part's name. CheckHead wakes her only
    // once all eleven are set. CHeadPiece::PETGainedObjectMsg sends a CTakeHeadPieceMsg on every pickup of a head piece.
    public static readonly IReadOnlyDictionary<string, long> TitaniaPartFlagOffsets =
        new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            ["SpeechCentre"] = 0x158,
            ["OlfactoryCentre"] = 0x159,
            ["AuditoryCentre"] = 0x15A,
            ["CentralCore"] = 0x15B,
            ["VisionCentre"] = 0x15C,
            ["Eye1"] = 0x15D,
            ["Eye2"] = 0x15E,
            ["Ear1"] = 0x15F,
            ["Ear 2"] = 0x160,
            ["Nose"] = 0x161,
            ["Mouth"] = 0x162,
        };

    // CTitania::_showSpeech, the bool after the part flags: her speech on first being seen is still to come.
    public const long TitaniaShowSpeechOffset = 0x163;

    // CDropTarget (titanic/core/drop_target.h) - fields follow CGameObject from 0x124, same as CCarry's. A drop target
    // shows its held item by its own frame (_dropFrame) rather than the item's, picked only in EnterViewMsg.
    public const long DropTargetDropFrameOffset = 0x1BC;   // int
    public const long DropTargetClipNameOffset = 0x1C8;    // CString: size (int32) @ +0, data ptr (int64) @ +8
    public const long DropTargetDropCursorIdOffset = 0x1F4; // CursorId

    // --- PET talk input hook ---
    public const long TextLineEnteredFunc = 0x242D6A0; // CPetConversations::textLineEntered()
    public const long ClearTextControlFunc = 0x240CED0; // CTextControl::setup() - clears the input box
    public const long TextInputFieldOffset = 0x4B0; // CPetConversations::_textInput, relative to the object itself

    // --- Mail-related fields, relative to a CGameObject (item) itself, NOT gameManager ---
    public const long ItemIsPendingMail = 0x10C;
    public const long ItemDestRoomFlags = 0x110;
    public const long ItemRoomFlags = 0x114;

    // CTreeItem layout: +0x08 _parent, +0x10 _nextSibling, +0x18 _priorSibling, +0x20 _firstChild
    // (HeaderOffset accounts for CMessageTarget's vtable pointer at +0x0.)
    private const long HeaderOffset = 0x8;
    public const long Parent = HeaderOffset + 0x00;

    // --- CPetRooms / CPetRoomsGlyph (titanic/pet_control/pet_rooms{,_glyphs}.cpp) ---
    // CPetRooms::reassignRoom's body:
    //   glyph = _glyphs.findAssignedRoom(); if (glyph) glyph->_mode = RGM_PREV_ASSIGNED_ROOM;   // mov [rax+48],2
    //   roomFlags.setRandomLocation(passClass, _elevatorBroken);                                 // reads [this+284]
    //   glyph = addRoom(roomFlags, true); if (glyph) { glyph->_mode = RGM_ASSIGNED_ROOM; ... }    // mov [rax+48],1
    // addRoom's dedup check (moduleBase+FindGlyphByFlagsFunc) walks _glyphs' linked list (list node layout:
    // node+0x08 = next, node+0x10 = pointer to the CPetRoomsGlyph payload) comparing each glyph's _roomFlags
    // (glyph+0x40) against the target, returning the matching CPetRoomsGlyph* (or falsy) in rax - a side-effect-free
    // query, callable via RemoteCaller.CallAndGetResult(rcx=&_glyphs, rdx=roomFlags).
    public const int RgmUnassigned = 0;
    public const int RgmAssignedRoom = 1;
    public const int RgmPrevAssignedRoom = 2;

    // CPetRooms's own embedded offset within CPetControl (i.e. CPetRooms's `this` == petControlAddr + this).
    public const long PetRoomsOffset = 0xFF0;

    // CPetRooms::_glyphs (a CPetGlyphs), relative to CPetRooms's own base.
    public const long PetRoomsGlyphsOffset = 0x10;

    // CPetRoomsGlyph field offsets, relative to the glyph object's own base (as returned by FindGlyphByFlagsFunc).
    public const long PetRoomsGlyphRoomFlagsOffset = 0x40; // uint
    public const long PetRoomsGlyphModeOffset = 0x48;      // RoomGlyphMode (int)

    // CPetRoomsGlyphs' internal linked-list search (used here as findGlyphByFlags): call with
    // rcx = petControlAddr + PetRoomsOffset + PetRoomsGlyphsOffset, rdx = target roomFlags (zero-extended uint).
    // Returns the matching CPetRoomsGlyph* in rax (module-relative; add mem.ModuleBase before calling).
    public const long FindGlyphByFlagsFunc = 0x2438460;
    public const long NextSibling = HeaderOffset + 0x08;
    public const long PriorSibling = HeaderOffset + 0x10;
    public const long FirstChild = HeaderOffset + 0x18;

    // CParrotNutBowlActor::_state (titanic/game/parrot_nut_bowl_actor.h) - the Pistachio Bowl puzzle's progress:
    // 0 before the nut-rustle, 1 once the parrot-eats-the-nuts animation has played, 2 once the bowl has unlocked
    // and renders pickable. Re-entering the view before the bowl is taken resets it to 0.
    public const long ParrotNutBowlActorStateOffset = 0x124;

    // CParrotNutBowlActor::_puzzleDone - the bool declared before _state, packed right after CGameObject's _visible.
    // Set for good by Ear1's first CPETGainedObjectMsg (BowlStateChangeMsg(3)); while set, the parrot never eats
    // the nuts (CEarSweetBowl::MovieEndMsg) and leaving the view no longer resets the puzzle.
    public const long ParrotNutBowlActorPuzzleDoneOffset = 0x121;
    public const int ParrotNutBowlActorStateUnlocked = 2; // bowl unlocked, ear rendered pickable

    // CGondolierFace::_flag - its only field, packed right after CGameObject's _visible. Cleared for good by
    // CGondolierMixer's StatusChangeMsg(1) when the gondolier puzzle is solved, the same moment the mixer sends the
    // Mouth its one-time CVisibleMsg. (The mixer's own _puzzleSolved is a static, with no field to read.)
    public const long GondolierFaceFlagOffset = 0x121;

    // CLight::_eyePresent (titanic/game/light.h) - true while the light fixture still holds its bulb, flipped
    // false by CLight::ActMsg("Eye Removed") once the bulb/eye is taken. The "6WTL" fixture (Room 7 / Node 6 /
    // View 4) holds Titania's Eye (Light)/Eye1.
    public const long LightEyePresentOffset = 0x194;

    // CProjectItem::loadGame(int slotId) (titanic/core/project_item.cpp) - the single path every save load (PET
    // Save/Load tab, ScummVM's own menu/launcher) and new game goes through. It does NOT replace the
    // CProjectItem or CGameManager - both live for the whole process - it destroys every child of the project
    // and re-parents freshly loaded ones under the same `this`, so every cached tree address goes stale while
    // _project itself never changes. Its prologue (8 pushes + sub rsp,0xC8 = 19 bytes) has no RIP-relative
    // operands; SaveLoadHook replays it verbatim.
    public const long ProjectLoadGameFunc = 0x23A63A0;

    // Where the startup load in CMainGameWindow::applicationStarting (selectSavegame's slot) returns to, which is how
    // SaveLoadHook tells it apart from loadGame's mid-game callers: the pending load in CMainGameWindow::draw (the PET's
    // Load and the client's own rebuild, returning to 0x246EE95) and TitanicEngine::loadGameState (ScummVM's menu,
    // 0x239C776). The game manager already exists at startup, so it can't tell them apart.
    public const long LoadGameStartupReturn = 0x246F33F;

    // CProjectItem::saveGame(int slotId, const CString &desc) - every save goes through it. Two callers:
    // TitanicEngine::saveGameState (ScummVM's menu and its autosave), returning to SaveGameEngineReturn, and the PET's
    // Save. Same prologue as loadGame (8 pushes + sub rsp,0xC8 = 19 bytes, no RIP-relative operands).
    public const long ProjectSaveGameFunc = 0x23A6190;
    public const long SaveGameEngineReturn = 0x239C7DE;

    // CProjectItem::postLoad() - called exactly once, from the tail of loadGame, after the loaded children have
    // been re-parented under the project (so the new tree is complete by the time it runs).
    public const long ProjectPostLoadFunc = 0x23A5410;

    // Target of the `lea rdx,[rip-0xCFD]` at ProjectPostLoadFunc+0x6 (the devirtualization check against
    // CProjectItem::getGameManager's address). SaveLoadHook's stub rebuilds it as an absolute mov.
    public const long ProjectPostLoadLeaTarget = 0x23A4720;

    // Events::pollEvents() (titanic/events.cpp) - entered once per pass of the game's main loop and of every nested
    // one, before that pass's events and drawing. Its prologue (6 pushes + sub rsp,0x78 + xor r12d,r12d = 15 bytes)
    // has no RIP-relative operands; GameThreadHook replays it.
    public const long EventsPollEventsFunc = 0x246B080;

    // CGameObject::playMovie(int startFrame, int endFrame, uint flags) - rcx = object, edx = start, r8d = end,
    // r9d = flags. Its prologue (7 pushes + sub rsp,0x30 = 14 bytes) has no RIP-relative operands; TravelSkipHook
    // replays it.
    public const long GameObjectPlayMovieFunc = 0x239FC10;

    // CLift::StatusChangeMsg and CPellerator::StatusChangeMsg - [start, end) of each function's code, so
    // TravelSkipHook can tell their playMovie calls apart by return address. Every playMovie call in both is a
    // direct `call`.
    public const long LiftStatusChangeMsgStart = 0x24011E0;
    public const long LiftStatusChangeMsgEnd = 0x24017B3;
    public const long PelleratorStatusChangeMsgStart = 0x2403810;
    public const long PelleratorStatusChangeMsgEnd = 0x240450C;

    // CBarbot::ActMsg (0x24192A0), the vodka sequence: the bounds check before the first of its 15 flagless playMovie
    // calls, and the one before the final locked _frames[40] call. BarbotVodkaPatch jumps from one to the other.
    public const long BarbotVodkaSkipSite = 0x2419341;
    public const long BarbotVodkaSkipTarget = 0x24195C0;

    // CBarbot::MovieFrameMsg, the "What's this?" branch (_glassContent > GG_EMPTY at the start of _frames[32] or
    // [55]): the argument setup for startTalking(this, 250580), 15 bytes ending at its call (0x24179CF). Only the
    // branch's jg at 0x241792F jumps here. BarbotPureePatch detours it.
    public const long BarbotWhatsThisSite = 0x24179C0;

    // CBarbot::MovieEndMsg, the end of _frames[32]: the call startTalking(this, 145) that sets BarbotScript state 57.
    // BarbotPureePatch NOPs it.
    public const long BarbotPuretEndTalkCall = 0x2418FBC;

    // CGameObject::startTalking(CTrueTalkNPC *npc, uint id, CViewItem *view) - rcx = this, rdx = npc, r8d = id,
    // r9 = view.
    public const long GameObjectStartTalkingFunc = 0x23A3510;

    // The two class gates on the Magazine hand-off; DeskBotMagazinePatch NOPs both conditional jumps.
    // CDeskbot::ActMsg (0x241D780): `cmp eax, 2; jle` after getPassengerClass() - "2ndClassUpgrade" needs class > 2.
    public const long DeskBotMagazineActMsgGate = 0x241D7B8;
    // DeskbotScript::scriptChanged (0x24921E0), case 140: `cmp eax, 3; jne` after getValue(1) - the payout
    // (addAssignedRoomDialogue3, 0x2492070) needs exactly Third.
    public const long DeskBotMagazineScriptGate = 0x24922CA;

    // TTnpcScript::getValue(int testNum) const - rcx = script, edx = testNum; case 1 reads the passenger class via
    // CTrueTalkManager::getPassengerClass() (0x2462000). Hooked by DeskBotClassHook.
    public const long NpcScriptGetValueFunc = 0x2464150;

    // DeskbotScript's vtable address point (the value at [script+0]); typeinfo N7Titanic13DeskbotScriptE at 0x54551D0,
    // stored by the constructor at 0x2491B89.
    public const long DeskbotScriptVtable = 0x5638D90;

    // CGameState::changeView(CViewItem *newView, CMovieClip *clip) (titanic/game_state.cpp) - every walking link,
    // scripted mover and cutscene-deferred move funnels through it, and its leaveView/preEnterView/enterView calls
    // all happen inside it. rcx = CGameState* (embedded in CGameManager at GameStateFromGameManager). Its prologue
    // (6 pushes + sub rsp,0x28 + mov rbx,rcx = 16 bytes) has no RIP-relative operands; RoomGateHook replays it.
    public const long GameStateChangeViewFunc = 0x246D160;
    public const long GameStateFromGameManager = 0xE728;

    // CGameState::_gameLocation._roomNumber, relative to CGameState (== RoomFromGameManager - GameStateFromGameManager).
    // Refreshed by CGameLocation::setView/getView, so it tracks the current room.
    public const long GameStateRoomNumberOffset = 0x18;

    // CNamedItem::findRoom()'s vtable slot - called on a view, walks _parent up to its CRoomItem (the same call
    // CGameLocation::getView makes).
    public const long NamedItemFindRoomVtableOffset = 0xE8;

    // CRoomItem::_roomNumber, relative to the room object's own base (the IDs in RoomNames.cs).
    public const long RoomItemRoomNumberOffset = 0x78;

    // CViewItem::MouseMoveMsg (titanic/core/view_item.cpp) - its hovered-link branch:
    //   0x...FF2A: mov edx,[rax+0x70] / mov rcx,[rdi+0x30] / call setCursor / jmp epilogue   (17 bytes)
    // with rax = the hovered CLinkItem*, rdi = CScreenManager*. RoomGateHook rebuilds it to show CURSOR_INVALID
    // on links into locked rooms.
    public const long ViewMouseMoveLinkCursorSite = 0x23CFF2A;
    public const long ViewMouseMoveEpilogue = 0x23CFEB7; // `mov eax,1` + pops + ret
    public const long MouseCursorSetCursorFunc = 0x2459080; // CMouseCursor::setCursor(CursorId)

    // CLinkItem field offsets, relative to the link's own base. _roomNumber/_nodeNumber/_viewNumber are the
    // link's DESTINATION; _cursorId is saved with the link, so it's never written - only the displayed cursor is
    // swapped.
    public const long LinkItemRoomNumberOffset = 0x58;
    public const long LinkItemCursorIdOffset = 0x70;

    // CViewItem::handleMouseMsg (titanic/core/view_item.cpp) - its hovered-object branch, picking the topmost
    // object's cursor:
    //   0x...FA8D: movsxd rdx,eax / mov rdx,[r12+rdx*8] / mov edx,[rdx+0x11C] / cmp edx,0xC / je next   (18 bytes)
    // with eax = idx, r12 = gameObjects' data; the setCursor call follows at the end of those bytes. "next"
    // decrements idx and loops.
    public const long ViewHandleMouseObjectCursorSite = 0x23CFA8D;
    public const long ViewHandleMouseObjectNext = 0x23CFA80;

    public const int CursorInvalid = 10; // CURSOR_INVALID (titanic/support/mouse_cursor.h)
    public const int CursorIgnore = 12;  // CURSOR_IGNORE - an object that defers to whatever's under it

    // CMovePlayerTo::_destination (titanic/moves/move_player_to.h) - a "Room.Node N.Dir" view name CString,
    // relative to the object's own base. Shared by its subclasses.
    public const long MovePlayerToDestinationOffset = 0x128;

    // CMultiMove::_viewNames[5] (titanic/moves/multi_move.h) - the views MouseButtonDownMsg changes to in order,
    // up to the first "NULL". Directly follows CMovePlayerTo::_destination, one CString (0x28) apart.
    public const long MultiMoveViewNamesOffset = 0x150;
    public const int MultiMoveViewNameCount = 5;
    public const long CStringSize = 0x28;

    // CExitLift::_viewName (titanic/moves/exit_lift.h) - the view the last exit went to. MouseButtonDownMsg
    // recomputes it from the PET's floor/elevator numbers, but leaves it unchanged for combinations it doesn't map.
    public const long ExitLiftViewNameOffset = 0x128;

    // CPetRooms::_floorNum / _elevatorNum, relative to CPetControl (PetRoomsOffset + 0x270/0x274) - the lift's
    // current floor and which of the four elevators the player is in. Read by CExitLift::MouseButtonDownMsg.
    public const long PetControlRoomsFloorNum = 0x1260;
    public const long PetControlRoomsElevatorNum = 0x1264;

    // CPetRooms::_roomNum / _sublevel (PetRoomsOffset + 0x278/0x27C), between _elevatorNum and _wellEntry/_elevatorBroken
    // (0x284). With the two above, what CPetRooms::getRoomFlags builds the player's room flags from. Not the Rooms
    // page's own glyph (+0x120), which only refreshes on a room change while that page is open.
    public const long PetControlRoomsRoomNum = 0x1268;
    public const long PetControlRoomsSublevel = 0x126C;

    // CPetRooms::_wellEntry (PetRoomsOffset + 0x280), the next field: which of the Well's three entries the player
    // last used (1-3).
    public const long PetControlRoomsWellEntry = 0x1270;

    // CExitPellerator::_statics (titanic/moves/exit_pellerator.h) - a STATIC `CExitPelleratorStatics *`, so a
    // module-relative global holding a pointer. _v2 is the stop the Pellerator is at (0 Promenade, 1 Music Room
    // Lobby, 2 Bar, 4 Top of Well, 5 Restaurant, 6 Arboretum); _isWinter picks Frozen Arboretum for stop 6.
    public const long ExitPelleratorStaticsPtrStatic = 0x5F32C90;
    public const long ExitPelleratorStaticsStopOffset = 0x28;
    public const long ExitPelleratorStaticsIsWinterOffset = 0x2C;

    // Window scanned for a name-string pointer on each tree node.
    public const long NameScanStart = HeaderOffset + 0x20;
    public const long NameScanEnd = HeaderOffset + 0x60;
    public const long NameScanStep = 0x8;
}
