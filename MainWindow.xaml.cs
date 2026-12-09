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
using System.Windows.Media;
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

    public class ContentFileItem
    {
        public string FullPath { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public bool IsEnabled { get; set; }
        public Brush TextColor => IsEnabled ? Brushes.White : new SolidColorBrush(Color.FromRgb(139, 148, 158));
    }

    public class ModpackProfile
    {
        public string Name { get; set; } = "Default";
        public string Version { get; set; } = "";
        public bool UseFabric { get; set; } = true;
    }

    public partial class MainWindow : Window
    {
        private readonly string _baseDir, _instancesDir, _settingsFile;
        private readonly MinecraftPath _sharedMcPath;
        private readonly MinecraftLauncher _launcher;
        private readonly HttpClient _mirrorClient;
        private readonly ModrinthService _modrinth = new();

        private List<string> _allFilteredVersions = new();
        private string? _latestUpdateDownloadUrl;
        private string _currentPackName = "Default";
        private bool _isLoadingPack = false;

        public MainWindow()
        {
            InitializeComponent();

            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            if (ver != null)
                AppVersionBadge.Text = $"v{ver.Major}.{ver.Minor}.{ver.Build} • 1.20.x — 26.x";

            _baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".nlauncher");
            _instancesDir = Path.Combine(_baseDir, "instances");
            _settingsFile = Path.Combine(_baseDir, "settings.json");

            Directory.CreateDirectory(_baseDir);
            Directory.CreateDirectory(_instancesDir);

            _sharedMcPath = new MinecraftPath(_baseDir);
            _mirrorClient = new HttpClient(new MirrorHttpHandler()) { Timeout = TimeSpan.FromSeconds(45) };

            var parameters = MinecraftLauncherParameters.CreateDefault(_sharedMcPath);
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

            EnsureDefaultPack();
            LoadSettings();
            RefreshPacksList();
            RefreshContentList();
            _ = LoadVersionsAsync();
            _ = CheckForUpdatesAsync();
        }

        // --- Управление сборками (модпаками) ---

        private string GetPackDir(string packName) => Path.Combine(_instancesDir, packName);
        private string GetCurrentPackDir() => GetPackDir(_currentPackName);

        private void EnsureDefaultPack()
        {
            string defDir = GetPackDir("Default");
            Directory.CreateDirectory(Path.Combine(defDir, "mods"));
            Directory.CreateDirectory(Path.Combine(defDir, "resourcepacks"));
            Directory.CreateDirectory(Path.Combine(defDir, "shaderpacks"));

            MigrateLegacyFolder(Path.Combine(_baseDir, "mods"), Path.Combine(defDir, "mods"));
            MigrateLegacyFolder(Path.Combine(_baseDir, "resourcepacks"), Path.Combine(defDir, "resourcepacks"));
            MigrateLegacyFolder(Path.Combine(_baseDir, "shaderpacks"), Path.Combine(defDir, "shaderpacks"));
        }

        private static void MigrateLegacyFolder(string oldDir, string newDir)
        {
            if (!Directory.Exists(oldDir)) return;
            foreach (var file in Directory.GetFiles(oldDir))
            {
                string dest = Path.Combine(newDir, Path.GetFileName(file));
                if (!File.Exists(dest)) File.Move(file, dest);
            }
        }

        private void RefreshPacksList()
        {
            _isLoadingPack = true;
            var packs = Directory.GetDirectories(_instancesDir)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToList()!;

            if (!packs.Contains("Default"))
            {
                EnsureDefaultPack();
                packs.Insert(0, "Default");
            }

            PackCombo.ItemsSource = packs;
            PackCombo.SelectedItem = packs.Contains(_currentPackName) ? _currentPackName : "Default";
            _currentPackName = PackCombo.SelectedItem?.ToString() ?? "Default";
            _isLoadingPack = false;
            LoadPackConfig(_currentPackName);
        }

        private void LoadPackConfig(string packName)
        {
            _isLoadingPack = true;
            string dir = GetPackDir(packName);
            Directory.CreateDirectory(Path.Combine(dir, "mods"));
            Directory.CreateDirectory(Path.Combine(dir, "resourcepacks"));
            Directory.CreateDirectory(Path.Combine(dir, "shaderpacks"));

            string cfgPath = Path.Combine(dir, "pack.json");
            if (File.Exists(cfgPath))
            {
                try
                {
                    var cfg = JsonSerializer.Deserialize<ModpackProfile>(File.ReadAllText(cfgPath));
                    if (cfg != null)
                    {
                        FabricCheck.IsChecked = cfg.UseFabric;
                        if (!string.IsNullOrWhiteSpace(cfg.Version) && _allFilteredVersions.Count > 0)
                            SelectVersionInCombo(cfg.Version);
                    }
                }
                catch { }
            }
            _isLoadingPack = false;
            RefreshContentList();
        }

        private void SaveCurrentPackConfig()
        {
            if (_isLoadingPack) return;
            try
            {
                string dir = GetCurrentPackDir();
                Directory.CreateDirectory(dir);
                var cfg = new ModpackProfile
                {
                    Name = _currentPackName,
                    Version = GetSelectedRawVersion(),
                    UseFabric = FabricCheck.IsChecked == true
                };
                File.WriteAllText(Path.Combine(dir, "pack.json"), JsonSerializer.Serialize(cfg));
            }
            catch { }
        }

        private void PackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingPack || PackCombo.SelectedItem is not string selected) return;
            _currentPackName = selected;
            LoadPackConfig(_currentPackName);
            SaveSettings();
            StatusText.Text = $"Выбрана сборка: {_currentPackName}";
        }

        private void CreatePack_Click(object sender, RoutedEventArgs e)
        {
            NewPackNameBox.Text = "";
            NewPackPanel.Visibility = Visibility.Visible;
            NewPackNameBox.Focus();
        }

        private void CancelCreatePack_Click(object sender, RoutedEventArgs e) =>
            NewPackPanel.Visibility = Visibility.Collapsed;

        private void ConfirmCreatePack_Click(object sender, RoutedEventArgs e)
        {
            string rawName = NewPackNameBox.Text.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                rawName = rawName.Replace(c.ToString(), "");

            if (string.IsNullOrWhiteSpace(rawName))
            {
                MessageBox.Show("Введи корректное название сборки!");
                return;
            }

            string dir = GetPackDir(rawName);
            Directory.CreateDirectory(Path.Combine(dir, "mods"));
            Directory.CreateDirectory(Path.Combine(dir, "resourcepacks"));
            Directory.CreateDirectory(Path.Combine(dir, "shaderpacks"));

            _currentPackName = rawName;
            NewPackPanel.Visibility = Visibility.Collapsed;
            RefreshPacksList();
            SaveCurrentPackConfig();
            SaveSettings();
            StatusText.Text = $"Создана новая сборка «{rawName}»";
        }

        private void DeletePack_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPackName == "Default")
            {
                MessageBox.Show("Базовую сборку Default удалить нельзя.", "NLauncher");
                return;
            }

            if (MessageBox.Show($"Удалить сборку «{_currentPackName}» вместе со всеми её модами?", "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                try
                {
                    Directory.Delete(GetCurrentPackDir(), true);
                    _currentPackName = "Default";
                    RefreshPacksList();
                    SaveSettings();
                    StatusText.Text = "Сборка удалена";
                }
                catch (Exception ex) { MessageBox.Show($"Ошибка удаления: {ex.Message}"); }
            }
        }

        private void PackSetting_Changed(object sender, RoutedEventArgs e) => SaveCurrentPackConfig();

        // --- Версии игры ---

        private bool IsVersionInstalled(string rawVersion) =>
            File.Exists(Path.Combine(_sharedMcPath.Versions, rawVersion, $"{rawVersion}.jar"));

        private string GetSelectedRawVersion()
        {
            if (VersionCombo.SelectedItem is not string item) return "";
            return item.StartsWith("✓ ") ? item.Substring(2).Trim() : item.Trim();
        }

        private void SelectVersionInCombo(string targetVer)
        {
            if (VersionCombo.ItemsSource is not List<string> list || list.Count == 0) return;
            int idx = list.FindIndex(x => x == targetVer || x == $"✓ {targetVer}");
            if (idx >= 0) VersionCombo.SelectedIndex = idx;
        }

        private void ApplyVersionFilter()
        {
            string prevSelected = GetSelectedRawVersion();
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
                string target = !string.IsNullOrEmpty(prevSelected) ? prevSelected : "";
                string cfgPath = Path.Combine(GetCurrentPackDir(), "pack.json");
                if (File.Exists(cfgPath))
                {
                    try
                    {
                        var cfg = JsonSerializer.Deserialize<ModpackProfile>(File.ReadAllText(cfgPath));
                        if (cfg != null && !string.IsNullOrEmpty(cfg.Version)) target = cfg.Version;
                    }
                    catch { }
                }

                int idx = !string.IsNullOrEmpty(target)
                    ? displayList.FindIndex(x => x == target || x == $"✓ {target}")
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
                if (Directory.Exists(_sharedMcPath.Versions))
                {
                    _allFilteredVersions = Directory.GetDirectories(_sharedMcPath.Versions)
                        .Select(Path.GetFileName)
                        .Where(n => n != null && !n.Contains("fabric", StringComparison.OrdinalIgnoreCase))
                        .ToList()!;
                    ApplyVersionFilter();
                }
                StatusText.Text = "Офлайн-режим (локальные версии)";
            }
            finally { PlayButton.IsEnabled = true; }
        }

        // --- Автообновление ---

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

        // --- Запуск игры (с изолированным gameDir текущей сборки) ---

        private async void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            string username = UsernameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(username)) { MessageBox.Show("Введи никнейм!"); return; }

            string selectedVersion = GetSelectedRawVersion();
            if (string.IsNullOrWhiteSpace(selectedVersion)) { MessageBox.Show("Выбери версию игры!"); return; }

            SaveSettings();
            SaveCurrentPackConfig();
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
                StatusText.Text = $"Запуск [{_currentPackName}]...";
                DownloadProgress.Value = 100;

                string serverIp = ServerIpBox.Text.Trim();
                var launchOption = new MLaunchOption
                {
                    MaximumRamMb = (int)RamSlider.Value,
                    Session = MSession.CreateOfflineSession(username),
                    ServerIp = string.IsNullOrWhiteSpace(serverIp) ? null : serverIp
                };

                var process = await _launcher.BuildProcessAsync(versionToLaunch, launchOption);

                // Подменяем --gameDir на папку выбранной сборки, оставляя общие assets/libraries
                string packDir = GetCurrentPackDir();
                process.StartInfo.Arguments = Regex.Replace(
                    process.StartInfo.Arguments,
                    @"--gameDir\s+(""[^""]+""|\S+)",
                    $"--gameDir \"{packDir}\"");

                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;
                process.StartInfo.UseShellExecute = false;

                process.OutputDataReceived += (_, args) => AppendLog(args.Data);
                process.ErrorDataReceived += (_, args) => AppendLog(args.Data);

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                StatusText.Text = $"Игра запущена: {_currentPackName} ({versionToLaunch})";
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
            string versionFolder = Path.Combine(_sharedMcPath.Versions, mcVersion);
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
            string versionFolder = Path.Combine(_sharedMcPath.Versions, profileName);
            string jsonPath = Path.Combine(versionFolder, $"{profileName}.json");

            if (!File.Exists(jsonPath))
            {
                Directory.CreateDirectory(versionFolder);
                string profileJson = await http.GetStringAsync($"{activeBaseUrl}{mcVersion}/{loaderVersion}/profile/json");
                await File.WriteAllTextAsync(jsonPath, profileJson);
            }
            return profileName;
        }

        // --- Промо-кнопки Mir-Time ---

        private void CopyServerIp_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string ip)
            {
                Clipboard.SetText(ip);
                ServerIpBox.Text = ip;
                StatusText.Text = $"IP {ip} скопирован и вставлен в автовход!";
            }
        }

        private void OpenMirTimeSite_Click(object sender, RoutedEventArgs e) =>
            Process.Start(new ProcessStartInfo { FileName = "https://don.mir-time.ru", UseShellExecute = true });

        private void PlayMirTime_Click(object sender, RoutedEventArgs e)
        {
            ServerIpBox.Text = "mc.mir-time.ru";
            string cur = GetSelectedRawVersion();
            if (cur.StartsWith("1.20") || cur == "1.21" || cur == "1.21.1" || cur == "1.21.2" || cur == "1.21.3")
            {
                var best = _allFilteredVersions.FirstOrDefault(v => !v.Contains('w'));
                if (!string.IsNullOrEmpty(best)) SelectVersionInCombo(best);
            }
            PlayButton_Click(sender, e);
        }

        // --- Локальные файлы сборки (Вкл/Выкл, Drag&Drop) ---

        private string GetActiveContentDir()
        {
            string packDir = GetCurrentPackDir();
            if (TabPacks?.IsChecked == true) return Path.Combine(packDir, "resourcepacks");
            if (TabShaders?.IsChecked == true) return Path.Combine(packDir, "shaderpacks");
            return Path.Combine(packDir, "mods");
        }

        private void RefreshContentList()
        {
            if (ContentList == null) return;
            string dir = GetActiveContentDir();
            Directory.CreateDirectory(dir);

            var items = new List<ContentFileItem>();
            foreach (var path in Directory.GetFiles(dir))
            {
                string name = Path.GetFileName(path);
                bool isDisabled = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                string cleanName = isDisabled ? name.Substring(0, name.Length - ".disabled".Length) : name;

                if (cleanName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                    cleanName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(new ContentFileItem
                    {
                        FullPath = path,
                        DisplayName = isDisabled ? $"{cleanName} (выкл)" : cleanName,
                        IsEnabled = !isDisabled
                    });
                }
            }
            ContentList.ItemsSource = items;
        }

        private void ToggleModEnabled_Click(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox cb && cb.Tag is ContentFileItem item && File.Exists(item.FullPath))
            {
                try
                {
                    string newPath = item.IsEnabled
                        ? item.FullPath + ".disabled"
                        : item.FullPath.Substring(0, item.FullPath.Length - ".disabled".Length);

                    File.Move(item.FullPath, newPath, overwrite: true);
                    RefreshContentList();
                }
                catch (Exception ex) { MessageBox.Show($"Не удалось переключить файл: {ex.Message}"); }
            }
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
            if (sender is Button btn && btn.Tag is ContentFileItem item && File.Exists(item.FullPath))
            {
                File.Delete(item.FullPath);
                RefreshContentList();
            }
        }

        private void OpenContentFolder_Click(object sender, RoutedEventArgs e) =>
            Process.Start(new ProcessStartInfo { FileName = GetActiveContentDir(), UseShellExecute = true });

        private void TabChanged(object sender, RoutedEventArgs e)
        {
            if (LocalFilesView == null || ModrinthView == null) return;
            bool isModrinth = TabModrinth?.IsChecked == true;
            LocalFilesView.Visibility = isModrinth ? Visibility.Collapsed : Visibility.Visible;
            ModrinthView.Visibility = isModrinth ? Visibility.Visible : Visibility.Collapsed;

            if (isModrinth && ModrinthList.ItemsSource == null)
                _ = SearchModrinthAsync("");
            else if (!isModrinth)
                RefreshContentList();
        }

        // --- Каталог Modrinth ---

        private void ModrinthSearch_Click(object sender, RoutedEventArgs e) =>
            _ = SearchModrinthAsync(ModrinthSearchBox.Text.Trim());

        private void ModrinthSearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) _ = SearchModrinthAsync(ModrinthSearchBox.Text.Trim());
        }

        private async Task SearchModrinthAsync(string query)
        {
            string ver = GetSelectedRawVersion();
            if (string.IsNullOrEmpty(ver)) return;

            bool isFabric = FabricCheck.IsChecked == true;
            ModrinthSearchBtn.IsEnabled = false;
            ModrinthHintText.Text = $"Поиск модов для {ver}...";

            try
            {
                var mods = await _modrinth.SearchModsAsync(query, ver, isFabric);
                ModrinthList.ItemsSource = mods;
                ModrinthHintText.Text = mods.Count > 0
                    ? $"Найдено модов: {mods.Count} (для {ver})"
                    : $"По запросу ничего не найдено для {ver}";
            }
            catch (Exception ex)
            {
                ModrinthHintText.Text = $"Ошибка Modrinth: {ex.Message}";
            }
            finally { ModrinthSearchBtn.IsEnabled = true; }
        }

        private async void InstallModrinthMod_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not ModrinthModItem mod) return;
            string ver = GetSelectedRawVersion();
            if (string.IsNullOrEmpty(ver)) return;

            btn.IsEnabled = false;
            btn.Content = "⏳...";
            StatusText.Text = $"Скачивание мода {mod.Title}...";

            try
            {
                string modsDir = Path.Combine(GetCurrentPackDir(), "mods");
                string fileName = await _modrinth.InstallModWithDependenciesAsync(
                    mod.ProjectId, ver, FabricCheck.IsChecked == true, modsDir);

                btn.Content = "✓ Готово";
                StatusText.Text = $"Установлен {fileName} в сборку «{_currentPackName}»!";
            }
            catch (Exception ex)
            {
                btn.Content = "⬇ Скачать";
                btn.IsEnabled = true;
                MessageBox.Show($"Не удалось скачать мод: {ex.Message}", "Modrinth", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // --- Общие настройки и окно ---

        private void FilterVersions_Changed(object sender, RoutedEventArgs e) => ApplyVersionFilter();

        private void VersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            SaveCurrentPackConfig();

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
                    SelectedPack = _currentPackName,
                    RamMb = (int)RamSlider.Value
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
                        if (!string.IsNullOrWhiteSpace(data.SelectedPack)) _currentPackName = data.SelectedPack;
                        if (data.RamMb >= 2048 && data.RamMb <= 16384) RamSlider.Value = data.RamMb;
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
        public string SelectedPack { get; set; } = "Default";
        public int RamMb { get; set; } = 4096;
    }
}