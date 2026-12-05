using System.Text.Json;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Serialization.Binary;
using Keen.VRage.Library.Serialization.Generic;
using Keen.VRage.Library.Serialization.Json;
using Keen.VRage.Library.Serialization.Serializers;
using Keen.VRage.Library.Utils.Cloning;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// Object builder for <see cref="LedgerSessionComponent"/>: the canonical WorldLedger payload as one
/// string. FROZEN FOREVER: saved worlds bind to this full type name
/// (IndustrialFrontier.SE2.Plugin.IndustrialFrontierLedgerObjectBuilder) in assembly
/// IndustrialFrontier.SE2.Plugin and to <see cref="LedgerBundle"/>. Never rename or move it.
/// </summary>
public sealed class IndustrialFrontierLedgerObjectBuilder : ISerializable
{
    public string? Payload;
}

/// <summary>
/// Stores the object builder as its payload string in every format, exactly like the proven
/// SessionMarker serializer. Decoding is permissive (any string); LedgerSessionState.Init
/// classifies it and never throws, so a bad payload cannot break native world load.
/// </summary>
[CustomSerializer(typeof(IndustrialFrontierLedgerObjectBuilder), SerializerFormatSet.All)]
[SerializerBundle(LedgerBundle.Name, LedgerBundle.Version)]
public sealed partial class IndustrialFrontierLedgerObjectBuilderSerializer
    : SerializerBase<IndustrialFrontierLedgerObjectBuilderSerializer, ReferenceUnbox<IndustrialFrontierLedgerObjectBuilder>, IndustrialFrontierLedgerObjectBuilder>
{
    public override void Serialize(ref JsonSerializationContext destination, in IndustrialFrontierLedgerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        if (value is null) destination.Writer.WriteNullValue();
        else destination.Writer.WriteStringValue(value.Payload ?? string.Empty);
    }

    public override IndustrialFrontierLedgerObjectBuilder? Deserialize(ref JsonDeserializationContext source, SerializerFlags flags = SerializerFlags.None)
    {
        if (source.Reader.TokenType == JsonTokenType.Null)
        {
            source.Reader.Read();
            return null;
        }
        var payload = source.Reader.GetString();
        source.Reader.Read();
        SavedEntryRead();
        return new IndustrialFrontierLedgerObjectBuilder { Payload = payload };
    }

    public override void DeserializeInto(ref JsonDeserializationContext source, ref IndustrialFrontierLedgerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        value = Deserialize(ref source, flags);
    }

    public override void Serialize(ref BinarySerializationContext destination, in IndustrialFrontierLedgerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        destination.WriteIsNull(value is null);
        if (value is not null) destination.Writer.WriteString(value.Payload ?? string.Empty);
    }

    public override IndustrialFrontierLedgerObjectBuilder? Deserialize(ref BinaryDeserializationContext source, SerializerFlags flags = SerializerFlags.None)
    {
        if (source.IsNull()) return null;
        var payload = source.Reader.ReadString();
        SavedEntryRead();
        return new IndustrialFrontierLedgerObjectBuilder { Payload = payload };
    }

    public override void DeserializeInto(ref BinaryDeserializationContext source, ref IndustrialFrontierLedgerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        value = Deserialize(ref source, flags);
    }

    public override void DeserializeInto(ref GenericObjectDeserializationContext source, ref IndustrialFrontierLedgerObjectBuilder? value, SerializerFlags flags = SerializerFlags.None)
    {
        value = source.Object switch
        {
            null => null,
            IndustrialFrontierLedgerObjectBuilder ob => ob,
            string payload => new IndustrialFrontierLedgerObjectBuilder { Payload = payload },
            _ => throw new InvalidDataException("Unexpected ledger generic value.")
        };
        if (value is not null) SavedEntryRead();
    }

    public override SerializationSchema GetSchema(Version version) =>
        new(typeof(IndustrialFrontierLedgerObjectBuilder), typeof(string));

    // R00.5 phase 4 per-world opt-in (docs/integration/OPTIN-SPIKE-RESULT.md): a saved ledger entry was just read
    // while the engine deserializes the "sessioncomponents" snapshot, after ConfigureSession and before Apply.
    // Declares the component on the remembered server builder so Apply restores the entry. Never throws.
    private static void SavedEntryRead() => LedgerRuntime.DeclareOnSavedEntry();
}

/// <summary>Value cloner, in case the engine deep-clones session snapshots (precedent: PathHandleCloner).</summary>
public sealed class IndustrialFrontierLedgerObjectBuilderCloner : IDeepCloner<IndustrialFrontierLedgerObjectBuilder>
{
    public static readonly IndustrialFrontierLedgerObjectBuilderCloner Instance = new();

    public IndustrialFrontierLedgerObjectBuilder Clone(IndustrialFrontierLedgerObjectBuilder value, ref CloningContext context) =>
        new() { Payload = value.Payload };
}

/// <summary>Assembly bundle and serializer bundle identity. FROZEN with the object builder.</summary>
public static class LedgerBundle
{
    public const string Name = "IndustrialFrontier";
    public const string Version = "1.0.0.0";
}
