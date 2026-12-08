using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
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
        private readonly string _installDir;
        private readonly string _targetExe;
        private const string UninstallRegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NLauncher";

        public InstallerWindow(bool isUninstall = false, bool isSilent = false)
        {
            InitializeComponent();
            _isUninstall = isUninstall;
            _isSilent = isSilent;

            _installDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "NLauncher");
            _targetExe = Path.Combine(_installDir, "NLauncher.exe");
            InstallPathText.Text = _installDir;

            if (_isUninstall)
            {
                HeaderTitle.Text = "Удаление NLauncher";
                MainHeading.Text = "Удалить NLauncher с компьютера?";
                SubDescription.Text = "Программа и её ярлыки будут удалены из системы без прав администратора.";
                DesktopShortcutCheck.Visibility = Visibility.Collapsed;
                RemoveGameDataCheck.Visibility = Visibility.Visible;
                ActionBtn.Content = "УДАЛИТЬ";
                StatusLabel.Text = "Ожидание подтверждения";
            }

            if (_isSilent)
            {
                Loaded += async (_, _) => await RunInstallAsync(launchAfter: true);
            }
        }

        private async void ActionBtn_Click(object sender, RoutedEventArgs e)
        {
            ActionBtn.IsEnabled = false;
            if (_isUninstall)
                await RunUninstallAsync();
            else
                await RunInstallAsync(launchAfter: true);
        }

        private async Task RunInstallAsync(bool launchAfter)
        {
            try
            {
                StatusLabel.Text = "Подготовка файлов...";
                InstallProgress.Value = 20;
                await Task.Delay(250);

                foreach (var proc in Process.GetProcessesByName("NLauncher"))
                {
                    if (proc.Id != Environment.ProcessId)
                    {
                        try { proc.Kill(); proc.WaitForExit(3000); } catch { }
                    }
                }

                Directory.CreateDirectory(_installDir);
                string currentExe = Environment.ProcessPath!;

                StatusLabel.Text = "Копирование NLauncher.exe...";
                InstallProgress.Value = 50;
                await Task.Run(() => File.Copy(currentExe, _targetExe, overwrite: true));

                StatusLabel.Text = "Создание ярлыков...";
                InstallProgress.Value = 75;
                string startMenuDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NLauncher");
                Directory.CreateDirectory(startMenuDir);
                CreateShortcut(Path.Combine(startMenuDir, "NLauncher.lnk"), _targetExe, "", "NLauncher Minecraft");
                CreateShortcut(Path.Combine(startMenuDir, "Удалить NLauncher.lnk"), _targetExe, "--uninstall", "Удалить NLauncher");

                if (DesktopShortcutCheck.IsChecked == true)
                {
                    string desktopLnk = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NLauncher.lnk");
                    CreateShortcut(desktopLnk, _targetExe, "", "NLauncher Minecraft");
                }

                StatusLabel.Text = "Регистрация в Windows...";
                InstallProgress.Value = 90;
                RegisterUninstaller();

                InstallProgress.Value = 100;
                StatusLabel.Text = "Установка завершена!";
                await Task.Delay(400);

                if (launchAfter)
                {
                    Process.Start(new ProcessStartInfo { FileName = _targetExe, UseShellExecute = true });
                }
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка установки: {ex.Message}", "NLauncher", MessageBoxButton.OK, MessageBoxImage.Error);
                ActionBtn.IsEnabled = true;
            }
        }

        private async Task RunUninstallAsync()
        {
            try
            {
                StatusLabel.Text = "Удаление ярлыков и записей...";
                InstallProgress.Value = 35;

                string desktopLnk = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NLauncher.lnk");
                if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

                string startMenuDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NLauncher");
                if (Directory.Exists(startMenuDir)) Directory.Delete(startMenuDir, true);

                Registry.CurrentUser.DeleteSubKeyTree(UninstallRegKey, false);

                InstallProgress.Value = 70;
                if (RemoveGameDataCheck.IsChecked == true)
                {
                    StatusLabel.Text = "Удаление папки игры (.nlauncher)...";
                    string gameDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".nlauncher");
                    if (Directory.Exists(gameDir)) Directory.Delete(gameDir, true);
                }

                InstallProgress.Value = 100;
                StatusLabel.Text = "Готово! Завершение...";
                await Task.Delay(300);

                string cmdArgs = $"/C ping 127.0.0.1 -n 2 > nul & rmdir /S /Q \"{_installDir}\"";
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = cmdArgs,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true
                });

                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка удаления: {ex.Message}", "NLauncher", MessageBoxButton.OK, MessageBoxImage.Error);
                ActionBtn.IsEnabled = true;
            }
        }

        private void RegisterUninstaller()
        {
            using var key = Registry.CurrentUser.CreateSubKey(UninstallRegKey);
            key.SetValue("DisplayName", "NLauncher");
            key.SetValue("DisplayVersion", "2.0.0");
            key.SetValue("Publisher", "NLauncher");
            key.SetValue("InstallLocation", _installDir);
            key.SetValue("DisplayIcon", _targetExe);
            key.SetValue("UninstallString", $"\"{_targetExe}\" --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        private static void CreateShortcut(string shortcutPath, string targetPath, string args, string description)
        {
            var link = (IShellLink)new ShellLink();
            link.SetDescription(description);
            link.SetPath(targetPath);
            link.SetArguments(args);
            link.SetWorkingDirectory(Path.GetDirectoryName(targetPath)!);
            var file = (IPersistFile)link;
            file.Save(shortcutPath, false);
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }
        private void Close_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLink
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }
    }
}
