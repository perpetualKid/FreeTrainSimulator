using System;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Models.SaveState;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class DeletedSaveStoreTests
    {
        private const string TimestampedSaveName = "Activity 2026-12-21 15-48-40.save";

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
                Assert.AreEqual(Path.Combine(trash, "Root"), Path.GetDirectoryName(Path.GetDirectoryName(deletedPaths[0])));
                Assert.AreEqual(Path.Combine(trash, "Saves"), Path.GetDirectoryName(Path.GetDirectoryName(deletedPaths[1])));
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

        [TestMethod]
        public void SessionSavesRestoreByFolderAndStem()
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-save-sessions-");
            try
            {
                string trash = Path.Combine(root.FullName, "Save Trash");
                string first = CreateSessionSavePath(root);
                string second = CreateSessionSavePath(root);
                string another = Path.Combine(Path.GetDirectoryName(first), "Activity 2026-12-21 15-49-01.save");
                string firstLink = Path.ChangeExtension(first, ".timeline");
                string secondLink = Path.ChangeExtension(second, ".timeline");
                string anotherLink = Path.ChangeExtension(another, ".timeline");
                string unrelated = Path.ChangeExtension(second, ".unrelated");
                File.WriteAllText(first, "first snapshot");
                File.WriteAllText(second, "second snapshot");
                File.WriteAllText(another, "another snapshot");
                File.WriteAllText(firstLink, "first link");
                File.WriteAllText(secondLink, "second link");
                File.WriteAllText(anotherLink, "another link");
                File.WriteAllText(unrelated, "unrelated");

                DeletedSaveStore store = new DeletedSaveStore(root.FullName, trash);
                store.Delete(first);
                Assert.AreEqual("second snapshot", File.ReadAllText(second));
                Assert.AreEqual("another snapshot", File.ReadAllText(another));
                Assert.AreEqual("another link", File.ReadAllText(anotherLink));
                store.Delete(second);
                store.Delete(another);
                Assert.IsFalse(File.Exists(first));
                Assert.IsFalse(File.Exists(second));
                Assert.IsFalse(File.Exists(another));
                Assert.IsFalse(File.Exists(firstLink));
                Assert.IsFalse(File.Exists(secondLink));
                Assert.IsFalse(File.Exists(anotherLink));
                Assert.AreEqual("unrelated", File.ReadAllText(unrelated));
                Directory.Delete(Path.GetDirectoryName(first));

                DeletedSaveStore reopened = new DeletedSaveStore(root.FullName, trash);
                string[] deletedPaths = reopened.EnumerateDeletedSaves().ToArray();
                Assert.HasCount(3, deletedPaths);
                foreach (string deleted in deletedPaths)
                    reopened.Restore(deleted);

                Assert.AreEqual("first snapshot", File.ReadAllText(first));
                Assert.AreEqual("second snapshot", File.ReadAllText(second));
                Assert.AreEqual("another snapshot", File.ReadAllText(another));
                Assert.AreEqual("first link", File.ReadAllText(firstLink));
                Assert.AreEqual("second link", File.ReadAllText(secondLink));
                Assert.AreEqual("another link", File.ReadAllText(anotherLink));
                Assert.IsEmpty(reopened.EnumerateDeletedSaves());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("Saves", "not-a-session")]
        [DataRow("Saves", "4fa2c33b-c096-4d34-a26c-264acbc2734d")]
        [DataRow("Saves", "00000000000000000000000000000000")]
        [DataRow("Recovery", "4fa2c33bc0964d34a26c264acbc2734d")]
        [DataRow("Saves\\nested", "4fa2c33bc0964d34a26c264acbc2734d")]
        public void DeleteRejectsFoldersOutsideTheManagedSessionLayout(string parent, string folder)
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-save-layout-");
            try
            {
                string save = Path.Combine(root.CreateSubdirectory(Path.Combine(parent, folder)).FullName, TimestampedSaveName);
                File.WriteAllText(save, "snapshot");
                string trash = Path.Combine(root.FullName, "Save Trash");
                DeletedSaveStore store = new DeletedSaveStore(root.FullName, trash);

                Assert.ThrowsExactly<ArgumentException>(() => store.Delete(save));
                Assert.AreEqual("snapshot", File.ReadAllText(save));
                Assert.IsFalse(Directory.Exists(trash));
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void StoredAndPendingGroupsUnderAnInvalidSessionIdAreIgnored()
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-trash-layout-");
            try
            {
                string trash = Path.Combine(root.FullName, "Save Trash");
                string group = Directory.CreateDirectory(Path.Combine(trash, "Sessions", "not-a-session", Guid.NewGuid().ToString("N"))).FullName;
                string deleted = Path.Combine(group, TimestampedSaveName);
                string stored = Path.Combine(group, "stored");
                File.WriteAllText(deleted, "snapshot");
                File.WriteAllLines(stored, [TimestampedSaveName, ".save"]);
                DeletedSaveStore store = new DeletedSaveStore(root.FullName, trash);

                Assert.IsEmpty(store.EnumerateDeletedSaves());
                Assert.ThrowsExactly<ArgumentException>(() => store.Restore(deleted));

                string pending = Path.Combine(group, "restore.pending");
                File.Move(stored, pending);
                store.RecoverInterruptedMoves();
                Assert.IsTrue(File.Exists(pending));
                Assert.AreEqual("snapshot", File.ReadAllText(deleted));
                Assert.IsFalse(Directory.Exists(Path.Combine(root.FullName, "Saves")));
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void SessionMovesDoNotFollowAnActiveDirectoryLink()
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-save-link-");
            try
            {
                string save = CreateSessionSavePath(root);
                File.WriteAllText(save, "snapshot");
                string trash = Path.Combine(root.FullName, "Save Trash");
                DeletedSaveStore store = new DeletedSaveStore(root.FullName, trash);
                store.Delete(save);
                string deleted = store.EnumerateDeletedSaves().Single();
                string session = Path.GetDirectoryName(save);
                Directory.Delete(session);
                string target = root.CreateSubdirectory("Unmanaged").FullName;
                try
                {
                    Directory.CreateSymbolicLink(session, target);
                }
                catch (Exception error) when (error is UnauthorizedAccessException || (error is IOException && (error.HResult & 0xFFFF) == 1314))
                {
                    Assert.Inconclusive("Creating directory symbolic links requires Windows Developer Mode or the corresponding privilege.");
                }

                string unmanagedSave = Path.Combine(target, Path.GetFileName(save));
                File.WriteAllText(unmanagedSave, "unmanaged snapshot");
                Assert.ThrowsExactly<IOException>(() => store.Delete(save));
                Assert.AreEqual("unmanaged snapshot", File.ReadAllText(unmanagedSave));
                File.Delete(unmanagedSave);

                Assert.ThrowsExactly<IOException>(() => store.Restore(deleted));
                string group = Path.GetDirectoryName(deleted);
                string pending = Path.Combine(group, "restore.pending");
                File.Move(Path.Combine(group, "stored"), pending);

                store.RecoverInterruptedMoves();
                Assert.AreEqual("snapshot", File.ReadAllText(deleted));
                Assert.IsTrue(File.Exists(pending));
                Assert.IsEmpty(Directory.EnumerateFileSystemEntries(target));

                Directory.Delete(session);
                store.RecoverInterruptedMoves();
                Assert.AreEqual("snapshot", File.ReadAllText(save));
                Assert.IsFalse(File.Exists(pending));
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        private static readonly string[] expected = new[] { "existing", "snapshot" };

        [TestMethod]
        [DataRow(".save", false)]
        [DataRow(".timeline", false)]
        [DataRow(".save", true)]
        [DataRow(".timeline", true)]
        public void RestoreLeavesBothSidesUntouchedWhenEvenAnOrphanCompanionCollides(string collisionExtension, bool session)
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-save-collision-");
            try
            {
                string save = session ? CreateSessionSavePath(root) : Path.Combine(root.FullName, "Pinned.save");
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
        [DataRow(false)]
        [DataRow(true)]
        public void LockedSnapshotRollsBackAlreadyMovedCompanions(bool session)
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-save-lock-");
            try
            {
                string save = session ? CreateSessionSavePath(root) : Path.Combine(root.FullName, "Pinned.save");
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
        [DataRow(false, false, false)]
        [DataRow(true, false, false)]
        [DataRow(true, true, false)]
        [DataRow(false, false, true)]
        [DataRow(true, false, true)]
        [DataRow(true, true, true)]
        public void ReopenedStoreFinishesAnInterruptedGroupMove(bool restoring, bool conflict, bool session)
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-deleted-save-interrupted-");
            try
            {
                string trash = Path.Combine(root.FullName, "Save Trash");
                string save = session ? CreateSessionSavePath(root) : Path.Combine(root.FullName, "Pinned.save");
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

        private static string CreateSessionSavePath(DirectoryInfo root)
        {
            string folder = SaveFileResolver.GetSessionSaveFolder(root.FullName, Guid.NewGuid());
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, TimestampedSaveName);
        }
    }
}