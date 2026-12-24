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
        // cmp edx,-1 / je pass; cmp edx,100 / je pass; cmp [rsp],startup return / jne refuse;
        // mov edx,-1; inc [mailbox+12]; jmp pass; refuse: inc [mailbox+16]; ret;
        // pass: inc [mailbox+0]; the real prologue; jmp loadGame+19.
        const string Expected =
            "49BA1111111111111111" + "83FAFF7425" + "83FA647420"
            + "49BB3FF3464201000000" + "4C391C24750B"
            + "BAFFFFFFFF" + "41FF420C" + "EB05"
            + "41FF4210" + "C3"
            + "41FF02" + "4157415641554154555756534881ECC8000000" + "FF2500000000B3633A4201000000";

        byte[] stub = SaveLoadHook.BuildLoadGameStub(Mailbox, ModuleBase + GameOffsets.ProjectLoadGameFunc,
            ModuleBase + GameOffsets.LoadGameStartupReturn);

        Assert.Equal(Expected, Convert.ToHexString(stub));
    }

    [Fact]
    public void SaveGameStubRefusesEverySave()
    {
        // mov [mailbox+24],edx; mov r11,[rsp]; mov [mailbox+32],r11; inc [mailbox+20]; ret
        const string Expected = "49BA1111111111111111" + "41895218" + "4C8B1C24" + "4D895A20" + "41FF4214" + "C3";

        Assert.Equal(Expected, Convert.ToHexString(SaveLoadHook.BuildSaveGameStub(Mailbox)));
    }
}
