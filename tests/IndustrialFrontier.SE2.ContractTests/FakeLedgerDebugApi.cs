// Original shapes for contract tests. The installed debug menu is verified separately by retail compilation.
using System.Collections.Immutable;
using System.Reflection;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Serialization;

namespace Keen.Game2.Simulation
{
    public static class GameFeatureConfig { public static bool MultiplayerEnabled; }
}

namespace Keen.Game2.Game.RuntimeSystems.GameSessions
{
    using Keen.VRage.Core.Services.GameSessions;

    public sealed class GameSessionHostComponent : Keen.VRage.DCS.Components.Component, IHostedGameSessionProvider { }
    public sealed class GameSessionDedicatedServerComponent : IServerGameSessionProvider { }
}

namespace Keen.VRage.Core.Services.GameSessions
{
    public interface IHostedGameSessionProvider { }
    public interface IServerGameSessionProvider { }
}

namespace Keen.Game2.Client.Debugging
{
    public sealed class DebugMenuSessionComponent : Keen.VRage.Core.Game.Components.SessionComponent { }
}

namespace Keen.VRage.Multiplayer
{
    public readonly record struct ClientId(int Value);
    public interface IInProcessClientProvider { ClientId LocalClientId { get; } }
}

namespace Keen.Game2.Simulation.GameSystems.Identities
{
    using Keen.VRage.Multiplayer;

    public sealed class IdentitiesSessionComponent
    {
        public long LocalIdentity { get; set; }
        public Dictionary<long, ClientId> Clients { get; } = [];
        public ClientId? TryGetClientFromIdentity(long identity) => Clients.TryGetValue(identity, out var client) ? client : null;
        public IEnumerable<ClientId> GetClientIds() => Clients.Values;
    }
}

namespace Keen.VRage.Core.DebugMenu
{
    public readonly record struct DebugMenuItem(string Category, string Name, IAccessible Instance);

    public sealed class DebugMenuManager
    {
        public delegate void DebugObjectAddedHandler(DebugMenuItem item);
        public delegate void DebugObjectRemovedHandler(DebugMenuItem item);
        public event DebugObjectAddedHandler? OnObjectRegistered;
        public event DebugObjectRemovedHandler? OnObjectUnregistered;
        private readonly List<DebugMenuItem> items = [];
        public int Registrations { get; private set; }
        public int Refreshes { get; private set; }
        public IReadOnlyList<DebugMenuItem> GetRegisteredObjects() => items;
        public void RegisterDebugObject(string category, string name, IAccessible item)
        {
            if (items.Any(x => x.Category == category && x.Name == name)) throw new InvalidOperationException("Duplicate registration.");
            Registrations++;
            var added = new DebugMenuItem(category, name, item);
            items.Add(added);
            OnObjectRegistered?.Invoke(added);
        }
        public void UnregisterObject(IAccessible item)
        {
            var index = items.FindIndex(x => ReferenceEquals(x.Instance, item));
            if (index < 0) return;
            var removed = items[index];
            items.RemoveAt(index);
            OnObjectUnregistered?.Invoke(removed);
        }
        public void RefreshObjectValues(IAccessible item) => Refreshes++;
    }
}

namespace Keen.VRage.Library.Collections.Readers
{
    public readonly record struct ListReader<T>(List<T> Values)
    {
        public static implicit operator ListReader<T>(List<T> values) => new(values);
        public List<T>.Enumerator GetEnumerator() => Values.GetEnumerator();
    }
}

namespace Keen.VRage.Library.Serialization
{
    public interface IAccessible { AccessibleTypeInfo GetTypeInfo(); }
    public interface IMemberAccessor { bool CanWrite { get; } object? Get(object instance); }

    public sealed class ClassMemberAccessor<T, TValue> : IMemberAccessor
    {
        public delegate TValue GetMemberValue(T owner);
        public delegate void SetMemberValue(T owner, in TValue value);
        public delegate ref TValue GetMemberRef(T owner);
        public ClassMemberAccessor(string name, string serializedName, SerializerFormatSet serializers, MemberInfo member,
            Type memberType, Func<AccessibleTypeInfo?>? accessibleTypeInfo, GetMemberValue? read, SetMemberValue? write, GetMemberRef? byRef)
        {
            CanWrite = write is not null;
            this.read = read;
        }
        private readonly GetMemberValue? read;
        public bool CanWrite { get; }
        public object? Get(object instance) => read is null ? null : read((T)instance);
    }

    public sealed record AccessibleTypeInfo(Type Type, string? Documentation, IEnumerable<(string Name, IMemberAccessor Accessor)> Members,
        ImmutableDictionary<MemberInfo, int> Order, ImmutableDictionary<MemberInfo, string?> Descriptions,
        ImmutableDictionary<MemberInfo, ListReader<Attribute>> Attributes)
    {
        // Retail names: MembersAttributes and a by-name member indexer whose Get reads the value.
        public ImmutableDictionary<MemberInfo, ListReader<Attribute>> MembersAttributes => Attributes;
        public IMemberAccessor this[string memberName] => Members.Single(m => m.Name == memberName).Accessor;
    }
}

namespace Keen.VRage.Library.UI.PropertyInspector
{
    public sealed class LabelAttribute(string label) : Attribute { public string Text => label; }
    public sealed class ButtonAttribute(string? content = null) : Attribute { public string? Content => content; }
}
