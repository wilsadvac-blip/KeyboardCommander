using Microsoft.Win32;

namespace KeyboardCommander;

public static class StartupRegistration
{
    public static void Apply(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true) ?? Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled) key.SetValue("KeyboardCommander", "\"" + Environment.ProcessPath + "\" --autostart", RegistryValueKind.String);
        else key.DeleteValue("KeyboardCommander", false);
    }
}
