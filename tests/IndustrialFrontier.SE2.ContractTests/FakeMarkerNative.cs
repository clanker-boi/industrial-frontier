// ORIGINAL CONTRACT DOUBLES: not a reflection of all real SE2 ABI rules.
// They allow compilation/testing of our actual PRIVATE marker plugin source on hosted CI.
// Never deploy this test assembly, treat game signatures as retail-confirmed, or grant effects.
using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;

namespace Keen.VRage.Library.Reflection
{
    [AttributeUsage(AttributeTargets.Assembly)]
    public sealed class IndexMetadataAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Assembly)]
    public sealed class MetadataDependenciesAttribute(string[] names) : Attribute
    {
        public string[] Names => names;
    }
}

namespace Keen.VRage.DCS.Internal
{
    [AttributeUsage(AttributeTargets.Module, AllowMultiple = true)]
    public sealed class ModuleIndexedAttributesAttribute(Type indexAttribute, Type[] types, string[] privateTypes) : Attribute
    {
        public Type IndexAttribute => indexAttribute;
        public Type[] Types => types;
        public string[] PrivateTypes => privateTypes;
    }
}

namespace Keen.VRage.DCS.Components
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class IndexedComponentAttribute : Attribute { }
}

namespace Keen.VRage.DCS.Builders
{
    public struct EntityBuilder
    {
        private List<Type>? types;
        public IReadOnlyCollection<Type> Types => types ?? (IReadOnlyCollection<Type>)Array.Empty<Type>();
        public void WithComponent<T>() where T : Component
        {
            types ??= [];
            if (types.Contains(typeof(T)))
                throw new InvalidOperationException("Test duplicate component");
            types.Add(typeof(T));
        }

        private List<object>? objectBuilders;
        public IReadOnlyList<object> ObjectBuilders => objectBuilders ?? (IReadOnlyList<object>)Array.Empty<object>();
        public EntityBuilder WithComponent<T>(object ob) where T : Component
        {
            WithComponent<T>();
            (objectBuilders ??= []).Add(ob);
            return this;
        }
    }
}

namespace Keen.Game2.Game.SessionComponents
{
    public static class GameWorldBuilder
    {
        public static object CreateBaseGame(ref Keen.VRage.DCS.Builders.EntityBuilder builder,
            bool isServer, int instanceIndex = 0, bool isMission = false) => new();
    }
}

namespace Keen.VRage.Library.Threading
{
    // Mimics only compiler-facing task-like behavior for testing original listener control flow.
    [AsyncMethodBuilder(typeof(FakeKeenTaskMethodBuilder))]
    public readonly struct Task
    {
        private readonly System.Threading.Tasks.Task? inner;
        internal Task(System.Threading.Tasks.Task inner) => this.inner = inner;
        public TaskAwaiter GetAwaiter() =>
            (inner ?? System.Threading.Tasks.Task.CompletedTask).GetAwaiter();
    }

    public struct FakeKeenTaskMethodBuilder
    {
        private AsyncTaskMethodBuilder inner;
        public static FakeKeenTaskMethodBuilder Create() => new() { inner = AsyncTaskMethodBuilder.Create() };
        public Task Task => new(inner.Task);
        public void SetResult() => inner.SetResult();
        public void SetException(Exception error) => inner.SetException(error);
        public void Start<TStateMachine>(ref TStateMachine machine)
            where TStateMachine : IAsyncStateMachine => inner.Start(ref machine);
        public void SetStateMachine(IAsyncStateMachine machine) => inner.SetStateMachine(machine);
        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine machine)
            where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine =>
            inner.AwaitOnCompleted(ref awaiter, ref machine);
        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine machine)
            where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine =>
            inner.AwaitUnsafeOnCompleted(ref awaiter, ref machine);
    }
}

namespace Keen.VRage.Core.Worlds
{
    public readonly record struct WorldSessionSaveGameMetaData();
}

namespace Keen.Game2.Simulation.RuntimeSystems.Saves
{
    public interface IWorldSessionSaveGameListener
    {
        Keen.VRage.Library.Threading.Task OnGameSaving(
            Keen.Game2.Simulation.RuntimeSystems.Serialization.EntityContainerSerializer<WorldSessionSaveGameMetaData> serializer);
        Keen.VRage.Library.Threading.Task OnGameLoading(
            Keen.Game2.Simulation.RuntimeSystems.Serialization.EntityContainerDeserializer<WorldSessionSaveGameMetaData> deserializer);
    }
}

namespace Keen.Game2.Simulation.RuntimeSystems.Serialization
{
    public sealed class FakeMarkerContainer
    {
        public MemoryStream? WrittenStream;
        public byte[]? ReadFile;
        public bool FailWrite;
        public bool FailRead;
        public Keen.VRage.Library.Threading.Task<Stream?>? PendingRead;
        public string? WriteName;
        public string? ReadName;

        public Keen.VRage.Library.Threading.Task<Stream> OpenWriteStream(string name)
        {
            WriteName = name;
            if (FailWrite) throw new IOException("Synthetic native write failure.");
            WrittenStream = new MemoryStream();
            return Keen.VRage.Library.Threading.Task<Stream>.FromResult(WrittenStream);
        }
        public Keen.VRage.Library.Threading.Task<Stream?> TryOpenReadStream(string name)
        {
            ReadName = name;
            if (FailRead) throw new IOException("Synthetic native read failure.");
            if (PendingRead is not null) return PendingRead;
            return Keen.VRage.Library.Threading.Task<Stream?>.FromResult(
                ReadFile is null ? null : new MemoryStream(ReadFile));
        }
    }

    public sealed class EntityContainerSerializer<T>(FakeMarkerContainer container)
    {
        public FakeMarkerContainer Container { get; } = container;
    }
    public sealed class EntityContainerDeserializer<T>(FakeMarkerContainer container)
    {
        public FakeMarkerContainer Container { get; } = container;
    }
}
