using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.IO;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Common
{
    [TestClass]
    public sealed class FileStreamOperationsReadTests
    {
        [TestMethod]
        public async Task HandleStaysOpenAcrossAwaitAndIsReleasedAfterReadFailure()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory();
            string path = Path.Combine(directory.FullName, "data");
            try
            {
                await File.WriteAllBytesAsync(path, [42]).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<EndOfStreamException>(() =>
                    FileStreamOperations.ReadAsync(path, FileShare.Read, 0, FileOptions.Asynchronous, ReadTruncatedAsync, CancellationToken.None)).ConfigureAwait(false);

                using (FileStream exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.AreEqual(42, exclusive.ReadByte());
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }

            static async Task<byte> ReadTruncatedAsync(FileStream stream, CancellationToken token)
            {
                byte[] bytes = new byte[1];
                await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                Assert.AreEqual((byte)42, bytes[0]);
                await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                return bytes[0];
            }
        }
    }
}