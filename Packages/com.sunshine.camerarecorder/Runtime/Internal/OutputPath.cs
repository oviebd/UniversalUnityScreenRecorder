using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SunShine.CameraRecorder
{
    /// <summary>Turns the file settings into the full path of a file that does not exist yet.</summary>
    internal static class OutputPath
    {
        const string Extension = ".mp4";
        // Refused on every platform, so that a name that works on one works on all.
        const string InvalidCharacters = "<>:\"/\\|?*";

        // Paths of running recordings, whose files may not exist yet.
        static readonly HashSet<string> s_reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Creates the folder. Call Release when the recording has ended.</summary>
        public static string Reserve(RecorderSettings settings)
        {
            try
            {
                string path = string.IsNullOrEmpty(settings.OutputPath)
                    ? FromNames(settings.FolderName, settings.FileName)
                    : Path.GetFullPath(settings.OutputPath);
                if (IsTaken(path))
                    throw new RecorderException(RecorderErrorCode.OutputFileExists, $"The file already exists: {path}");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                s_reserved.Add(path);
                return path;
            }
            catch (Exception e) when (!(e is RecorderException))
            {
                throw new RecorderException(RecorderErrorCode.OutputPathInvalid, $"Cannot write the recording: {e.Message}");
            }
        }

        public static void Release(string path)
        {
            if (path != null) s_reserved.Remove(path);
        }

        /// <summary>The folder name with '/' between its parts. Empty when there is none.</summary>
        public static string CleanFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return "";
            string[] parts = folder.Split('/', '\\');
            foreach (string part in parts) RequireValid(part, nameof(RecorderSettings.FolderName));
            return string.Join("/", parts);
        }

        /// <summary>Finished recordings in a folder, the newest first.</summary>
        public static string[] Find(string folder)
        {
            string directory = Path.Combine(Application.persistentDataPath, CleanFolder(folder));
            if (!Directory.Exists(directory)) return Array.Empty<string>();
            var files = new List<FileInfo>();
            foreach (FileInfo file in new DirectoryInfo(directory).GetFiles("*" + Extension))
                if (!s_reserved.Contains(file.FullName)) files.Add(file);
            files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            return files.ConvertAll(file => file.FullName).ToArray();
        }

        static string FromNames(string folder, string file)
        {
            string directory = Path.Combine(Application.persistentDataPath, CleanFolder(folder));

            if (string.IsNullOrEmpty(file))
                file = $"rec_{DateTime.Now:yyyyMMdd_HHmmss_fff}";
            else if (file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                file = file.Substring(0, file.Length - Extension.Length);
            RequireValid(file, nameof(RecorderSettings.FileName));

            string path = Path.Combine(directory, file + Extension);
            for (int i = 1; IsTaken(path); i++)
                path = Path.Combine(directory, $"{file} ({i}){Extension}");
            return path;
        }

        static bool IsTaken(string path) => s_reserved.Contains(path) || File.Exists(path);

        static string RequireValid(string name, string setting)
        {
            bool valid = name.Trim().Length > 0 && !name.EndsWith(".") && !name.EndsWith(" ");
            foreach (char c in name)
                valid &= c >= ' ' && InvalidCharacters.IndexOf(c) < 0;
            if (!valid)
                throw new RecorderException(RecorderErrorCode.OutputPathInvalid,
                    $"{setting} contains '{name}', which is not a valid name on every platform.");
            return name;
        }
    }
}
