using Newtonsoft.Json.Linq;
using Xunit;

namespace StarshipTitanicAp.Tests;

public class SavelessSeedTests
{
    private static Dictionary<string, object> Slot(object? format) =>
        format is null ? new() : new() { [SavelessSeed.SlotDataKey] = format };

    [Fact]
    public void AcceptsTheCurrentFormat()
    {
        Assert.Null(SavelessSeed.Refusal(Slot(1L)));
        Assert.Null(SavelessSeed.Refusal(Slot(new JValue(1))));
    }

    [Fact]
    public void RefusesAnOldSeed()
    {
        Assert.Contains("1.x client", SavelessSeed.Refusal(Slot(null)));
        Assert.Contains("1.x client", SavelessSeed.Refusal(null));
        Assert.Contains("1.x client", SavelessSeed.Refusal(Slot("junk")));
    }

    [Fact]
    public void RefusesANewerFormat() =>
        Assert.Contains("Update the client", SavelessSeed.Refusal(Slot((long)SavelessSeed.Format + 1)));
}
