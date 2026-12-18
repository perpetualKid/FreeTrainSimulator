using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using Orts.Formats.Msts.Parsers;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        public bool RequestEndOfTrainMount(bool mount, string filePath)
        {
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            Train train = player?.Train;
            string folder = Simulator.RouteFolder.ContentFolder.EndOfTrainDevicesFolder;
            string stockPath = Path.GetRelativePath(folder, filePath).Replace('\\', '/');
            if (!EndOfTrainMountRequest.IsDevicePath(stockPath) || !CanChangeFittedEndOfTrain(player, mount, filePath))
                return false;

            EndOfTrainDevice newDevice = null;
            if (mount)
            {
                try
                {
                    newDevice = LoadEndOfTrainDevice(train, filePath, null);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or STFException)
                {
                    Trace.TraceWarning($"Could not mount EOT '{filePath}': {error}");
                    return false;
                }
            }

            if (ReplayOwnsInput)
                TakeOverReplay();
            if (!ReferenceEquals(player, Simulator.PlayerLocomotive) || !ReferenceEquals(train, player.Train) || !CanChangeFittedEndOfTrain(player, mount, filePath))
                return false;

            EndOfTrainMountRequest request = DescribeEndOfTrainMount(player, mount, stockPath);
            double clockTime = Simulator.ClockTime;
            bool validRequest = request?.PayloadValid() == true;
            bool validClock = double.IsFinite(clockTime);
            bool supported = validRequest && IsOriginalExploreLocomotive(player) && EndOfTrainLayoutMatches(train);
            string command = mount ? "Mount end-of-train device" : "Remove end-of-train device";
            ObservePeriodicJournalInputBoundary();
            EndOfTrainMountInput input = null;
            if (supported && validClock && PeriodicCommandJournalAcceptingInputs && commandJournalSelections != null)
            {
                try
                {
                    ImmutableArray<byte> stockPathHash = HashEndOfTrainStockPath(stockPath).ToImmutableArray();
                    ImmutableArray<byte> stockDefinitionHash = default;
                    if (mount)
                    {
                        string resolved = ResolveJournalEndOfTrainStock(folder, stockPath);
                        if (!string.Equals(Path.GetFullPath(filePath), resolved, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("The selected end-of-train stock does not match the journal locator.");
                        stockDefinitionHash = HashEndOfTrainDefinition(filePath).ToImmutableArray();
                    }
                    ImmutableArray<byte> consistHash = Convert.FromHexString(request.ConsistFingerprint).ToImmutableArray();
                    input = CreateInput(mount ? stockPath : null);
                    if (input.StockPath != null && JournalPayloadCodec.EncodeInput(input).Payload.Length >= JournalFile.MaxInputBytes)
                        input = CreateInput(null);

                    EndOfTrainMountInput CreateInput(string locator) => new EndOfTrainMountInput(clockTime)
                    {
                        MountedDeviceId = newDevice?.ID,
                        TrainNumber = request.TrainNumber.Value,
                        LeadIndex = request.LeadIndex.Value,
                        ConsistHash = consistHash,
                        StockPathHash = stockPathHash,
                        StockDefinitionHash = stockDefinitionHash,
                        StockPath = locator,
                    };
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    supported = false;
                    command = $"{command} ({error.Message})";
                }
            }
            TrainCar[] previousCars = input == null ? null : train.Cars.ToArray();
            if (input == null)
                CapturePeriodicCabInput(player, supported, validClock, null, command);
            bool applied = false;
            try
            {
                ApplyEndOfTrainMount(train, newDevice);
                applied = true;
            }
            finally
            {
                if (!applied)
                    MarkReplayHistoryUnavailable();
            }
            if (previousCars != null && PeriodicCommandJournalAcceptingInputs)
            {
                if (!EndOfTrainMountOutcomeMatches(player, train, previousCars, newDevice))
                    InvalidatePeriodicCommandJournal(CommandJournalStopReason.TargetChanged, command);
                else
                {
                    periodicEndOfTrainDevice = train.EndOfTrainDevice;
                    periodicEndOfTrainCarCount = train.Cars.Count;
                }
            }

            if (input != null)
                CapturePeriodicCabInput(player, supported, validClock, input, command);
            
            if (resumedFromSnapshot || !validRequest)
                MarkManualHistoryIncomplete();
            else
                RecordAppliedReplayEntry(new ReplayEntry<EndOfTrainMountRequest>(clockTime, request));
            return true;
        }

        private void ApplyReplayEndOfTrainMount(EndOfTrainMountRequest request)
        {
            if (resumedFromSnapshot || request?.PayloadValid() != true)
                throw new InvalidDataException("Invalid EOT mount replay request.");

            MSTSLocomotive player = Simulator.PlayerLocomotive;
            bool mount = request.Mount.Value;
            string filePath = Path.Combine(Simulator.RouteFolder.ContentFolder.EndOfTrainDevicesFolder, request.StockPath.Replace('/', Path.DirectorySeparatorChar));

            if (!CanChangeFittedEndOfTrain(player, mount, filePath) || DescribeEndOfTrainMount(player, mount, request.StockPath) != request)
                throw new InvalidDataException("EOT mount replay does not match the original stopped consist and device.");

            Train train = player.Train;
            ApplyEndOfTrainMount(train, mount ? LoadEndOfTrainDevice(train, filePath, null) : null);
        }

        private void ApplyJournalEndOfTrainMount(EndOfTrainMountInput input)
        {
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            if (!IsOriginalExploreLocomotive(player) || input.StockPathHash.IsDefault || input.StockPathHash.Length != SHA256.HashSizeInBytes
                || input.ConsistHash.IsDefault || input.ConsistHash.Length != SHA256.HashSizeInBytes || input.MountedDeviceId is < 0 or >= 99999)
                throw new InvalidDataException("Invalid end-of-train journal mount request.");

            Train train = player.Train;
            bool mount = input.MountedDeviceId.HasValue;
            if (mount ? input.StockDefinitionHash.IsDefault || input.StockDefinitionHash.Length != SHA256.HashSizeInBytes : !input.StockDefinitionHash.IsDefault)
                throw new InvalidDataException("Invalid end-of-train journal stock definition fingerprint.");
            string stockFolder = Simulator.RouteFolder.ContentFolder.EndOfTrainDevicesFolder;
            if (input.StockPath != null && (!mount || !EndOfTrainMountRequest.IsDevicePath(input.StockPath)
                || !input.StockPathHash.AsSpan().SequenceEqual(HashEndOfTrainStockPath(input.StockPath))))
                throw new InvalidDataException("Invalid end-of-train journal stock locator.");
            string filePath = !mount ? train.EndOfTrainDevice?.WagFilePath : input.StockPath == null
                ? FindJournalEndOfTrainStock(stockFolder, input.StockPathHash) : ResolveJournalEndOfTrainStock(stockFolder, input.StockPath);
            if (filePath == null || !EndOfTrainLayoutMatches(train) || !CanChangeFittedEndOfTrain(player, mount, filePath))
                throw new InvalidDataException("End-of-train journal mount does not match the stopped consist or fitted device.");

            string relativePath = Path.GetRelativePath(stockFolder, filePath).Replace('\\', '/');
            EndOfTrainMountRequest request = DescribeEndOfTrainMount(player, mount, relativePath);
            
            if (request?.PayloadValid() != true || request.TrainNumber != input.TrainNumber || request.LeadIndex != input.LeadIndex || !input.StockPathHash.AsSpan().SequenceEqual(HashEndOfTrainStockPath(relativePath))
                || !input.ConsistHash.AsSpan().SequenceEqual(Convert.FromHexString(request.ConsistFingerprint)))
                throw new InvalidDataException("End-of-train journal mount does not match the recorded consist or stock identity.");
            
            if (mount && !input.StockDefinitionHash.AsSpan().SequenceEqual(HashEndOfTrainDefinition(filePath)))
                throw new InvalidDataException("The end-of-train stock definition has changed since recording.");

            TrainCar[] previousCars = train.Cars.ToArray();
            EndOfTrainDevice device = mount ? LoadEndOfTrainDevice(train, filePath, input.MountedDeviceId) : null;
            ApplyEndOfTrainMount(train, device);

            if (!EndOfTrainMountOutcomeMatches(player, train, previousCars, device))
                throw new InvalidDataException("End-of-train journal mount changed more than the recorded tail device.");
        }

        private bool EndOfTrainMountOutcomeMatches(MSTSLocomotive player, Train train, TrainCar[] previousCars, EndOfTrainDevice mounted)
        {
            int unchangedCars = mounted == null ? previousCars.Length - 1 : previousCars.Length;
            if (!ReferenceEquals(player, Simulator.PlayerLocomotive) || !ReferenceEquals(train, player.Train) || !ReferenceEquals(train.LeadLocomotive, player) || !ReferenceEquals(train.EndOfTrainDevice, mounted)
                || train.Cars.Count != unchangedCars + (mounted == null ? 0 : 1) 
                || (mounted == null ? previousCars[^1].Train != null : !ReferenceEquals(train.Cars[^1], mounted) || !ReferenceEquals(mounted.Train, train)))
                return false;
            
            for (int index = 0; index < unchangedCars; index++)
            {
                if (!ReferenceEquals(train.Cars[index], previousCars[index]) || !ReferenceEquals(previousCars[index].Train, train))
                    return false;
            }
            return true;
        }

        private static byte[] HashEndOfTrainStockPath(string relativePath) => SHA256.HashData(Encoding.UTF8.GetBytes(relativePath.ToUpperInvariant()));

        private static byte[] HashEndOfTrainDefinition(string filePath)
        {
            using (FileStream stream = File.OpenRead(filePath))
            {
                return SHA256.HashData(stream);
            }
        }

        private static string ResolveJournalEndOfTrainStock(string stockFolder, string stockPath)
        {
            int separator = stockPath.IndexOf('/', StringComparison.Ordinal);
            EnumerationOptions matching = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0, IgnoreInaccessible = false };
            string fileName = stockPath[(separator + 1)..];
            IEnumerable<string> paths = Directory.EnumerateDirectories(stockFolder, stockPath[..separator], matching).SelectMany(folder => Directory.EnumerateFiles(folder, fileName, matching));
            return RequireUniqueStockMatch(paths);
        }

        private static string RequireUniqueStockMatch(IEnumerable<string> paths)
        {
            using (IEnumerator<string> matches = paths.GetEnumerator())
            {
                if (!matches.MoveNext())
                    throw new InvalidDataException("The end-of-train stock recorded by the journal is missing.");
                string path = matches.Current;
                if (matches.MoveNext())
                    throw new InvalidDataException("The end-of-train stock recorded by the journal is ambiguous.");
                return path;
            }
        }

        private static string FindJournalEndOfTrainStock(string stockFolder, ImmutableArray<byte> stockPathHash)
        {
            string match = null;
            if (Directory.Exists(stockFolder))
            {
                foreach (string directory in Directory.EnumerateDirectories(stockFolder))
                {
                    foreach (string path in Directory.EnumerateFiles(directory, "*.eot"))
                    {
                        string relativePath = Path.GetRelativePath(stockFolder, path).Replace('\\', '/');
                        if (!EndOfTrainMountRequest.IsDevicePath(relativePath) || !stockPathHash.AsSpan().SequenceEqual(HashEndOfTrainStockPath(relativePath)))
                            continue;
                        if (match != null)
                            throw new InvalidDataException("The end-of-train stock recorded by the journal is ambiguous.");
                        match = path;
                    }
                }
            }
            return match ?? throw new InvalidDataException("The end-of-train stock recorded by the journal is missing.");
        }

        private EndOfTrainMountRequest DescribeEndOfTrainMount(MSTSLocomotive player, bool mount, string stockPath)
        {
            Train train = player.Train;
            if (MultiPlayerManager.IsMultiPlayer() || Simulator.TimetableMode || !ReferenceEquals(train, Simulator.OriginalPlayerTrain) || !ReferenceEquals(train.LeadLocomotive, player))
                return null;

            return new EndOfTrainMountRequest
            {
                Mount = mount,
                TrainNumber = train.Number,
                LeadIndex = train.LeadLocomotiveIndex,
                ConsistFingerprint = train.GetConsistFingerprint(GetReplayStockPath, requireCarOwnership: true, static (_, _) => { }),
                StockPath = stockPath,
            };
        }

        private static bool CanChangeFittedEndOfTrain(MSTSLocomotive player, bool mount, string filePath)
        {
            Train train = player?.Train;
            if (train == null || train.Cars.Count == 0 || !(player.AbsSpeedMpS <= Simulator.MaxStoppedMpS))
                return false;

            EndOfTrainDevice current = train.EndOfTrainDevice;
            return mount ? current == null && train.Cars[^1] is not EndOfTrainDevice
                : current != null && ReferenceEquals(current, train.Cars[^1]) && ReferenceEquals(current.Train, train)
                    && string.Equals(current.WagFilePath, filePath, StringComparison.OrdinalIgnoreCase);
        }

        private static EndOfTrainDevice LoadEndOfTrainDevice(Train train, string filePath, int? recordedDeviceId)
        {
            RollingStock.GenericWAGFile stock = RollingStock.SharedGenericWAGFileManager.Get(filePath);
            if (stock.IsEngine || stock.OpenRails?.DLL != null)
                throw new InvalidDataException("Expected a native end-of-train device definition.");

            EndOfTrainDevice device = new(filePath, recordedDeviceId) { Train = train };
            device.Load();
            device.Initialize();
            return device;
        }

        private static void ApplyEndOfTrainMount(Train train, EndOfTrainDevice device)
        {
            if (device != null)
            {
                device.CarID = $"{train.Number} - EOT";
                train.Cars.Add(device);
                Simulator.Instance.WheelGeometry.Initialize(device);
                train.EndOfTrainDevice = device;
                train.CalculatePositionOfEOT();
            }
            else
            {
                device = train.EndOfTrainDevice;
                train.RecalculateRearTraveller();
                device.Train = null;
                device.IsPartOfActiveTrain = false;
                train.Cars.RemoveAt(train.Cars.Count - 1);
                train.EndOfTrainDevice = null;
            }
            train.PhysicsUpdate(0);
        }
    }
}