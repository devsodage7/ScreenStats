using System;
using System.Drawing;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        string exePath = Application.ExecutablePath;
        using (Icon appIcon = Icon.ExtractAssociatedIcon(exePath))
            ScreenStats.Run("\"" + exePath + "\"", appIcon ?? SystemIcons.Application);
    }
}
