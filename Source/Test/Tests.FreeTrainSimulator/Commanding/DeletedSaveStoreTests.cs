using System;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Models.Imported.Persistence;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class DeletedSaveStoreTests
    {
        [TestMethod]
        public void SameStemGroupsRestoreToTheirOriginalFolders()
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-saves-");
            try
            {
                string trash = Path.Combine(root.FullName, "Deleted Saves");
                string dedicated = root.CreateSubdirectory("Saves").FullName;
                string rootSave = Path.Combine(root.FullName, "Pinned.save");
                string dedicatedSave = Path.Combine(dedicated, "Pinned.save");
                string rootLink = Path.ChangeExtension(rootSave, ".timeline");
                string dedicatedLink = Path.ChangeExtension(dedicatedSave, ".timeline");
                string otherFile = Path.Combine(dedicated, "Pinned.unrelated");
                File.WriteAllText(rootSave, "root snapshot");
                File.WriteAllText(dedicatedSave, "dedicated snapshot");
                File.WriteAllText(rootLink, "root link");
                File.WriteAllText(dedicatedLink, "dedicated link");
                File.WriteAllText(otherFile, "unrelated");

                DeletedSaveStore store = new DeletedSaveStore(root.FullName, trash);
                store.Delete(rootSave);
                store.Delete(dedicatedSave);
                Assert.IsFalse(File.Exists(rootSave));
                Assert.IsFalse(File.Exists(dedicatedSave));
                Assert.AreEqual("unrelated", File.ReadAllText(otherFile));

                DeletedSaveStore reopenedStore = new DeletedSaveStore(root.FullName, trash);
                string[] deletedPaths = reopenedStore.EnumerateDeletedSaves().ToArray();
                Assert.HasCount(2, deletedPaths);
                Assert.AreEqual("root snapshot", File.ReadAllText(deletedPaths[0]));
                Assert.AreEqual("dedicated snapshot", File.ReadAllText(deletedPaths[1]));
                foreach (string deleted in deletedPaths)
                    reopenedStore.Restore(deleted);

                Assert.AreEqual("root snapshot", File.ReadAllText(rootSave));
                Assert.AreEqual("dedicated snapshot", File.ReadAllText(dedicatedSave));
                Assert.AreEqual("root link", File.ReadAllText(rootLink));
                Assert.AreEqual("dedicated link", File.ReadAllText(dedicatedLink));
                Assert.IsEmpty(reopenedStore.EnumerateDeletedSaves());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        private static readonly string[] expected = new[] { "existing", "snapshot" };

        [TestMethod]
        [DataRow(".save")]
        [DataRow(".timeline")]
        public void RestoreLeavesBothSidesUntouchedWhenEvenAnOrphanCompanionCollides(string collisionExtension)
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-save-collision-");
            try
            {
                string save = Path.Combine(root.FullName, "Pinned.save");
                string replay = Path.ChangeExtension(save, ".replay");
                File.WriteAllText(save, "snapshot");
                File.WriteAllText(replay, "replay");
                DeletedSaveStore store = new DeletedSaveStore(root.FullName, Path.Combine(root.FullName, "Deleted Saves"));
                store.Delete(save);
                string deleted = store.EnumerateDeletedSaves().Single();
                string collision = Path.ChangeExtension(save, collisionExtension);
                File.WriteAllText(collision, "existing");

                Assert.ThrowsExactly<IOException>(() => store.Restore(deleted));
                Assert.AreEqual("existing", File.ReadAllText(collision));
                Assert.AreEqual("snapshot", File.ReadAllText(deleted));
                Assert.AreEqual("replay", File.ReadAllText(Path.ChangeExtension(deleted, ".replay")));
                Assert.IsFalse(File.Exists(replay));
                if (collisionExtension == ".save")
                {
                    store.Delete(save);
                    Assert.AreSequenceEqual(expected, store.EnumerateDeletedSaves().Select(File.ReadAllText).Order(StringComparer.Ordinal));
                }
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void LockedSnapshotRollsBackAlreadyMovedCompanions()
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-save-lock-");
            try
            {
                string save = Path.Combine(root.FullName, "Pinned.save");
                string replay = Path.ChangeExtension(save, ".replay");
                File.WriteAllText(save, "snapshot");
                File.WriteAllText(replay, "replay");
                string trash = Path.Combine(root.FullName, "Deleted Saves");
                DeletedSaveStore store = new DeletedSaveStore(root.FullName, trash);
                using (FileStream lockedSave = File.Open(save, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.Throws<IOException>(() => store.Delete(save));
                }
                Assert.AreEqual("snapshot", File.ReadAllText(save));
                Assert.AreEqual("replay", File.ReadAllText(replay));
                Assert.IsEmpty(store.EnumerateDeletedSaves());
                store.RecoverInterruptedMoves();
                Assert.AreEqual("replay", File.ReadAllText(replay));
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public void ReopenedStoreFinishesAnInterruptedGroupMove(bool restoring, bool conflict)
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-save-interrupted-");
            try
            {
                string trash = Path.Combine(root.FullName, "Save Trash");
                string save = Path.Combine(root.FullName, "Pinned.save");
                string replay = Path.ChangeExtension(save, ".replay");
                File.WriteAllText(save, "snapshot");
                File.WriteAllText(replay, "replay");
                DeletedSaveStore store = new DeletedSaveStore(root.FullName, trash);
                store.Delete(save);
                string deleted = store.EnumerateDeletedSaves().Single();
                string deletedReplay = Path.ChangeExtension(deleted, ".replay");
                string group = Path.GetDirectoryName(deleted);
                File.Move(Path.Combine(group, "stored"), Path.Combine(group, restoring ? "restore.pending" : "delete.pending"));
                // Preserve the actual manifest and reconstruct the on-disk boundary after the companion move, before the snapshot move.
                if (restoring)
                    File.Move(deletedReplay, replay);
                else
                    File.Move(deleted, save);
                if (conflict)
                    File.WriteAllText(save, "independent snapshot");

                DeletedSaveStore reopened = new DeletedSaveStore(root.FullName, trash);
                reopened.RecoverInterruptedMoves();
                if (conflict)
                {
                    Assert.AreEqual("independent snapshot", File.ReadAllText(save));
                    Assert.AreEqual("snapshot", File.ReadAllText(deleted));
                    Assert.AreEqual("replay", File.ReadAllText(replay));
                    File.Delete(save);
                }
                reopened.RecoverInterruptedMoves();
                Assert.AreEqual("snapshot", File.ReadAllText(restoring ? save : deleted));
                Assert.AreEqual("replay", File.ReadAllText(restoring ? replay : deletedReplay));
                Assert.IsFalse(File.Exists(restoring ? deleted : save));
                Assert.IsFalse(File.Exists(restoring ? deletedReplay : replay));
                Assert.HasCount(restoring ? 0 : 1, reopened.EnumerateDeletedSaves().ToArray());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }
    }
}