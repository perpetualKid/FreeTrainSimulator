using System.Buffers;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Scripting.Api;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    public sealed partial class TrainControlSystemStateSaverTests
    {
        [TestMethod]
        public async Task CustomScriptRestoresCapturedStateAsync()
        {
            TestScript source = new TestScript { Acknowledgments = 7 };
            ReadOnlySequence<byte> payload = await source.Snapshot().ConfigureAwait(false);
            source.Acknowledgments = 12;

            TestScript restored = new TestScript();
            await restored.Restore(payload).ConfigureAwait(false);

            Assert.AreEqual(7, restored.Acknowledgments);
        }

        private sealed class TestScript : TrainControlSystem
        {
            private readonly TrainControlSystemStateSaver<ScriptState> saver;

            public int Acknowledgments { get; set; }

            protected override TrainControlSystemStateSaver StateSaver => saver;

            public TestScript()
            {
                saver = new TrainControlSystemStateSaver<ScriptState>(this);
            }

            protected override void OnSnapshot() => saver.SaveState = new ScriptState { Acknowledgments = Acknowledgments };

            protected override void OnRestore() => Acknowledgments = saver.SaveState.Acknowledgments;

            public override void Initialize() { }

            public override void Update() { }

            public override void HandleEvent(TCSEvent evt, string message) { }
        }

        [MemoryPackable]
        private sealed partial class ScriptState : TrainControlSystem.TrainControlSystemSaveState
        {
            public int Acknowledgments { get; init; }
        }
    }
}