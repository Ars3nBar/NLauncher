using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace NLauncher
{
    public partial class InstallerWindow : Window
    {
        private readonly bool _isUninstall;
        private readonly bool _isSilent;

        public InstallerWindow(bool isUninstall = false, bool isSilent = false)
        {
            InitializeComponent();
            _isUninstall = isUninstall;
            _isSilent = isSilent;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            TxtInstallPath.Text = Path.Combine(localAppData, "Programs", "NLauncher");

            if (_isUninstall)
            {
                BtnInstall.Content = "Удалить";
                TxtInstallStatus.Text = "Готов к удалению NLauncher";
                ChkCreateShortcut.Visibility = Visibility.Collapsed;
                ChkLaunchAfter.Visibility = Visibility.Collapsed;
            }

            if (_isSilent)
            {
                Loaded += async (_, _) => await RunInstallOrUninstallAsync();
            }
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
            await RunInstallOrUninstallAsync();
        }

        private async Task RunInstallOrUninstallAsync()
        {
            BtnInstall.IsEnabled = false;
            BtnBrowse.IsEnabled = false;

            try
            {
                string targetDir = TxtInstallPath.Text;

                if (_isUninstall)
                {
                    TxtInstallStatus.Text = "Удаление файлов лаунчера...";
                    ProgressInstall.Value = 50;

                    string desktopShortcut = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        "NLauncher.lnk");
                    if (File.Exists(desktopShortcut)) File.Delete(desktopShortcut);

                    if (Directory.Exists(targetDir))
                    {
                        await Task.Run(() =>
                        {
                            foreach (var file in Directory.GetFiles(targetDir))
                            {
                                try { File.Delete(file); } catch { }
                            }
                        });
                    }

                    ProgressInstall.Value = 100;
                    TxtInstallStatus.Text = "Удаление завершено!";
                    await Task.Delay(500);
                    Close();
                    return;
                }

                Directory.CreateDirectory(targetDir);

                TxtInstallStatus.Text = "Копирование файлов лаунчера...";
                ProgressInstall.Value = 35;

                string currentExe = Environment.ProcessPath ?? "";
                string targetExe = Path.Combine(targetDir, "NLauncher.exe");

                if (!string.IsNullOrEmpty(currentExe) && !string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(targetExe), StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Run(() => File.Copy(currentExe, targetExe, true));
                }

                ProgressInstall.Value = 75;

                if (ChkCreateShortcut.IsChecked == true && !_isSilent)
                {
                    TxtInstallStatus.Text = "Создание ярлыка...";
                    CreateDesktopShortcut(targetExe);
                }

                ProgressInstall.Value = 100;
                TxtInstallStatus.Text = "Установка завершена!";
                await Task.Delay(500);

                if ((ChkLaunchAfter.IsChecked == true || _isSilent) && File.Exists(targetExe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = targetExe,
                        WorkingDirectory = targetDir,
                        UseShellExecute = true
                    });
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
