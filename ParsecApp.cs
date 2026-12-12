using System;
using System.IO;
using System.Linq;

namespace Midna;

internal static class ParsecApp
{
    internal const string Key = "parsecd";

    internal static bool IsExecutable(string? path) =>
        string.Equals(Path.GetFileNameWithoutExtension(path), Key, StringComparison.OrdinalIgnoreCase);

    internal static string? InstalledExecutable() =>
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(folder => Environment.GetFolderPath(folder))
            .Where(root => !string.IsNullOrEmpty(root))
            .Select(root => Path.Combine(root, "Parsec", Key + ".exe"))
            .FirstOrDefault(File.Exists);
}
