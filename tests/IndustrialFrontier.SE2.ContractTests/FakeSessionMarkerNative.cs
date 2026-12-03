// ORIGINAL CONTRACT DOUBLES for the opt-in SessionMarker probe. Shapes only; NOT retail ABI,
// metadata indexing, snapshot or serializer semantics. Never deploy this test assembly.
using System.Text;
using System.Text.Json;

namespace Keen.VRage.Core.Game.Systems
{
    public interface ISessionConfigurator
    {
        void ConfigureSession(SessionBuilder sessionBuilder);
    }

    public class SessionBuilder
    {
        public bool IsServer;
        public Keen.VRage.DCS.Builders.EntityBuilder SessionComponents;
    }
}

namespace Keen.VRage.Core.Game.Components
{
    public abstract class SessionComponent : Keen.VRage.DCS.Components.Component
    {
        public int BaseInitCalls { get; private set; }

        [Keen.VRage.DCS.Annotations.Init]
        protected void Init() => BaseInitCalls++;

        // Retail: protected Session set by Init(); OnSessionLoaded is protected internal virtual
        // (protected across the assembly boundary), called by SessionMarshal.MarkReadyForSimulation.
        public Keen.VRage.Core.Game.Systems.Session? AssignedSession { get; set; }
        protected Keen.VRage.Core.Game.Systems.Session? Session => AssignedSession;
        protected virtual void OnSessionLoaded() { }
        protected virtual void OnBeforeSessionUnloaded() { }
        public void MarkReadyForSimulation() => OnSessionLoaded();
        public void BeforeUnload() => OnBeforeSessionUnloaded();
    }
}

namespace Keen.VRage.DCS.Annotations
{
    [AttributeUsage(AttributeTargets.Method)]
    public class InitAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public class SerializerAttribute : Attribute { }
}

namespace Keen.VRage.Library.Reflection
{
    [AttributeUsage(AttributeTargets.Class)]
    public class MetadataIndexerAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Assembly)]
    public class BundleAttribute(string name, string version) : Attribute
    {
        public string Name => name;
        public Version Version { get; } = new(version);
    }

    [AttributeUsage(AttributeTargets.Module)]
    public class ModuleMetadataIndexersAttribute(Type[] indexers) : Attribute
    {
        public Type[] Indexers = indexers;
    }

    public abstract class MetadataIndexerBase { }

    public abstract class MetadataIndexerBase<TInstance> : MetadataIndexerBase
        where TInstance : MetadataIndexerBase<TInstance>, new() { }
}

namespace Keen.VRage.Library.Threading
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
    public class WithLifetimeAdapterAttribute(Type lifetimeAdapterType) : Attribute
    {
        public readonly Type LifetimeAdapterType = lifetimeAdapterType;
    }
}

namespace Keen.VRage.Library.Memory
{
    public interface IUnbox<T>
    {
        static abstract ref T Unbox(ref object? instance);
    }

    public struct ReferenceUnbox<T> : IUnbox<T> where T : class
    {
        public static ref T Unbox(ref object? instance) =>
            ref System.Runtime.CompilerServices.Unsafe.As<object?, T>(ref instance);
    }
}

namespace Keen.VRage.Library.Utils.Cloning
{
    public struct CloningContext { }

    public interface IDeepCloner
    {
        object Clone(object value, ref CloningContext context);
    }

    public interface IDeepCloner<T> : IDeepCloner
    {
        T Clone(T value, ref CloningContext context);
        object IDeepCloner.Clone(object value, ref CloningContext context) => Clone((T)value, ref context)!;
    }

    [AttributeUsage(AttributeTargets.Module)]
    public class ModuleCustomClonersAttribute(Type[] customCloners, Type[] targets) : Attribute
    {
        public Type[] CustomCloners { get; } = customCloners;
        public Type[] Targets { get; } = targets;
    }
}

namespace Keen.VRage.Library.Serialization
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface)]
    public class HasSerializableMetadataAttribute : Attribute { }

    [HasSerializableMetadata]
    public interface ISerializable { }

    [Flags]
    public enum SerializerFormatSet { None = 0, Binary = 1, Json = 2, All = 3 }

    [Flags]
    public enum SerializerFlags { None = 0 }

    [AttributeUsage(AttributeTargets.Class)]
    public class CustomSerializerAttribute(Type target, SerializerFormatSet formats = SerializerFormatSet.All) : Attribute
    {
        public readonly Type Target = target;
        public readonly SerializerFormatSet Formats = formats;
    }

    [AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
    public class SerializerBundleAttribute(string name, string version) : Attribute
    {
        public string Name => name;
        public Version Version { get; } = new(version);
    }

    [AttributeUsage(AttributeTargets.Module)]
    public class ModuleCustomSerializersAttribute(Type[] serializers, Type[] targets, SerializerFormatSet[] formats) : Attribute
    {
        public Type[] SerializerTypes => serializers;
        public Type[] Targets => targets;
        public SerializerFormatSet[] Formats => formats;
    }

    public readonly struct SerializationSchema(Type type, Type? primitiveType = null)
    {
        public Type Type => type;
        public Type? PrimitiveType => primitiveType;
    }
}

namespace Keen.VRage.Library.Serialization.Json
{
    public struct JsonSerializationContext(Utf8JsonWriter writer)
    {
        public Utf8JsonWriter Writer { get; } = writer;
    }

    public ref struct JsonDeserializationContext(Utf8JsonReader reader)
    {
        public Utf8JsonReader Reader = reader;
    }
}

namespace Keen.VRage.Library.Serialization.Binary
{
    // Fake encoding only: one null byte, then a BinaryWriter string.
    public sealed class FakeVRageBinaryWriter(BinaryWriter inner)
    {
        public BinaryWriter Inner => inner;
        public void WriteString(string? value) => inner.Write(value ?? string.Empty);
    }

    public sealed class FakeVRageBinaryReader(BinaryReader inner)
    {
        public BinaryReader Inner => inner;
        public string ReadString() => inner.ReadString();
    }

    public struct BinarySerializationContext(BinaryWriter writer)
    {
        public FakeVRageBinaryWriter Writer { get; } = new(writer);
        public void WriteIsNull(bool isNull) => Writer.Inner.Write(isNull);
    }

    public struct BinaryDeserializationContext(BinaryReader reader)
    {
        public FakeVRageBinaryReader Reader { get; } = new(reader);
        public bool IsNull(bool advance = true) => Reader.Inner.ReadBoolean();
    }
}

namespace Keen.VRage.Library.Serialization.Generic
{
    public struct GenericObjectDeserializationContext(object? value)
    {
        public object? Object { get; } = value;
    }
}

namespace Keen.VRage.Library.Serialization.Serializers
{
    using Keen.VRage.Library.Memory;
    using Keen.VRage.Library.Serialization.Binary;
    using Keen.VRage.Library.Serialization.Generic;
    using Keen.VRage.Library.Serialization.Json;

    public abstract class SerializerBase<TSerializer, TUnbox, TValue>
        where TSerializer : SerializerBase<TSerializer, TUnbox, TValue>, new()
        where TUnbox : struct, IUnbox<TValue>
    {
        public static readonly TSerializer Instance = new();
        public abstract TValue? Deserialize(ref JsonDeserializationContext source, SerializerFlags flags = SerializerFlags.None);
        public abstract void Serialize(ref JsonSerializationContext destination, in TValue? value, SerializerFlags flags = SerializerFlags.None);
        public abstract void DeserializeInto(ref JsonDeserializationContext source, ref TValue? value, SerializerFlags flags = SerializerFlags.None);
        public abstract TValue? Deserialize(ref BinaryDeserializationContext source, SerializerFlags flags = SerializerFlags.None);
        public abstract void Serialize(ref BinarySerializationContext destination, in TValue? value, SerializerFlags flags = SerializerFlags.None);
        public abstract void DeserializeInto(ref BinaryDeserializationContext source, ref TValue? value, SerializerFlags flags = SerializerFlags.None);
        public abstract void DeserializeInto(ref GenericObjectDeserializationContext source, ref TValue? value, SerializerFlags flags = SerializerFlags.None);
        public abstract SerializationSchema GetSchema(Version version);
    }
}
