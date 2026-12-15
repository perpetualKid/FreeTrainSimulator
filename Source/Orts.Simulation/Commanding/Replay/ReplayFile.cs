using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Online.Operations;

using MemoryPack;

using NuGet.Versioning;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;

namespace Orts.Simulation.Commanding.Replay
{
    internal static class ReplayFile
    {
        internal const int MaxEntries = 1_000_000;
        private const int MaxPayloadBytes = 4096;
        private const long MaxFileBytes = 64 * 1024 * 1024;
        private const int FrameHeaderBytes = sizeof(byte) + sizeof(int);

        private enum EntryKind : byte
        {
            BrakeAdjustment = 1,
            BrakeValue = 2,
            SaveMarker = 3,
            ThrottlePercent = 4,
            ThrottleKey = 5,
            ThrottleToZero = 6,
            ReverserStep = 7,
            EngineBrakeKey = 8,
            DynamicBrakeKey = 9,
            WiperState = 10,
            CabLightState = 11,
            GenericCabItemState = 12,
            MasterKeyRequest = 13,
            OdometerDirection = 14,
            HeadlightRequest = 15,
            OdometerResetRequest = 16,
            ManualBellRequest = 17,
            WaterScoopRequest = 18,
            SanderRequest = 19,
            VacuumExhausterRequest = 20,
            PantographRequest = 21,
            TrainBrakeEquipmentRequest = 22,
            TrainDoorRequest = 23,
            BrakeInitializationRequest = 24,
            SteamValveRequest = 25,
            SteamFiringRequest = 26,
            SteamFiremanRequest = 27,
            SteamGearRequest = 28,
            SteamHandleRequest = 29,
            CameraReplayRequest = 30,
            TractionSwitchRequest = 31,
            PlayerPowerRequest = 32,
            CabButtonRequest = 33,
            ThrottleReplayRequest = 34,
            BrakeHandleRequest = 35,
            SafetyControlRequest = 36,
            TcsControlRequest = 37,
            DistributedPowerRequest = 38,
            CarOperationRequest = 39,
            ReverserRequest = 40,
            EndOfTrainControlRequest = 41,
            OutOfControlResetRequest = 42,
            JunctionSwitchRequest = 43,
            MovingTableReplayRequest = 44,
            RefillRequest = 45,
            ActivityAcknowledgementRequest = 46,
            CabChangeRequest = 47,
            UncoupleRequest = 48,
            EndOfTrainMountRequest = 49,
        }

        internal static IReplayEntry[] Capture(string filePath, Collection<IReplayEntry> history, ReplaySaveMarker marker)
        {
            IReplayEntry[] entries = history.Append(marker).ToArray();
            ValidateSession(filePath, entries);

            foreach (IReplayEntry entry in entries)
                _ = GetKind(entry);

            return entries;
        }

        internal static async Task WriteAsync(string filePath, IReadOnlyList<IReplayEntry> entries, bool cameraHistoryOmitted, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = Path.GetFullPath(filePath);
            string temporary = Path.Combine(Path.GetDirectoryName(destination), $"{Guid.NewGuid():N}{FileNameExtensions.ReplayFile}.tmp");
            bool created = false;
            try
            {
                FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
                created = true;
                await using (stream.ConfigureAwait(false))
                {
                    byte[] prefix = new byte[FrameHeaderBytes];
                    // Older readers reject a negative count rather than replaying without the camera restriction.
                    int storedCount = cameraHistoryOmitted ? -entries.Count : entries.Count;
                    byte[] header = MemoryPackSerializer.Serialize(new ReplayFileHeader
                    {
                        Version = VersionInfo.Version,
                        EntryCount = storedCount,
                    });
                    await WriteFrameAsync(stream, prefix.AsMemory(1), header, cancellationToken).ConfigureAwait(false);
                    foreach (IReplayEntry entry in entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        prefix[0] = (byte)GetKind(entry);
                        byte[] payload = entry switch
                        {
                            ReplayEntry<TrainBrakeAdjustment> adjustment => MemoryPackSerializer.Serialize(adjustment),
                            ReplayEntry<TrainBrakeValue> value => MemoryPackSerializer.Serialize(value),
                            ReplaySaveMarker marker => MemoryPackSerializer.Serialize(marker),
                            ReplayThrottlePercentInput throttle => MemoryPackSerializer.Serialize(throttle),
                            ThrottleKeyInput key => MemoryPackSerializer.Serialize(key),
                            ThrottleToZeroInput zero => MemoryPackSerializer.Serialize(zero),
                            ReverserStepInput reverser => MemoryPackSerializer.Serialize(reverser),
                            ReplayEntry<ReverserRequest> reverserRequest => MemoryPackSerializer.Serialize(reverserRequest),
                            EngineBrakeKeyInput engineBrake => MemoryPackSerializer.Serialize(engineBrake),
                            DynamicBrakeKeyInput dynamicBrake => MemoryPackSerializer.Serialize(dynamicBrake),
                            ReplayEntry<WiperState> wiper => MemoryPackSerializer.Serialize(wiper),
                            ReplayEntry<CabLightState> light => MemoryPackSerializer.Serialize(light),
                            ReplayEntry<GenericCabItemState> item => MemoryPackSerializer.Serialize(item),
                            ReplayEntry<MasterKeyRequest> masterKey => MemoryPackSerializer.Serialize(masterKey),
                            ReplayEntry<OdometerDirectionRequest> odometer => MemoryPackSerializer.Serialize(odometer),
                            ReplayEntry<HeadlightRequest> headlight => MemoryPackSerializer.Serialize(headlight),
                            ReplayEntry<OdometerResetRequest> reset => MemoryPackSerializer.Serialize(reset),
                            ReplayEntry<ManualBellRequest> bell => MemoryPackSerializer.Serialize(bell),
                            ReplayEntry<WaterScoopRequest> scoop => MemoryPackSerializer.Serialize(scoop),
                            ReplayEntry<SanderRequest> sander => MemoryPackSerializer.Serialize(sander),
                            ReplayEntry<VacuumExhausterRequest> exhauster => MemoryPackSerializer.Serialize(exhauster),
                            ReplayEntry<PantographRequest> pantograph => MemoryPackSerializer.Serialize(pantograph),
                            ReplayEntry<TrainBrakeEquipmentRequest> equipment => MemoryPackSerializer.Serialize(equipment),
                            ReplayEntry<TrainDoorRequest> doors => MemoryPackSerializer.Serialize(doors),
                            ReplayEntry<BrakeInitializationRequest> initialization => MemoryPackSerializer.Serialize(initialization),
                            ReplayEntry<SteamValveRequest> valve => MemoryPackSerializer.Serialize(valve),
                            ReplayEntry<SteamFiringRequest> firing => MemoryPackSerializer.Serialize(firing),
                            ReplayEntry<SteamFiremanRequest> fireman => MemoryPackSerializer.Serialize(fireman),
                            ReplayEntry<SteamGearRequest> gear => MemoryPackSerializer.Serialize(gear),
                            ReplayEntry<SteamHandleRequest> handle => MemoryPackSerializer.Serialize(handle),
                            ReplayEntry<CameraReplayRequest> camera => MemoryPackSerializer.Serialize(camera),
                            ReplayEntry<TractionSwitchRequest> traction => MemoryPackSerializer.Serialize(traction),
                            ReplayEntry<PlayerPowerRequest> power => MemoryPackSerializer.Serialize(power),
                            ReplayEntry<CabButtonRequest> cabButton => MemoryPackSerializer.Serialize(cabButton),
                            ReplayEntry<ThrottleReplayRequest> throttleRequest => MemoryPackSerializer.Serialize(throttleRequest),
                            ReplayEntry<BrakeHandleRequest> brakeHandle => MemoryPackSerializer.Serialize(brakeHandle),
                            ReplayEntry<SafetyControlRequest> safetyControl => MemoryPackSerializer.Serialize(safetyControl),
                            ReplayEntry<TcsControlRequest> tcsControl => MemoryPackSerializer.Serialize(tcsControl),
                            ReplayEntry<DistributedPowerRequest> distributedPower => MemoryPackSerializer.Serialize(distributedPower),
                            ReplayEntry<CarOperationRequest> carOperation => MemoryPackSerializer.Serialize(carOperation),
                            ReplayEntry<EndOfTrainControlRequest> endOfTrain => MemoryPackSerializer.Serialize(endOfTrain),
                            ReplayEntry<OutOfControlResetRequest> reset => MemoryPackSerializer.Serialize(reset),
                            ReplayEntry<JunctionSwitchRequest> junction => MemoryPackSerializer.Serialize(junction),
                            ReplayEntry<MovingTableReplayRequest> movingTable => MemoryPackSerializer.Serialize(movingTable),
                            ReplayEntry<RefillRequest> refill => MemoryPackSerializer.Serialize(refill),
                            ReplayEntry<ActivityAcknowledgementRequest> activity => MemoryPackSerializer.Serialize(activity),
                            ReplayEntry<CabChangeRequest> cabChange => MemoryPackSerializer.Serialize(cabChange),
                            ReplayEntry<UncoupleRequest> uncouple => MemoryPackSerializer.Serialize(uncouple),
                            ReplayEntry<EndOfTrainMountRequest> mount => MemoryPackSerializer.Serialize(mount),
                            _ => throw new NotSupportedException($"Unsupported replay entry: {entry.GetType().Name}."),
                        };
                        await WriteFrameAsync(stream, prefix, payload, cancellationToken).ConfigureAwait(false);
                    }
                    await stream.FlushToDiskAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, destination, overwrite: true);
                created = false;
            }
            finally
            {
                if (created)
                {
                    try
                    {
                        File.Delete(temporary);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Could not clean up temporary replay file {temporary}: {error.Message}");
                    }
                }
            }
        }

        internal static async Task<(Collection<IReplayEntry> Entries, bool CameraHistoryOmitted)> ReadAsync(string filePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (FileStream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (stream.Length > MaxFileBytes)
                    throw new InvalidDataException("Replay exceeds the supported file size.");
                byte[] prefix = new byte[FrameHeaderBytes];
                byte[] buffer = new byte[MaxPayloadBytes];
                int headerLength = await ReadFrameAsync(stream, prefix.AsMemory(1), buffer, cancellationToken).ConfigureAwait(false);
                ReplayFileHeader header = Decode<ReplayFileHeader>(buffer.AsSpan(0, headerLength));
                if (!NuGetVersion.TryParse(header.Version, out NuGetVersion minimumVersion))
                    throw new InvalidDataException("Replay header does not contain a valid application version.");
                if (VersionInfo.CurrentVersion.CompareTo(minimumVersion) < 0)
                    throw new InvalidDataException($"Replay requires FreeTrainSimulator {minimumVersion.ToNormalizedString()} or newer. Current version: {VersionInfo.Version}.");

                if (header.EntryCount < -MaxEntries)
                    throw new InvalidDataException("Invalid replay entry count.");
                int count = Math.Abs(header.EntryCount);
                if (count is <= 0 or > MaxEntries || count > (stream.Length - stream.Position) / (FrameHeaderBytes + 1))
                    throw new InvalidDataException("Invalid replay entry count.");

                List<IReplayEntry> entries = new List<IReplayEntry>(count);
                for (int index = 0; index < count; index++)
                {
                    int length = await ReadFrameAsync(stream, prefix, buffer, cancellationToken).ConfigureAwait(false);
                    EntryKind kind = (EntryKind)prefix[0];
                    ReadOnlySpan<byte> payload = buffer.AsSpan(0, length);
                    entries.Add(kind switch
                    {
                        EntryKind.BrakeAdjustment => Decode<ReplayEntry<TrainBrakeAdjustment>>(payload),
                        EntryKind.BrakeValue => Decode<ReplayEntry<TrainBrakeValue>>(payload),
                        EntryKind.SaveMarker => Decode<ReplaySaveMarker>(payload),
                        EntryKind.ThrottlePercent => Decode<ReplayThrottlePercentInput>(payload),
                        EntryKind.ThrottleKey => Decode<ThrottleKeyInput>(payload),
                        EntryKind.ThrottleToZero => Decode<ThrottleToZeroInput>(payload),
                        EntryKind.ReverserStep => Decode<ReverserStepInput>(payload),
                        EntryKind.ReverserRequest => Decode<ReplayEntry<ReverserRequest>>(payload),
                        EntryKind.EngineBrakeKey => Decode<EngineBrakeKeyInput>(payload),
                        EntryKind.DynamicBrakeKey => Decode<DynamicBrakeKeyInput>(payload),
                        EntryKind.WiperState => Decode<ReplayEntry<WiperState>>(payload),
                        EntryKind.CabLightState => Decode<ReplayEntry<CabLightState>>(payload),
                        EntryKind.GenericCabItemState => Decode<ReplayEntry<GenericCabItemState>>(payload),
                        EntryKind.MasterKeyRequest => Decode<ReplayEntry<MasterKeyRequest>>(payload),
                        EntryKind.OdometerDirection => Decode<ReplayEntry<OdometerDirectionRequest>>(payload),
                        EntryKind.HeadlightRequest => Decode<ReplayEntry<HeadlightRequest>>(payload),
                        EntryKind.OdometerResetRequest => Decode<ReplayEntry<OdometerResetRequest>>(payload),
                        EntryKind.ManualBellRequest => Decode<ReplayEntry<ManualBellRequest>>(payload),
                        EntryKind.WaterScoopRequest => Decode<ReplayEntry<WaterScoopRequest>>(payload),
                        EntryKind.SanderRequest => Decode<ReplayEntry<SanderRequest>>(payload),
                        EntryKind.VacuumExhausterRequest => Decode<ReplayEntry<VacuumExhausterRequest>>(payload),
                        EntryKind.PantographRequest => Decode<ReplayEntry<PantographRequest>>(payload),
                        EntryKind.TrainBrakeEquipmentRequest => Decode<ReplayEntry<TrainBrakeEquipmentRequest>>(payload),
                        EntryKind.TrainDoorRequest => Decode<ReplayEntry<TrainDoorRequest>>(payload),
                        EntryKind.BrakeInitializationRequest => Decode<ReplayEntry<BrakeInitializationRequest>>(payload),
                        EntryKind.SteamValveRequest => Decode<ReplayEntry<SteamValveRequest>>(payload),
                        EntryKind.SteamFiringRequest => Decode<ReplayEntry<SteamFiringRequest>>(payload),
                        EntryKind.SteamFiremanRequest => Decode<ReplayEntry<SteamFiremanRequest>>(payload),
                        EntryKind.SteamGearRequest => Decode<ReplayEntry<SteamGearRequest>>(payload),
                        EntryKind.SteamHandleRequest => Decode<ReplayEntry<SteamHandleRequest>>(payload),
                        EntryKind.CameraReplayRequest => Decode<ReplayEntry<CameraReplayRequest>>(payload),
                        EntryKind.TractionSwitchRequest => Decode<ReplayEntry<TractionSwitchRequest>>(payload),
                        EntryKind.PlayerPowerRequest => Decode<ReplayEntry<PlayerPowerRequest>>(payload),
                        EntryKind.CabButtonRequest => Decode<ReplayEntry<CabButtonRequest>>(payload),
                        EntryKind.ThrottleReplayRequest => Decode<ReplayEntry<ThrottleReplayRequest>>(payload),
                        EntryKind.BrakeHandleRequest => Decode<ReplayEntry<BrakeHandleRequest>>(payload),
                        EntryKind.SafetyControlRequest => Decode<ReplayEntry<SafetyControlRequest>>(payload),
                        EntryKind.TcsControlRequest => Decode<ReplayEntry<TcsControlRequest>>(payload),
                        EntryKind.DistributedPowerRequest => Decode<ReplayEntry<DistributedPowerRequest>>(payload),
                        EntryKind.CarOperationRequest => Decode<ReplayEntry<CarOperationRequest>>(payload),
                        EntryKind.EndOfTrainControlRequest => Decode<ReplayEntry<EndOfTrainControlRequest>>(payload),
                        EntryKind.OutOfControlResetRequest => Decode<ReplayEntry<OutOfControlResetRequest>>(payload),
                        EntryKind.JunctionSwitchRequest => Decode<ReplayEntry<JunctionSwitchRequest>>(payload),
                        EntryKind.MovingTableReplayRequest => Decode<ReplayEntry<MovingTableReplayRequest>>(payload),
                        EntryKind.RefillRequest => Decode<ReplayEntry<RefillRequest>>(payload),
                        EntryKind.ActivityAcknowledgementRequest => Decode<ReplayEntry<ActivityAcknowledgementRequest>>(payload),
                        EntryKind.CabChangeRequest => Decode<ReplayEntry<CabChangeRequest>>(payload),
                        EntryKind.UncoupleRequest => Decode<ReplayEntry<UncoupleRequest>>(payload),
                        EntryKind.EndOfTrainMountRequest => Decode<ReplayEntry<EndOfTrainMountRequest>>(payload),
                        _ => throw new InvalidDataException($"Unsupported replay entry kind {(byte)kind} at entry {index}."),
                    });
                }
                if (stream.Position != stream.Length)
                    throw new InvalidDataException("Unexpected bytes after the final replay entry.");
                ValidateSession(filePath, entries);
                return (new Collection<IReplayEntry>(entries), header.EntryCount < 0);
            }
        }

        private static async ValueTask WriteFrameAsync(FileStream stream, Memory<byte> prefix, byte[] payload, CancellationToken cancellationToken)
        {
            if (payload.Length is <= 0 or > MaxPayloadBytes || stream.Position + prefix.Length + payload.Length > MaxFileBytes)
                throw new InvalidDataException("Replay exceeds the supported file or frame size.");
            BinaryPrimitives.WriteInt32LittleEndian(prefix.Span[^sizeof(int)..], payload.Length);
            await stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        }

        private static async ValueTask<int> ReadFrameAsync(FileStream stream, Memory<byte> prefix, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stream.Length - stream.Position < prefix.Length)
                throw new InvalidDataException("Missing replay frame prefix.");
            await stream.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadInt32LittleEndian(prefix.Span[^sizeof(int)..]);
            if (length <= 0 || length > buffer.Length || length > stream.Length - stream.Position)
                throw new InvalidDataException("Invalid replay frame length.");
            await stream.ReadExactlyAsync(buffer[..length], cancellationToken).ConfigureAwait(false);
            return length;
        }

        private static T Decode<T>(ReadOnlySpan<byte> payload) where T : class
        {
            try
            {
                T entry = null;
                return MemoryPackSerializer.Deserialize(payload, ref entry) != payload.Length || entry == null
                    ? throw new InvalidDataException("Replay frame does not contain exactly one entry.")
                    : entry;
            }
            catch (Exception error) when (error is MemoryPackSerializationException or ArgumentException)
            {
                throw new InvalidDataException("Invalid replay frame payload.", error);
            }
        }

        private static EntryKind GetKind(IReplayEntry entry) => entry switch
        {
            ReplayEntry<TrainBrakeAdjustment> adjustment when adjustment.Payload != null && (adjustment.Payload.Target is not float target || float.IsFinite(target)) => EntryKind.BrakeAdjustment,
            ReplayEntry<TrainBrakeValue> value when value.Payload != null && float.IsFinite(value.Payload.Value) => EntryKind.BrakeValue,
            ReplaySaveMarker => EntryKind.SaveMarker,
            ReplayThrottlePercentInput => EntryKind.ThrottlePercent,
            ThrottleKeyInput => EntryKind.ThrottleKey,
            ThrottleToZeroInput => EntryKind.ThrottleToZero,
            ReverserStepInput => EntryKind.ReverserStep,
            ReplayEntry<ReverserRequest> => EntryKind.ReverserRequest,
            EngineBrakeKeyInput => EntryKind.EngineBrakeKey,
            DynamicBrakeKeyInput => EntryKind.DynamicBrakeKey,
            ReplayEntry<WiperState> => EntryKind.WiperState,
            ReplayEntry<CabLightState> => EntryKind.CabLightState,
            ReplayEntry<GenericCabItemState> => EntryKind.GenericCabItemState,
            ReplayEntry<MasterKeyRequest> => EntryKind.MasterKeyRequest,
            ReplayEntry<OdometerDirectionRequest> => EntryKind.OdometerDirection,
            ReplayEntry<HeadlightRequest> => EntryKind.HeadlightRequest,
            ReplayEntry<OdometerResetRequest> => EntryKind.OdometerResetRequest,
            ReplayEntry<ManualBellRequest> => EntryKind.ManualBellRequest,
            ReplayEntry<WaterScoopRequest> => EntryKind.WaterScoopRequest,
            ReplayEntry<SanderRequest> => EntryKind.SanderRequest,
            ReplayEntry<VacuumExhausterRequest> => EntryKind.VacuumExhausterRequest,
            ReplayEntry<PantographRequest> => EntryKind.PantographRequest,
            ReplayEntry<TrainBrakeEquipmentRequest> => EntryKind.TrainBrakeEquipmentRequest,
            ReplayEntry<TrainDoorRequest> => EntryKind.TrainDoorRequest,
            ReplayEntry<BrakeInitializationRequest> => EntryKind.BrakeInitializationRequest,
            ReplayEntry<SteamValveRequest> => EntryKind.SteamValveRequest,
            ReplayEntry<SteamFiringRequest> => EntryKind.SteamFiringRequest,
            ReplayEntry<SteamFiremanRequest> => EntryKind.SteamFiremanRequest,
            ReplayEntry<SteamGearRequest> => EntryKind.SteamGearRequest,
            ReplayEntry<SteamHandleRequest> => EntryKind.SteamHandleRequest,
            ReplayEntry<CameraReplayRequest> => EntryKind.CameraReplayRequest,
            ReplayEntry<TractionSwitchRequest> => EntryKind.TractionSwitchRequest,
            ReplayEntry<PlayerPowerRequest> => EntryKind.PlayerPowerRequest,
            ReplayEntry<CabButtonRequest> => EntryKind.CabButtonRequest,
            ReplayEntry<ThrottleReplayRequest> => EntryKind.ThrottleReplayRequest,
            ReplayEntry<BrakeHandleRequest> => EntryKind.BrakeHandleRequest,
            ReplayEntry<SafetyControlRequest> => EntryKind.SafetyControlRequest,
            ReplayEntry<TcsControlRequest> => EntryKind.TcsControlRequest,
            ReplayEntry<DistributedPowerRequest> => EntryKind.DistributedPowerRequest,
            ReplayEntry<CarOperationRequest> => EntryKind.CarOperationRequest,
            ReplayEntry<EndOfTrainControlRequest> => EntryKind.EndOfTrainControlRequest,
            ReplayEntry<OutOfControlResetRequest> => EntryKind.OutOfControlResetRequest,
            ReplayEntry<JunctionSwitchRequest> => EntryKind.JunctionSwitchRequest,
            ReplayEntry<MovingTableReplayRequest> => EntryKind.MovingTableReplayRequest,
            ReplayEntry<RefillRequest> => EntryKind.RefillRequest,
            ReplayEntry<ActivityAcknowledgementRequest> => EntryKind.ActivityAcknowledgementRequest,
            ReplayEntry<CabChangeRequest> => EntryKind.CabChangeRequest,
            ReplayEntry<UncoupleRequest> => EntryKind.UncoupleRequest,
            ReplayEntry<EndOfTrainMountRequest> => EntryKind.EndOfTrainMountRequest,
            _ => throw new NotSupportedException($"Unsupported or invalid replay entry: {entry?.GetType().Name}."),
        };

        private static void ValidateSession(string filePath, IReadOnlyList<IReplayEntry> entries)
        {
            if (entries.Count is <= 0 or > MaxEntries || entries[^1] is not ReplaySaveMarker terminal || !string.Equals(terminal.FileStem, Path.GetFileNameWithoutExtension(filePath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Replay must end with the save marker matching the destination filename.");
            foreach (IReplayEntry entry in entries)
            {
                if (entry == null || !double.IsFinite(entry.ClockTime) || entry.ClockTime > terminal.ClockTime)
                    throw new InvalidDataException("Replay entry has an invalid clock or occurs after the terminal save marker.");
                if (entry is ReplayEntry<ReverserRequest> reverser && reverser.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid manual reverser request.");
                if (entry is ReplayEntry<HeadlightRequest> headlight
                    && (headlight.Payload == null || headlight.Payload.Action == HeadlightAction.None || !Enum.IsDefined(headlight.Payload.Action)))
                    throw new InvalidDataException("Replay contains an invalid headlight request.");
                if (entry is ReplayEntry<OdometerResetRequest> reset
                    && (reset.Payload == null || reset.Payload.Edge == OdometerResetEdge.None || !Enum.IsDefined(reset.Payload.Edge)))
                    throw new InvalidDataException("Replay contains an invalid odometer reset request.");
                if (entry is ReplayEntry<ManualBellRequest> bell && (bell.Payload == null || !bell.Payload.Enabled.HasValue))
                    throw new InvalidDataException("Replay contains an invalid manual bell request.");
                if (entry is ReplayEntry<WaterScoopRequest> scoop && (scoop.Payload == null || !scoop.Payload.Lowered.HasValue))
                    throw new InvalidDataException("Replay contains an invalid water scoop request.");
                if (entry is ReplayEntry<SanderRequest> sander && (sander.Payload == null || !sander.Payload.Enabled.HasValue))
                    throw new InvalidDataException("Replay contains an invalid sander request.");
                if (entry is ReplayEntry<VacuumExhausterRequest> exhauster && (exhauster.Payload == null || !exhauster.Payload.Enabled.HasValue))
                    throw new InvalidDataException("Replay contains an invalid vacuum exhauster request.");
                if (entry is ReplayEntry<PantographRequest> pantograph && (pantograph.Payload == null || !pantograph.Payload.Raised.HasValue
                    || pantograph.Payload.Number < 1 || pantograph.Payload.Number > Pantographs.MaxPantoID))
                    throw new InvalidDataException("Replay contains an invalid pantograph request.");
                if (entry is ReplayEntry<TrainBrakeEquipmentRequest> equipment
                    && (equipment.Payload == null || equipment.Payload.Action == TrainBrakeEquipmentAction.None || !Enum.IsDefined(equipment.Payload.Action)))
                    throw new InvalidDataException("Replay contains an invalid train brake equipment request.");
                if (entry is ReplayEntry<TrainDoorRequest> doors
                    && (doors.Payload == null || doors.Payload.Side is not (DoorSide.Left or DoorSide.Right) || !doors.Payload.Open.HasValue))
                    throw new InvalidDataException("Replay contains an invalid train door request.");
                if (entry is ReplayEntry<BrakeInitializationRequest> initialization && initialization.Payload == null)
                    throw new InvalidDataException("Replay contains an invalid brake initialization request.");
                if (entry is ReplayEntry<SteamValveRequest> valve && (valve.Payload == null || !valve.Payload.Open.HasValue
                    || valve.Payload.Valve == SteamValve.None || !Enum.IsDefined(valve.Payload.Valve)))
                    throw new InvalidDataException("Replay contains an invalid steam valve request.");
                if (entry is ReplayEntry<SteamFiringRequest> firing && (firing.Payload == null || !firing.Payload.Enabled.HasValue
                    || firing.Payload.Control == SteamFiringControl.None || !Enum.IsDefined(firing.Payload.Control)))
                    throw new InvalidDataException("Replay contains an invalid steam firing request.");
                if (entry is ReplayEntry<SteamFiremanRequest> fireman && (fireman.Payload == null
                    || fireman.Payload.Action == SteamFiremanAction.None || !Enum.IsDefined(fireman.Payload.Action)))
                    throw new InvalidDataException("Replay contains an invalid steam fireman request.");
                if (entry is ReplayEntry<SteamGearRequest> gear && (gear.Payload == null
                    || !gear.Payload.Position.HasValue || !Enum.IsDefined(gear.Payload.Position.Value)))
                    throw new InvalidDataException("Replay contains an invalid steam gear request.");
                if (entry is ReplayEntry<SteamHandleRequest> handle && (handle.Payload == null || !handle.Payload.IsValid()))
                    throw new InvalidDataException("Replay contains an invalid steam handle request.");
                if (entry is ReplayEntry<TractionSwitchRequest> traction && traction.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid traction-switch request.");
                if (entry is ReplayEntry<PlayerPowerRequest> power && power.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid player power request.");
                if (entry is ReplayEntry<CabButtonRequest> cabButton && cabButton.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid cab button request.");
                if (entry is ReplayEntry<ThrottleReplayRequest> throttle && throttle.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid throttle request.");
                if (entry is ReplayEntry<BrakeHandleRequest> brakeHandle && brakeHandle.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid brake handle request.");
                if (entry is ReplayEntry<SafetyControlRequest> safetyControl && safetyControl.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid safety control request.");
                if (entry is ReplayEntry<TcsControlRequest> tcsControl && tcsControl.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid indexed TCS request.");
                if (entry is ReplayEntry<DistributedPowerRequest> distributedPower && distributedPower.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid distributed-power request.");
                if (entry is ReplayEntry<OutOfControlResetRequest> outOfControlReset && outOfControlReset.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid out-of-control reset request.");
                if (entry is ReplayEntry<JunctionSwitchRequest> junction && junction.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid junction switch request.");
                if (entry is ReplayEntry<MovingTableReplayRequest> movingTable && movingTable.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid moving-table request.");
                if (entry is ReplayEntry<RefillRequest> refill && refill.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid refill request.");
                if (entry is ReplayEntry<ActivityAcknowledgementRequest> activity && activity.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid activity acknowledgement.");
                if (entry is ReplayEntry<CabChangeRequest> cabChange && cabChange.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid cab change request.");
                if (entry is ReplayEntry<UncoupleRequest> uncouple && uncouple.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid uncouple request.");
                if (entry is ReplayEntry<EndOfTrainMountRequest> mount && mount.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid EOT mount request.");
                if (entry is ReplayEntry<CarOperationRequest> carOperation && carOperation.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid per-car operation request.");
                if (entry is ReplayEntry<EndOfTrainControlRequest> endOfTrain && endOfTrain.Payload?.IsValid() != true)
                    throw new InvalidDataException("Replay contains an invalid EOT control request.");
                if (entry is ReplayEntry<CameraReplayRequest> camera && (camera.Payload == null || !camera.Payload.IsValid(camera.ClockTime)
                    || camera.ClockTime + camera.Payload.Duration > terminal.ClockTime))
                    throw new InvalidDataException("Replay contains an invalid camera request.");
            }

            if (!entries.Any(IsHeldButtonEntry))
                return;

            HashSet<(TractionSwitchDevice Device, TractionSwitchAction Release)> held = new HashSet<(TractionSwitchDevice Device, TractionSwitchAction Release)>();
            HashSet<PlayerPowerAction> heldPower = new HashSet<PlayerPowerAction>();
            HashSet<CabButton> heldCabButtons = new HashSet<CabButton>();
            HashSet<int> heldTcsButtons = new HashSet<int>();
            MovingTableReplayRequest heldMovingTable = null;
            RefillRequest heldRefill = null;
            bool alerterPressed = false;
            foreach (IReplayEntry entry in entries.Where(entry => entry is ReplaySaveMarker || IsHeldButtonEntry(entry)).OrderBy(entry => entry.ClockTime))
            {
                if (entry is ReplaySaveMarker && (heldMovingTable != null || heldRefill != null))
                    throw new InvalidDataException("Replay contains a save marker during a moving-table or refill hold.");
                if (entry is ReplayEntry<MovingTableReplayRequest> table)
                {
                    MovingTableReplayRequest request = table.Payload;
                    if (request.Pressed == true)
                    {
                        if (heldMovingTable != null)
                            throw new InvalidDataException("Replay contains overlapping moving-table presses.");
                        heldMovingTable = request;
                    }
                    else
                    {
                        if (heldMovingTable == null || heldMovingTable.Uid != request.Uid || heldMovingTable.Kind != request.Kind
                            || !string.Equals(heldMovingTable.WorldFile, request.WorldFile, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Replay contains an unmatched moving-table release.");
                        heldMovingTable = null;
                    }
                }
                if (entry is ReplayEntry<RefillRequest> refill && refill.Payload.Pressed.HasValue)
                {
                    RefillRequest request = refill.Payload;
                    if (request.Pressed == true)
                    {
                        if (heldRefill != null)
                            throw new InvalidDataException("Replay contains overlapping refill presses.");
                        heldRefill = request;
                    }
                    else
                    {
                        if (heldRefill == null || (heldRefill with { Pressed = false }) != request)
                            throw new InvalidDataException("Replay contains an unmatched refill release.");
                        heldRefill = null;
                    }
                }
                if (entry is ReplaySaveMarker && heldTcsButtons.Count != 0)
                    throw new InvalidDataException("Replay contains a save marker during an indexed TCS button hold.");
                if (entry is ReplayEntry<TcsControlRequest> tcs)
                {
                    if (tcs.Payload.Control == TcsControl.MomentaryButton && tcs.Payload.Enabled.Value)
                        heldTcsButtons.Add(tcs.Payload.Index.Value);
                    else
                        heldTcsButtons.Remove(tcs.Payload.Index.Value);
                }
                if (entry is ReplaySaveMarker && alerterPressed)
                    throw new InvalidDataException("Replay contains a save marker during an alerter button hold.");
                if (entry is ReplayEntry<SafetyControlRequest> safety && safety.Payload.Control == SafetyControl.Alerter)
                    alerterPressed = safety.Payload.Pressed.Value;
                if (entry is ReplaySaveMarker && held.Count != 0)
                    throw new InvalidDataException("Replay contains a save marker during a traction-switch button hold.");
                if (entry is ReplaySaveMarker && heldPower.Count != 0)
                    throw new InvalidDataException("Replay contains a save marker during a player power button hold.");
                if (entry is ReplaySaveMarker && heldCabButtons.Count != 0)
                    throw new InvalidDataException("Replay contains a save marker during a cab button hold.");
                if (entry is ReplayEntry<CabButtonRequest> cab && !(cab.Payload.Pressed == true
                    ? heldCabButtons.Add(cab.Payload.Button) : heldCabButtons.Remove(cab.Payload.Button)))
                    throw new InvalidDataException("Replay contains an unmatched cab button edge.");
                if (entry is ReplayEntry<PlayerPowerRequest> power)
                {
                    PlayerPowerAction edge = power.Payload.ButtonRelease;
                    if (edge != PlayerPowerAction.None && !(power.Payload.Action == edge ? heldPower.Remove(edge) : heldPower.Add(edge)))
                        throw new InvalidDataException("Replay contains an unmatched player power button edge.");
                }

                if (entry is not ReplayEntry<TractionSwitchRequest> traction)
                    continue;

                TractionSwitchAction release = TractionSwitchRequest.ButtonRelease(traction.Payload.Action);
                var button = (traction.Payload.Device, release);
                if (release != TractionSwitchAction.None && !(traction.Payload.Action == release ? held.Remove(button) : held.Add(button)))
                    throw new InvalidDataException("Replay contains an unmatched traction-switch button edge.");
            }

            static bool IsHeldButtonEntry(IReplayEntry entry) => entry is ReplayEntry<TractionSwitchRequest> or ReplayEntry<PlayerPowerRequest> or ReplayEntry<CabButtonRequest>
                or ReplayEntry<MovingTableReplayRequest> || entry is ReplayEntry<RefillRequest> refill && refill.Payload.Pressed.HasValue
                || entry is ReplayEntry<SafetyControlRequest> safety && safety.Payload.Control == SafetyControl.Alerter
                || entry is ReplayEntry<TcsControlRequest> tcs && tcs.Payload.Control != TcsControl.Switch;
        }
    }
}