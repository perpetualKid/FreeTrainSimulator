using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.Shim;

using Orts.Formats.Msts;
using Orts.Formats.Msts.Files;
using Orts.Formats.Msts.Models;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator
{
    /// <summary>Imports one legacy consist and its reusable vehicles.</summary>
    internal sealed class FormationModelImportHandler : ContentHandlerBase<FormationModelHeader>
    {
        public static Task<FormationModel> ExpandFormationModel(FolderModel folder, string consistId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folder);
            ArgumentException.ThrowIfNullOrWhiteSpace(consistId);
            if (!IsValidSourceName(consistId) || consistId.EndsWith(".con", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected a consist filename stem.", nameof(consistId));

            ValidateFileId(consistId, nameof(consistId));
            cancellationToken.ThrowIfCancellationRequested();
            return Convert(consistId, folder, cancellationToken);
        }

        private static async Task<FormationModel> Convert(string consistId, FolderModel folder, CancellationToken cancellationToken)
        {
            FolderStructure.ContentFolder content = folder.MstsContentFolder();
            string consistPath = content.ConsistFile(consistId);
            ConsistFile consist = ConsistFile.ReadForImport(consistPath);
            Dictionary<string, VehicleModel> vehicles = new Dictionary<string, VehicleModel>(StringComparer.OrdinalIgnoreCase);
            Dictionary<int, int> occurrences = consist.Train.Wagons.Where(entry => entry.HasUiD).CountBy(entry => entry.UiD).ToDictionary();
            ImmutableArray<FormationVehicle>.Builder entries = ImmutableArray.CreateBuilder<FormationVehicle>();
            int poweredVehicleCount = 0;
            VehiclePropulsion propulsionKinds = VehiclePropulsion.None;

            foreach (Wagon entry in consist.Train.Wagons)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsEOT)
                    throw Invalid("End-of-train devices are not supported.");

                bool uniqueId = entry.HasUiD && occurrences[entry.UiD] == 1;
                if (!uniqueId)
                    Trace.TraceWarning($"'{consistPath}': Missing, invalid or duplicate UiD at position {entries.Count + 1}; leaving MemberId unset.");

                bool powered = entry.IsEngine;
                string trainset = entry.Folder;
                string basename = entry.Name;

                if (!IsValidSourceName(trainset) || !IsValidSourceName(basename) || HasVehicleExtension(basename))
                    throw Invalid($"Expected a vehicle basename and a single TRAINSET folder at position {entries.Count + 1}.");

                string vehiclePath = powered ? content.EngineFile(trainset, basename) : content.WagonFile(trainset, basename);
                if (!vehicles.TryGetValue(vehiclePath, out VehicleModel vehicle))
                {
                    if (File.Exists(Path.Combine(content.TrainSetsFolder, trainset, "OpenRails", Path.GetFileName(vehiclePath))))
                        throw Invalid($"Open Rails vehicle overlay is not supported for '{vehiclePath}'.");

                    vehicle = await VehicleModelImportHandler.Convert(vehiclePath, basename, powered, folder, cancellationToken).ConfigureAwait(false);
                    vehicles.Add(vehiclePath, vehicle);
                }

                if (vehicle.Propulsion != VehiclePropulsion.None)
                    poweredVehicleCount++;
                propulsionKinds |= vehicle.Propulsion;

                entries.Add(new FormationVehicle()
                {
                    VehicleId = vehicle.Id,
                    Reversed = entry.Flip,
                    MemberId = uniqueId ? entry.UiD.ToString(CultureInfo.InvariantCulture) : null,
                });
            }

            FormationModel formation = new FormationModel()
            {
                Id = consistId,
                Name = consist.Name,
                VehicleCount = entries.Count,
                PoweredVehicleCount = poweredVehicleCount,
                PropulsionKinds = propulsionKinds,
                Vehicles = entries.ToImmutable(),
            };
            await CreateWithHeader<FormationModelHeader, FormationModel, FolderModel>(formation, folder, cancellationToken).ConfigureAwait(false);
            modelTaskCache[formation.Hierarchy()] = Task.FromResult<FormationModelHeader>(formation);
            collectionUpdateRequired[folder.Hierarchy()] = true;
            return formation;

            InvalidDataException Invalid(string reason) => new InvalidDataException($"'{consistPath}': {reason}");
        }

        private static bool IsValidSourceName(string name) => name.ValidateFileNameComponent() && name.AsSpan().Trim().Length == name.Length && !name.Contains('~', StringComparison.OrdinalIgnoreCase); // no DOS short-path aliases

        private static bool HasVehicleExtension(string name) => name.EndsWith(".eng", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".wag", StringComparison.OrdinalIgnoreCase);
    }
}