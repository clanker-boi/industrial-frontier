namespace IndustrialFrontier.SE2;

// Intentionally not a plugin. Concrete implementation depends on verified game hooks.
public sealed record GameCapabilities(string GameBuild, string Runtime, bool Lifecycle,
    bool InventoryRead, bool InventoryWrite, bool WorldPersistence, bool HostAuthority);

public sealed record InventoryObservation(string WorldId, string OwnerId, string InventoryId,
    string ItemId, decimal Quantity);

public interface IIntegrationProbe
{
    GameCapabilities Capabilities { get; }
    // Implementations must run on the appropriate game thread and report unsupported operations.
    InventoryObservation ReadInventory(string inventoryId, string itemId);
}
