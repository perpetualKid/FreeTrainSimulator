using System;
using System.IO;

using FreeTrainSimulator.Common;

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
            CarOperationInput car => (JournalInputKind.CarOperation, MemoryPackSerializer.Serialize(car)),
            ReverserPositionInput position => (JournalInputKind.ReverserPosition, MemoryPackSerializer.Serialize(position)),
            PantographInput pantograph => (JournalInputKind.Pantograph, MemoryPackSerializer.Serialize(pantograph)),
            TractionSwitchInput traction => (JournalInputKind.TractionSwitch, MemoryPackSerializer.Serialize(traction)),
            ImmediateRefillInput refill => (JournalInputKind.ImmediateRefill, MemoryPackSerializer.Serialize(refill)),
            CabChangeInput cabChange => (JournalInputKind.CabChange, MemoryPackSerializer.Serialize(cabChange)),
            UncoupleInput uncouple => (JournalInputKind.Uncouple, MemoryPackSerializer.Serialize(uncouple)),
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
            JournalInputKind.CarOperation => DecodeCarOperation(payload),
            JournalInputKind.ReverserPosition => DecodeReverserPosition(payload),
            JournalInputKind.Pantograph => DecodePantograph(payload),
            JournalInputKind.TractionSwitch => DecodeTractionSwitch(payload),
            JournalInputKind.ImmediateRefill => DecodeImmediateRefill(payload),
            JournalInputKind.CabChange => DecodeCabChange(payload),
            JournalInputKind.Uncouple => DecodeUncouple(payload),
            _ => throw new InvalidDataException($"Unknown journal input type: {(byte)kind}."),
        };

        private static UncoupleInput DecodeUncouple(ReadOnlySpan<byte> payload)
        {
            UncoupleInput input = Decode<UncoupleInput>(payload);
            if (!input.IsValid())
                throw new InvalidDataException("Invalid journal uncoupling request.");
            return input;
        }

        private static CabChangeInput DecodeCabChange(ReadOnlySpan<byte> payload)
        {
            CabChangeInput input = Decode<CabChangeInput>(payload);
            if (input.Request?.IsSameLocomotiveJournalChange() != true)
                throw new InvalidDataException("Invalid journal cab change request.");
            return input;
        }

        private static ImmediateRefillInput DecodeImmediateRefill(ReadOnlySpan<byte> payload)
        {
            ImmediateRefillInput input = Decode<ImmediateRefillInput>(payload);
            if (input.Request?.IsValid() != true || input.Request.Pressed.HasValue)
                throw new InvalidDataException("Invalid journal immediate refill request.");
            return input;
        }

        private static TractionSwitchInput DecodeTractionSwitch(ReadOnlySpan<byte> payload)
        {
            TractionSwitchInput input = Decode<TractionSwitchInput>(payload);
            if (input.Request?.IsValid() != true || input.Request.Device != TractionSwitchDevice.TractionCutOffRelay)
                throw new InvalidDataException("Invalid journal traction switch request.");
            return input;
        }

        private static PantographInput DecodePantograph(ReadOnlySpan<byte> payload)
        {
            PantographInput input = Decode<PantographInput>(payload);
            if (input.Request?.IsValid() != true)
                throw new InvalidDataException("Invalid journal pantograph request.");
            return input;
        }

        private static CarOperationInput DecodeCarOperation(ReadOnlySpan<byte> payload)
        {
            CarOperationInput input = Decode<CarOperationInput>(payload);
            if (input.Request?.IsValid() != true || !CarOperationInput.SupportsOperation(input.Request.Operation))
                throw new InvalidDataException("Invalid journal car operation.");
            return input;
        }

        private static ReverserPositionInput DecodeReverserPosition(ReadOnlySpan<byte> payload)
        {
            ReverserPositionInput input = Decode<ReverserPositionInput>(payload);
            if (input.Direction is not (MidpointDirection.Reverse or MidpointDirection.N or MidpointDirection.Forward))
                throw new InvalidDataException("Invalid journal reverser position.");
            return input;
        }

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