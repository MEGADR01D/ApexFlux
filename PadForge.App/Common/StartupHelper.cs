using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace PadForge.Common
{
    /// <summary>
    /// Manages PadForge's launch-at-logon entry via a Task Scheduler task.
    /// PadForge runs with administrator rights, which it asks Windows for
    /// at its own start (StartWithRights), and a Run key entry would raise
    /// that prompt at every logon. A scheduled task with <c>/SC ONLOGON</c>
    /// + <c>/RL HIGHEST</c> is the documented Microsoft path that bypasses
    /// UAC at logon for trusted launchers.
    ///
    /// <para>schtasks output is locale-dependent, so this helper drives it by
    /// exit code only (0 = task exists / created / deleted; non-zero = not
    /// found or error). Same lesson as HM #17 / PadForge #69 — never grep
    /// the human-readable text on a localized Windows install.</para>
    /// </summary>
    public static class StartupHelper
    {
        private const string LegacyRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "PadForge";
        private const string TaskName = "PadForge";

        /// <summary>Set by the test assembly for the life of its process
        /// (PadForge.Tests StartupOffLimits), never by the app. The task is
        /// made for the running program and replaces the one of that name,
        /// so a test host that created it would put itself in place of the
        /// PadForge its PC starts at logon. While this is set, schtasks is
        /// never started and the legacy Run value is not deleted: the task
        /// reads as absent, as when schtasks fails. False in production,
        /// where every path is as it was.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>
        /// True when PadForge is configured to launch at logon. Reports the
        /// scheduled task as the source of truth, but also reports the legacy
        /// HKCU\Run entry as enabled so a user who had startup on under an
        /// older build sees the toggle accurately reflect their intent until
        /// the migration runs.
        /// </summary>
        public static bool IsStartupEnabled()
        {
            return ScheduledTaskExists() || LegacyRunEntryExists();
        }

        /// <summary>
        /// Creates or removes the launch-at-logon entry. Always purges the
        /// legacy HKCU\Run entry as well — that mechanism never worked for
        /// elevated PadForge, so leaving it around just confuses future
        /// IsStartupEnabled() probes.
        /// </summary>
        public static void SetStartupEnabled(bool enabled)
        {
            DeleteLegacyRunEntry();

            if (enabled) CreateScheduledTask();
            else DeleteScheduledTask();
        }

        /// <summary>
        /// Idempotent one-shot migration. Call once during app startup so a
        /// user who toggled launch-at-logon on under an older (HKCU\Run) build
        /// gets auto-upgraded to a working scheduled task without having to
        /// re-toggle the setting. Safe to call when no legacy entry exists.
        /// </summary>
        public static void MigrateLegacyEntryIfNeeded()
        {
            try
            {
                if (LegacyRunEntryExists() && !ScheduledTaskExists())
                    CreateScheduledTask();
                DeleteLegacyRunEntry();
            }
            catch
            {
                // Migration is best-effort; never fail the launch path.
            }
        }

        private static bool LegacyRunEntryExists()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, false);
                return key?.GetValue(AppName) != null;
            }
            catch { return false; }
        }

        private static void DeleteLegacyRunEntry()
        {
            if (OffLimitsForTest) return;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, true);
                key?.DeleteValue(AppName, throwOnMissingValue: false);
            }
            catch { }
        }

        private static bool ScheduledTaskExists()
        {
            return RunSchtasks($"/Query /TN \"{TaskName}\"") == 0;
        }

        internal static string BuildTaskXml(string exePath, string userId)
        {
            string workDir = System.IO.Path.GetDirectoryName(exePath) ?? string.Empty;
            string escExe = System.Security.SecurityElement.Escape(exePath);
            string escDir = System.Security.SecurityElement.Escape(workDir);
            string escUser = System.Security.SecurityElement.Escape(userId ?? string.Empty);
            string userTriggerLine = string.IsNullOrEmpty(escUser)
                ? string.Empty
                : $"\r\n      <UserId>{escUser}</UserId>";
            string principalUserLine = string.IsNullOrEmpty(escUser)
                ? string.Empty
                : $"\r\n      <UserId>{escUser}</UserId>";

            return
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <Triggers>\r\n" +
                "    <LogonTrigger>\r\n" +
                "      <Enabled>true</Enabled>" +
                userTriggerLine + "\r\n" +
                "      <Delay>PT3S</Delay>\r\n" +
                "    </LogonTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">" +
                principalUserLine + "\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                $"      <Command>\"{escExe}\"</Command>\r\n" +
                $"      <WorkingDirectory>{escDir}</WorkingDirectory>\r\n" +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n";
        }

        private static void CreateScheduledTask()
        {
            string exePath = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(exePath)) return;

            string userId = string.Empty;
            try { userId = System.Security.Principal.WindowsIdentity.GetCurrent().Name; } catch { }

            string xmlPath = null;
            try
            {
                xmlPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"PadForge_startup_{Guid.NewGuid():N}.xml");
                System.IO.File.WriteAllText(xmlPath, BuildTaskXml(exePath, userId), System.Text.Encoding.Unicode);
                if (RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F") == 0)
                    return;
            }
            catch { }
            finally
            {
                if (!string.IsNullOrEmpty(xmlPath))
                {
                    try { System.IO.File.Delete(xmlPath); } catch { }
                }
            }

            // Fallback to simple command-line creation if XML import was rejected.
            string taskRun = $"\\\"{exePath}\\\"";
            string args = $"/Create /TN \"{TaskName}\" /TR \"{taskRun}\" /SC ONLOGON /RL HIGHEST /F";
            RunSchtasks(args);
        }

        private static void DeleteScheduledTask()
        {
            RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
        }

        private static int RunSchtasks(string arguments)
        {
            if (OffLimitsForTest) return -1;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return -1;
                p.WaitForExit();
                return p.ExitCode;
            }
            catch
            {
                return -1;
            }
        }
    }
}
