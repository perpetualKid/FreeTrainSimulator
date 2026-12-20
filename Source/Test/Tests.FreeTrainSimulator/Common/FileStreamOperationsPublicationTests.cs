using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.IO;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Common
{
    [TestClass]
    public sealed class FileStreamOperationsPublicationTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task IncompleteWriteDoesNotReplaceDestinationAndRemovesStage(bool cancel)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory();
            string destination = Path.Combine(directory.FullName, "model.save");
            try
            {
                await File.WriteAllTextAsync(destination, "original").ConfigureAwait(false);
                using (CancellationTokenSource cancellation = new CancellationTokenSource())
                {
                    IOException failure = new IOException("Incomplete write.");
                    async ValueTask WritePartialAsync(FileStream stream, CancellationToken token)
                    {
                        await stream.WriteAsync("partial"u8.ToArray(), token).ConfigureAwait(false);
                        if (!cancel)
                            throw failure;
                        await cancellation.CancelAsync().ConfigureAwait(false);
                    }

                    if (cancel)
                    {
                        _ = await Assert.ThrowsAsync<OperationCanceledException>(() =>
                            FileStreamOperations.PublishOrReplaceAsync(destination, WritePartialAsync, cancellation.Token)).ConfigureAwait(false);
                    }
                    else
                    {
                        IOException observed = await Assert.ThrowsExactlyAsync<IOException>(() =>
                            FileStreamOperations.PublishOrReplaceAsync(destination, WritePartialAsync, cancellation.Token)).ConfigureAwait(false);
                        Assert.AreSame(failure, observed);
                    }
                }

                Assert.AreEqual("original", await File.ReadAllTextAsync(destination).ConfigureAwait(false));
                Assert.AreSequenceEqual(new[] { destination }, Directory.GetFileSystemEntries(directory.FullName));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }
}