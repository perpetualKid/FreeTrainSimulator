using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Online;
using FreeTrainSimulator.Online.Operations;

using GetText;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation;
using Orts.Simulation.Commanding;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Multiplayer.Messaging;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [DoNotParallelize]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class WiperStateTests
    {
        private const string isolationContextName = "Tests.FreeTrainSimulator.Commanding.WiperStateTests.NativeCase";

        public TestContext TestContext { get; set; }

        private static readonly int[] expected = new[] { 1, 3, 4, 6, 2, 8 };

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ToggleWipersPreservesNativeStateSoundAndRepeatedPlayerConfirmation(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(ToggleWipersPreservesNativeStateSoundAndRepeatedPlayerConfirmation), new object[] { enabled }, enabled))
                return;

            WithNativeFixture(fixture =>
            {
                MSTSLocomotive locomotive = fixture.Locomotives[0];
                locomotive.Wiper = !enabled;

                locomotive.ToggleWipers(enabled);
                locomotive.ToggleWipers(enabled);

                Assert.AreEqual(enabled, locomotive.Wiper);
                AssertWiperSounds(fixture.SoundEvents[0], enabled, 2);
                Assert.IsEmpty(fixture.SoundEvents[1]);
                Assert.IsEmpty(fixture.SoundEvents[2]);
                AssertWiperConfirmations(fixture, enabled, 2);
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void LegacyWipersCommandUsesNativeApplicationDuringConstructionAndReplay(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(LegacyWipersCommandUsesNativeApplicationDuringConstructionAndReplay), new object[] { enabled }, false))
                return;

            WithNativeFixture(fixture =>
            {
                MSTSLocomotive previousReceiver = WipersCommand.Receiver;
                try
                {
                    WipersCommand.Receiver = fixture.Locomotives[0];
                    fixture.Locomotives[0].Wiper = !enabled;
                    fixture.Simulator.ClockTime = 12;
                    CommandLog log = new CommandLog(fixture.Simulator) { PauseState = ReplayPauseState.Done };

                    WipersCommand command = new WipersCommand(log, enabled);

                    Assert.AreEqual(enabled, fixture.Locomotives[0].Wiper);
                    Assert.HasCount(1, log.CommandList);
                    Assert.AreSame(command, log.CommandList[0]);
                    Assert.AreEqual(12d, command.Time);
                    AssertWiperSounds(fixture.SoundEvents[0], enabled, 1);
                    AssertWiperConfirmations(fixture, enabled, 1);

                    log.CommandList.Clear();
                    Collection<ICommand> replay = new Collection<ICommand> { command };
                    log.Update(replay);

                    Assert.IsEmpty(replay);
                    Assert.HasCount(1, log.CommandList);
                    Assert.AreSame(command, log.CommandList[0]);
                    Assert.AreEqual(enabled, fixture.Locomotives[0].Wiper);
                    AssertWiperSounds(fixture.SoundEvents[0], enabled, 2);
                    AssertWiperConfirmations(fixture, enabled, 2);
                    Assert.IsEmpty(fixture.SoundEvents[1]);
                    Assert.IsEmpty(fixture.SoundEvents[2]);
                }
                finally
                {
                    WipersCommand.Receiver = previousReceiver;
                }
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void SharedHandlerDispatchesRepeatedWiperEventsToNonLocomotiveCars(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(SharedHandlerDispatchesRepeatedWiperEventsToNonLocomotiveCars), new object[] { enabled }, false))
                return;

            WithNativeFixture(fixture =>
            {
                WiperState state = new WiperState(enabled);

                WiperStateHandler.ApplyWiperState(fixture.Wagon, state);
                WiperStateHandler.ApplyWiperState(fixture.Wagon, state);

                AssertWiperSounds(fixture.SoundEvents[2], enabled, 2);
                Assert.IsEmpty(fixture.SoundEvents[0]);
                Assert.IsEmpty(fixture.SoundEvents[1]);
                Assert.IsEmpty(fixture.Confirmations);
            });
        }

        [TestMethod]
        [DataRow(false, 0)]
        [DataRow(true, 0)]
        [DataRow(false, 1)]
        [DataRow(true, 1)]
        [DataRow(false, 2)]
        [DataRow(true, 2)]
        [DataRow(false, -1)]
        [DataRow(true, -1)]
        [DataRow(false, int.MinValue)]
        [DataRow(true, int.MinValue)]
        public void IncomingWiperEventsPreserveCarTargetsWholeTrainAndRepeatedDispatch(bool enabled, int carIndex)
        {
            if (InvokeNativeCaseInIsolation(nameof(IncomingWiperEventsPreserveCarTargetsWholeTrainAndRepeatedDispatch), new object[] { enabled, carIndex }, false))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(fixture.Train, user =>
            {
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    locomotive.Wiper = !enabled;
                TrainEventMessage message = new TrainEventMessage
                {
                    User = user,
                    TrainEvent = enabled ? TrainEvent.WiperOn : TrainEvent.WiperOff,
                    CarIndex = carIndex,
                };

                message.HandleMessage();
                message.HandleMessage();

                for (int index = 0; index < fixture.Train.Cars.Count; index++)
                {
                    bool targeted = carIndex < 0 || carIndex == index;
                    AssertWiperSounds(fixture.SoundEvents[index], enabled, targeted ? 2 : 0);
                    if (index < fixture.Locomotives.Length)
                        Assert.AreEqual(targeted ? enabled : !enabled, fixture.Locomotives[index].Wiper, $"Car {index}");
                }
                AssertWiperConfirmations(fixture, enabled, carIndex < 0 || carIndex == 0 ? 2 : 0);
            }));
        }

        [TestMethod]
        [DataRow(TrainEvent.HeadlightOn, HeadLightState.HeadlightOn, 0)]
        [DataRow(TrainEvent.HeadlightOff, HeadLightState.HeadlightOff, 1)]
        [DataRow(TrainEvent.HeadlightDim, HeadLightState.HeadlightDimmed, 2)]
        [DataRow(TrainEvent.HeadlightOn, HeadLightState.HeadlightOn, -1)]
        [DataRow(TrainEvent.HeadlightOff, HeadLightState.HeadlightOff, int.MinValue)]
        public void IncomingNonWiperEventsKeepNativeDispatch(TrainEvent trainEvent, HeadLightState expectedHeadlight, int carIndex)
        {
            if (InvokeNativeCaseInIsolation(nameof(IncomingNonWiperEventsKeepNativeDispatch), new object[] { trainEvent, expectedHeadlight, carIndex }, false))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(fixture.Train, user =>
            {
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                {
                    locomotive.Headlight = HeadLightState.HeadlightDimmed;
                    locomotive.Wiper = true;
                }

                new TrainEventMessage { User = user, TrainEvent = trainEvent, CarIndex = carIndex }.HandleMessage();

                for (int index = 0; index < fixture.Train.Cars.Count; index++)
                {
                    bool targeted = carIndex < 0 || carIndex == index;
                    Assert.AreSequenceEqual(targeted ? new[] { trainEvent } : Array.Empty<TrainEvent>(), fixture.SoundEvents[index]);
                    if (index < fixture.Locomotives.Length)
                    {
                        Assert.AreEqual(targeted ? expectedHeadlight : HeadLightState.HeadlightDimmed, fixture.Locomotives[index].Headlight);
                        Assert.IsTrue(fixture.Locomotives[index].Wiper);
                    }
                }
                Assert.IsEmpty(fixture.Confirmations);
            }));
        }

        [TestMethod]
        [DataRow(TrainEvent.WiperOn, 3)]
        [DataRow(TrainEvent.WiperOff, int.MaxValue)]
        [DataRow(TrainEvent.HeadlightOn, 3)]
        public void IncomingInvalidCarIndexKeepsTraceErrorWithoutDispatch(TrainEvent trainEvent, int carIndex)
        {
            if (InvokeNativeCaseInIsolation(nameof(IncomingInvalidCarIndexKeepsTraceErrorWithoutDispatch), new object[] { trainEvent, carIndex }, false))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(fixture.Train, user =>
            {
                using (StringWriter output = new StringWriter())
                {
                    using (TextWriterTraceListener listener = new TextWriterTraceListener(output))
                    {
                        Trace.Listeners.Add(listener);
                        try
                        {
                            new TrainEventMessage { User = user, TrainEvent = trainEvent, CarIndex = carIndex }.HandleMessage();
                            listener.Flush();

                            Assert.Contains($"Invalid TrainCar Index {carIndex}", output.ToString());
                            AssertNoDispatch(fixture);
                            foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                            {
                                Assert.IsFalse(locomotive.Wiper);
                                Assert.AreEqual(HeadLightState.HeadlightOff, locomotive.Headlight);
                            }
                        }
                        finally
                        {
                            Trace.Listeners.Remove(listener);
                        }
                    }
                }
            }));
        }

        [TestMethod]
        [DataRow(TrainEvent.WiperOn)]
        [DataRow(TrainEvent.WiperOff)]
        [DataRow(TrainEvent.HeadlightOn)]
        public void IncomingUnknownPlayerDoesNotDispatch(TrainEvent trainEvent)
        {
            if (InvokeNativeCaseInIsolation(nameof(IncomingUnknownPlayerDoesNotDispatch), new object[] { trainEvent }, false))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(null, user =>
            {
                new TrainEventMessage { User = user, TrainEvent = trainEvent, CarIndex = -1 }.HandleMessage();

                AssertNoDispatch(fixture);
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    Assert.IsFalse(locomotive.Wiper);
            }));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void WiperPayloadRoundTripIsInertAndKeepsTheFirstBooleanLayout(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(WiperPayloadRoundTripIsInertAndKeepsTheFirstBooleanLayout), new object[] { enabled }, false))
                return;

            WithNativeFixture(fixture =>
            {
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    locomotive.Wiper = !enabled;

                WiperState state = new WiperState(enabled);
                byte[] payload = MemoryPackSerializer.Serialize(state);
                WiperState restored = MemoryPackSerializer.Deserialize<WiperState>(payload);

                Assert.IsNotNull(restored);
                Assert.AreEqual(enabled, restored.Enabled);
                Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(new WiperStateLayoutV1(enabled)), payload);
                AssertNoDispatch(fixture);
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    Assert.AreEqual(!enabled, locomotive.Wiper);
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void NewerSerializedWiperFixtureCanBeReadWithoutApplyingItsState(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(NewerSerializedWiperFixtureCanBeReadWithoutApplyingItsState), new object[] { enabled }, false))
                return;

            WithNativeFixture(fixture =>
            {
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    locomotive.Wiper = !enabled;
                byte[] payload = MemoryPackSerializer.Serialize(new WiperStateLayoutV2(enabled, 173));

                WiperState restored = MemoryPackSerializer.Deserialize<WiperState>(payload);
                WiperStateLayoutV1 oldReader = MemoryPackSerializer.Deserialize<WiperStateLayoutV1>(payload);

                Assert.AreEqual(enabled, restored.Enabled);
                Assert.AreEqual(enabled, oldReader.Enabled);
                AssertNoDispatch(fixture);
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    Assert.AreEqual(!enabled, locomotive.Wiper);
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void OlderWiperPayloadDefaultsOnlyTheAppendedFixtureMember(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(OlderWiperPayloadDefaultsOnlyTheAppendedFixtureMember), new object[] { enabled }, false))
                return;

            byte[] payload = MemoryPackSerializer.Serialize(new WiperStateLayoutV1(enabled));

            WiperState restored = MemoryPackSerializer.Deserialize<WiperState>(payload);
            WiperStateLayoutV2 newerReader = MemoryPackSerializer.Deserialize<WiperStateLayoutV2>(payload);

            Assert.AreEqual(enabled, restored.Enabled);
            Assert.AreEqual(enabled, newerReader.Enabled);
            Assert.AreEqual(0, newerReader.Marker);
        }

        [TestMethod]
        [DataRow(TrainEvent.WiperOn, 0)]
        [DataRow(TrainEvent.WiperOff, -1)]
        [DataRow(TrainEvent.HeadlightOn, int.MaxValue)]
        public void CurrentTrainEventMessageKeepsItsProtocolAndSerializedLayout(TrainEvent trainEvent, int carIndex)
        {
            if (InvokeNativeCaseInIsolation(nameof(CurrentTrainEventMessageKeepsItsProtocolAndSerializedLayout), new object[] { trainEvent, carIndex }, false))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(fixture.Train, user =>
            {
                TrainEventMessage message = new TrainEventMessage { User = user, TrainEvent = trainEvent, CarIndex = carIndex };
                byte[] payload = MemoryPackSerializer.Serialize(message);
                byte[] originalLayout = MemoryPackSerializer.Serialize(new TrainEventMessageLayoutV24(user, trainEvent, carIndex));

                TrainEventMessage restored = MemoryPackSerializer.Deserialize<TrainEventMessage>(payload);

                Assert.AreSequenceEqual(originalLayout, payload);
                Assert.AreEqual(user, restored.User);
                Assert.AreEqual(trainEvent, restored.TrainEvent);
                Assert.AreEqual(carIndex, restored.CarIndex);
                Assert.AreEqual(24, MultiPlayerManager.ProtocolVersion);
                Assert.AreEqual(7, (int)MessageType.TrainEvent);
                AssertNoDispatch(fixture);
            }));
        }

        [TestMethod]
        public void SharedHandlerRequiresResolvedTargetsAndPayloads()
        {
            if (InvokeNativeCaseInIsolation(nameof(SharedHandlerRequiresResolvedTargetsAndPayloads), Array.Empty<object>(), false))
                return;

            WithNativeFixture(fixture =>
            {
                WiperState state = new WiperState(true);

                Assert.ThrowsExactly<ArgumentNullException>(() => WiperStateHandler.ApplyWiperState((TrainCar)null, state));
                Assert.ThrowsExactly<ArgumentNullException>(() => WiperStateHandler.ApplyWiperState((Train)null, state));
                Assert.ThrowsExactly<ArgumentNullException>(() => WiperStateHandler.ApplyWiperState(fixture.Wagon, null));
                Assert.ThrowsExactly<ArgumentNullException>(() => WiperStateHandler.ApplyWiperState(fixture.Train, null));
                AssertNoDispatch(fixture);
            });
        }

        [TestMethod]
        public async Task IsolatedNativeWiperChecksAllowSubsequentDefaultContextExploreStartupAsync()
        {
            Assert.AreSame(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(typeof(WiperStateTests).Assembly));
            ToggleWipersPreservesNativeStateSoundAndRepeatedPlayerConfirmation(true);
            LegacyWipersCommandUsesNativeApplicationDuringConstructionAndReplay(false);
            IncomingWiperEventsPreserveCarTargetsWholeTrainAndRepeatedDispatch(true, -1);

            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext);
            Simulation simulator = await fixture.CreateSimulator(false, TestContext.CancellationToken).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, TestContext.CancellationToken).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(TestContext.CancellationToken);

            Assert.IsNotNull(simulator.OriginalPlayerTrain);
            Assert.HasCount(1, simulator.OriginalPlayerTrain.Cars);
            TrainSaveState snapshot = await simulator.OriginalPlayerTrain.Snapshot().ConfigureAwait(false);
            Assert.HasCount(1, snapshot.TrainCars);
            Assert.HasCount(1, snapshot.RoutePathSaveState.RoutePaths);
            Assert.AreSequenceEqual(expected, snapshot.RoutePathSaveState.RoutePaths[0].RouteElements.Select(element => element.TrackCircuitSectionIndex).ToArray());
        }

        private static bool IsNativeCaseContext()
        {
            AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(typeof(WiperStateTests).Assembly);
            return context != null && context.IsCollectible && context.Name == isolationContextName;
        }

        private static bool InvokeNativeCaseInIsolation(string methodName, object[] arguments, bool verifyCollection)
        {
            if (IsNativeCaseContext())
                return false;

            WeakReference contextReference = ExecuteAndUnloadNativeCase(methodName, arguments, out string failure);
            if (failure != null)
                Assert.Fail(failure);

            // Representative native cases verify collection after all reflection references leave the no-inline helper.
            if (verifyCollection)
            {
                for (int attempt = 0; contextReference.IsAlive && attempt < 10; attempt++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                }
                Assert.IsFalse(contextReference.IsAlive, $"The isolated native case {methodName} retained its load context.");
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference ExecuteAndUnloadNativeCase(string methodName, object[] arguments, out string failure)
        {
            NativeWiperLoadContext context = new NativeWiperLoadContext(typeof(WiperStateTests).Assembly.Location);
            WeakReference contextReference = new WeakReference(context, trackResurrection: true);
            failure = null;
            try
            {
                Assembly assembly = context.LoadFromAssemblyPath(typeof(WiperStateTests).Assembly.Location);
                Type testType = assembly.GetType(typeof(WiperStateTests).FullName, throwOnError: true);
                MethodInfo method = testType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance)
                    ?? throw new MissingMethodException(testType.FullName, methodName);
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != arguments.Length || method.ReturnType != typeof(void))
                    throw new InvalidOperationException($"Unexpected isolated native case signature: {methodName}.");
                object[] isolatedArguments = new object[arguments.Length];
                for (int index = 0; index < arguments.Length; index++)
                {
                    Type parameterType = parameters[index].ParameterType;
                    isolatedArguments[index] = parameterType.IsEnum
                        ? Enum.ToObject(parameterType, Convert.ToInt32(arguments[index], CultureInfo.InvariantCulture))
                        : arguments[index];
                }
                object test = Activator.CreateInstance(testType);
                method.Invoke(test, isolatedArguments);
            }
            catch (TargetInvocationException exception)
            {
                failure = (exception.InnerException ?? exception).ToString();
            }
            catch (Exception exception) when (exception is FileNotFoundException or FileLoadException or BadImageFormatException
                or TypeLoadException or MissingMethodException or InvalidOperationException)
            {
                failure = exception.ToString();
            }
            finally
            {
                context.Unload();
            }
            return contextReference;
        }

        private sealed class NativeWiperLoadContext : AssemblyLoadContext
        {
            private readonly AssemblyDependencyResolver resolver;
            private readonly HashSet<string> runtimeAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public NativeWiperLoadContext(string assemblyPath) : base(isolationContextName, isCollectible: true)
            {
                resolver = new AssemblyDependencyResolver(assemblyPath);
                string runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
                string sharedDirectory = Directory.GetParent(runtimeDirectory).Parent.FullName;
                string corePrefix = Path.Combine(sharedDirectory, "Microsoft.NETCore.App") + Path.DirectorySeparatorChar;
                string desktopPrefix = Path.Combine(sharedDirectory, "Microsoft.WindowsDesktop.App") + Path.DirectorySeparatorChar;
                string trustedPaths = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
                    ?? throw new InvalidOperationException("Trusted runtime assembly paths are required for native case isolation.");
                foreach (string path in trustedPaths.Split(Path.PathSeparator))
                {
                    if (path.StartsWith(corePrefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(desktopPrefix, StringComparison.OrdinalIgnoreCase))
                        runtimeAssemblies.Add(Path.GetFileNameWithoutExtension(path));
                }
            }

            protected override Assembly Load(AssemblyName assemblyName)
            {
                if (runtimeAssemblies.Contains(assemblyName.Name))
                    return null;

                string assemblyPath = resolver.ResolveAssemblyToPath(assemblyName)
                    ?? throw new FileNotFoundException($"Private native-case dependency could not be resolved: {assemblyName.FullName}.");
                return LoadFromAssemblyPath(assemblyPath);
            }

            protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
            {
                string libraryPath = resolver.ResolveUnmanagedDllToPath(unmanagedDllName)
                    ?? throw new DllNotFoundException($"Private native-case library could not be resolved: {unmanagedDllName}.");
                return LoadUnmanagedDllFromPath(libraryPath);
            }
        }

        private static void AssertWiperSounds(List<TrainEvent> events, bool enabled, int count)
        {
            Assert.HasCount(count, events);
            foreach (TrainEvent trainEvent in events)
                Assert.AreEqual(enabled ? TrainEvent.WiperOn : TrainEvent.WiperOff, trainEvent);
        }

        private static void AssertWiperConfirmations(NativeWiperFixture fixture, bool enabled, int count)
        {
            Assert.HasCount(count, fixture.Confirmations);
            foreach (DisplayMessageEventArgs confirmation in fixture.Confirmations)
            {
                Assert.AreEqual($"{CabControl.Wipers}/{ConfirmLevel.None}", confirmation.Key);
                Assert.AreEqual($"{Simulation.Catalog.GetString("Wipers")}: {Simulation.Catalog.GetString(enabled ? "on" : "off")}", confirmation.Text);
                Assert.AreEqual(1.5d, confirmation.Duration);
            }
        }

        private static void AssertNoDispatch(NativeWiperFixture fixture)
        {
            foreach (List<TrainEvent> events in fixture.SoundEvents)
                Assert.IsEmpty(events);
            Assert.IsEmpty(fixture.Confirmations);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WithNativeFixture(Action<NativeWiperFixture> test)
        {
            Assert.IsTrue(IsNativeCaseContext(), "Native wiper fixtures must not initialize default-context simulation caches.");
            AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(typeof(WiperStateTests).Assembly);
            foreach (Assembly assembly in new[] { typeof(Simulation).Assembly, typeof(TrainEvent).Assembly, typeof(ProfileUserSettingsModel).Assembly, typeof(WiperState).Assembly, typeof(MemoryPackSerializer).Assembly, typeof(ICatalog).Assembly, typeof(Assert).Assembly })
                Assert.AreSame(context, AssemblyLoadContext.GetLoadContext(assembly), $"Dependency escaped native case isolation: {assembly.FullName}");

            Simulation previousInstance = Simulation.Instance;
            ICatalog previousCatalog = Simulation.Catalog;
            PropertyInfo instanceProperty = typeof(Simulation).GetProperty(nameof(Simulation.Instance));
            PropertyInfo catalogProperty = typeof(Simulation).GetProperty(nameof(Simulation.Catalog));
            try
            {
                catalogProperty.SetValue(null, CatalogManager.Catalog);
                Simulation simulator = (Simulation)RuntimeHelpers.GetUninitializedObject(typeof(Simulation));
                ProfileUserSettingsModel settings = new ProfileUserSettingsModel { Confirmations = true, NotificationsTimeout = 1500 };
                SetField(simulator, typeof(Simulation), "<UserSettings>k__BackingField", settings);
                instanceProperty.SetValue(null, simulator);
                test(new NativeWiperFixture(simulator));
            }
            finally
            {
                instanceProperty.SetValue(null, previousInstance);
                catalogProperty.SetValue(null, previousCatalog);
            }
        }

        private static void WithOnlineTrain(Train train, Action<string> test)
        {
            const string user = nameof(WiperStateTests);
            Dictionary<string, OnlinePlayer> players = MultiPlayerManager.OnlineTrains.Players;
            bool hadPrevious = players.TryGetValue(user, out OnlinePlayer previousPlayer);
            try
            {
                if (train == null)
                    players.Remove(user);
                else
                {
                    OnlinePlayer player = (OnlinePlayer)RuntimeHelpers.GetUninitializedObject(typeof(OnlinePlayer));
                    player.Train = train;
                    players[user] = player;
                }
                test(user);
            }
            finally
            {
                if (hadPrevious)
                    players[user] = previousPlayer;
                else
                    players.Remove(user);
            }
        }

        private static void SetField(object target, Type declaringType, string name, object value)
        {
            FieldInfo field = declaringType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Missing fixture field {declaringType.Name}.{name}");
            field.SetValue(target, value);
        }

        private sealed class NativeWiperFixture
        {
            public Simulation Simulator { get; }
            public Train Train { get; }
            public MSTSLocomotive[] Locomotives { get; }
            public MSTSWagon Wagon { get; }
            public List<TrainEvent>[] SoundEvents { get; }
            public List<DisplayMessageEventArgs> Confirmations { get; } = new List<DisplayMessageEventArgs>();

            public NativeWiperFixture(Simulation simulator)
            {
                Simulator = simulator;
                Confirmer confirmer = new Confirmer(simulator);
                confirmer.DisplayMessage += (_, args) => Confirmations.Add(args);
                SetField(simulator, typeof(Simulation), "<Confirmer>k__BackingField", confirmer);

                Locomotives = new[]
                {
                    (MSTSLocomotive)RuntimeHelpers.GetUninitializedObject(typeof(MSTSDieselLocomotive)),
                    (MSTSLocomotive)RuntimeHelpers.GetUninitializedObject(typeof(MSTSDieselLocomotive)),
                };
                Wagon = (MSTSWagon)RuntimeHelpers.GetUninitializedObject(typeof(MSTSWagon));
                Train = (Train)RuntimeHelpers.GetUninitializedObject(typeof(Train));
                List<TrainCar> cars = new List<TrainCar> { Locomotives[0], Locomotives[1], Wagon };
                SetField(Train, typeof(Train), "<Cars>k__BackingField", cars);
                Simulator.PlayerLocomotive = Locomotives[0];
                SoundEvents = new List<TrainEvent>[cars.Count];
                for (int index = 0; index < cars.Count; index++)
                {
                    SetField(cars[index], typeof(TrainCar), "<Train>k__BackingField", Train);
                    List<TrainEvent> events = new List<TrainEvent>();
                    SoundEvents[index] = events;
                    MSTSWagon wagon = (MSTSWagon)cars[index];
                    wagon.OnCarSound += (sender, args) =>
                    {
                        Assert.AreSame(wagon, sender);
                        Assert.IsNull(args.Owner);
                        events.Add(args.SoundEvent);
                    };
                }
            }
        }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class WiperStateLayoutV1
    {
        /// <summary>Gets the original first serialized boolean.</summary>
        public bool Enabled { get; init; }

        public WiperStateLayoutV1(bool enabled)
        {
            Enabled = enabled;
        }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class WiperStateLayoutV2
    {
        /// <summary>Gets the unchanged first serialized boolean.</summary>
        public bool Enabled { get; init; }

        /// <summary>Gets an appended member used to exercise both directions of version tolerance.</summary>
        public int Marker { get; init; }

        public WiperStateLayoutV2(bool enabled, int marker)
        {
            Enabled = enabled;
            Marker = marker;
        }
    }

    [MemoryPackable]
    internal sealed partial class TrainEventMessageLayoutV24
    {
        /// <summary>Gets the existing base-message user member, serialized before derived members.</summary>
        public string User { get; init; }

        /// <summary>Gets the existing native event member.</summary>
        public TrainEvent TrainEvent { get; init; }

        /// <summary>Gets the existing car selector member.</summary>
        public int CarIndex { get; init; }

        public TrainEventMessageLayoutV24(string user, TrainEvent trainEvent, int carIndex)
        {
            User = user;
            TrainEvent = trainEvent;
            CarIndex = carIndex;
        }
    }
}