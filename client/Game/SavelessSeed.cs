namespace StarshipTitanicAp;

/// <summary>Which seeds this client can play. Seeds from apworld 2.0 on carry <c>saveless_format</c> in their slot
/// data. Older seeds have none and use save files, so they stay on the 1.x client.</summary>
internal static class SavelessSeed
{
    public const string SlotDataKey = "saveless_format";

    /// <summary>The newest slot data format this client reads.</summary>
    public const int Format = 1;

    /// <summary>Null when this client can play the seed, otherwise why not, for the player.</summary>
    public static string? Refusal(IReadOnlyDictionary<string, object>? slotData)
    {
        int? format = null;
        if (slotData is not null && slotData.TryGetValue(SlotDataKey, out object? raw))
        {
            try { format = Convert.ToInt32(raw); }
            catch { /* malformed reads as missing */ }
        }

        if (format is not int f || f < 1)
            return "This seed was made with an apworld older than 2.0, which uses save files. Play it with a 1.x client.";
        if (f > Format)
            return "This seed was made with a newer apworld than this client supports. Update the client.";
        return null;
    }
}
