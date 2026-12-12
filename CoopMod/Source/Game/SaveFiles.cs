using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace MscCoop.Game
{
    /// <summary>
    /// One file of the My Summer Car save slot, as it sits on disk.
    ///
    /// MSC keeps a single save slot per profile in Unity's persistent data
    /// folder (%USERPROFILE%\AppData\LocalLow\Amistech\My Summer Car\ on
    /// Windows). The slot is a handful of EasySave 2 text files:
    ///
    ///   defaultES2File.txt  player, car parts, story/unlock flags, weather
    ///   items.txt           multi-instance items (oil, food, belts, ...)
    ///   meshsave.txt        cosmetic body damage of the Satsuma
    ///   graveyard.txt       permadeath tombstones
    ///   trophies.txt        rally trophies
    ///
    /// options.txt is deliberately excluded: it holds the peer's own game
    /// settings (resolution, audio, controls) and must never be overwritten.
    ///
    /// Everything here is plain file I/O, so it can be unit-tested without
    /// the game. SaveSync is the networking layer on top of it.
    /// </summary>
    internal static class SaveFiles
    {
        /// <summary>Save slot files that belong to gameplay progress, in send order.</summary>
        public static readonly string[] Uploaded =
        {
            "defaultES2File.txt",
            "items.txt",
            "meshsave.txt",
            "graveyard.txt",
            "trophies.txt",
        };

        /// <summary>Never transceived: local options, not progress.</summary>
        public const string OptionsFile = "options.txt";

        /// <summary>Backup suffix; the peer's previous save is renamed, never deleted.</summary>
        public const string BackupSuffix = ".msccoop-backup";

        /// <summary>
        /// Unity's persistent data path already *is* the MSC save folder:
        /// %USERPROFILE%\AppData\LocalLow\Amistech\My Summer Car on Windows
        /// (company name + product name are appended by Unity itself).
        /// </summary>
        public static string Folder
        {
            get
            {
                string path = Application.persistentDataPath;
                return string.IsNullOrEmpty(path) ? string.Empty : path;
            }
        }

        public static bool FolderExists
        {
            get
            {
                string folder = Folder;
                return folder.Length != 0 && Directory.Exists(folder);
            }
        }

        /// <summary>Full path of a slot file, or empty when the folder is unknown.</summary>
        public static string PathFor(string fileName)
        {
            string folder = Folder;
            if (folder.Length == 0)
                return string.Empty;
            return Path.Combine(folder, fileName);
        }

        /// <summary>True when the save folder holds a usable save slot.</summary>
        public static bool HasSave
        {
            get { return File.Exists(PathFor("defaultES2File.txt")); }
        }

        /// <summary>
        /// Reads a slot file. Returns false (and a reason) when it is missing or
        /// too big to be a real save, so we never push junk at a peer.
        /// </summary>
        public static bool TryRead(string fileName, out byte[] content, out string error)
        {
            content = null;
            error = null;

            string path = PathFor(fileName);
            if (path.Length == 0)
            {
                error = "the game save folder is unknown on this PC";
                return false;
            }
            if (!IsTransferable(fileName))
            {
                error = fileName + " is not part of the shared save";
                return false;
            }

            try
            {
                if (!File.Exists(path))
                    return false; // absent files are simply skipped, not an error

                long size = new FileInfo(path).Length;
                if (size <= 0)
                {
                    error = fileName + " is empty";
                    return false;
                }
                if (size > Net.Protocol.MaxSaveFileBytes)
                {
                    // MSC never produces a save anywhere near this; refusing
                    // keeps a corrupt file from eating the connection budget.
                    error = fileName + " is too large (" + size + " bytes) to be a save";
                    return false;
                }

                content = File.ReadAllBytes(path);
                return true;
            }
            catch (Exception ex)
            {
                error = fileName + ": " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Writes a received file, keeping the previous copy as
        /// &lt;name&gt;.msccoop-backup. The write is atomic (temp + replace) so a
        /// crash mid-write cannot leave a half-written save behind.
        /// </summary>
        public static bool TryWrite(string fileName, byte[] content, out string error)
        {
            error = null;

            string path = PathFor(fileName);
            if (path.Length == 0)
            {
                error = "the game save folder is unknown on this PC";
                return false;
            }
            if (!IsTransferable(fileName))
            {
                error = "refusing to write " + fileName + ": not part of the shared save";
                return false;
            }
            if (content == null || content.Length == 0)
            {
                error = "refusing to write an empty " + fileName;
                return false;
            }

            try
            {
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
                    Directory.CreateDirectory(folder);

                if (File.Exists(path))
                {
                    string backup = path + BackupSuffix;
                    try
                    {
                        if (File.Exists(backup))
                            File.Delete(backup);
                        File.Copy(path, backup);
                    }
                    catch (Exception backupError)
                    {
                        // Losing the backup is not fatal: the new save is the
                        // point. Report it but keep going.
                        error = "backup of " + fileName + " failed: " + backupError.Message;
                    }
                }

                string temp = path + ".msccoop-tmp";
                File.WriteAllBytes(temp, content);
                if (File.Exists(path))
                    File.Delete(path);
                File.Move(temp, path);
                return true;
            }
            catch (Exception ex)
            {
                error = fileName + ": " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Files we accept over the wire. An allow-list, not a block-list: a
        /// peer must not be able to drop an arbitrary file into the save folder.
        /// </summary>
        public static bool IsTransferable(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return false;
            for (int i = 0; i < Uploaded.Length; i++)
            {
                if (string.Equals(Uploaded[i], fileName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Cheap content signature used to decide whether a transfer is needed
        /// and to verify the result. FNV-1a over the bytes; the same hash the
        /// object registry uses for paths.
        /// </summary>
        public static string Fingerprint(byte[] content)
        {
            if (content == null)
                return "0";
            unchecked
            {
                uint hash = 2166136261;
                for (int i = 0; i < content.Length; i++)
                {
                    hash ^= content[i];
                    hash *= 16777619;
                }
                return hash.ToString("x8") + "-" + content.Length.ToString("x");
            }
        }

        /// <summary>
        /// Fingerprint of the whole slot, in a stable order. Empty string when
        /// there is no save at all (a fresh install with no progress).
        /// </summary>
        public static string SlotFingerprint()
        {
            if (!HasSave)
                return string.Empty;

            StringBuilder sb = new StringBuilder(64);
            for (int i = 0; i < Uploaded.Length; i++)
            {
                byte[] content;
                string error;
                if (!TryRead(Uploaded[i], out content, out error))
                {
                    sb.Append('-');
                }
                else
                {
                    sb.Append(Fingerprint(content));
                }
                sb.Append('|');
            }
            return Fingerprint(Encoding.UTF8.GetBytes(sb.ToString()));
        }

        /// <summary>Names of the slot files actually present on this PC.</summary>
        public static List<string> PresentFiles()
        {
            List<string> present = new List<string>();
            for (int i = 0; i < Uploaded.Length; i++)
            {
                if (File.Exists(PathFor(Uploaded[i])))
                    present.Add(Uploaded[i]);
            }
            return present;
        }

        /// <summary>Human-readable summary for the HUD/console.</summary>
        public static string Describe()
        {
            if (!FolderExists)
                return "save folder not found (" + Folder + ")";
            List<string> present = PresentFiles();
            if (present.Count == 0)
                return "no save in " + Folder;
            return present.Count + " file(s), fingerprint " + SlotFingerprint();
        }
    }
}
