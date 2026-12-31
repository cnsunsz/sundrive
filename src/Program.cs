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

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
        return 0;
    }
}
