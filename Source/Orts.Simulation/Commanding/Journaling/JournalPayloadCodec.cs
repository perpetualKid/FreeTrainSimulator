using System;
using System.IO;

using MemoryPack;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    internal static class JournalPayloadCodec
    {
        private const string InvalidPayloadMessage = "Invalid journal payload.";
        internal static (JournalInputKind Kind, byte[] Payload) EncodeInput(IJournalInput input) => input switch
        {
            JournalBrakeInput brake => (JournalInputKind.BrakeInput, MemoryPackSerializer.Serialize(brake)),
            JournalThrottlePercentInput throttle => (JournalInputKind.ThrottlePercent, MemoryPackSerializer.Serialize(throttle)),
            JournalThrottleValueInput throttle => (JournalInputKind.ThrottleValue, MemoryPackSerializer.Serialize(throttle)),
            JournalGearBoxValueInput gearBox => (JournalInputKind.GearBoxValue, MemoryPackSerializer.Serialize(gearBox)),
            JournalGearBoxKeyInput gearBoxKey => (JournalInputKind.GearBoxKey, MemoryPackSerializer.Serialize(gearBoxKey)),
            JournalSteamValveInput steamValve => (JournalInputKind.SteamValve, MemoryPackSerializer.Serialize(steamValve)),
            JournalSteamGearInput steamGear => (JournalInputKind.SteamGear, MemoryPackSerializer.Serialize(steamGear)),
            JournalSteamFiringInput steamFiring => (JournalInputKind.SteamFiring, MemoryPackSerializer.Serialize(steamFiring)),
            JournalSteamFiremanInput steamFireman => (JournalInputKind.SteamFireman, MemoryPackSerializer.Serialize(steamFireman)),
            JournalSteamBlowerInput steamBlower => (JournalInputKind.SteamBlower, MemoryPackSerializer.Serialize(steamBlower)),
            JournalSteamInjectorFlowInput steamInjector => (JournalInputKind.SteamInjectorFlow, MemoryPackSerializer.Serialize(steamInjector)),
            JournalSteamFiringRateInput steamFiringRate => (JournalInputKind.SteamFiringRate, MemoryPackSerializer.Serialize(steamFiringRate)),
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
            DieselRefillInput dieselRefill => (JournalInputKind.DieselRefill, MemoryPackSerializer.Serialize(dieselRefill)),
            DistributedPowerInput distributedPower => (JournalInputKind.DistributedPower, MemoryPackSerializer.Serialize(distributedPower)),
            OutOfControlResetInput reset => (JournalInputKind.OutOfControlReset, MemoryPackSerializer.Serialize(reset)),
            NotchedDynamicBrakeKeyInput notchedBrake => (JournalInputKind.NotchedDynamicBrakeKey, MemoryPackSerializer.Serialize(notchedBrake)),
            JournalSteamCabHandleInput steamHandle => (JournalInputKind.SteamCabHandle, MemoryPackSerializer.Serialize(steamHandle)),
            ActivityAcknowledgementInput acknowledgement => (JournalInputKind.ActivityAcknowledgement, MemoryPackSerializer.Serialize(acknowledgement)),
            ExploreWeatherInput weather => (JournalInputKind.ExploreWeather, MemoryPackSerializer.Serialize(weather)),
            JournalWeatherLimitation weatherLimitation => (JournalInputKind.WeatherLimitation, MemoryPackSerializer.Serialize(weatherLimitation)),
            JournalSlipperyTrackDraw draw => (JournalInputKind.SlipperyTrackDraw, MemoryPackSerializer.Serialize(draw)),
            CruiseCabThrottleInput throttle => (JournalInputKind.CruiseCabThrottle, MemoryPackSerializer.Serialize(throttle)),
            DirectCruiseInput cruise => (JournalInputKind.DirectCruise, MemoryPackSerializer.Serialize(cruise)),
            CombinedAirBrakeInput brake => (JournalInputKind.CombinedAirBrake, MemoryPackSerializer.Serialize(brake)),
            CombinedDynamicBrakeInput brake => (JournalInputKind.CombinedDynamicBrake, MemoryPackSerializer.Serialize(brake)),
            CruiseControlInput cruise => (JournalInputKind.CruiseControl, MemoryPackSerializer.Serialize(cruise)),
            CruiseCabAdjustmentInput cruise => (JournalInputKind.CruiseCabAdjustment, MemoryPackSerializer.Serialize(cruise)),
            CruiseAuxiliaryInput cruise => (JournalInputKind.CruiseAuxiliary, MemoryPackSerializer.Serialize(cruise)),
            AdhesionInput adhesion => (JournalInputKind.Adhesion, MemoryPackSerializer.Serialize(adhesion)),
            CabMultiPositionInput multiPosition => (JournalInputKind.CabMultiPosition, MemoryPackSerializer.Serialize(multiPosition)),
            RouteClockShiftInput clockShift => (JournalInputKind.RouteClockShift, MemoryPackSerializer.Serialize(clockShift)),
            _ => throw new InvalidDataException("Unsupported journal input type."),
        };

        internal static IJournalInput DecodeInput(JournalInputKind kind, ReadOnlySpan<byte> payload)
        {
            IJournalInput input = kind switch
            {
                JournalInputKind.BrakeInput => Decode<JournalBrakeInput>(payload),
                JournalInputKind.ThrottlePercent => Decode<JournalThrottlePercentInput>(payload),
                JournalInputKind.ThrottleValue => Decode<JournalThrottleValueInput>(payload),
                JournalInputKind.GearBoxValue => Decode<JournalGearBoxValueInput>(payload),
                JournalInputKind.GearBoxKey => Decode<JournalGearBoxKeyInput>(payload),
                JournalInputKind.SteamValve => Decode<JournalSteamValveInput>(payload),
                JournalInputKind.SteamGear => Decode<JournalSteamGearInput>(payload),
                JournalInputKind.SteamFiring => Decode<JournalSteamFiringInput>(payload),
                JournalInputKind.SteamFireman => Decode<JournalSteamFiremanInput>(payload),
                JournalInputKind.SteamBlower => Decode<JournalSteamBlowerInput>(payload),
                JournalInputKind.SteamInjectorFlow => Decode<JournalSteamInjectorFlowInput>(payload),
                JournalInputKind.SteamFiringRate => Decode<JournalSteamFiringRateInput>(payload),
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
                JournalInputKind.CarOperation => Decode<CarOperationInput>(payload),
                JournalInputKind.ReverserPosition => Decode<ReverserPositionInput>(payload),
                JournalInputKind.Pantograph => Decode<PantographInput>(payload),
                JournalInputKind.TractionSwitch => Decode<TractionSwitchInput>(payload),
                JournalInputKind.ImmediateRefill => Decode<ImmediateRefillInput>(payload),
                JournalInputKind.CabChange => Decode<CabChangeInput>(payload),
                JournalInputKind.Uncouple => Decode<UncoupleInput>(payload),
                JournalInputKind.DieselRefill => Decode<DieselRefillInput>(payload),
                JournalInputKind.DistributedPower => Decode<DistributedPowerInput>(payload),
                JournalInputKind.OutOfControlReset => Decode<OutOfControlResetInput>(payload),
                JournalInputKind.NotchedDynamicBrakeKey => Decode<NotchedDynamicBrakeKeyInput>(payload),
                JournalInputKind.SteamCabHandle => Decode<JournalSteamCabHandleInput>(payload),
                JournalInputKind.ActivityAcknowledgement => Decode<ActivityAcknowledgementInput>(payload),
                JournalInputKind.ExploreWeather => Decode<ExploreWeatherInput>(payload),
                JournalInputKind.WeatherLimitation => Decode<JournalWeatherLimitation>(payload),
                JournalInputKind.SlipperyTrackDraw => Decode<JournalSlipperyTrackDraw>(payload),
                JournalInputKind.CruiseCabThrottle => Decode<CruiseCabThrottleInput>(payload),
                JournalInputKind.DirectCruise => Decode<DirectCruiseInput>(payload),
                JournalInputKind.CombinedAirBrake => Decode<CombinedAirBrakeInput>(payload),
                JournalInputKind.CombinedDynamicBrake => Decode<CombinedDynamicBrakeInput>(payload),
                JournalInputKind.CruiseControl => Decode<CruiseControlInput>(payload),
                JournalInputKind.CruiseCabAdjustment => Decode<CruiseCabAdjustmentInput>(payload),
                JournalInputKind.CruiseAuxiliary => Decode<CruiseAuxiliaryInput>(payload),
                JournalInputKind.Adhesion => Decode<AdhesionInput>(payload),
                JournalInputKind.CabMultiPosition => Decode<CabMultiPositionInput>(payload),
                JournalInputKind.RouteClockShift => Decode<RouteClockShiftInput>(payload),
                _ => throw new InvalidDataException($"Unknown journal input type: {(byte)kind}."),
            };

            if (!input.PayloadValid())
                throw new InvalidDataException(kind switch
                {
                    JournalInputKind.SteamValve => "Invalid journal steam valve request.",
                    JournalInputKind.SteamGear => "Invalid journal steam gear position.",
                    JournalInputKind.SteamFiring => "Invalid journal steam firing request.",
                    JournalInputKind.SteamFireman => "Invalid journal steam fireman action.",
                    JournalInputKind.SteamBlower => "Invalid journal steam blower request.",
                    JournalInputKind.SteamInjectorFlow => "Invalid journal steam injector flow request.",
                    JournalInputKind.SteamFiringRate => "Invalid journal steam firing rate request.",
                    JournalInputKind.CarOperation => "Invalid journal car operation.",
                    JournalInputKind.ReverserPosition => "Invalid journal reverser position.",
                    JournalInputKind.Pantograph => "Invalid journal pantograph request.",
                    JournalInputKind.TractionSwitch => "Invalid journal traction switch request.",
                    JournalInputKind.ImmediateRefill => "Invalid journal immediate refill request.",
                    JournalInputKind.CabChange => "Invalid journal cab change request.",
                    JournalInputKind.Uncouple => "Invalid journal uncoupling request.",
                    JournalInputKind.DieselRefill => "Invalid journal diesel refill request.",
                    JournalInputKind.DistributedPower => "Invalid journal distributed-power request.",
                    JournalInputKind.OutOfControlReset => "Invalid journal out-of-control reset request.",
                    JournalInputKind.RouteClockShift => "Invalid journal route clock shift.",
                    _ => InvalidPayloadMessage,
                });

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
                throw new InvalidDataException(InvalidPayloadMessage, error);
            }
        }
    }
}