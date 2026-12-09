using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace NLauncher
{
    public partial class Installer : Window
    {
        public Installer()

        {
            InitializeComponent();
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            TxtInstallPath.Text = Path.Combine(localAppData, "NLauncher");
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Выберите папку для установки NLauncher",
                InitialDirectory = TxtInstallPath.Text
            };

            if (dialog.ShowDialog() == true)
            {
                TxtInstallPath.Text = Path.Combine(dialog.FolderName, "NLauncher");
            }
        }

        private async void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            BtnInstall.IsEnabled = false;
            BtnBrowse.IsEnabled = false;

            try
            {
                string targetDir = TxtInstallPath.Text;
                Directory.CreateDirectory(targetDir);

                TxtInstallStatus.Text = "Копирование файлов лаунчера...";
                ProgressInstall.Value = 35;

                string currentExe = Process.GetCurrentProcess().MainModule?.FileName ?? "";
                string targetExe = Path.Combine(targetDir, "NLauncher.exe");

                if (!string.IsNullOrEmpty(currentExe) && !string.Equals(currentExe, targetExe, StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Run(() => File.Copy(currentExe, targetExe, true));
                }

                ProgressInstall.Value = 75;

                if (ChkCreateShortcut.IsChecked == true)
                {
                    TxtInstallStatus.Text = "Создание ярлыка...";
                    CreateDesktopShortcut(targetExe);
                }

                ProgressInstall.Value = 100;
                TxtInstallStatus.Text = "Установка завершена!";
                await Task.Delay(500);

                if (ChkLaunchAfter.IsChecked == true && File.Exists(targetExe))
                {
                    Process.Start(new ProcessStartInfo { FileName = targetExe, UseShellExecute = true });
                }

                Close();
            }
            catch (Exception ex)
            {
                TxtInstallStatus.Text = $"Ошибка: {ex.Message}";
                BtnInstall.IsEnabled = true;
                BtnBrowse.IsEnabled = true;
            }
        }

        private static void CreateDesktopShortcut(string targetExe)
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string shortcutPath = Path.Combine(desktop, "NLauncher.lnk");
                string psCommand = $"$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{shortcutPath}'); $s.TargetPath = '{targetExe}'; $s.WorkingDirectory = '{Path.GetDirectoryName(targetExe)}'; $s.Save()";

                Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{psCommand}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                })?.WaitForExit();
            }
            catch { }
        }
    }
}
