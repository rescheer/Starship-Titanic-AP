using Xunit;

namespace StarshipTitanicAp.Tests;

/// <summary>The stubs as checked with a disassembler (capstone) when they were written. A change here needs the same
/// check again: every short jump has to land on the right instruction.</summary>
public class SaveLoadHookTests
{
    private const long Mailbox = 0x1111111111111111;
    private const long ModuleBase = 0x140000000;

    [Fact]
    public void LoadGameStubMatchesTheDisassembledOne()
    {
        // cmp [mailbox+8],Attached / jne detached;
        // cmp edx,-1 / je pass; cmp edx,100 / je pass; cmp [rsp],startup return / jne refuse;
        // mov edx,-1; inc [mailbox+12]; jmp pass; refuse: inc [mailbox+16]; ret;
        // detached: cmp edx,100 / je pass; mov [mailbox+8],Released;
        // pass: inc [mailbox+0]; the real prologue; jmp loadGame+19.
        const string Expected =
            "49BA1111111111111111" + "41837A0800752A"
            + "83FAFF7432" + "83FA64742D"
            + "49BB3FF3464201000000" + "4C391C24750B"
            + "BAFFFFFFFF" + "41FF420C" + "EB12"
            + "41FF4210" + "C3"
            + "83FA647408" + "41C7420802000000"
            + "41FF02" + "4157415641554154555756534881ECC8000000" + "FF2500000000B3633A4201000000";

        byte[] stub = SaveLoadHook.BuildLoadGameStub(Mailbox, ModuleBase + GameOffsets.ProjectLoadGameFunc,
            ModuleBase + GameOffsets.LoadGameStartupReturn);

        Assert.Equal(Expected, Convert.ToHexString(stub));
    }

    [Fact]
    public void SaveGameStubRefusesEverySaveUnlessReleased()
    {
        // cmp [mailbox+8],Released / je pass;
        // mov [mailbox+24],edx; mov r11,[rsp]; mov [mailbox+32],r11; inc [mailbox+20]; ret;
        // pass: the real prologue; jmp saveGame+19.
        const string Expected =
            "49BA1111111111111111" + "41837A08027411"
            + "41895218" + "4C8B1C24" + "4D895A20" + "41FF4214" + "C3"
            + "4157415641554154555756534881ECC8000000" + "FF2500000000A3613A4201000000";

        byte[] stub = SaveLoadHook.BuildSaveGameStub(Mailbox, ModuleBase + GameOffsets.ProjectSaveGameFunc);

        Assert.Equal(Expected, Convert.ToHexString(stub));
    }
}
