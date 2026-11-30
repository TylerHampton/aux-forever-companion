using System;
using System.Diagnostics;

namespace AuxForeverCompanion.Core
{
    public sealed class TaskResult
    {
        public bool Ok { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Registers or removes a user-level Windows Task Scheduler job (no Admin rights).
    /// Runs `"auxForeverCompanion.exe" --once` hourly and exits immediately (~1s),
    /// leaving 0% CPU and 0 MB RAM in between.
    /// </summary>
    public static class TaskSchedulerHelper
    {
        public const string TaskName = "auxForeverCompanion_Hourly";

        public static string BuildCreateArguments(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath))
                throw new ArgumentException("Executable path is required.", "exePath");
            string quoted = "\\\"" + exePath.Trim() + "\\\" --once";
            return "/Create /F /SC HOURLY /MO 1 /TN \"" + TaskName + "\" /TR \"" + quoted + "\"";
        }

        public static string BuildDeleteArguments()
        {
            return "/Delete /F /TN \"" + TaskName + "\"";
        }

        public static string BuildQueryArguments()
        {
            return "/Query /TN \"" + TaskName + "\"";
        }

        public static TaskResult EnableHourlyTask(string exePath)
        {
            return RunSchtasks(BuildCreateArguments(exePath));
        }

        public static TaskResult DisableHourlyTask()
        {
            var res = RunSchtasks(BuildDeleteArguments());
            // Deleting a task that does not exist is already the desired state.
            if (!res.Ok && res.Message != null &&
                (res.Message.IndexOf("cannot find", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 res.Message.IndexOf("does not exist", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return new TaskResult { Ok = true, Message = "No scheduled task was registered." };
            }
            return res;
        }

        public static bool IsHourlyTaskEnabled()
        {
            return RunSchtasks(BuildQueryArguments()).Ok;
        }

        private static TaskResult RunSchtasks(string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var proc = Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(10000);
                    bool ok = proc.ExitCode == 0;
                    string msg = (ok ? stdout : stderr).Trim();
                    if (string.IsNullOrEmpty(msg))
                        msg = ok ? "OK" : ("schtasks exited with code " + proc.ExitCode);
                    return new TaskResult { Ok = ok, Message = msg };
                }
            }
            catch (Exception ex)
            {
                return new TaskResult { Ok = false, Message = ex.Message };
            }
        }
    }
}
