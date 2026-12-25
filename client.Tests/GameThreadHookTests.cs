using Xunit;

namespace StarshipTitanicAp.Tests;

public class GameThreadHookTests
{
    [Fact]
    public void TheRealPrologueIsNoDetour() =>
        Assert.False(GameThreadHook.IsDetour(Convert.FromHexString("415541545557565348" + "83EC784531E4")));

    [Fact]
    public void AClientsDetourIsSeen() =>
        // As read from a game with a client on it (2026-12-24): jmp [rip+0], the stub's address, a nop.
        Assert.True(GameThreadHook.IsDetour(Convert.FromHexString("FF2500000000" + "00002F67180200" + "0090")));

    [Theory]
    [InlineData("FF2500000000" + "00002F67180200" + "00CC")] // not padded with nops
    [InlineData("FF2501000000" + "00002F67180200" + "0090")] // not rip+0
    [InlineData("E90000000000" + "00000000000000" + "0090")] // another kind of jump
    [InlineData("FF2500000000" + "00002F67180200")] // too short
    public void AnythingElseIsNoDetour(string hex) =>
        Assert.False(GameThreadHook.IsDetour(Convert.FromHexString(hex)));
}
