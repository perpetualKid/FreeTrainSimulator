using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;

using MemoryPack;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    internal static class JournalPayloadCodec
    {
        private const string InvalidPayloadMessage = "Invalid journal payload.";

        private delegate IJournalInput DecodeInputPayload(ReadOnlySpan<byte> payload);

        private static readonly FrozenDictionary<Type, (JournalInputKind Kind, Func<IJournalInput, byte[]> Encode)> encoders;
        private static readonly FrozenDictionary<JournalInputKind, DecodeInputPayload> decoders;

        static JournalPayloadCodec()
        {
            Dictionary<Type, (JournalInputKind Kind, Func<IJournalInput, byte[]> Encode)> byType = new();
            Dictionary<JournalInputKind, DecodeInputPayload> byKind = new();

            Register<JournalBrakeInput>(JournalInputKind.BrakeInput);
            Register<JournalThrottlePercentInput>(JournalInputKind.ThrottlePercent);
            Register<JournalThrottleValueInput>(JournalInputKind.ThrottleValue);
            Register<JournalGearBoxValueInput>(JournalInputKind.GearBoxValue);
            Register<JournalGearBoxKeyInput>(JournalInputKind.GearBoxKey);
            Register<JournalSteamValveInput>(JournalInputKind.SteamValve);
            Register<JournalSteamGearInput>(JournalInputKind.SteamGear);
            Register<JournalSteamFiringInput>(JournalInputKind.SteamFiring);
            Register<JournalSteamFiremanInput>(JournalInputKind.SteamFireman);
            Register<JournalSteamBlowerInput>(JournalInputKind.SteamBlower);
            Register<JournalSteamInjectorFlowInput>(JournalInputKind.SteamInjectorFlow);
            Register<JournalSteamFiringRateInput>(JournalInputKind.SteamFiringRate);
            Register<ThrottleKeyInput>(JournalInputKind.ThrottleKey);
            Register<ThrottleToZeroInput>(JournalInputKind.ThrottleToZero);
            Register<ReverserStepInput>(JournalInputKind.ReverserStep);
            Register<EngineBrakeKeyInput>(JournalInputKind.EngineBrakeKey);
            Register<DynamicBrakeKeyInput>(JournalInputKind.DynamicBrakeKey);
            Register<VigilanceButtonInput>(JournalInputKind.VigilanceButton);
            Register<CabOccupancyInput>(JournalInputKind.CabOccupancy);
            Register<VigilanceResetInput>(JournalInputKind.VigilanceReset);
            Register<JournalSaveMarker>(JournalInputKind.SaveMarker);
            Register<CabSwitchInput>(JournalInputKind.CabSwitch);
            Register<JunctionSwitchInput>(JournalInputKind.JunctionSwitch);
            Register<PlayerPowerInput>(JournalInputKind.PlayerPower);
            Register<BrakeButtonInput>(JournalInputKind.BrakeButton);
            Register<EngineBrakeValueInput>(JournalInputKind.EngineBrakeValue);
            Register<BrakemanBrakeInput>(JournalInputKind.BrakemanBrake);
            Register<DynamicBrakeValueInput>(JournalInputKind.DynamicBrakeValue);
            Register<EndOfTrainControlInput>(JournalInputKind.EndOfTrainControl);
            Register<EndOfTrainMountInput>(JournalInputKind.EndOfTrainMount);
            Register<ExplorerSignalInput>(JournalInputKind.ExplorerSignalRequest);
            Register<CarOperationInput>(JournalInputKind.CarOperation);
            Register<ReverserPositionInput>(JournalInputKind.ReverserPosition);
            Register<PantographInput>(JournalInputKind.Pantograph);
            Register<TractionSwitchInput>(JournalInputKind.TractionSwitch);
            Register<ImmediateRefillInput>(JournalInputKind.ImmediateRefill);
            Register<CabChangeInput>(JournalInputKind.CabChange);
            Register<UncoupleInput>(JournalInputKind.Uncouple);
            Register<DieselRefillInput>(JournalInputKind.DieselRefill);
            Register<DistributedPowerInput>(JournalInputKind.DistributedPower);
            Register<OutOfControlResetInput>(JournalInputKind.OutOfControlReset);
            Register<NotchedDynamicBrakeKeyInput>(JournalInputKind.NotchedDynamicBrakeKey);
            Register<JournalSteamCabHandleInput>(JournalInputKind.SteamCabHandle);
            Register<ActivityAcknowledgementInput>(JournalInputKind.ActivityAcknowledgement);
            Register<ExploreWeatherInput>(JournalInputKind.ExploreWeather);
            Register<JournalWeatherLimitation>(JournalInputKind.WeatherLimitation);
            Register<JournalCommandLimitation>(JournalInputKind.CommandLimitation);
            Register<JournalSlipperyTrackDraw>(JournalInputKind.SlipperyTrackDraw);
            Register<CruiseCabThrottleInput>(JournalInputKind.CruiseCabThrottle);
            Register<DirectCruiseInput>(JournalInputKind.DirectCruise);
            Register<CombinedAirBrakeInput>(JournalInputKind.CombinedAirBrake);
            Register<CombinedDynamicBrakeInput>(JournalInputKind.CombinedDynamicBrake);
            Register<CruiseControlInput>(JournalInputKind.CruiseControl);
            Register<CruiseCabAdjustmentInput>(JournalInputKind.CruiseCabAdjustment);
            Register<CruiseAuxiliaryInput>(JournalInputKind.CruiseAuxiliary);
            Register<AdhesionInput>(JournalInputKind.Adhesion);
            Register<CabMultiPositionInput>(JournalInputKind.CabMultiPosition);
            Register<RouteClockShiftInput>(JournalInputKind.RouteClockShift);

            encoders = byType.ToFrozenDictionary();
            decoders = byKind.ToFrozenDictionary();

            void Register<T>(JournalInputKind kind) where T : class, IJournalInput
            {
                byType.Add(typeof(T), (kind, static input => MemoryPackSerializer.Serialize((T)input)));
                byKind.Add(kind, Decode<T>);
            }
        }

        internal static (JournalInputKind Kind, byte[] Payload) EncodeInput(IJournalInput input)
        {
            return input is null || !encoders.TryGetValue(input.GetType(), out (JournalInputKind Kind, Func<IJournalInput, byte[]> Encode) encoder)
                ? throw new InvalidDataException("Unsupported journal input type.")
                : ((JournalInputKind Kind, byte[] Payload))(encoder.Kind, encoder.Encode(input));
        }

        internal static IJournalInput DecodeInput(JournalInputKind kind, ReadOnlySpan<byte> payload)
        {
            if (!decoders.TryGetValue(kind, out DecodeInputPayload decode))
                throw new InvalidDataException($"Unknown journal input type: {(byte)kind}.");

            IJournalInput input = decode(payload);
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