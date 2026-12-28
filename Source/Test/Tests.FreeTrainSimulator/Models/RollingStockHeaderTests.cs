using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Base;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Shim;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Models
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class RollingStockHeaderTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod]
        public async Task BrowseReadsHeaderWithoutPayload()
        {
            CancellationToken token = TestContext.CancellationToken;
            FolderModel folder = new FolderModel(Guid.NewGuid().ToString("N"), string.Empty, new ContentModel());
            VehicleLoadCapabilities mixedLoad = VehicleLoadCapabilities.Passenger | VehicleLoadCapabilities.Freight;
            VehicleModel vehicle = new VehicleModel { Id = "motor", Category = TrainCarType.Engine, Propulsion = VehiclePropulsion.Electric, LoadCapabilities = mixedLoad, Mass = 40_000, ServiceBrakeForce = 10_000 };
            FormationModel formation = new FormationModel { Id = "train", VehicleCount = 1, PoweredVehicleCount = 1, PropulsionKinds = VehiclePropulsion.Electric, Vehicles = [new FormationVehicle { VehicleId = vehicle.Id }] };
            await WriteHeaderPrefix<VehicleModelHeader>(vehicle.Id, MemoryPackSerializer.Serialize(vehicle)).ConfigureAwait(false);
            await WriteHeaderPrefix<FormationModelHeader>(formation.Id, MemoryPackSerializer.Serialize(formation)).ConfigureAwait(false);

            Task<FormationModel> brokenPayload = folder.GetFormation(formation.Id, token);
            ImmutableArray<VehicleModelHeader> vehicles = await folder.GetVehicles(token).ConfigureAwait(false);
            ImmutableArray<FormationModelHeader> formations = await folder.GetFormations(token).ConfigureAwait(false);
            Assert.HasCount(1, vehicles);
            Assert.HasCount(1, formations);
            VehicleModelHeader vehicleHeader = vehicles[0];
            FormationModelHeader formationHeader = formations[0];
            Assert.AreEqual((vehicle.Id, VehiclePropulsion.Electric), (vehicleHeader.Id, vehicleHeader.Propulsion));
            Assert.AreEqual(mixedLoad, vehicleHeader.LoadCapabilities);
            Assert.AreEqual((formation.Id, 1, 1), (formationHeader.Id, formationHeader.VehicleCount, formationHeader.PoweredVehicleCount));
            await Assert.ThrowsExactlyAsync<MemoryPackSerializationException>(() => brokenPayload).ConfigureAwait(false);

            async Task WriteHeaderPrefix<THeader>(string id, byte[] bytes) where THeader : ModelBase, IMemoryPackable<THeader>, new()
            {
                using (MemoryStream stream = new MemoryStream(bytes))
                {
                    _ = await HeaderModelHandler<THeader>.ReadAsync(stream, bytes.Length, token).ConfigureAwait(false);
                    Assert.IsLessThan(stream.Length, stream.Position);
                    string path = ModelFileResolver<THeader>.FilePath(id, folder) + ContentHandlerBase<THeader>.SaveStateExtension;
                    _ = Directory.CreateDirectory(Path.GetDirectoryName(path));
                    await File.WriteAllBytesAsync(path, bytes.AsMemory(0, (int)stream.Position), token).ConfigureAwait(false);
                }
            }
        }

        [TestMethod]
        public async Task FormationReimportRefreshesSummaryAndRejectsOversizedMetadata()
        {
            CancellationToken token = TestContext.CancellationToken;
            const string signature = "SIMISA@@@@@@@@@@JINX0D0t______\n\n";
            const string consistId = "train";
            const string diesel = "Engine ( UiD ( 0 ) EngineData ( Diesel Stock ) )";
            string folderId = Guid.NewGuid().ToString("N");
            string legacy = Path.Combine(ModelStore.ContentRoot, "legacy-" + folderId);
            FolderModel folder = new FolderModel(folderId, legacy, new ContentModel());
            string consists = Directory.CreateDirectory(Path.Combine(legacy, "TRAINS", "CONSISTS")).FullName;
            string stock = Directory.CreateDirectory(Path.Combine(legacy, "TRAINS", "TRAINSET", "Stock")).FullName;
            string source = Path.Combine(consists, consistId + ".con");
            await File.WriteAllTextAsync(Path.Combine(stock, "Diesel.eng"), signature + "Wagon ( Diesel Mass ( 40t ) ) Engine ( Diesel Type ( Diesel ) MaxForce ( 60kN ) )", token).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(stock, "Electric.eng"), signature + "Wagon ( Electric Mass ( 40t ) ) Engine ( Electric Type ( Electric ) MaxForce ( 60kN ) )", token).ConfigureAwait(false);
            await File.WriteAllTextAsync(source, signature + $"Train ( TrainCfg ( Original {diesel} ) )", token).ConfigureAwait(false);
            await ContentModelConverter.ConvertFormation(folder, consistId, token).ConfigureAwait(false);
            FormationModelHeader original = (await folder.GetFormations(token).ConfigureAwait(false))[0];
            Assert.AreEqual((1, 1, VehiclePropulsion.Diesel), (original.VehicleCount, original.PoweredVehicleCount, original.PropulsionKinds));

            await File.WriteAllTextAsync(source, signature + $"""
                Train ( TrainCfg ( Mixed
                    Engine ( UiD ( 1 ) EngineData ( Electric Stock ) )
                    {diesel}
                    Engine ( UiD ( 2 ) EngineData ( Diesel Stock ) )
                ) )
                """, token).ConfigureAwait(false);
            FormationModel imported = await ContentModelConverter.ConvertFormation(folder, consistId, token).ConfigureAwait(false);
            FormationModelHeader mixed = (await folder.GetFormations(token).ConfigureAwait(false))[0];
            Assert.AreEqual((3, 3, VehiclePropulsion.Diesel | VehiclePropulsion.Electric), (mixed.VehicleCount, mixed.PoweredVehicleCount, mixed.PropulsionKinds));
            Assert.AreSame(imported, await folder.GetFormation(consistId, token).ConfigureAwait(false));

            string destination = ModelFileResolver<FormationModelHeader>.FilePath(consistId, folder) + ContentHandlerBase<FormationModelHeader>.SaveStateExtension;
            byte[] priorBytes = await File.ReadAllBytesAsync(destination, token).ConfigureAwait(false);
            string oversizedName = new string('a', 70 * 1024);
            await File.WriteAllTextAsync(source, signature + $"Train ( TrainCfg ( Oversized Name ( {oversizedName} ) {diesel} ) )", token).ConfigureAwait(false);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ContentModelConverter.ConvertFormation(folder, consistId, token)).ConfigureAwait(false);
            Assert.AreSequenceEqual(priorBytes, await File.ReadAllBytesAsync(destination, token).ConfigureAwait(false));
            Assert.AreSame(imported, await folder.GetFormation(consistId, token).ConfigureAwait(false));
        }

        [TestMethod]
        public async Task FormationSaveBoundsHeaderNotPayload()
        {
            CancellationToken token = TestContext.CancellationToken;
            const int headerLimit = 64 * 1024;
            FolderModel folder = new FolderModel(Guid.NewGuid().ToString("N"), string.Empty, new ContentModel());
            FormationVehicle vehicle = new FormationVehicle { VehicleId = new string('v', 512) };
            FormationModel model = new FormationModel
            {
                Id = "train",
                Name = new string('a', headerLimit),
                VehicleCount = 256,
                Vehicles = Enumerable.Repeat(vehicle, 256).ToImmutableArray(),
            };
            model.RefreshModel();
            int overhead = MemoryPackSerializer.Serialize<FormationModelHeader>(model).Length - model.Name.Length;
            FormationModel atLimit = model with { Name = new string('a', headerLimit - overhead) };
            Assert.AreEqual(headerLimit, MemoryPackSerializer.Serialize<FormationModelHeader>(atLimit).Length);

            await FormationModelHandler.SaveAsync(atLimit, folder, token).ConfigureAwait(false);
            string destination = ModelFileResolver<FormationModelHeader>.FilePath(atLimit.Id, folder) + ContentHandlerBase<FormationModelHeader>.SaveStateExtension;
            Assert.IsTrue(new FileInfo(destination).Length > 2L * headerLimit);

            FormationModel overLimit = atLimit with { Name = atLimit.Name + "a" };
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => FormationModelHandler.SaveAsync(overLimit, folder, token)).ConfigureAwait(false);
        }
    }
}