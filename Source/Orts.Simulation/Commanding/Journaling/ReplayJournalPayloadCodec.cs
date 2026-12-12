using System;
using System.IO;

using MemoryPack;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    internal static class ReplayJournalPayloadCodec
    {

        internal static (JournalInputKind Kind, byte[] Payload) EncodeInput(IReplayJournalInput input) => input switch
        {
            JournalBrakeInput brake => (JournalInputKind.BrakeInput, MemoryPackSerializer.Serialize(brake)),
            JournalThrottleInput throttle => (JournalInputKind.ThrottlePercent, MemoryPackSerializer.Serialize(throttle)),
            ThrottleKeyInput key => (JournalInputKind.ThrottleKey, MemoryPackSerializer.Serialize(key)),
            ThrottleToZeroInput zero => (JournalInputKind.ThrottleToZero, MemoryPackSerializer.Serialize(zero)),
            ReverserStepInput reverser => (JournalInputKind.ReverserStep, MemoryPackSerializer.Serialize(reverser)),
            EngineBrakeKeyInput engineBrake => (JournalInputKind.EngineBrakeKey, MemoryPackSerializer.Serialize(engineBrake)),
            DynamicBrakeKeyInput dynamicBrake => (JournalInputKind.DynamicBrakeKey, MemoryPackSerializer.Serialize(dynamicBrake)),
            _ => throw new InvalidDataException("Unsupported journal input type."),
        };

        internal static IReplayJournalInput DecodeInput(JournalInputKind kind, ReadOnlySpan<byte> payload) => kind switch
        {
            JournalInputKind.BrakeInput => Decode<JournalBrakeInput>(payload),
            JournalInputKind.ThrottlePercent => Decode<JournalThrottleInput>(payload),
            JournalInputKind.ThrottleKey => Decode<ThrottleKeyInput>(payload),
            JournalInputKind.ThrottleToZero => Decode<ThrottleToZeroInput>(payload),
            JournalInputKind.ReverserStep => Decode<ReverserStepInput>(payload),
            JournalInputKind.EngineBrakeKey => Decode<EngineBrakeKeyInput>(payload),
            JournalInputKind.DynamicBrakeKey => Decode<DynamicBrakeKeyInput>(payload),
            _ => throw new InvalidDataException($"Unknown journal input type: {(byte)kind}."),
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