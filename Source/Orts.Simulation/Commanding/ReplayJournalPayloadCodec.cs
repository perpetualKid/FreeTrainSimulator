using System;
using System.IO;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    internal static class ReplayJournalPayloadCodec
    {
        private const byte BrakeInputTag = 1;
        private const byte ThrottleInputTag = 2;
        private const byte ThrottleKeyTag = 3;

        internal static (byte Tag, byte[] Payload) EncodeInput(IReplayJournalInput input) => input switch
        {
            JournalBrakeInput brake => (BrakeInputTag, MemoryPackSerializer.Serialize(brake)),
            JournalThrottleInput throttle => (ThrottleInputTag, MemoryPackSerializer.Serialize(throttle)),
            ThrottleKeyInput key => (ThrottleKeyTag, MemoryPackSerializer.Serialize(key)),
            _ => throw new InvalidDataException("Unsupported journal input type."),
        };

        internal static IReplayJournalInput DecodeTaggedInput(ReadOnlySpan<byte> payload) => payload[0] switch
        {
            BrakeInputTag => Decode<JournalBrakeInput>(payload[1..]),
            ThrottleInputTag => Decode<JournalThrottleInput>(payload[1..]),
            ThrottleKeyTag => Decode<ThrottleKeyInput>(payload[1..]),
            _ => throw new InvalidDataException($"Unknown journal input type: {payload[0]}."),
        };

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