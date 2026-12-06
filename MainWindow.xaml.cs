using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.ProcessBuilder;
using Microsoft.Win32;

namespace NLauncher
{
    public partial class MainWindow : Window
    {
        private readonly string _gameDir;
        private readonly string _modsDir;
        private readonly string _settingsFile;
        private readonly MinecraftPath _mcPath;
        private readonly MinecraftLauncher _launcher;

        public MainWindow()
        {
            InitializeComponent();

            // Изолированная папка в профиле пользователя (работает без прав админа)
            _gameDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                ".nlauncher");
            _modsDir = Path.Combine(_gameDir, "mods");
            _settingsFile = Path.Combine(_gameDir, "settings.json");

            Directory.CreateDirectory(_gameDir);
            Directory.CreateDirectory(_modsDir);

            _mcPath = new MinecraftPath(_gameDir);
            _launcher = new MinecraftLauncher(_mcPath);

            // Подписка на прогресс скачивания файлов и Java
            _launcher.FileProgressChanged += (sender, args) =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (args.TotalTasks > 0)
                    {
                        double percent = (double)args.ProgressedTasks / args.TotalTasks * 100;
                        DownloadProgress.Value = percent;
                        StatusText.Text = $"Загрузка файлов: {args.ProgressedTasks} / {args.TotalTasks} ({args.Name})";
                    }
                });
            };

            LoadSettings();
            RefreshModsList();
            _ = LoadVersionsAsync();
        }

        // Загрузка списка версий от 1.20.x до 26.x
        private async Task LoadVersionsAsync()
        {
            try
            {
                StatusText.Text = "Получение списка версий (1.20.x — 26.x)...";
                PlayButton.IsEnabled = false;

                var versions = await _launcher.GetAllVersionsAsync();
                var filtered = new List<string>();

                foreach (var v in versions)
                {
                    if (v.Name.Contains("fabric", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // Релизы 1.20.x, 1.21.x и новые ветки 26.x
                    if (Regex.IsMatch(v.Name, @"^1\.(2[0-9]|[3-9]\d)(\.\d+)?$") ||
                        Regex.IsMatch(v.Name, @"^26\.\d+(\.\d+)?$"))
                    {
                        filtered.Add(v.Name);
                    }
                    // Снапшоты 23w.., 24w.., 25w.., 26w..
                    else if (Regex.IsMatch(v.Name, @"^(2[3-9])w\d+[a-z]$"))
                    {
                        filtered.Add(v.Name);
                    }
                }

                VersionCombo.ItemsSource = filtered;
                if (filtered.Count > 0)
                {
                    VersionCombo.SelectedIndex = 0;
                    StatusText.Text = "Готов к запуску";
                }
                else
                {
                    StatusText.Text = "Не удалось найти подходящие версии";
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = "Ошибка сети при загрузке версий";
                MessageBox.Show($"Ошибка получения версий: {ex.Message}", "NLauncher", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                PlayButton.IsEnabled = true;
            }
        }
        // Главная кнопка ИГРАТЬ: установка Fabric (если включен), докачка файлов и запуск
        private async void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            string username = UsernameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(username))
            {
                MessageBox.Show("Введи никнейм игрока!", "NLauncher", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (VersionCombo.SelectedItem is not string selectedVersion)
            {
                MessageBox.Show("Выбери версию игры!", "NLauncher", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SaveSettings();
            PlayButton.IsEnabled = false;
            DownloadProgress.Value = 0;

            try
            {
                string versionToLaunch = selectedVersion;

                // Если стоит галочка Fabric — скачиваем официальный профиль загрузчика для выбранной версии
                if (FabricCheck.IsChecked == true)
                {
                    StatusText.Text = $"Проверка и установка Fabric для {selectedVersion}...";
                    versionToLaunch = await InstallFabricProfileAsync(selectedVersion);
                }

                StatusText.Text = $"Подготовка файлов и Java для {versionToLaunch}...";
                await _launcher.InstallAsync(versionToLaunch);

                StatusText.Text = "Запуск Minecraft...";
                DownloadProgress.Value = 100;

                var launchOption = new MLaunchOption
                {
                    MaximumRamMb = (int)RamSlider.Value,
                    Session = MSession.CreateOfflineSession(username),
                    ServerIp = null
                };

                var process = await _launcher.BuildProcessAsync(versionToLaunch, launchOption);
                process.Start();

                StatusText.Text = $"Игра запущена ({versionToLaunch})";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Ошибка при запуске";
                MessageBox.Show($"Не удалось запустить игру:\n{ex.Message}", "Ошибка NLauncher", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                PlayButton.IsEnabled = true;
            }
        }

        // Скачивание профиля Fabric через официальный Meta API (без сторонних пакетов)
        private async Task<string> InstallFabricProfileAsync(string mcVersion)
        {
            string baseUrl = Encoding.UTF8.GetString(
                Convert.FromBase64String("aHR0cHM6Ly9tZXRhLmZhYnJpY21jLm5ldC92Mi92ZXJzaW9ucy9sb2FkZXIv"));

            using var http = new HttpClient();
            
            string loadersJson = await http.GetStringAsync($"{baseUrl}{mcVersion}");
            using var doc = JsonDocument.Parse(loadersJson);
            
            if (doc.RootElement.GetArrayLength() == 0)
                throw new Exception($"Fabric пока не поддерживает версию {mcVersion}");

            string loaderVersion = doc.RootElement[0]
                .GetProperty("loader")
                .GetProperty("version")
                .GetString()!;

            string profileName = $"fabric-loader-{loaderVersion}-{mcVersion}";
            string versionFolder = Path.Combine(_mcPath.Versions, profileName);
            string jsonPath = Path.Combine(versionFolder, $"{profileName}.json");

            if (!File.Exists(jsonPath))
            {
                Directory.CreateDirectory(versionFolder);
                string profileJson = await http.GetStringAsync($"{baseUrl}{mcVersion}/{loaderVersion}/profile/json");
                await File.WriteAllTextAsync(jsonPath, profileJson);
            }

            return profileName;
        }

        // Добавление .jar модов через проводник
        private void AddMod_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Выбери моды для Minecraft",
                Filter = "Файлы модов (*.jar)|*.jar",
                Multiselect = true
            };

            if (dialog.ShowDialog() == true)
            {
                foreach (string file in dialog.FileNames)
                {
                    string destFile = Path.Combine(_modsDir, Path.GetFileName(file));
                    File.Copy(file, destFile, overwrite: true);
                }
                RefreshModsList();
            }
        }

        // Удаление конкретного мода по нажатию крестика
        private void RemoveMod_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string fileName)
            {
                string fullPath = Path.Combine(_modsDir, fileName);
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                    RefreshModsList();
                }
            }
        }

        // Открытие папки mods в Проводнике
        private void OpenModsFolder_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _modsDir,
                UseShellExecute = true
            });
        }

        // Обновление списка модов в окне лаунчера
        private void RefreshModsList()
        {
            if (!Directory.Exists(_modsDir)) return;

            var mods = Directory.GetFiles(_modsDir, "*.jar")
                                .Select(Path.GetFileName)
                                .Where(name => name != null)
                                .ToList();
            ModsList.ItemsSource = mods;
        }

        // Сохранение ника и ОЗУ
        private void SaveSettings()
        {
            try
            {
                var data = new LauncherSettings
                {
                    Username = UsernameBox.Text.Trim(),
                    RamMb = (int)RamSlider.Value,
                    UseFabric = FabricCheck.IsChecked == true
                };
                File.WriteAllText(_settingsFile, JsonSerializer.Serialize(data));
            }
            catch { }
        }

        // Загрузка сохраненных настроек
        private void LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsFile))
                {
                    var data = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(_settingsFile));
                    if (data != null)
                    {
                        if (!string.IsNullOrWhiteSpace(data.Username))
                            UsernameBox.Text = data.Username;
                        if (data.RamMb >= 2048 && data.RamMb <= 16384)
                            RamSlider.Value = data.RamMb;
                        FabricCheck.IsChecked = data.UseFabric;
                    }
                }
            }
            catch { }
        }

        // Управление окном без рамки и слайдером ОЗУ
        private void RamSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (RamLabel != null)
                RamLabel.Text = $"{(int)e.NewValue} МБ";
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }

    public class LauncherSettings
    {
        public string Username { get; set; } = "Player";
        public int RamMb { get; set; } = 4096;
        public bool UseFabric { get; set; } = true;
    }
}
