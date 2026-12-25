namespace StarshipTitanicAp;

/// <summary>Detects in-process save loads, which swap out the object tree under the same CProjectItem/CGameManager,
/// and keeps the player's own saves out of reach of the slot's game.
///
/// Three detours, each writing to a remote mailbox. What they do depends on the mode at [mailbox+8]:
///   Attached (a client is attached):
///     loadGame entry -> refuses any slot but -1 (new game) and the rebuild's slot, else bumps [mailbox+0] "loads
///                       started" and runs the real function. A refused startup load (the startup save dialog, or
///                       ScummVM's launcher) becomes a new game, as there's no game to go back to, and bumps
///                       [mailbox+12]; a refused mid-game load returns at once, leaving the game as it was, and bumps
///                       [mailbox+16].
///     saveGame entry -> refuses every save: writes the slot to [mailbox+24] and the caller's return address to
///                       [mailbox+32], bumps [mailbox+20] and returns.
///   Held (the client detached, leaving the slot's game running): every load runs, and saves are refused as above.
///                       A load of any slot but the rebuild's replaces the slot's game, so it switches to Released.
///   Released: every load and save runs.
///   postLoad entry   -> [mailbox+4] "loads finished" (the new tree is fully re-parented by this point), in every mode.
/// started > finished means a load is mid-flight and the tree must not be touched; a change in finished means
/// every cached address must be dropped and re-resolved. A refused load never bumps "started", so it can't look
/// like a load in flight.
///
/// Installed all or nothing: the client syncs no game it can't protect the saves of. A client that finds the detours
/// an earlier one left on detaching (held, or released since) takes them over. Detours a client left when it died,
/// still Attached, aren't: its other hooks are still in the game too, so the game has to restart.
///
/// All three stolen prologues are checked byte-for-byte against the expected ScummVM 2.9.1 build before patching.</summary>
public static class SaveLoadHook
{
    // loadGame and saveGame: push r15/r14/r13/r12/rbp/rdi/rsi/rbx; sub rsp,0xC8 - no RIP-relative operands, replayed
    // verbatim.
    private static readonly byte[] LoadGameExpectedBytes =
    {
        0x41, 0x57, 0x41, 0x56, 0x41, 0x55, 0x41, 0x54, 0x55, 0x57, 0x56, 0x53,
        0x48, 0x81, 0xEC, 0xC8, 0x00, 0x00, 0x00,
    };

    private static readonly byte[] SaveGameExpectedBytes = LoadGameExpectedBytes;

    // postLoad: push r12; sub rsp,0x20; lea rdx,[rip-0xCFD]; mov rax,[rcx] - the lea is rebuilt as an absolute
    // mov rdx,imm64 (see GameOffsets.ProjectPostLoadLeaTarget).
    private static readonly byte[] PostLoadExpectedBytes =
    {
        0x41, 0x54, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x8D, 0x15, 0x03, 0xF3, 0xFF, 0xFF, 0x48, 0x8B, 0x01,
    };

    /// <summary>The only slots a load may use while a client is attached: a new game, and the rebuild.</summary>
    private const int NewGameSlot = -1;

    private const int ModeAttached = 0;
    private const int ModeHeld = 1;
    private const int ModeReleased = 2;

    private const int LoadsStartedOffset = 0;
    private const int LoadsFinishedOffset = 4;
    private const int ModeOffset = 8;
    private const int StartupLoadsReplacedOffset = 12;
    private const int LoadsRefusedOffset = 16;
    private const int SavesRefusedOffset = 20;
    private const int LastRefusedSaveSlotOffset = 24;
    private const int LastRefusedSaveCallerOffset = 32;
    private const int MailboxTotalSize = 40;

    private const int DetourJumpLength = 14;

    private static bool _installed;
    private static long _loadGameAddr;
    private static long _postLoadAddr;
    private static long _saveGameAddr;
    private static long _loadGameStubAddr;
    private static long _postLoadStubAddr;
    private static long _saveGameStubAddr;
    private static long _mailboxAddr;
    private static long _moduleBase;
    private static int _lastSeenFinished;
    private static int _lastSeenStartupReplaced;
    private static int _lastSeenLoadsRefused;
    private static int _lastSeenSavesRefused;

    public static bool IsInstalled => _installed;

    /// <summary>Installs the detours, or takes over the ones an earlier client left (<paramref name="adopted"/>).</summary>
    public static bool Install(MemoryReader mem, out bool adopted)
    {
        adopted = false;
        if (_installed)
            return true;
        if (!mem.IsAttached)
            return false;

        long loadGameAddr = mem.ModuleBase + GameOffsets.ProjectLoadGameFunc;
        long postLoadAddr = mem.ModuleBase + GameOffsets.ProjectPostLoadFunc;
        long saveGameAddr = mem.ModuleBase + GameOffsets.ProjectSaveGameFunc;

        if (!HasBytes(mem, loadGameAddr, LoadGameExpectedBytes)
            || !HasBytes(mem, postLoadAddr, PostLoadExpectedBytes)
            || !HasBytes(mem, saveGameAddr, SaveGameExpectedBytes))
        {
            adopted = TryAdopt(mem, loadGameAddr, postLoadAddr, saveGameAddr);
            return adopted;
        }

        var allocated = new List<long>();
        long Allocate(byte[] bytes)
        {
            long addr = RemoteCaller.AllocateAndWrite(mem, bytes);
            if (addr != 0)
                allocated.Add(addr);
            return addr;
        }
        bool Fail()
        {
            foreach (long addr in allocated)
                RemoteCaller.FreeRemoteMemory(mem, addr);
            return false;
        }

        long mailboxAddr = Allocate(new byte[MailboxTotalSize]); // all zero: Attached, nothing counted
        if (mailboxAddr == 0)
            return Fail();

        long loadGameStubAddr = Allocate(BuildLoadGameStub(mailboxAddr, loadGameAddr,
            mem.ModuleBase + GameOffsets.LoadGameStartupReturn));
        long postLoadStubAddr = Allocate(BuildPostLoadStub(mailboxAddr, postLoadAddr,
            mem.ModuleBase + GameOffsets.ProjectPostLoadLeaTarget));
        long saveGameStubAddr = Allocate(BuildSaveGameStub(mailboxAddr, saveGameAddr));
        if (loadGameStubAddr == 0 || postLoadStubAddr == 0 || saveGameStubAddr == 0)
            return Fail();

        // Saves first: once loads are hooked the game counts as protected, so saves must already be.
        if (!mem.WriteBytes(saveGameAddr, BuildDetour(saveGameStubAddr, SaveGameExpectedBytes.Length)))
            return Fail();
        if (!mem.WriteBytes(postLoadAddr, BuildDetour(postLoadStubAddr, PostLoadExpectedBytes.Length)))
        {
            mem.WriteBytes(saveGameAddr, SaveGameExpectedBytes);
            return Fail();
        }
        if (!mem.WriteBytes(loadGameAddr, BuildDetour(loadGameStubAddr, LoadGameExpectedBytes.Length)))
        {
            mem.WriteBytes(postLoadAddr, PostLoadExpectedBytes);
            mem.WriteBytes(saveGameAddr, SaveGameExpectedBytes);
            return Fail();
        }

        Remember(mem, loadGameAddr, postLoadAddr, saveGameAddr, loadGameStubAddr, postLoadStubAddr, saveGameStubAddr,
            mailboxAddr, new byte[MailboxTotalSize]);
        return true;
    }

    /// <summary>Takes over detours an earlier client left on detaching, if all three are exactly what this client would
    /// build around one mailbox, and sets them back to Attached. Anything else fails: another build's stubs, a mix, or
    /// detours still Attached, left by a client that died.</summary>
    private static bool TryAdopt(MemoryReader mem, long loadGameAddr, long postLoadAddr, long saveGameAddr)
    {
        if (ReadDetourTarget(mem, loadGameAddr, LoadGameExpectedBytes.Length) is not { } loadGameStubAddr
            || ReadDetourTarget(mem, postLoadAddr, PostLoadExpectedBytes.Length) is not { } postLoadStubAddr
            || ReadDetourTarget(mem, saveGameAddr, SaveGameExpectedBytes.Length) is not { } saveGameStubAddr)
            return false;

        // The load stub opens with mov r10, imm64: the mailbox.
        byte[]? head = mem.ReadBytes(loadGameStubAddr, 10);
        if (head is not [0x49, 0xBA, ..])
            return false;
        long mailboxAddr = BitConverter.ToInt64(head, 2);

        if (!HasBytes(mem, loadGameStubAddr,
                BuildLoadGameStub(mailboxAddr, loadGameAddr, mem.ModuleBase + GameOffsets.LoadGameStartupReturn))
            || !HasBytes(mem, postLoadStubAddr,
                BuildPostLoadStub(mailboxAddr, postLoadAddr, mem.ModuleBase + GameOffsets.ProjectPostLoadLeaTarget))
            || !HasBytes(mem, saveGameStubAddr, BuildSaveGameStub(mailboxAddr, saveGameAddr)))
            return false;

        // Still Attached: the earlier client died without detaching, which also left its other hooks in the game,
        // where no client can install them again. Taking this one over would let syncing run without them (calls
        // into the game on a remote thread, among others), so the game has to restart, as before.
        byte[]? mailbox = mem.ReadBytes(mailboxAddr, MailboxTotalSize);
        if (mailbox is null || BitConverter.ToInt32(mailbox, ModeOffset) == ModeAttached)
            return false;
        if (!mem.WriteInt32(mailboxAddr + ModeOffset, ModeAttached))
            return false;
        // Counted from where the earlier client left off, so its loads and refusals aren't reported again.

        Remember(mem, loadGameAddr, postLoadAddr, saveGameAddr, loadGameStubAddr, postLoadStubAddr, saveGameStubAddr,
            mailboxAddr, mailbox);
        return true;
    }

    private static void Remember(MemoryReader mem, long loadGameAddr, long postLoadAddr, long saveGameAddr,
        long loadGameStubAddr, long postLoadStubAddr, long saveGameStubAddr, long mailboxAddr, byte[] mailbox)
    {
        _installed = true;
        _loadGameAddr = loadGameAddr;
        _postLoadAddr = postLoadAddr;
        _saveGameAddr = saveGameAddr;
        _loadGameStubAddr = loadGameStubAddr;
        _postLoadStubAddr = postLoadStubAddr;
        _saveGameStubAddr = saveGameStubAddr;
        _mailboxAddr = mailboxAddr;
        _moduleBase = mem.ModuleBase;
        _lastSeenFinished = BitConverter.ToInt32(mailbox, LoadsFinishedOffset);
        _lastSeenStartupReplaced = BitConverter.ToInt32(mailbox, StartupLoadsReplacedOffset);
        _lastSeenLoadsRefused = BitConverter.ToInt32(mailbox, LoadsRefusedOffset);
        _lastSeenSavesRefused = BitConverter.ToInt32(mailbox, SavesRefusedOffset);
    }

    private static void Forget()
    {
        _installed = false;
        _loadGameAddr = 0;
        _postLoadAddr = 0;
        _saveGameAddr = 0;
        _loadGameStubAddr = 0;
        _postLoadStubAddr = 0;
        _saveGameStubAddr = 0;
        _mailboxAddr = 0;
        _moduleBase = 0;
        _lastSeenFinished = 0;
        _lastSeenStartupReplaced = 0;
        _lastSeenLoadsRefused = 0;
        _lastSeenSavesRefused = 0;
    }

    /// <summary>Restores all three functions and frees the stubs.</summary>
    public static bool Uninstall(MemoryReader mem)
    {
        if (!_installed)
            return false;

        // Loads first, the reverse of Install, so saves stay refused until loads are no longer.
        bool restored = mem.WriteBytes(_loadGameAddr, LoadGameExpectedBytes);
        restored &= mem.WriteBytes(_postLoadAddr, PostLoadExpectedBytes);
        restored &= mem.WriteBytes(_saveGameAddr, SaveGameExpectedBytes);
        RemoteCaller.FreeRemoteMemory(mem, _loadGameStubAddr);
        RemoteCaller.FreeRemoteMemory(mem, _postLoadStubAddr);
        RemoteCaller.FreeRemoteMemory(mem, _saveGameStubAddr);
        RemoteCaller.FreeRemoteMemory(mem, _mailboxAddr);

        Forget();
        return restored;
    }

    /// <summary>For detaching while the slot's game runs: leaves the detours in the game, with loads allowed and saves
    /// still refused until a load replaces the slot's game, so the player's saves can't take it in the meantime. The
    /// next client takes the detours over. False if the mode couldn't be set, which leaves loads refused too.</summary>
    public static bool Hold(MemoryReader mem)
    {
        if (!_installed)
            return false;
        bool held = mem.WriteInt32(_mailboxAddr + ModeOffset, ModeHeld);
        Forget();
        return held;
    }

    public enum LoadState { Idle, Loading, JustLoaded }

    /// <summary>Loading while a load has started but not reached postLoad; JustLoaded exactly once per completed
    /// load. A load already in flight when the hook was installed only bumps "finished", so started &lt; finished
    /// is treated as not loading rather than stuck.</summary>
    public static LoadState Poll(MemoryReader mem)
    {
        if (!_installed)
            return LoadState.Idle;

        byte[]? raw = mem.ReadBytes(_mailboxAddr, 8);
        if (raw is null)
            return LoadState.Idle;

        int started = BitConverter.ToInt32(raw, LoadsStartedOffset);
        int finished = BitConverter.ToInt32(raw, LoadsFinishedOffset);

        if (finished != _lastSeenFinished)
        {
            _lastSeenFinished = finished;
            return LoadState.JustLoaded;
        }
        return started > finished ? LoadState.Loading : LoadState.Idle;
    }

    /// <summary>What the hook refused since the last call. <see cref="LastSaveWasAutosave"/> says whether the last
    /// refused save was ScummVM's autosave.</summary>
    public readonly record struct Refusals(int StartupLoadsReplaced, int LoadsRefused, int SavesRefused, bool LastSaveWasAutosave)
    {
        public bool Any => StartupLoadsReplaced > 0 || LoadsRefused > 0 || SavesRefused > 0;
    }

    /// <summary>The loads and saves refused since the last call.</summary>
    public static Refusals PollRefusals(MemoryReader mem)
    {
        if (!_installed)
            return default;

        byte[]? raw = mem.ReadBytes(_mailboxAddr, MailboxTotalSize);
        if (raw is null)
            return default;

        int startupReplaced = BitConverter.ToInt32(raw, StartupLoadsReplacedOffset);
        int loadsRefused = BitConverter.ToInt32(raw, LoadsRefusedOffset);
        int savesRefused = BitConverter.ToInt32(raw, SavesRefusedOffset);
        int lastSaveSlot = BitConverter.ToInt32(raw, LastRefusedSaveSlotOffset);
        long lastSaveCaller = BitConverter.ToInt64(raw, LastRefusedSaveCallerOffset);

        var result = new Refusals(
            startupReplaced - _lastSeenStartupReplaced,
            loadsRefused - _lastSeenLoadsRefused,
            savesRefused - _lastSeenSavesRefused,
            IsAutosave(lastSaveSlot, lastSaveCaller));
        _lastSeenStartupReplaced = startupReplaced;
        _lastSeenLoadsRefused = loadsRefused;
        _lastSeenSavesRefused = savesRefused;
        return result;
    }

    /// <summary>ScummVM autosaves through TitanicEngine::saveGameState to slot 0. Its menu's Save comes the same way,
    /// but its save dialog keeps slot 0 for the autosave, so a save there from that caller is taken as one.</summary>
    private static bool IsAutosave(int slot, long caller) =>
        slot == 0 && caller == _moduleBase + GameOffsets.SaveGameEngineReturn;

    // ------------------------------------------------------------------
    // Stub construction
    // ------------------------------------------------------------------

    private static bool HasBytes(MemoryReader mem, long addr, byte[] expected)
    {
        byte[]? actual = mem.ReadBytes(addr, expected.Length);
        return actual is not null && actual.AsSpan().SequenceEqual(expected);
    }

    /// <summary>14-byte absolute far jmp, NOP-padded to the stolen length.</summary>
    private static byte[] BuildDetour(long stubAddr, int length)
    {
        byte[] detour = new byte[length];
        detour[0] = 0xFF; detour[1] = 0x25; // jmp qword ptr [rip+0]
        BitConverter.GetBytes(stubAddr).CopyTo(detour, 6);
        for (int i = DetourJumpLength; i < length; i++)
            detour[i] = 0x90;
        return detour;
    }

    /// <summary>Where a detour <see cref="BuildDetour"/> made jumps, or null if the bytes aren't one.</summary>
    private static long? ReadDetourTarget(MemoryReader mem, long addr, int length)
    {
        byte[]? bytes = mem.ReadBytes(addr, length);
        if (bytes is null)
            return null;
        long target = BitConverter.ToInt64(bytes, 6);
        return target != 0 && bytes.AsSpan().SequenceEqual(BuildDetour(target, length)) ? target : null;
    }

    /// <summary>mov r10, imm64 (the mailbox) - r10 and r11 are volatile and unused at all three function entries.</summary>
    private static void AppendLoadMailbox(List<byte> b, long mailboxAddr)
    {
        b.AddRange(new byte[] { 0x49, 0xBA });
        b.AddRange(BitConverter.GetBytes(mailboxAddr));
    }

    /// <summary>inc dword ptr [r10 + offset]</summary>
    private static void AppendIncrement(List<byte> b, int offset)
    {
        if (offset == 0)
            b.AddRange(new byte[] { 0x41, 0xFF, 0x02 });
        else
            b.AddRange(new byte[] { 0x41, 0xFF, 0x42, (byte)offset });
    }

    /// <summary>cmp dword ptr [r10 + 8], mode</summary>
    private static void AppendCompareMode(List<byte> b, int mode) =>
        b.AddRange(new byte[] { 0x41, 0x83, 0x7A, ModeOffset, (byte)mode });

    private static void AppendJmpAbsolute(List<byte> b, long target)
    {
        b.AddRange(new byte[] { 0xFF, 0x25, 0x00, 0x00, 0x00, 0x00 }); // jmp qword ptr [rip+0]
        b.AddRange(BitConverter.GetBytes(target));
    }

    /// <summary>Emits a short jump with a placeholder, returning where its displacement goes.</summary>
    private static int AppendShortJump(List<byte> b, byte opcode)
    {
        b.Add(opcode);
        b.Add(0);
        return b.Count - 1;
    }

    /// <summary>Points the short jump at <paramref name="displacementAt"/> to the end of what's emitted so far.</summary>
    private static void BindHere(List<byte> b, int displacementAt)
    {
        int displacement = b.Count - (displacementAt + 1);
        if (displacement > sbyte.MaxValue)
            throw new InvalidOperationException("short jump out of range");
        b[displacementAt] = (byte)displacement;
    }

    internal static byte[] BuildLoadGameStub(long mailboxAddr, long loadGameAddr, long startupReturnAddr)
    {
        const byte Je = 0x74, Jne = 0x75, Jmp = 0xEB;
        var b = new List<byte>();
        AppendLoadMailbox(b, mailboxAddr);

        AppendCompareMode(b, ModeAttached);
        int toDetached = AppendShortJump(b, Jne);

        b.AddRange(new byte[] { 0x83, 0xFA, unchecked((byte)NewGameSlot) });   // cmp edx, -1
        int toPassNewGame = AppendShortJump(b, Je);
        b.AddRange(new byte[] { 0x83, 0xFA, (byte)RebuildLoader.SaveSlot });    // cmp edx, 100
        int toPassRebuild = AppendShortJump(b, Je);

        b.AddRange(new byte[] { 0x49, 0xBB });                                  // mov r11, imm64 (the startup return)
        b.AddRange(BitConverter.GetBytes(startupReturnAddr));
        b.AddRange(new byte[] { 0x4C, 0x39, 0x1C, 0x24 });                      // cmp [rsp], r11
        int toRefuse = AppendShortJump(b, Jne);

        // At startup: a new game instead, which the client then swaps for the slot's game.
        b.AddRange(new byte[] { 0xBA, 0xFF, 0xFF, 0xFF, 0xFF });                // mov edx, -1
        AppendIncrement(b, StartupLoadsReplacedOffset);
        int toPassReplaced = AppendShortJump(b, Jmp);

        // Mid-game: return before preLoad() and clear(), so the game carries on. Neither caller reads a result.
        BindHere(b, toRefuse);
        AppendIncrement(b, LoadsRefusedOffset);
        b.Add(0xC3);                                                            // ret

        // Held or Released: the load runs. Unless it's the rebuild, it replaces the slot's game, so saves are free.
        BindHere(b, toDetached);
        b.AddRange(new byte[] { 0x83, 0xFA, (byte)RebuildLoader.SaveSlot });    // cmp edx, 100
        int toPassDetachedRebuild = AppendShortJump(b, Je);
        b.AddRange(new byte[] { 0x41, 0xC7, 0x42, ModeOffset });                // mov dword [r10+8], Released
        b.AddRange(BitConverter.GetBytes(ModeReleased));

        BindHere(b, toPassNewGame);
        BindHere(b, toPassRebuild);
        BindHere(b, toPassReplaced);
        BindHere(b, toPassDetachedRebuild);
        AppendIncrement(b, LoadsStartedOffset);
        b.AddRange(LoadGameExpectedBytes); // replay the real prologue
        AppendJmpAbsolute(b, loadGameAddr + LoadGameExpectedBytes.Length);
        return b.ToArray();
    }

    private static byte[] BuildPostLoadStub(long mailboxAddr, long postLoadAddr, long leaTarget)
    {
        var b = new List<byte>();
        AppendLoadMailbox(b, mailboxAddr);
        AppendIncrement(b, LoadsFinishedOffset);

        b.AddRange(new byte[] { 0x41, 0x54 });             // push r12
        b.AddRange(new byte[] { 0x48, 0x83, 0xEC, 0x20 }); // sub rsp, 0x20
        b.AddRange(new byte[] { 0x48, 0xBA });             // mov rdx, imm64 (replaces the RIP-relative lea)
        b.AddRange(BitConverter.GetBytes(leaTarget));
        b.AddRange(new byte[] { 0x48, 0x8B, 0x01 });       // mov rax, [rcx]

        AppendJmpAbsolute(b, postLoadAddr + PostLoadExpectedBytes.Length);
        return b.ToArray();
    }

    /// <summary>Refuses the save outright unless the mode is Released: saveGame returns nothing, and neither caller
    /// looks at the file.</summary>
    internal static byte[] BuildSaveGameStub(long mailboxAddr, long saveGameAddr)
    {
        const byte Je = 0x74;
        var b = new List<byte>();
        AppendLoadMailbox(b, mailboxAddr);
        AppendCompareMode(b, ModeReleased);
        int toPass = AppendShortJump(b, Je);

        b.AddRange(new byte[] { 0x41, 0x89, 0x52, LastRefusedSaveSlotOffset });   // mov [r10+24], edx
        b.AddRange(new byte[] { 0x4C, 0x8B, 0x1C, 0x24 });                       // mov r11, [rsp]
        b.AddRange(new byte[] { 0x4D, 0x89, 0x5A, LastRefusedSaveCallerOffset }); // mov [r10+32], r11
        AppendIncrement(b, SavesRefusedOffset); // last, so the slot and caller are there when the count moves
        b.Add(0xC3);                                                             // ret

        BindHere(b, toPass);
        b.AddRange(SaveGameExpectedBytes); // replay the real prologue
        AppendJmpAbsolute(b, saveGameAddr + SaveGameExpectedBytes.Length);
        return b.ToArray();
    }
}
