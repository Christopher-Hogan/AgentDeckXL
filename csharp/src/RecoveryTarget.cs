// Shared with the one-time installer. Do not take task arguments from user configuration.
internal static class RecoveryTarget
{
    public const string Serial = "YOUR_XL_SERIAL";
    public const string DeviceId = @"USB\VID_0FD9&PID_006C\" + Serial;
    public const string TaskName = "Deck Dashboard - Restart XL " + Serial;
    public const string Arguments = "/restart-device \"" + DeviceId + "\"";
    public static string Utility { get { return System.IO.Path.Combine(System.Environment.SystemDirectory, "pnputil.exe"); } }
}
