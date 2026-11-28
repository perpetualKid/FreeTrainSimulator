using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class CommandLogTests
    {
        [TestMethod]
        [DataRow(1)]
        [DataRow(3)]
        public void SuspendedCamerasDoNotBlockDueControls(int cameraCount)
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            Collection<ICommand> replay = new Collection<ICommand>();
            Collection<TestCameraCommand> cameras = new Collection<TestCameraCommand>();
            for (int index = 0; index < cameraCount; index++)
            {
                TestCameraCommand camera = new TestCameraCommand(log, log.Simulator.ClockTime);
                cameras.Add(camera);
                replay.Add(camera);
            }
            TestControlCommand firstControl = new TestControlCommand(log.Simulator.ClockTime);
            TestControlCommand secondControl = new TestControlCommand(log.Simulator.ClockTime);
            replay.Add(firstControl);
            replay.Add(secondControl);
            log.CommandList.Clear();

            log.Update(replay);

            foreach (TestCameraCommand camera in cameras)
                Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(1, firstControl.Executions);
            Assert.AreEqual(0, secondControl.Executions);
            Assert.HasCount(1, replay);
            Assert.AreSame(secondControl, replay[0]);
            Assert.HasCount(1, log.CommandList);
            Assert.AreSame(firstControl, log.CommandList[0]);

            log.Update(replay);

            Assert.AreEqual(1, firstControl.Executions);
            Assert.AreEqual(1, secondControl.Executions);
            Assert.IsEmpty(replay);
            Assert.HasCount(2, log.CommandList);
            Assert.AreSame(secondControl, log.CommandList[1]);
        }

        [TestMethod]
        public void SuspendedFutureCameraRemainsQueuedUntilDue()
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            double commandTime = log.Simulator.ClockTime + 1;
            TestCameraCommand camera = new TestCameraCommand(log, commandTime);
            TestControlCommand control = new TestControlCommand(commandTime);
            Collection<ICommand> replay = new Collection<ICommand>() { camera, control };
            log.CommandList.Clear();

            log.Update(replay);

            Assert.HasCount(2, replay);
            Assert.AreSame(camera, replay[0]);
            Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(0, control.Executions);
            Assert.IsEmpty(log.CommandList);

            log.Simulator.ClockTime = commandTime;
            log.Update(replay);

            Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(1, control.Executions);
            Assert.IsEmpty(replay);
            Assert.HasCount(1, log.CommandList);
            Assert.AreSame(control, log.CommandList[0]);
        }

        [TestMethod]
        public void CameraReplayResumedBeforeDueExecutesCameraNormally()
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            double commandTime = log.Simulator.ClockTime + 1;
            TestCameraCommand camera = new TestCameraCommand(log, commandTime);
            TestControlCommand control = new TestControlCommand(commandTime);
            Collection<ICommand> replay = new Collection<ICommand>() { camera, control };
            log.CommandList.Clear();
            log.Update(replay);

            log.CameraReplaySuspended = false;
            log.Simulator.ClockTime = commandTime;
            log.Update(replay);

            Assert.AreEqual(1, camera.Executions);
            Assert.AreEqual(0, control.Executions);
            Assert.HasCount(1, replay);
            Assert.AreSame(control, replay[0]);
            Assert.HasCount(1, log.CommandList);
            Assert.AreSame(camera, log.CommandList[0]);
        }

        [TestMethod]
        public void SuspendedCameraOnlyReplayCompletesAfterExistingDelay()
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            TestCameraCommand camera = new TestCameraCommand(log, log.Simulator.ClockTime);
            Collection<ICommand> replay = new Collection<ICommand>() { camera };
            log.CommandList.Clear();

            log.Update(replay);

            Assert.IsEmpty(replay);
            Assert.AreEqual(0, camera.Executions);
            Assert.IsEmpty(log.CommandList);
            Assert.IsFalse(log.ReplayComplete);

            log.Simulator.ClockTime += 2;
            log.Update(replay);
            Assert.IsFalse(log.ReplayComplete);

            log.Simulator.ClockTime += 1;
            log.Update(replay);
            Assert.IsTrue(log.ReplayComplete);

            log.ReplayComplete = false;
            log.Simulator.ClockTime += 1;
            log.Update(replay);
            Assert.IsFalse(log.ReplayComplete);
        }

        [TestMethod]
        public void SuspendedCameraDoesNotBypassPausedCommandWait()
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            TestCameraCommand camera = new TestCameraCommand(log, log.Simulator.ClockTime);
            TestPausedCommand paused = new TestPausedCommand(log, 1);
            TestControlCommand control = new TestControlCommand(log.Simulator.ClockTime);
            Collection<ICommand> replay = new Collection<ICommand>() { camera, paused, control };
            log.CommandList.Clear();

            log.Update(replay);

            Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(0, paused.Executions);
            Assert.AreEqual(0, control.Executions);
            Assert.HasCount(2, replay);
            Assert.AreSame(paused, replay[0]);
            Assert.AreSame(control, replay[1]);
            Assert.IsEmpty(log.CommandList);
        }

        [TestMethod]
        [DataRow(false, 2, 0)]
        [DataRow(true, 0, 1)]
        public void SuspendedCameraPreservesExistingPausedDueMargin(bool gamePaused, int remainingCommands, int controlExecutions)
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            log.Simulator.GamePaused = gamePaused;
            double commandTime = log.Simulator.ClockTime + 0.25;
            TestCameraCommand camera = new TestCameraCommand(log, commandTime);
            TestControlCommand control = new TestControlCommand(commandTime);
            Collection<ICommand> replay = new Collection<ICommand>() { camera, control };
            log.CommandList.Clear();

            log.Update(replay);

            Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(controlExecutions, control.Executions);
            Assert.HasCount(remainingCommands, replay);
            Assert.HasCount(controlExecutions, log.CommandList);
        }

        private static CommandLog CreateLog()
        {
            Simulation simulator = (Simulation)RuntimeHelpers.GetUninitializedObject(typeof(Simulation));
            simulator.ClockTime = 100;
            return new CommandLog(simulator) { PauseState = ReplayPauseState.Done };
        }

        private sealed class TestControlCommand : ICommand
        {
            public double Time { get; set; }
            public int Executions { get; private set; }

            public TestControlCommand(double time)
            {
                Time = time;
            }

            public void Redo()
            {
                Executions++;
            }

            public void Report()
            {
            }
        }

        private sealed class TestCameraCommand : CameraCommand
        {
            public int Executions { get; private set; }

            public TestCameraCommand(CommandLog log, double time) : base(log)
            {
                Time = time;
            }

            public override void Redo()
            {
                Executions++;
            }
        }

        private sealed class TestPausedCommand : PausedCommand
        {
            public int Executions { get; private set; }

            public TestPausedCommand(CommandLog log, double pauseDuration) : base(log, pauseDuration)
            {
            }

            public override void Redo()
            {
                Executions++;
            }
        }
    }
}