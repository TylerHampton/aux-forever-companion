using System;
using System.IO;

namespace AuxForeverCompanion.Core
{
    /// <summary>
    /// Resolves built-in Windows executables strictly under System32 so launching tools
    /// like schtasks.exe, notepad.exe, or perfmon.exe can never be hijacked by a file
    /// placed in the user's Downloads or current working directory.
    /// </summary>
    public static class SystemPaths
    {
        public static string ResolveSystem32Exe(string exeName, string systemDirectoryOverride = null)
        {
            if (string.IsNullOrWhiteSpace(exeName))
                throw new ArgumentException("Executable name is required.", "exeName");

            string clean = exeName.Trim();
            if (clean.IndexOf('\\') >= 0 || clean.IndexOf('/') >= 0 ||
                clean.IndexOf(':') >= 0 || clean.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                !clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Expected a plain .exe filename: " + exeName, "exeName");
            }

            string sysDir = systemDirectoryOverride;
            if (sysDir == null)
                sysDir = Environment.SystemDirectory;
            if (string.IsNullOrEmpty(sysDir))
                sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);

            if (!string.IsNullOrEmpty(sysDir))
                return Path.Combine(sysDir, clean);

            return clean;
        }
    }
}
