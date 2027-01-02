using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Models.Imported
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class RollingStockImportTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task ImportTrimsIdsButRetainsSelectedSourceNames(bool hasCleanSource)
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory();
            try
            {
                FolderModel folder = new FolderModel(Guid.NewGuid().ToString("N"), root.FullName, null);
                string consists = root.CreateSubdirectory(Path.Combine("Trains", "Consists")).FullName;
                string stock = root.CreateSubdirectory(Path.Combine("Trains", "Trainset", "Fleet")).FullName;
                string consist = Path.Combine(consists, "Local .con");
                string wagon = Path.Combine(stock, "Box Car .wag");
                await File.WriteAllTextAsync(consist, """
                    SIMISA@@@@@@@@@@JINX0D0t______
                    Train ( TrainCfg ( Old Name ( "Local" ) MaxVelocity ( 30 1 )
                        Wagon ( UiD ( 0 ) WagonData ( "Box Car " Fleet ) ) ) )
                    """).ConfigureAwait(false);
                await File.WriteAllTextAsync(wagon, """
                    SIMISA@@@@@@@@@@JINX0D0t______
                    Wagon ( Box Name ( "Freight" ) Type ( Freight ) Mass ( 10t ) )
                    """).ConfigureAwait(false);
                if (hasCleanSource)
                {
                    File.Copy(consist, Path.Combine(consists, "Local.con"));
                    File.Copy(wagon, Path.Combine(stock, "Box Car.wag"));
                }

                WagonSetModel train = (await WagonSetModelImportHandler.ExpandWagonSetModels(folder, TestContext.CancellationToken).ConfigureAwait(false)).Single();
                WagonReferenceModel car = (await WagonReferenceModelImportHandler.ExpandWagonModels(folder, TestContext.CancellationToken).ConfigureAwait(false)).Single();
                Assert.AreEqual("Local", train.Id);
                Assert.AreEqual(hasCleanSource ? "Local" : "Local ", train.Tags[WagonSetModelImportHandler.SourceNameKey]);
                Assert.AreEqual("Box Car", car.Id);
                Assert.AreEqual(hasCleanSource ? "Box Car" : "Box Car ", car.Tags[WagonReferenceModelImportHandler.SourceNameKey]);
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }
    }
}