using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        private static readonly int[] expectedWheelBogieMatrices = [1, 1, 4, 4];

        [TestMethod]
        [DataRow("valid")]
        [DataRow("missing")]
        [DataRow("cyclic")]
        [DataRow("malformed")]
        [DataRow("eot")]
        public async Task WagonWheelGeometryIsAvailableWithoutAViewerAsync(string shapeKind)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(WagonWheelGeometryIsAvailableWithoutAViewerAsync), [shapeKind], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, Path.Combine(Environment.CurrentDirectory, "TestResults", "NativeContent"));
            bool endOfTrain = shapeKind == "eot";
            string stockDirectory = endOfTrain ? Path.Combine(fixture.ContentRoot, "Trains", "Orts_Eot", "GeometryCar") : Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine");
            Directory.CreateDirectory(stockDirectory);
            string stockPath = Path.Combine(stockDirectory, endOfTrain ? "GeometryCar.eot" : "GeometryCar.wag");
            string stockDefinition = """
                SIMISA@@@@@@@@@@JINX0D0t______
                Wagon ( GeometryCar
                    Type ( Freight ) WagonShape ( Geometry.s ) Size ( 3m 4m 16m ) Mass ( 20t )
                    WheelRadius ( 0.5m ) NumWheels ( 4 ) BrakeSystemType ( Air_single_pipe )
                )
                """;
            if (endOfTrain)
                stockDefinition += "\nORTSEOT ( Level ( TwoWay ) )";
            await File.WriteAllTextAsync(stockPath, stockDefinition, token).ConfigureAwait(false);
            if (shapeKind == "malformed")
            {
                await File.WriteAllTextAsync(Path.Combine(stockDirectory, "Geometry.s"), "SIMISA@@@@@@@@@@JINX0s1t________\nshape ( shape_header label bad token )", token).ConfigureAwait(false);
            }
            else if (shapeKind != "missing")
            {
                string rootParent = shapeKind == "cyclic" ? "1" : "-1";
                await File.WriteAllTextAsync(Path.Combine(stockDirectory, "Geometry.s"), $$"""
                    SIMISA@@@@@@@@@@JINX0s1t________
                    shape (
                        shape_header ( 0 ) volumes ( 0 ) shader_names ( 0 ) texture_filter_names ( 0 )
                        points ( 0 ) uv_points ( 0 ) normals ( 0 ) sort_vectors ( 0 ) colours ( 0 )
                        matrices ( 8
                            matrix MAIN ( 1 0 0 0 1 0 0 0 1 0 10 100 )
                            matrix BOGIE1 ( 1 0 0 0 1 0 0 0 1 0 0 4 )
                            matrix WHEELS11 ( 1 0 0 0 1 0 0 0 1 0 0 1 )
                            matrix WHEELS12 ( 1 0 0 0 1 0 0 0 1 0 0 -1 )
                            matrix BOGIE2 ( -1 0 0 0 1 0 0 0 -1 0 0 -4 )
                            matrix WHEELS21 ( 1 0 0 0 1 0 0 0 1 0 0 2 )
                            matrix WHEELS2.2 ( 1 0 0 0 1 0 0 0 1 0 0 -1 )
                            matrix WHEELS9 ( 1 0 0 0 1 0 0 0 1 0 3 0 )
                        )
                        images ( 0 ) textures ( 0 ) light_materials ( 0 ) light_model_cfgs ( 0 )
                        vtx_states ( 0 ) prim_states ( 0 )
                        lod_controls ( 1 lod_control ( distance_levels_header ( 0 ) distance_levels ( 1
                            distance_level ( distance_level_header ( dlevel_selection ( 100 ) hierarchy ( 8 {{rootParent}} 0 1 1 0 4 4 0 ) )
                                sub_objects ( 1 sub_object (
                                    sub_object_header ( 0 0 0 0 0 geometry_info ( 0 0 0 0 0 0 0 0 0 0 geometry_nodes ( 0 ) geometry_node_map ( 0 ) ) )
                                    vertices ( 0 ) vertex_sets ( 0 )
                                    primitives ( 1 indexed_trilist ( vertex_idxs ( 3 0 0 0 ) normal_idxs ( 0 ) flags ( 0 ) ) )
                                ) )
                            )
                        ) ) )
                    )
                    """, token).ConfigureAwait(false);
            }
            if (!endOfTrain)
            {
                string consist = await File.ReadAllTextAsync(fixture.ConsistFile, token).ConfigureAwait(false);
                await File.WriteAllTextAsync(fixture.ConsistFile, consist.Replace("EngineData ( BridgeEngine BridgeEngine ) )", "EngineData ( BridgeEngine BridgeEngine ) )\nWagon ( UiD ( 1 ) WagonData ( GeometryCar BridgeEngine ) )", StringComparison.Ordinal), token).ConfigureAwait(false);
            }

            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            Train train = simulator.PlayerLocomotive.Train;
            float originalLength = train.Length;
            WorldLocation originalRear = train.RearLocation;
            if (endOfTrain)
            {
                Assert.IsTrue(simulator.Log.RequestEndOfTrainMount(true, stockPath));
                Assert.IsGreaterThan(originalLength, train.Length);
            }
            Assert.HasCount(2, train.Cars);
            AssertGeometry(train.Cars[1]);

            byte[] snapshot = MemoryPackSerializer.Serialize(await simulator.Snapshot().ConfigureAwait(false));
            Simulation restored = await Simulation.CreateAsync(simulator.UserSettings, simulator.RouteModel, token).ConfigureAwait(false);
            restored.BeforeRestore(simulator.PathName, simulator.InitialLocation);
            await restored.Restore(MemoryPackSerializer.Deserialize<SimulatorSaveState>(snapshot)).ConfigureAwait(false);
            Train restoredTrain = restored.OriginalPlayerTrain;
            Assert.HasCount(2, restoredTrain.Cars);
            AssertGeometry(restoredTrain.Cars[1]);
            if (endOfTrain)
            {
                Assert.AreEqual(train.Length, restoredTrain.Length, 0.001f);
                Assert.AreEqual(0f, WorldLocation.GetDistanceVector(train.RearLocation, restoredTrain.RearLocation).Length(), 0.001f);
                restored.PlayerLocomotive = (MSTSLocomotive)restoredTrain.Cars[0];
                Assert.IsTrue(restored.Log.RequestEndOfTrainMount(false, stockPath));
                Assert.HasCount(1, restoredTrain.Cars);
                Assert.AreEqual(originalLength, restoredTrain.Length, 0.001f);
                Assert.AreEqual(0f, WorldLocation.GetDistanceVector(originalRear, restoredTrain.RearLocation).Length(), 0.001f);
            }

            void AssertGeometry(TrainCar car)
            {
                if (shapeKind != "valid" && !endOfTrain)
                {
                    Assert.IsFalse(car.WheelAxlesLoaded);
                    Assert.IsEmpty(car.WheelAxles);
                    return;
                }

                Assert.IsTrue(car.WheelAxlesLoaded);
                CollectionAssert.AreEqual(new[] { -5f, -3f, 3f, 6f }, car.WheelAxles.Select(axle => axle.OffsetM).ToArray());
                CollectionAssert.AreEqual(expectedWheelBogieMatrices, car.WheelAxles.Select(axle => axle.BogieMatrix).ToArray());
                Assert.AreEqual(1, car.Parts[1].Matrix);
                Assert.AreEqual(4, car.Parts[2].Matrix);
            }
        }
    }
}