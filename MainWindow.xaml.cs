using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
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
        private readonly string _mirrorHost, _mojangMeta, _mojangPistonMeta, _mojangPistonData, _mojangLibs, _mojangAssets, _fabricMaven;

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

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri == null) return await base.SendAsync(request, cancellationToken);

            string originalUrl = request.RequestUri.ToString();
            string mirrorUrl = originalUrl;

            if (mirrorUrl.StartsWith(_mojangMeta)) mirrorUrl = mirrorUrl.Replace(_mojangMeta, _mirrorHost);
            else if (mirrorUrl.StartsWith(_mojangPistonMeta)) mirrorUrl = mirrorUrl.Replace(_mojangPistonMeta, _mirrorHost);
            else if (mirrorUrl.StartsWith(_mojangPistonData)) mirrorUrl = mirrorUrl.Replace(_mojangPistonData, _mirrorHost);
            else if (mirrorUrl.StartsWith(_mojangLibs)) mirrorUrl = mirrorUrl.Replace(_mojangLibs, $"{_mirrorHost}/maven");
            else if (mirrorUrl.StartsWith(_mojangAssets)) mirrorUrl = mirrorUrl.Replace(_mojangAssets, $"{_mirrorHost}/assets");
            else if (mirrorUrl.StartsWith(_fabricMaven)) mirrorUrl = mirrorUrl.Replace(_fabricMaven, $"{_mirrorHost}/maven");

            try
            {
                request.RequestUri = new Uri(mirrorUrl);
                var response = await base.SendAsync(request, cancellationToken);
                if (response.IsSuccessStatusCode) return response;
            }
            catch { }

            request.RequestUri = new Uri(originalUrl);
            return await base.SendAsync(request, cancellationToken);
        }
    }

    public partial class MainWindow : Window
    {
        private readonly string _gameDir, _modsDir, _packsDir, _shadersDir, _settingsFile;
        private readonly MinecraftPath _mcPath;
        private readonly MinecraftLauncher _launcher;
        private readonly HttpClient _mirrorClient;
        private List<string> _allFilteredVersions = new();
        private string? _latestUpdateDownloadUrl, _savedVersion;

        public MainWindow()
        {
            InitializeComponent();

            _gameDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".nlauncher");
            _modsDir = Path.Combine(_gameDir, "mods");
            _packsDir = Path.Combine(_gameDir, "resourcepacks");
            _shadersDir = Path.Combine(_gameDir, "shaderpacks");
            _settingsFile = Path.Combine(_gameDir, "settings.json");

            Directory.CreateDirectory(_gameDir);
            Directory.CreateDirectory(_modsDir);
            Directory.CreateDirectory(_packsDir);
            Directory.CreateDirectory(_shadersDir);

            _mcPath = new MinecraftPath(_gameDir);
            _mirrorClient = new HttpClient(new MirrorHttpHandler()) { Timeout = TimeSpan.FromSeconds(45) };

            var parameters = MinecraftLauncherParameters.CreateDefault(_mcPath);
            parameters.HttpClient = _mirrorClient;
            _launcher = new MinecraftLauncher(parameters);

            _launcher.FileProgressChanged += (_, args) =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (args.TotalTasks > 0)
                    {
                        DownloadProgress.Value = (double)args.ProgressedTasks / args.TotalTasks * 100;
                        StatusText.Text = $"Загрузка: {args.ProgressedTasks} / {args.TotalTasks} ({args.Name})";
                    }
                });
            };

            LoadSettings();
            RefreshContentList();
            _ = LoadVersionsAsync();
            _ = CheckForUpdatesAsync();
        }

        private bool IsVersionInstalled(string rawVersion) =>
            File.Exists(Path.Combine(_mcPath.Versions, rawVersion, $"{rawVersion}.jar"));

        private string GetSelectedRawVersion()
        {
            if (VersionCombo.SelectedItem is not string item) return "";
            return item.StartsWith("✓ ") ? item.Substring(2).Trim() : item.Trim();
        }

        private void ApplyVersionFilter()
        {
            bool onlyInstalled = OnlyInstalledCheck.IsChecked == true;
            var displayList = new List<string>();

            foreach (var v in _allFilteredVersions)
            {
                bool installed = IsVersionInstalled(v);
                if (onlyInstalled && !installed) continue;
                displayList.Add(installed ? $"✓ {v}" : v);
            }

            VersionCombo.ItemsSource = displayList;
            if (displayList.Count > 0)
            {
                int idx = !string.IsNullOrEmpty(_savedVersion)
                    ? displayList.FindIndex(x => x == _savedVersion || x == $"✓ {_savedVersion}")
                    : 0;
                VersionCombo.SelectedIndex = idx >= 0 ? idx : 0;
            }
        }

        private async Task LoadVersionsAsync()
        {
            try
            {
                StatusText.Text = "Загрузка списка версий (1.20.x — 26.x)...";
                PlayButton.IsEnabled = false;

                var versions = await _launcher.GetAllVersionsAsync();
                _allFilteredVersions.Clear();

                foreach (var v in versions)
                {
                    if (v.Name.Contains("fabric", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Regex.IsMatch(v.Name, @"^1\.(2[0-9]|[3-9]\d)(\.\d+)?$") ||
                        Regex.IsMatch(v.Name, @"^26\.\d+(\.\d+)?$") ||
                        Regex.IsMatch(v.Name, @"^(2[3-9])w\d+[a-z]$"))
                    {
                        _allFilteredVersions.Add(v.Name);
                    }
                }

                ApplyVersionFilter();
                StatusText.Text = _allFilteredVersions.Count > 0 ? "Готов к запуску" : "Версии не найдены";
            }
            catch
            {
                if (Directory.Exists(_mcPath.Versions))
                {
                    _allFilteredVersions = Directory.GetDirectories(_mcPath.Versions)
                        .Select(Path.GetFileName)
                        .Where(n => n != null && !n.Contains("fabric", StringComparison.OrdinalIgnoreCase))
                        .ToList()!;
                    ApplyVersionFilter();
                }
                StatusText.Text = "Офлайн-режим (локальные версии)";
            }
            finally { PlayButton.IsEnabled = true; }
        }
        private async Task CheckForUpdatesAsync()
        {
            try
            {
                string apiUrl = Encoding.UTF8.GetString(
                    Convert.FromBase64String("aHR0cHM6Ly9hcGkuZ2l0aHViLmNvbS9yZXBvcy9BcnMzbkJhci9OTGF1bmNoZXIvcmVsZWFzZXMvbGF0ZXN0"));

                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("NLauncher-Updater");

                string json = await http.GetStringAsync(apiUrl);
                using var doc = JsonDocument.Parse(json);

                string tagName = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                if (Version.TryParse(tagName.TrimStart('v', 'V'), out var remoteVer))
                {
                    var currentVer = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(2, 0, 0);
                    if (remoteVer > new Version(currentVer.Major, currentVer.Minor, currentVer.Build))
                    {
                        foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
                        {
                            string name = asset.GetProperty("name").GetString() ?? "";
                            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                _latestUpdateDownloadUrl = asset.GetProperty("browser_download_url").GetString();
                                UpdateText.Text = $"Доступно обновление NLauncher {tagName}!";
                                UpdateBanner.Visibility = Visibility.Visible;
                                break;
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private async void UpdateNowBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_latestUpdateDownloadUrl)) return;
            UpdateNowBtn.IsEnabled = false;
            UpdateText.Text = "Скачивание обновления...";

            try
            {
                string tempSetup = Path.Combine(Path.GetTempPath(), "NLauncherSetup_Update.exe");
                using var http = new HttpClient();
                byte[] data = await http.GetByteArrayAsync(_latestUpdateDownloadUrl);
                await File.WriteAllBytesAsync(tempSetup, data);

                Process.Start(new ProcessStartInfo { FileName = tempSetup, Arguments = "--silent", UseShellExecute = true });
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка обновления: {ex.Message}", "NLauncher", MessageBoxButton.OK, MessageBoxImage.Warning);
                UpdateNowBtn.IsEnabled = true;
            }
        }

        private async void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            string username = UsernameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(username)) { MessageBox.Show("Введи никнейм!"); return; }

            string selectedVersion = GetSelectedRawVersion();
            if (string.IsNullOrWhiteSpace(selectedVersion)) { MessageBox.Show("Выбери версию игры!"); return; }

            SaveSettings();
            PlayButton.IsEnabled = false;
            DownloadProgress.Value = 0;
            ConsoleBox.Clear();

            try
            {
                StatusText.Text = $"Проверка манифеста {selectedVersion}...";
                await PreloadVanillaJsonAsync(selectedVersion);

                string versionToLaunch = selectedVersion;
                if (FabricCheck.IsChecked == true)
                {
                    StatusText.Text = $"Проверка Fabric для {selectedVersion}...";
                    versionToLaunch = await InstallFabricProfileAsync(selectedVersion);
                }

                StatusText.Text = $"Подготовка файлов и Java для {versionToLaunch}...";
                await _launcher.InstallAsync(versionToLaunch);

                ApplyVersionFilter();
                StatusText.Text = "Запуск Minecraft...";
                DownloadProgress.Value = 100;

                string serverIp = ServerIpBox.Text.Trim();
                var launchOption = new MLaunchOption
                {
                    MaximumRamMb = (int)RamSlider.Value,
                    Session = MSession.CreateOfflineSession(username),
                    ServerIp = string.IsNullOrWhiteSpace(serverIp) ? null : serverIp
                };

                var process = await _launcher.BuildProcessAsync(versionToLaunch, launchOption);
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;
                process.StartInfo.UseShellExecute = false;

                process.OutputDataReceived += (_, args) => AppendLog(args.Data);
                process.ErrorDataReceived += (_, args) => AppendLog(args.Data);

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                StatusText.Text = $"Игра запущена ({versionToLaunch})";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Ошибка при запуске";
                string details = ex.InnerException != null ? $"\nДетали: {ex.InnerException.Message}" : "";
                MessageBox.Show($"Не удалось запустить игру:\n{ex.Message}{details}", "Ошибка NLauncher", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { PlayButton.IsEnabled = true; }
        }

        private void AppendLog(string? line)
        {
            if (string.IsNullOrEmpty(line)) return;
            Dispatcher.Invoke(() => { ConsoleBox.AppendText(line + Environment.NewLine); ConsoleBox.ScrollToEnd(); });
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
                    string versionJson = await _mirrorClient.GetStringAsync(item.GetProperty("url").GetString()!);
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

            try { loadersJson = await http.GetStringAsync($"{mirrorMeta}{mcVersion}"); }
            catch { activeBaseUrl = officialMeta; loadersJson = await http.GetStringAsync($"{officialMeta}{mcVersion}"); }

            using var doc = JsonDocument.Parse(loadersJson);
            if (doc.RootElement.GetArrayLength() == 0)
                throw new Exception($"Fabric пока не поддерживает версию {mcVersion}");

            string loaderVersion = doc.RootElement[0].GetProperty("loader").GetProperty("version").GetString()!;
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
        private string GetActiveContentDir() =>
            TabPacks?.IsChecked == true ? _packsDir : (TabShaders?.IsChecked == true ? _shadersDir : _modsDir);

        private void RefreshContentList()
        {
            string dir = GetActiveContentDir();
            if (!Directory.Exists(dir) || ContentList == null) return;
            ContentList.ItemsSource = Directory.GetFiles(dir)
                .Select(Path.GetFileName)
                .Where(n => n != null && (n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        private void AddContent_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "Выбери файлы (.jar или .zip)", Filter = "Моды и паки (*.jar;*.zip)|*.jar;*.zip", Multiselect = true };
            if (dialog.ShowDialog() == true)
            {
                string targetDir = GetActiveContentDir();
                foreach (string file in dialog.FileNames)
                    File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
                RefreshContentList();
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string targetDir = GetActiveContentDir();
                foreach (string file in (string[])e.Data.GetData(DataFormats.FileDrop))
                    if (file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
                RefreshContentList();
            }
        }

        private void RemoveContent_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string fileName)
            {
                string fullPath = Path.Combine(GetActiveContentDir(), fileName);
                if (File.Exists(fullPath)) { File.Delete(fullPath); RefreshContentList(); }
            }
        }

        private void OpenContentFolder_Click(object sender, RoutedEventArgs e) =>
            Process.Start(new ProcessStartInfo { FileName = GetActiveContentDir(), UseShellExecute = true });

        private void TabChanged(object sender, RoutedEventArgs e) => RefreshContentList();
        private void FilterVersions_Changed(object sender, RoutedEventArgs e) => ApplyVersionFilter();
        private void VersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => _savedVersion = GetSelectedRawVersion();

        private void ToggleConsole_Click(object sender, RoutedEventArgs e)
        {
            bool showConsole = ConsolePanel.Visibility != Visibility.Visible;
            ConsolePanel.Visibility = showConsole ? Visibility.Visible : Visibility.Collapsed;
            FilesPanel.Visibility = showConsole ? Visibility.Collapsed : Visibility.Visible;
            ConsoleBtn.Content = showConsole ? "📦 Файлы" : "📋 Логи";
        }

        private void SaveSettings()
        {
            try
            {
                File.WriteAllText(_settingsFile, JsonSerializer.Serialize(new LauncherSettings
                {
                    Username = UsernameBox.Text.Trim(),
                    ServerIp = ServerIpBox.Text.Trim(),
                    SelectedVersion = GetSelectedRawVersion(),
                    RamMb = (int)RamSlider.Value,
                    UseFabric = FabricCheck.IsChecked == true
                }));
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
                        if (!string.IsNullOrWhiteSpace(data.Username)) UsernameBox.Text = data.Username;
                        if (!string.IsNullOrWhiteSpace(data.ServerIp)) ServerIpBox.Text = data.ServerIp;
                        _savedVersion = data.SelectedVersion;
                        if (data.RamMb >= 2048 && data.RamMb <= 16384) RamSlider.Value = data.RamMb;
                        FabricCheck.IsChecked = data.UseFabric;
                    }
                }
            }
            catch { }
        }

        private void RamSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (RamLabel != null) RamLabel.Text = $"{(int)e.NewValue} МБ";
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }

    public class LauncherSettings
    {
        public string Username { get; set; } = "Player";
        public string ServerIp { get; set; } = "";
        public string SelectedVersion { get; set; } = "";
        public int RamMb { get; set; } = 4096;
        public bool UseFabric { get; set; } = true;
    }
}
