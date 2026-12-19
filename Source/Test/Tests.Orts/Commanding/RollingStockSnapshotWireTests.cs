using System;
using System.Collections.Immutable;
using System.Security.Cryptography;

using FreeTrainSimulator.Models.SaveState;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.Orts.Commanding
{
    [TestClass]
    public sealed class RollingStockSnapshotWireTests
    {
        [TestMethod]
        public void PopulatedTrainKeepsRollingStockWireLayout()
        {
            ControllerSaveState gearboxController = new ControllerSaveState
            {
                CurrentValue = 0.75f,
                NotchIndex = 2,
                NotchStates =
                [
                    new NotchSaveState { CurrentValue = 0.25f },
                    null,
                    new NotchSaveState { CurrentValue = 0.75f, Smooth = true },
                ],
            };
            TrainSaveState original = new TrainSaveState
            {
                TrainBrakeSaveState = new TrainBrakeSaveState { EqualReservoirPressure = 85.25, RetainerPercent = 25 },
                TrainCars =
                [
                    new TrainCarSaveState
                    {
                        CarId = "diesel",
                        CachedAbsoluteSpeed = 12.5f,
                        BrakeSystemSaveState = new BrakeSystemSaveState { BrakeLine1Pressure = 80.125f, HandBrake = 0.25f },
                        WagonSaveState = new WagonSaveState
                        {
                            PantographSaveStates = [new PantographSaveState { Time = 1.75, Delay = 2.5 }],
                            DoorSaveStates = [new DoorSaveState { Locked = true }, new DoorSaveState()],
                            CouplerSaveStates = [new CouplerSaveState { Rigid = true, R0X = 0.125f }],
                            FreightAnimationsSaveState = new FreightAnimationsSetSaveState
                            {
                                FreightWeight = 600.5f,
                                FreightAnimations = [new FreightAnimationSaveState { Loaded = true, IntakeWidth = 4, Container = new ContainerSaveState { Name = "fixture-load" } }],
                                EmptyAnimations = [],
                            },
                            PowerSupplySaveStates = new PowerSupplySaveState
                            {
                                BatterySwitchState = new CommandSwitchSaveState { CommandButtonOn = true, State = true },
                                CircuitBreakerState = new CircuitBreakerSaveState { ScriptName = "breaker", DriverClosingOrder = true, DelayTimer = 3.5 },
                                TractionCutOffRelayState = new CircuitBreakerSaveState { DriverOpeningOrder = true },
                            },
                        },
                        LocomotiveSaveState = new LocomotiveSaveState
                        {
                            MainReservoirPressure = 117.25f,
                            DieselLocomotiveSaveState = new DieselLocomotiveSaveState
                            {
                                GearboxControllerSaveState = gearboxController,
                                DieselLevel = 1000.5f,
                                EngineSaveStates =
                                [
                                    new DieselEngineSaveState { Rpm = 500.25f, GearboxSaveState = new GearBoxSaveState { GearIndex = 1, NextGearIndex = 2 } },
                                    new DieselEngineSaveState { Rpm = 900.5f },
                                ],
                            },
                            AxleSaveState = new TrainAxleSaveState { AxleForce = 123.5f },
                            CruiseControlSaveState = new CruiseControlSaveState { SelectetdSpeed = 14.25f },
                            TrainControlSystemSaveState = new ScriptedTrainControlSystemSaveState
                            {
                                ScriptName = "fixture-script",
                                ScriptState = [7, 0, 255, 3],
                                IndexedSwitches = ImmutableDictionary<int, bool>.Empty.Add(11, true),
                                BuiltInVigilance = new BuiltInVigilanceSaveState { Phase = 2, AlarmTimerOffset = 10.5 },
                            },
                        },
                    },
                    new TrainCarSaveState { CarId = "steam", LocomotiveSaveState = new LocomotiveSaveState { SteamLocomotiveSaveState = new SteamLocomotiveSaveState { RestoreGame = true, BoilerHeatOut = 200.25, CutoffController = new ControllerSaveState() }, TrainControlSystemSaveState = new ScriptedTrainControlSystemSaveState() } },
                    new TrainCarSaveState { CarId = "trailer", LocomotiveSaveState = new LocomotiveSaveState { ControlTrailerSaveState = new ControlTrailerSaveState { GearIndex = 3, GearboxControllerSaveState = gearboxController } } },
                    new TrainCarSaveState { CarId = "eot", EndOfTrainSaveState = new EndOfTrainSaveState { DeviceId = 791 }, WagonSaveState = new WagonSaveState() },
                ],
            };

            byte[] bytes = MemoryPackSerializer.Serialize(original);
            // Captured on 9fccb4b3d before changing the rolling-stock DTOs.
            Assert.AreEqual("929d482603de8a9038bbc9f07d4091d0403122a7e88a0c301df30baa0ea69f87", Convert.ToHexStringLower(SHA256.HashData(bytes)));
            TrainSaveState restored = MemoryPackSerializer.Deserialize<TrainSaveState>(bytes);
            Assert.AreSequenceEqual(bytes, MemoryPackSerializer.Serialize(restored));
            TrainCarSaveState diesel = restored.TrainCars[0];
            ImmutableArray<NotchSaveState> notches = diesel.LocomotiveSaveState.DieselLocomotiveSaveState.GearboxControllerSaveState.NotchStates;
            Assert.AreEqual(0.25f, notches[0].CurrentValue);
            Assert.IsNull(notches[1]);
            Assert.AreEqual(0.75f, notches[2].CurrentValue);
            Assert.IsFalse(diesel.WagonSaveState.FreightAnimationsSaveState.EmptyAnimations.IsDefault);
            Assert.IsEmpty(diesel.WagonSaveState.FreightAnimationsSaveState.EmptyAnimations);
            Assert.IsTrue(restored.TrainCars[3].WagonSaveState.DoorSaveStates.IsDefault);
        }
    }
}
