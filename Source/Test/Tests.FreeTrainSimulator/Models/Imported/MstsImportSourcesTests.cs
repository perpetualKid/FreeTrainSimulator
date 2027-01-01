using System.Collections.Generic;
using System.Linq;

using FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Models.Imported
{
    [TestClass]
    public sealed class MstsImportSourcesTests
    {
        [TestMethod]
        public void CleanSourceIsAvailableBeforeDiscoveryCompletes()
        {
            bool finished = false;
            IEnumerable<string> Files()
            {
                yield return "Hill .pat";
                yield return "Hill.pat";
                finished = true;
            }

            Assert.AreEqual("Hill.pat", Files().DedupWhitespaceVariants(NullLogger.Instance).First());
            Assert.IsFalse(finished);
        }

        private static readonly string[] expected = new[] { @"A\CAR.WAG", @"A\Car .eng", @"B\Car .wag" };

        [TestMethod]
        public void OnlyMatchingFolderAndExtensionCompeteForSelection()
        {
            string[] files = { @"A\Car .wag", @"A\CAR.WAG", @"A\Car .eng", @"B\Car  .wag", @"B\Car .wag", @"A\car .wag" };
            string[] selected = files.DedupWhitespaceVariants(NullLogger.Instance).ToArray();
            Assert.AreSequenceEqual(expected
                , selected, SequenceOrder.InAnyOrder);
        }
    }
}