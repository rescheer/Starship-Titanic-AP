namespace StarshipTitanicAp;

/// <summary>Which of the parents the client moves items between an item is under, live.</summary>
internal enum LiveItemParent
{
    /// <summary>The PET control, which holds the inventory.</summary>
    Inventory,
    /// <summary>CMailMan.</summary>
    Mail,
    HiddenRoom,
    /// <summary>Anywhere else: at home, placed in the world, or installed.</summary>
    Elsewhere,
}

/// <summary>Turns what capture reads from the live game into what's stored for a rebuild.</summary>
internal static class SavelessCapture
{
    /// <summary>The stored entry for one item. Under one of the three parents, the item is stored there as it is. Anywhere
    /// else, its stage says what happened to it, so its home parent never has to be known:
    /// <list type="bullet">
    /// <item>Never handled (stage None): Home, where the rebuild leaves it.</item>
    /// <item>Restored to its home spot for a natural pickup: back where it came from, the way leaving its room would
    /// put it. One pulled from the mail or the hidden room goes to the hidden room, which ItemSync delivers by mail again
    /// (only granted items are restored). One pulled from an install goes to the hidden room as an installed part, as
    /// its socket or slot still holds it.</item>
    /// <item>Hidden: the hidden room.</item>
    /// <item>Held at some point (Inventory or Mail) and now placed in the world or used in a puzzle: the inventory, so it
    /// comes back as clutter rather than being lost. Fuses and Titania's parts aren't here while installed: the game
    /// parks them in the hidden room.</item>
    /// </list>
    /// <paramref name="mail"/> is the item's mail fields, used only under <see cref="LiveItemParent.Mail"/>.</summary>
    public static StoredItem Classify(LiveItemParent parent, ItemPersistedState state, StoredMail mail)
    {
        switch (parent)
        {
            case LiveItemParent.Inventory:
                return new StoredItem(ItemPlace.Inventory, state);
            case LiveItemParent.Mail:
                return new StoredItem(ItemPlace.Mail, state, mail);
            case LiveItemParent.HiddenRoom:
                return new StoredItem(ItemPlace.Hidden, state);
        }

        return state.Stage switch
        {
            ItemStage.None => new StoredItem(ItemPlace.Home, state),
            ItemStage.Hidden => new StoredItem(ItemPlace.Hidden, state),
            ItemStage.Restored => state.PulledFrom switch
            {
                ItemPulledFrom.Inventory => InInventory(state),
                ItemPulledFrom.Installed => InInventory(state) with { Place = ItemPlace.Hidden },
                ItemPulledFrom.Mail or ItemPulledFrom.Hidden =>
                    new StoredItem(ItemPlace.Hidden, new ItemPersistedState(ItemStage.Hidden, state.CheckFired, ItemPulledFrom.None)),
                _ => new StoredItem(ItemPlace.Home, new ItemPersistedState(ItemStage.None, state.CheckFired, ItemPulledFrom.None)),
            },
            _ => InInventory(state),
        };
    }

    private static StoredItem InInventory(ItemPersistedState state) =>
        new(ItemPlace.Inventory, new ItemPersistedState(ItemStage.Inventory, state.CheckFired, ItemPulledFrom.None));
}
