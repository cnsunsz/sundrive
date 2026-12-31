using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SunDrive;

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest")
        {
            AttachConsole(-1); // parent console, so output is visible from cmd
            return SelfTest.Run();
        }

        // Without this the app is DPI-unaware and Windows bitmap-scales it
        // (huge blurry fonts, broken layout) at 125%/150% display scaling.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var mutex = new System.Threading.Mutex(true, "SunDrive.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            MessageBox.Show("SunDrive 已经在运行（可能在系统托盘里）。", "SunDrive",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
        return 0;
    }
}
