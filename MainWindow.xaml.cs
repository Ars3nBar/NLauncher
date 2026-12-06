using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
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
    public class MirrorHttpHandler : DelegatingHandler
    {
        private readonly string _mirrorHost;
        private readonly string _mojangMeta;
        private readonly string _mojangPistonMeta;
        private readonly string _mojangPistonData;
        private readonly string _mojangLibs;
        private readonly string _mojangAssets;
        private readonly string _fabricMaven;

        public MirrorHttpHandler() : base(new HttpClientHandler())
        {
            _mirrorHost = Dec("aHR0cHM6Ly9ibWNsYXBpMi5iYW5nYmFuZzkzLmNvbQ==");
            _mojangMeta = Dec("aHR0cHM6Ly9sYXVuY2hlcm1ldGEubW9qYW5nLmNvbQ==");
            _mojangPistonMeta = Dec("aHR0cHM6Ly9waXN0b24tbWV0YS5tb2phbmcuY29t");
            _mojangPistonData = Dec("aHR0cHM6Ly9waXN0b24tZGF0YS5tb2phbmcuY29t");
            _mojangLibs = Dec("aHR0cHM6Ly9saWJyYXJpZXMubWluZWNyYWZ0Lm5ldA==");
            _mojangAssets = Dec("aHR0cHM6Ly9yZXNvdXJjZXMuZG93bmxvYWQubWluZWNyYWZ0Lm5ldA==");
            _fabricMaven = Dec("aHR0cHM6Ly9tYXZlbi5mYWJyaWNtYy5uZXQ=");
        }

        private static string Dec(string b64) => Encoding.UTF8.GetString(Convert.FromBase64String(b64));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri != null)
            {
                string url = request.RequestUri.ToString();
                if (url.StartsWith(_mojangMeta))
                    url = url.Replace(_mojangMeta, _mirrorHost);
                else if (url.StartsWith(_mojangPistonMeta))
                    url = url.Replace(_mojangPistonMeta, _mirrorHost);
                else if (url.StartsWith(_mojangPistonData))
                    url = url.Replace(_mojangPistonData, _mirrorHost);
                else if (url.StartsWith(_mojangLibs))
                    url = url.Replace(_mojangLibs, $"{_mirrorHost}/maven");
                else if (url.StartsWith(_mojangAssets))
                    url = url.Replace(_mojangAssets, $"{_mirrorHost}/assets");
                else if (url.StartsWith(_fabricMaven))
                    url = url.Replace(_fabricMaven, $"{_mirrorHost}/maven");

                request.RequestUri = new Uri(url);
            }
            return base.SendAsync(request, cancellationToken);
        }
    }

    public partial class MainWindow : Window
    {
        private readonly string _gameDir;
        private readonly string _modsDir;
        private readonly string _settingsFile;
        private readonly MinecraftPath _mcPath;
        private readonly MinecraftLauncher _launcher;
        private readonly HttpClient _mirrorClient;

        public MainWindow()
        {
            InitializeComponent();

            _gameDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                ".nlauncher");
            _modsDir = Path.Combine(_gameDir, "mods");
            _settingsFile = Path.Combine(_gameDir, "settings.json");

            Directory.CreateDirectory(_gameDir);
            Directory.CreateDirectory(_modsDir);

            _mcPath = new MinecraftPath(_gameDir);

            _mirrorClient = new HttpClient(new MirrorHttpHandler())
            {
                Timeout = TimeSpan.FromSeconds(45)
            };

            var parameters = MinecraftLauncherParameters.CreateDefault(_mcPath);
            parameters.HttpClient = _mirrorClient;

            _launcher = new MinecraftLauncher(parameters);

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

                    if (Regex.IsMatch(v.Name, @"^1\.(2[0-9]|[3-9]\d)(\.\d+)?$") ||
                        Regex.IsMatch(v.Name, @"^26\.\d+(\.\d+)?$"))
                    {
                        filtered.Add(v.Name);
                    }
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
                StatusText.Text = $"Загрузка манифеста версии {selectedVersion}...";
                await PreloadVanillaJsonAsync(selectedVersion);

                string versionToLaunch = selectedVersion;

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

        private async Task PreloadVanillaJsonAsync(string mcVersion)
        {
            string versionFolder = Path.Combine(_mcPath.Versions, mcVersion);
            string jsonPath = Path.Combine(versionFolder, $"{mcVersion}.json");
            if (File.Exists(jsonPath)) return;

            string manifestUrl = Encoding.UTF8.GetString(
                Convert.FromBase64String("aHR0cHM6Ly9sYXVuY2hlcm1ldGEubW9qYW5nLmNvbS9tYy9nYW1lL3ZlcnNpb25fbWFuaWZlc3RfdjIuanNvbg=="));

            string manifestJson = await _mirrorClient.GetStringAsync(manifestUrl);
            using var doc = JsonDocument.Parse(manifestJson);

            foreach (var item in doc.RootElement.GetProperty("versions").EnumerateArray())
            {
                if (item.GetProperty("id").GetString() == mcVersion)
                {
                    string versionUrl = item.GetProperty("url").GetString()!;
                    string versionJson = await _mirrorClient.GetStringAsync(versionUrl);
                    Directory.CreateDirectory(versionFolder);
                    await File.WriteAllTextAsync(jsonPath, versionJson);
                    break;
                }
            }
        }

        private async Task<string> InstallFabricProfileAsync(string mcVersion)
        {
            string mirrorMeta = Encoding.UTF8.GetString(
                Convert.FromBase64String("aHR0cHM6Ly9ibWNsYXBpMi5iYW5nYmFuZzkzLmNvbS9mYWJyaWMtbWV0YS92Mi92ZXJzaW9ucy9sb2FkZXIv"));
            string officialMeta = Encoding.UTF8.GetString(
                Convert.FromBase64String("aHR0cHM6Ly9tZXRhLmZhYnJpY21jLm5ldC92Mi92ZXJzaW9ucy9sb2FkZXIv"));

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            string activeBaseUrl = mirrorMeta;
            string loadersJson;

            try
            {
                loadersJson = await http.GetStringAsync($"{mirrorMeta}{mcVersion}");
            }
            catch
            {
                activeBaseUrl = officialMeta;
                loadersJson = await http.GetStringAsync($"{officialMeta}{mcVersion}");
            }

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
                string profileJson = await http.GetStringAsync($"{activeBaseUrl}{mcVersion}/{loaderVersion}/profile/json");
                await File.WriteAllTextAsync(jsonPath, profileJson);
            }

            return profileName;
        }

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

        private void OpenModsFolder_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _modsDir,
                UseShellExecute = true
            });
        }

        private void RefreshModsList()
        {
            if (!Directory.Exists(_modsDir)) return;

            var mods = Directory.GetFiles(_modsDir, "*.jar")
                                .Select(Path.GetFileName)
                                .Where(name => name != null)
                                .ToList();
            ModsList.ItemsSource = mods;
        }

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
