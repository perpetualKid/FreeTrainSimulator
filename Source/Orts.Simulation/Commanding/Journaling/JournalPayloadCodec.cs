using System;
using System.IO;

using MemoryPack;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    internal static class JournalPayloadCodec
    {

        internal static (JournalInputKind Kind, byte[] Payload) EncodeInput(IJournalInput input) => input switch
        {
            JournalBrakeInput brake => (JournalInputKind.BrakeInput, MemoryPackSerializer.Serialize(brake)),
            JournalThrottlePercentInput throttle => (JournalInputKind.ThrottlePercent, MemoryPackSerializer.Serialize(throttle)),
            ThrottleKeyInput key => (JournalInputKind.ThrottleKey, MemoryPackSerializer.Serialize(key)),
            ThrottleToZeroInput zero => (JournalInputKind.ThrottleToZero, MemoryPackSerializer.Serialize(zero)),
            ReverserStepInput reverser => (JournalInputKind.ReverserStep, MemoryPackSerializer.Serialize(reverser)),
            EngineBrakeKeyInput engineBrake => (JournalInputKind.EngineBrakeKey, MemoryPackSerializer.Serialize(engineBrake)),
            DynamicBrakeKeyInput dynamicBrake => (JournalInputKind.DynamicBrakeKey, MemoryPackSerializer.Serialize(dynamicBrake)),
            VigilanceButtonInput button => (JournalInputKind.VigilanceButton, MemoryPackSerializer.Serialize(button)),
            CabOccupancyInput cab => (JournalInputKind.CabOccupancy, MemoryPackSerializer.Serialize(cab)),
            VigilanceResetInput reset => (JournalInputKind.VigilanceReset, MemoryPackSerializer.Serialize(reset)),
            JournalSaveMarker marker => (JournalInputKind.SaveMarker, MemoryPackSerializer.Serialize(marker)),
            CabSwitchInput cabSwitch => (JournalInputKind.CabSwitch, MemoryPackSerializer.Serialize(cabSwitch)),
            JunctionSwitchInput junction => (JournalInputKind.JunctionSwitch, MemoryPackSerializer.Serialize(junction)),
            PlayerPowerInput power => (JournalInputKind.PlayerPower, MemoryPackSerializer.Serialize(power)),
            BrakeButtonInput brakeButton => (JournalInputKind.BrakeButton, MemoryPackSerializer.Serialize(brakeButton)),
            EngineBrakeValueInput value => (JournalInputKind.EngineBrakeValue, MemoryPackSerializer.Serialize(value)),
            BrakemanBrakeInput brakeman => (JournalInputKind.BrakemanBrake, MemoryPackSerializer.Serialize(brakeman)),
            DynamicBrakeValueInput dynamicValue => (JournalInputKind.DynamicBrakeValue, MemoryPackSerializer.Serialize(dynamicValue)),
            EndOfTrainControlInput endOfTrain => (JournalInputKind.EndOfTrainControl, MemoryPackSerializer.Serialize(endOfTrain)),
            EndOfTrainMountInput endOfTrainMount => (JournalInputKind.EndOfTrainMount, MemoryPackSerializer.Serialize(endOfTrainMount)),
            ExplorerSignalInput signal => (JournalInputKind.ExplorerSignalRequest, MemoryPackSerializer.Serialize(signal)),
            _ => throw new InvalidDataException("Unsupported journal input type."),
        };

        internal static IJournalInput DecodeInput(JournalInputKind kind, ReadOnlySpan<byte> payload) => kind switch
        {
            JournalInputKind.BrakeInput => Decode<JournalBrakeInput>(payload),
            JournalInputKind.ThrottlePercent => Decode<JournalThrottlePercentInput>(payload),
            JournalInputKind.ThrottleKey => Decode<ThrottleKeyInput>(payload),
            JournalInputKind.ThrottleToZero => Decode<ThrottleToZeroInput>(payload),
            JournalInputKind.ReverserStep => Decode<ReverserStepInput>(payload),
            JournalInputKind.EngineBrakeKey => Decode<EngineBrakeKeyInput>(payload),
            JournalInputKind.DynamicBrakeKey => Decode<DynamicBrakeKeyInput>(payload),
            JournalInputKind.VigilanceButton => Decode<VigilanceButtonInput>(payload),
            JournalInputKind.CabOccupancy => Decode<CabOccupancyInput>(payload),
            JournalInputKind.VigilanceReset => Decode<VigilanceResetInput>(payload),
            JournalInputKind.SaveMarker => Decode<JournalSaveMarker>(payload),
            JournalInputKind.CabSwitch => Decode<CabSwitchInput>(payload),
            JournalInputKind.JunctionSwitch => Decode<JunctionSwitchInput>(payload),
            JournalInputKind.PlayerPower => Decode<PlayerPowerInput>(payload),
            JournalInputKind.BrakeButton => Decode<BrakeButtonInput>(payload),
            JournalInputKind.EngineBrakeValue => Decode<EngineBrakeValueInput>(payload),
            JournalInputKind.BrakemanBrake => Decode<BrakemanBrakeInput>(payload),
            JournalInputKind.DynamicBrakeValue => Decode<DynamicBrakeValueInput>(payload),
            JournalInputKind.EndOfTrainControl => Decode<EndOfTrainControlInput>(payload),
            JournalInputKind.EndOfTrainMount => Decode<EndOfTrainMountInput>(payload),
            JournalInputKind.ExplorerSignalRequest => Decode<ExplorerSignalInput>(payload),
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