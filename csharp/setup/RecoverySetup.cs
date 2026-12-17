using System;
using System.Diagnostics;
using System.Security.Principal;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;

[assembly: AssemblyTitle("Deck Dashboard XL Recovery Setup")]
[assembly: AssemblyDescription("Deck Dashboard XL Recovery Setup")]

internal static class RecoverySetup
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                // Capture the interactive user before Windows asks for administrator credentials.
                string user = WindowsIdentity.GetCurrent().User.Value;
                var info = new ProcessStartInfo(Application.ExecutablePath, "--install " + user);
                info.UseShellExecute = true;
                info.Verb = "runas";
                info.WorkingDirectory = Environment.SystemDirectory;
                using (var setup = Process.Start(info))
                {
                    setup.WaitForExit();
                    return setup.ExitCode;
                }
            }
            if (args.Length != 2 || args[0] != "--install" ||
                !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
            var sid = new SecurityIdentifier(args[1]);
            if (!Regex.IsMatch(sid.Value, @"^S-1-(5-21|12-1)(-\d+){4}$")) return 87;

            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Description = "Restart the single Stream Deck XL " + RecoveryTarget.Serial +
                " on request. No startup or time triggers.";
            task.Principal.UserId = "S-1-5-18"; // Local System
            task.Principal.LogonType = 5;       // TASK_LOGON_SERVICE_ACCOUNT
            task.Settings.AllowDemandStart = true;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.MultipleInstances = 2; // ignore duplicate requests
            task.Settings.ExecutionTimeLimit = "PT1M";
            dynamic action = task.Actions.Create(0);
            action.Path = RecoveryTarget.Utility;
            action.Arguments = RecoveryTarget.Arguments;
            action.WorkingDirectory = Environment.SystemDirectory;

            // Only administrators and SYSTEM may modify it. Grant this user read + execute.
            string acl = "D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;" + sid.Value + ")";
            dynamic root = service.GetFolder(@"\");
            root.RegisterTaskDefinition(RecoveryTarget.TaskName, task, 2, "S-1-5-18", null, 5, acl); // create only
            return 0;
        }
        catch (System.ComponentModel.Win32Exception ex) { return ex.NativeErrorCode; }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message + " (0x" + ex.HResult.ToString("X8") + ")", "XL recovery setup failed",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return ex.HResult;
        }
    }
}
