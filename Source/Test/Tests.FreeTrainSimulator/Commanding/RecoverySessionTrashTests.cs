using System;
using System.IO;

using FreeTrainSimulator.Models.Recovery;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class RecoverySessionTrashTests
    {
        [TestMethod]
        public void RoundTripPreservesAllFilesAndLeavesPinnedSaveAlone()
        {
            WithSession((root, recovery, id, session) =>
            {
                string save = Path.Combine(root, "checkpoint.save");
                string link = Path.ChangeExtension(save, ".timeline");
                File.WriteAllText(save, "manual save");
                File.WriteAllText(link, id.ToString("N"));
                string[] files = ["0001.baseline", "0001.journal", "0001.journal.0000000000000000001.part", "0002.baseline", "0002.journal", "continue.snapshot", "continue.closed", "extra.tmp"];
                foreach (string file in files)
                    File.WriteAllText(Path.Combine(session, file), file);

                RecoverySessionTrash.MoveToTrash(recovery, id.ToString("N"));
                string trashed = Path.Combine(RecoverySessionTrash.TrashFolder(recovery), id.ToString("N"));
                Assert.IsFalse(Directory.Exists(session));
                AssertFiles(trashed);

                RecoverySessionTrash.RestoreFromTrash(recovery, id.ToString("N"));
                Assert.IsFalse(Directory.Exists(trashed));
                AssertFiles(session);
                Assert.AreEqual("manual save", File.ReadAllText(save));
                Assert.AreEqual(id.ToString("N"), File.ReadAllText(link));

                void AssertFiles(string folder)
                {
                    Assert.HasCount(files.Length, Directory.GetFiles(folder));
                    foreach (string file in files)
                        Assert.AreEqual(file, File.ReadAllText(Path.Combine(folder, file)));
                }
            });
        }

        [TestMethod]
        [DataRow("lease")]
        [DataRow("journal")]
        [DataRow("continuation")]
        public void RefusesLeasedOrLockedSessions(string locked)
        {
            WithSession((_, recovery, id, session) =>
            {
                string part = Path.Combine(session, "0001.journal.0000000000000000001.part");
                File.WriteAllText(part, "continuation");
                using (FileStream held = locked == "lease" ? RecoverySessionTrash.AcquireSessionLease(recovery, id)
                    : File.Open(locked == "journal" ? Path.Combine(session, "0001.journal") : part, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.ThrowsExactly<IOException>(() => RecoverySessionTrash.MoveToTrash(recovery, id.ToString("N")));
                    Assert.IsTrue(File.Exists(part));
                }
                RecoverySessionTrash.MoveToTrash(recovery, id.ToString("N"));
                Assert.IsFalse(Directory.Exists(session));
            });
        }

        [TestMethod]
        public void SharedReadersPreventMovesUntilBothReadersRelease()
        {
            WithSession((_, recovery, id, session) =>
            {
                string sessionName = id.ToString("N");
                using (RecoverySessionTrash.AcquireSessionReadLease(recovery, id))
                {
                    using (RecoverySessionTrash.AcquireSessionReadLease(recovery, id))
                    {
                        RecoverySessionTrash.RequireUnleasedSession(session);
                        Assert.ThrowsExactly<IOException>(() => RecoverySessionTrash.MoveToTrash(recovery, sessionName));
                    }
                    Assert.ThrowsExactly<IOException>(() => RecoverySessionTrash.MoveToTrash(recovery, sessionName));
                }

                RecoverySessionTrash.MoveToTrash(recovery, sessionName);
                Assert.IsFalse(Directory.Exists(session));
            });
        }

        [TestMethod]
        public void ConflictsNeverMergeOrReplaceEitherDirectory()
        {
            WithSession((_, recovery, id, session) =>
            {
                string trashed = Path.Combine(RecoverySessionTrash.TrashFolder(recovery), id.ToString("N"));
                Directory.CreateDirectory(trashed);
                Assert.ThrowsExactly<IOException>(() => RecoverySessionTrash.MoveToTrash(recovery, id.ToString("N")));
                Assert.IsEmpty(Directory.GetFileSystemEntries(trashed));
                Directory.Delete(trashed);
                RecoverySessionTrash.MoveToTrash(recovery, id.ToString("N"));

                Directory.CreateDirectory(session);
                Assert.ThrowsExactly<IOException>(() => RecoverySessionTrash.RestoreFromTrash(recovery, id.ToString("N")));
                Assert.IsEmpty(Directory.GetFileSystemEntries(session));
                Assert.IsTrue(File.Exists(Path.Combine(trashed, "0001.journal")));
            });
        }

        [TestMethod]
        public void RejectsUnknownAndNestedPaths()
        {
            WithSession((_, recovery, id, session) =>
            {
                Assert.ThrowsExactly<ArgumentException>(() => RecoverySessionTrash.MoveToTrash(recovery, Path.Combine("..", id.ToString("N"))));
                Directory.CreateDirectory(Path.Combine(session, "unexpected"));
                Assert.ThrowsExactly<InvalidDataException>(() => RecoverySessionTrash.MoveToTrash(recovery, id.ToString("N")));
                Assert.IsTrue(Directory.Exists(session));
            });
        }

        private static void WithSession(Action<string, string, Guid, string> action)
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("fts-recovery-trash-");
            try
            {
                DirectoryInfo recovery = root.CreateSubdirectory("Recovery");
                Guid id = Guid.NewGuid();
                string session = recovery.CreateSubdirectory(id.ToString("N")).FullName;
                File.WriteAllText(Path.Combine(session, "0001.baseline"), "baseline");
                File.WriteAllText(Path.Combine(session, "0001.journal"), "journal");
                action(root.FullName, recovery.FullName, id, session);
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }
    }
}