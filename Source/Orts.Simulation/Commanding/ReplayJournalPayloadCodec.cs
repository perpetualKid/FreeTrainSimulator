using System;
using System.IO;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    internal static class ReplayJournalPayloadCodec
    {
        internal static byte[] EncodeInput(IReplayJournalInput input) => input switch
        {
            JournalBrakeInput brake => MemoryPackSerializer.Serialize(brake),
            _ => throw new InvalidDataException("Unsupported journal input type."),
        };

        // The existing wire format has an untagged concrete brake payload, not a polymorphic envelope.
        internal static IReplayJournalInput DecodeInput(ReadOnlySpan<byte> payload) => Decode<JournalBrakeInput>(payload);

        internal static T Decode<T>(ReadOnlySpan<byte> payload) where T : class
        {
            try
            {
                T entry = null;

                return MemoryPackSerializer.Deserialize(payload, ref entry) != payload.Length || entry == null
                    ? throw new InvalidDataException("Journal payload does not contain exactly one entry.")
                    : entry;
            }
            catch (Exception error) when (error is MemoryPackSerializationException or ArgumentException)
            {
                throw new InvalidDataException("Invalid journal payload.", error);
            }
        }
    }
}