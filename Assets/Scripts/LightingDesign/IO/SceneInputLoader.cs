using System;
using System.IO;
using System.Linq;
using UnityEngine;

namespace LightingDesign.IO
{
    /// <summary>Reads a folder and picks the first matching image + script file.</summary>
    public static class SceneInputLoader
    {
        public static SceneInput Load(string directory, string[] imageExtensions, string[] scriptExtensions)
        {
            string resolvedDirectory = ResolveDirectory(directory);
            if (string.IsNullOrEmpty(resolvedDirectory) || !Directory.Exists(resolvedDirectory))
                throw new DirectoryNotFoundException(
                    $"未找到输入目录：“{directory}”（解析为“{resolvedDirectory}”）。");

            var files = Directory.GetFiles(resolvedDirectory);

            string imagePath = FirstWithExtension(files, imageExtensions);
            string scriptPath = FirstWithExtension(files, scriptExtensions);

            if (imagePath == null)
                throw new FileNotFoundException(
                    $"在“{resolvedDirectory}”中未找到图像（{string.Join("/", imageExtensions)}）。");

            var input = new SceneInput
            {
                StoryboardPath = imagePath,
                StoryboardBytes = File.ReadAllBytes(imagePath),
                StoryboardMimeType = MimeFromExtension(Path.GetExtension(imagePath)),
            };

            if (scriptPath != null)
            {
                input.ScriptPath = scriptPath;
                input.ScriptText = File.ReadAllText(scriptPath);
            }

            return input;
        }

        public static string FindFirstScriptPath(string directory, string[] scriptExtensions)
        {
            string resolvedDirectory = ResolveDirectory(directory);
            if (string.IsNullOrEmpty(resolvedDirectory) || !Directory.Exists(resolvedDirectory))
                return null;

            return FirstWithExtension(Directory.GetFiles(resolvedDirectory), scriptExtensions);
        }

        public static string ResolveDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return directory;
            if (Path.IsPathRooted(directory)) return directory;

#if UNITY_EDITOR
            string baseDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
#else
            if (LooksLikeWindowsAbsolutePath(directory))
                return "";

            // No project root exists in a device build; resolve relative paths
            // against the app's writable storage instead.
            string baseDirectory = Application.persistentDataPath;
#endif
            return Path.GetFullPath(Path.Combine(baseDirectory, directory));
        }

        private static bool LooksLikeWindowsAbsolutePath(string path)
        {
            return path.Length >= 3 &&
                   char.IsLetter(path[0]) &&
                   path[1] == ':' &&
                   (path[2] == '\\' || path[2] == '/');
        }

        private static string FirstWithExtension(string[] files, string[] extensions)
        {
            if (files == null || extensions == null) return null;

            return files.FirstOrDefault(f =>
                extensions.Any(ext => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase)));
        }

        private static string MimeFromExtension(string ext)
        {
            switch (ext.ToLowerInvariant())
            {
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".webp": return "image/webp";
                default: return "application/octet-stream";
            }
        }
    }
}
