using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace NLauncher
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            string installDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "NLauncher");
            string installedExe = Path.Combine(installDir, "NLauncher.exe");
            string currentExe = Environment.ProcessPath ?? "";

            bool isUninstall = e.Args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase);
            bool isSilent = e.Args.Contains("--silent", StringComparer.OrdinalIgnoreCase);

            if (isUninstall)
            {
                new InstallerWindow(isUninstall: true).Show();
                return;
            }

            if (!string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(installedExe), StringComparison.OrdinalIgnoreCase))
            {
                new InstallerWindow(isUninstall: false, isSilent: isSilent).Show();
                return;
            }

            new MainWindow().Show();
        }
    }
}
