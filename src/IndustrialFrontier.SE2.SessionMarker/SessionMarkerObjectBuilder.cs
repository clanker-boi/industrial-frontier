using System.Text.Json;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Serialization.Binary;
using Keen.VRage.Library.Serialization.Generic;
using Keen.VRage.Library.Serialization.Json;
using Keen.VRage.Library.Serialization.Serializers;
using Keen.VRage.Library.Utils.Cloning;

namespace IndustrialFrontier.SE2.SessionMarker;

/// <summary>
/// Object builder for <see cref="SessionMarkerComponent"/>. Implements the non-generic
/// ISerializable marker (required by the session snapshot capture) and is persisted as a
/// single bounded string by the hand-written <see cref="SessionMarkerObjectBuilderSerializer"/>,
/// registered through ModuleCustomSerializers. No source generator is used.
/// </summary>
public sealed class SessionMarkerObjectBuilder : ISerializable
{
    public string? Payload;
}

/// <summary>
/// Stores the object builder as its payload string in every format. Shape follows the native
/// PathHandleSerializer / StringSerializer precedents; GetSchema declares string storage.
/// Decoding is permissive here (any string); validation happens in the component's [Init],
/// which never throws, so a malformed private payload cannot break native world load.
/// </summary>
[CustomSerializer(typeof(SessionMarkerObjectBuilder), SerializerFormatSet.All)]
[SerializerBundle(SessionMarkerBundle.Name, SessionMarkerBundle.Version)]
public sealed class SessionMarkerObjectBuilderSerializer
    : SerializerBase<SessionMarkerObjectBuilderSerializer, ReferenceUnbox<SessionMarkerObjectBuilder>, SessionMarkerObjectBuilder>
{
    public override void Serialize(ref JsonSerializationContext destination, in SessionMarkerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        if (value is null) destination.Writer.WriteNullValue();
        else destination.Writer.WriteStringValue(value.Payload ?? string.Empty);
    }

    public override SessionMarkerObjectBuilder? Deserialize(ref JsonDeserializationContext source, SerializerFlags flags = SerializerFlags.None)
    {
        if (source.Reader.TokenType == JsonTokenType.Null)
        {
            source.Reader.Read();
            return null;
        }
        var payload = source.Reader.GetString();
        source.Reader.Read();
        return new SessionMarkerObjectBuilder { Payload = payload };
    }

    public override void DeserializeInto(ref JsonDeserializationContext source, ref SessionMarkerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        value = Deserialize(ref source, flags);
    }

    public override void Serialize(ref BinarySerializationContext destination, in SessionMarkerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        destination.WriteIsNull(value is null);
        if (value is not null) destination.Writer.WriteString(value.Payload ?? string.Empty);
    }

    public override SessionMarkerObjectBuilder? Deserialize(ref BinaryDeserializationContext source, SerializerFlags flags = SerializerFlags.None)
    {
        if (source.IsNull()) return null;
        return new SessionMarkerObjectBuilder { Payload = source.Reader.ReadString() };
    }

    public override void DeserializeInto(ref BinaryDeserializationContext source, ref SessionMarkerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        value = Deserialize(ref source, flags);
    }

    public override void DeserializeInto(ref GenericObjectDeserializationContext source, ref SessionMarkerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        value = source.Object switch
        {
            null => null,
            SessionMarkerObjectBuilder ob => ob,
            string payload => new SessionMarkerObjectBuilder { Payload = payload },
            _ => throw new InvalidDataException("Unexpected session marker generic value.")
        };
    }

    public override SerializationSchema GetSchema(Version version) =>
        new(typeof(SessionMarkerObjectBuilder), typeof(string));
}

/// <summary>
/// Value cloner for the object builder, in case the engine deep-clones session snapshots.
/// Registered through ModuleCustomCloners (precedent: PathHandleCloner).
/// </summary>
public sealed class SessionMarkerObjectBuilderCloner : IDeepCloner<SessionMarkerObjectBuilder>
{
    public static readonly SessionMarkerObjectBuilderCloner Instance = new();

    public SessionMarkerObjectBuilder Clone(SessionMarkerObjectBuilder value, ref CloningContext context) =>
        new() { Payload = value.Payload };
}

internal static class SessionMarkerBundle
{
    public const string Name = "IndustrialFrontier.SessionMarker";
    public const string Version = "0.1.0.0";
}
