using System.Collections.Immutable;
using System.Reflection;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.UI.PropertyInspector;

namespace IndustrialFrontier.SE2.Plugin;

// DEV BUILD ONLY (Configuration=Dev): the legacy Debug Menu entry (IF_R00_LEDGER_DEBUG, needs developer mode).
// Listed only in the Dev item group of PluginSources.props; never part of the Player plugin.

/// <summary>Read-only inspector properties and two buttons using metadata for our own public members.</summary>
internal sealed class LedgerDebugEntry(Action<LedgerHostAction, long> command) : IAccessible
{
    private sealed record View(string Mode, string Revision, string Station, string Balances, string Warning, string Status, long ObservedRevision);
    private volatile View view = new("Unloaded", "—", "—", "—", "", "", -1);

    public string Mode => view.Mode;
    public string Revision => view.Revision;
    public string Station => view.Station;
    public string SimulatedBalances => view.Balances;
    public string Warning => view.Warning;
    public string Status => view.Status;

    public void Initialize() => command(LedgerHostAction.Initialize, view.ObservedRevision);
    public void AdvanceOneTick() => command(LedgerHostAction.Advance, view.ObservedRevision);

    public bool UpdateValues(LedgerSnapshot snapshot, string? feedback = null)
    {
        var data = snapshot.Ledger?.State;
        var station = data?.Stations.FirstOrDefault(item => item.Id == data.Location);
        var next = new View(snapshot.Mode.ToString(),
            snapshot.Ledger is null ? "—" : FormattableString.Invariant($"{snapshot.Revision}"),
            station is null ? "—" : FormattableString.Invariant($"{station.Name} · stock {station.Stock}/{station.Capacity}"),
            data is null || station is null ? "—" : FormattableString.Invariant(
                $"Player credits {data.Credits:0.00} · cargo {data.Cargo}/{data.CargoCapacity} · station credits {station.Credits:0.00} · tick {data.Tick}"),
            snapshot.Mode == LedgerSessionMode.Uninitialized
                ? "This save has no Industrial Frontier ledger. Select Initialize to start a new ledger."
                : LedgerMessages.For(snapshot.Mode) ?? "",
            feedback ?? view.Status, snapshot.Revision);
        if (next == view) return false;
        view = next;
        return true;
    }

    public AccessibleTypeInfo GetTypeInfo() => Metadata.TypeInfo;

    private static class Metadata
    {
        public static readonly AccessibleTypeInfo TypeInfo = Build();

        private static AccessibleTypeInfo Build()
        {
            var type = typeof(LedgerDebugEntry);
            var members = new List<(string Name, IMemberAccessor Accessor)>();
            var order = ImmutableDictionary.CreateBuilder<MemberInfo, int>();
            var attributes = ImmutableDictionary.CreateBuilder<MemberInfo, ListReader<Attribute>>();

            void AddText(string name, string label, ClassMemberAccessor<LedgerDebugEntry, string>.GetMemberValue read)
            {
                var property = type.GetProperty(name)!;
                members.Add((name, new ClassMemberAccessor<LedgerDebugEntry, string>(name, name,
                    SerializerFormatSet.None, property, typeof(string), null, read, null, null)));
                order.Add(property, order.Count);
                attributes.Add(property, new List<Attribute> { new LabelAttribute(label) });
            }

            void AddButton(string name, string label)
            {
                var method = type.GetMethod(name)!;
                order.Add(method, order.Count);
                attributes.Add(method, new List<Attribute> { new ButtonAttribute(label) });
            }

            AddText(nameof(Mode), "Mode", model => model.Mode);
            AddText(nameof(Revision), "Revision", model => model.Revision);
            AddText(nameof(Station), "Current station", model => model.Station);
            AddText(nameof(SimulatedBalances), "Simulated balances", model => model.SimulatedBalances);
            AddText(nameof(Warning), "World data", model => model.Warning);
            AddText(nameof(Status), "Last action", model => model.Status);
            AddButton(nameof(Initialize), "Initialize world ledger");
            AddButton(nameof(AdvanceOneTick), "Advance one tick");
            return new AccessibleTypeInfo(type, null, members, order.ToImmutable(),
                ImmutableDictionary<MemberInfo, string?>.Empty, attributes.ToImmutable());
        }
    }
}
