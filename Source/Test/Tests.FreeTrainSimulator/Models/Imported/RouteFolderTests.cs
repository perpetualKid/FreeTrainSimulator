using System.IO;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Formats.Msts;

namespace Tests.FreeTrainSimulator.Models.Imported
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class RouteFolderTests
    {
        [TestMethod]
        [DataRow("Zeta.trk", "Zeta.trk")]
        [DataRow("zeta.trk", "zeta.trk")]
        [DataRow(null, "Alternate.trk")]
        public void TrackFileNamePrefersFolderNameAndFallsBackWhenAbsent(string matchingFileName, string expectedFileName)
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory();
            try
            {
                const string routeName = "Zeta";
                FolderStructure.ContentFolder content = FolderStructure.Content(root.FullName);
                FolderStructure.ContentFolder.RouteFolder route = content.Route(routeName);
                Directory.CreateDirectory(route.CurrentFolder);
                File.WriteAllText(Path.Combine(route.CurrentFolder, "Alternate.trk"), string.Empty);
                if (matchingFileName != null)
                    File.WriteAllText(Path.Combine(route.CurrentFolder, matchingFileName), string.Empty);

                Assert.AreEqual(Path.Combine(route.CurrentFolder, expectedFileName), route.TrackFileName);
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }
    }
}