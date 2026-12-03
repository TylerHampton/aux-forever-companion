using System;
#if NETFRAMEWORK
using Microsoft.Win32;
#endif

namespace AuxForeverCompanion.Core
{
    /// <summary>
    /// Registers or removes an optional user-level Windows Startup entry under
    /// HKCU\Software\Microsoft\Windows\CurrentVersion\Run (no Admin rights).
    /// Launches `"auxForeverCompanion.exe" --minimized` so the app starts quietly in the system tray.
    /// </summary>
    public static class StartupHelper
    {
        public const string RegistryKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RegistryValueName = "auxForeverCompanion";
        public const string StartupArgument = "--minimized";
        public const string OnceArgument = "--once";

        public static string BuildStartupCommand(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath))
                throw new ArgumentException("Executable path is required.", "exePath");
            string clean = exePath.Trim();
            if (clean.IndexOf('"') >= 0 || clean.IndexOf('\r') >= 0 || clean.IndexOf('\n') >= 0)
                throw new ArgumentException("Executable path contains invalid characters.", "exePath");
            return "\"" + clean + "\" " + StartupArgument;
        }

        public static bool MatchesStartupCommand(string existingCommand, string expectedExePath)
        {
            if (string.IsNullOrWhiteSpace(existingCommand) || string.IsNullOrWhiteSpace(expectedExePath))
                return false;
            try
            {
                string expected = BuildStartupCommand(expectedExePath);
                return string.Equals(existingCommand.Trim(), expected, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static string BuildManualRemoveCommand()
        {
            return "reg delete \"HKCU\\" + RegistryKeyPath + "\" /v " + RegistryValueName + " /f";
        }

        public static bool IsMinimizedArg(string[] args)
        {
            return HasArg(args, StartupArgument);
        }

        public static bool IsOnceArg(string[] args)
        {
            return HasArg(args, OnceArgument);
        }

        private static bool HasArg(string[] args, string flag)
        {
            if (args == null) return false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static TaskResult EnableStartup(string exePath)
        {
            string command;
            try
            {
                command = BuildStartupCommand(exePath);
            }
            catch (Exception ex)
            {
                return new TaskResult { Ok = false, Message = ex.Message };
            }
#if NETFRAMEWORK
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath, true))
                {
                    if (key == null)
                        return new TaskResult { Ok = false, Message = "Could not open HKCU Run registry key." };
                    key.SetValue(RegistryValueName, command, RegistryValueKind.String);
                }
                return new TaskResult { Ok = true, Message = "Windows Startup entry created." };
            }
            catch (Exception ex)
            {
                return new TaskResult { Ok = false, Message = ex.Message };
            }
#else
            return new TaskResult { Ok = false, Message = "Windows Startup registry is only available on Windows (.NET Framework): " + command };
#endif
        }

        public static TaskResult DisableStartup()
        {
#if NETFRAMEWORK
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath, true))
                {
                    if (key != null)
                        key.DeleteValue(RegistryValueName, false);
                }
                return new TaskResult { Ok = true, Message = "Windows Startup entry removed." };
            }
            catch (Exception ex)
            {
                return new TaskResult { Ok = false, Message = ex.Message };
            }
#else
            return new TaskResult { Ok = true, Message = "No Windows Startup entry on non-Windows runtime." };
#endif
        }

        public static string GetRegisteredStartupCommand()
        {
#if NETFRAMEWORK
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath, false))
                {
                    if (key == null) return null;
                    return key.GetValue(RegistryValueName) as string;
                }
            }
            catch
            {
                return null;
            }
#else
            return null;
#endif
        }

        public static bool IsStartupEnabled()
        {
            return !string.IsNullOrWhiteSpace(GetRegisteredStartupCommand());
        }
    }
}
