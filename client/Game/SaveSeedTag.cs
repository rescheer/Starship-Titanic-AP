namespace StarshipTitanicAp;

/// <summary>The AP seed tag stored on a save's BeamBridge item, which <see cref="SaveSeedGuard"/> uses to tell
/// whether a save belongs to the connected seed.</summary>
public static class SaveSeedTag
{
    private const string BeamBridgeItemName = "BeamBridge";

    /// <summary>Deterministic positive tag for a seed_name + slot name pair (so two Starship Titanic slots in the same
    /// seed get different tags): an FNV-1a hash reduced to [1, 16,000,000], an integer a 32-bit float represents
    /// exactly. 0 means "untagged".</summary>
    public static long ComputeSeedTag(string seedName, string slotName)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in $"{seedName}\0{slotName}")
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        return unchecked((long)(hash % 16_000_000UL) + 1);
    }

    /// <summary>Locates the BeamBridge item via a full carry-item tree walk.</summary>
    public static long? FindBeamBridgeAddress(MemoryReader mem, long project)
    {
        foreach (CarryItemLocation item in GameState.FindAllCarryItems(mem, project))
        {
            if (string.Equals(item.Name, BeamBridgeItemName, StringComparison.OrdinalIgnoreCase))
                return item.Address;
        }
        return null;
    }

    /// <summary>Reads back the tag written by <see cref="WriteSeedTag"/>, decoding it as the double
    /// value it was stored as (not as raw 64-bit bits).</summary>
    public static long? ReadStoredSeedTag(MemoryReader mem, long beamBridgeAddr)
    {
        long? raw = mem.ReadInt64(beamBridgeAddr + GameOffsets.GameObjectUnused3Offset);
        if (raw is null)
            return null;

        double value = BitConverter.Int64BitsToDouble(raw.Value);
        if (double.IsNaN(value) || double.IsInfinity(value))
            return null;

        return (long)Math.Round(value);
    }

    /// <summary>Stores tag as the double value it numerically represents, not as raw 64-bit bits.</summary>
    public static bool WriteSeedTag(MemoryReader mem, long beamBridgeAddr, long tag) =>
        mem.WriteInt64(beamBridgeAddr + GameOffsets.GameObjectUnused3Offset, BitConverter.DoubleToInt64Bits(tag));

    /// <summary>The stored generation this game was last captured at, kept on BeamBridge's _unused2 as generation + 1,
    /// so a client that attaches to a running game can carry on capturing it (see <see cref="SavelessSync"/>). Null
    /// when the game isn't being captured: 0, as in every save, or unreadable. Only lives in memory, as a saveless game
    /// is never saved.</summary>
    public static long? ReadCaptureGeneration(MemoryReader mem, long beamBridgeAddr)
    {
        if (mem.ReadInt64(beamBridgeAddr + GameOffsets.GameObjectUnused2Offset) is not long raw)
            return null;
        double value = BitConverter.Int64BitsToDouble(raw);
        return double.IsFinite(value) && value >= 1 && value <= MaxCaptureMarker && value == Math.Floor(value)
            ? (long)value - 1
            : null;
    }

    /// <summary>Records the generation <see cref="ReadCaptureGeneration"/> reads.</summary>
    public static bool WriteCaptureGeneration(MemoryReader mem, long beamBridgeAddr, long generation) =>
        generation >= 0 && generation < MaxCaptureMarker
        && mem.WriteInt64(beamBridgeAddr + GameOffsets.GameObjectUnused2Offset, BitConverter.DoubleToInt64Bits(generation + 1));

    // The largest integer a 32-bit float holds exactly, as for the seed tag, though this field is never saved.
    private const long MaxCaptureMarker = 1 << 24;
}
