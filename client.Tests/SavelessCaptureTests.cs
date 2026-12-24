using Xunit;

namespace StarshipTitanicAp.Tests;

public class SavelessCaptureTests
{
    private static readonly StoredMail AtLobby = new(Visible: false, Pending: false, 0, 838001);

    private static ItemPersistedState State(ItemStage stage, bool checkFired = false, ItemPulledFrom pulledFrom = ItemPulledFrom.None,
        bool toolPlaced = false) => new(stage, checkFired, pulledFrom, toolPlaced);

    [Fact]
    public void TheThreeParentsKeepTheStateAsItIs()
    {
        ItemPersistedState restored = new(ItemStage.Restored, true, ItemPulledFrom.Inventory, ReshowSibling: true);

        Assert.Equal(new StoredItem(ItemPlace.Inventory, restored),
            SavelessCapture.Classify(LiveItemParent.Inventory, restored, AtLobby));
        Assert.Equal(new StoredItem(ItemPlace.Hidden, State(ItemStage.Hidden, true)),
            SavelessCapture.Classify(LiveItemParent.HiddenRoom, State(ItemStage.Hidden, true), AtLobby));
    }

    [Fact]
    public void MailKeepsItsFields()
    {
        ItemPersistedState delivered = State(ItemStage.Mail, true, toolPlaced: true);
        Assert.Equal(new StoredItem(ItemPlace.Mail, delivered, AtLobby),
            SavelessCapture.Classify(LiveItemParent.Mail, delivered, AtLobby));
    }

    [Fact]
    public void MailFieldsAreDroppedOutsideTheMail()
    {
        StoredItem stored = SavelessCapture.Classify(LiveItemParent.Inventory, State(ItemStage.Inventory, true), AtLobby);
        Assert.Null(stored.Mail);
    }

    [Fact]
    public void AnUntouchedItemStaysHome()
    {
        Assert.Equal(StoredItem.Untouched,
            SavelessCapture.Classify(LiveItemParent.Elsewhere, ItemPersistedState.None, default));
    }

    [Fact]
    public void AnItemHeldThenPlacedComesBackToTheInventory()
    {
        StoredItem expected = new(ItemPlace.Inventory, State(ItemStage.Inventory, true));
        Assert.Equal(expected, SavelessCapture.Classify(LiveItemParent.Elsewhere, State(ItemStage.Inventory, true), default));
        Assert.Equal(expected, SavelessCapture.Classify(LiveItemParent.Elsewhere, State(ItemStage.Mail, true, toolPlaced: true), default));
    }

    [Fact]
    public void RestoredItemsGoBackWhereTheyCameFrom()
    {
        Assert.Equal(new StoredItem(ItemPlace.Inventory, State(ItemStage.Inventory, true)),
            SavelessCapture.Classify(LiveItemParent.Elsewhere,
                new ItemPersistedState(ItemStage.Restored, true, ItemPulledFrom.Inventory, ReshowSibling: true), default));
        Assert.Equal(new StoredItem(ItemPlace.Inventory, State(ItemStage.Inventory, false)),
            SavelessCapture.Classify(LiveItemParent.Elsewhere,
                new ItemPersistedState(ItemStage.Restored, false, ItemPulledFrom.Installed, InstalledVisible: true, InstalledFlag: true), default));
        Assert.Equal(new StoredItem(ItemPlace.Hidden, State(ItemStage.Hidden, true)),
            SavelessCapture.Classify(LiveItemParent.Elsewhere, State(ItemStage.Restored, true, ItemPulledFrom.Mail, toolPlaced: true), default));
        Assert.Equal(new StoredItem(ItemPlace.Hidden, State(ItemStage.Hidden, false)),
            SavelessCapture.Classify(LiveItemParent.Elsewhere, State(ItemStage.Restored, false, ItemPulledFrom.Hidden), default));
    }

    [Fact]
    public void AHiddenItemOutsideTheHiddenRoomIsStoredHidden()
    {
        Assert.Equal(new StoredItem(ItemPlace.Hidden, State(ItemStage.Hidden, true)),
            SavelessCapture.Classify(LiveItemParent.Elsewhere, State(ItemStage.Hidden, true), default));
    }

    [Fact]
    public void EveryCaptureEncodes()
    {
        // Whatever capture produces, the items key accepts.
        var items = new Dictionary<string, StoredItem>();
        int n = 0;
        foreach (LiveItemParent parent in Enum.GetValues<LiveItemParent>())
        foreach (ItemStage stage in Enum.GetValues<ItemStage>())
        foreach (ItemPulledFrom from in Enum.GetValues<ItemPulledFrom>())
            items[$"item{n++}"] = SavelessCapture.Classify(parent, State(stage, true, from), AtLobby);
        Assert.Equal(items.Where(i => i.Value != StoredItem.Untouched).Count(),
            SavelessState.DecodeItems(SavelessState.EncodeItems(items)).Count);
    }
}
