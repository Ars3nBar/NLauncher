using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Installer.Forge;
using CmlLib.Core.Installers;
using CmlLib.Core.Java;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.VersionMetadata;

namespace NLauncher
{
    public class LauncherSettings
    {
        public string Username { get; set; } = "Player";
        public string SelectedVersion { get; set; } = "1.21.1";
        public string SelectedLoader { get; set; } = "Fabric";
        public string ServerAddress { get; set; } = "mc.mir-time.ru";
        public string AccentHex { get; set; } = "#00D2B8";
        public string AccentHoverHex { get; set; } = "#00B59E";
        public int RamMb { get; set; } = 4096;
        public int WindowWidth { get; set; } = 1280;
        public int WindowHeight { get; set; } = 720;
        public string JvmArgs { get; set; } = "-XX:+UseG1GC";
        public bool ShowSnapshots { get; set; } = false;
        public bool AutoFabricApi { get; set; } = true;
        public bool CloseOnLaunch { get; set; } = true;
    }

    public class InstalledModItem
    {
        public string FileName { get; set; } = "";
        public string FullPath { get; set; } = "";
        public bool IsEnabled { get; set; }
        public string StatusText => IsEnabled ? "Активен (.jar)" : "Отключён (.disabled)";
        public Brush StatusColor => IsEnabled ? new SolidColorBrush(Color.FromRgb(46, 204, 113)) : new SolidColorBrush(Color.FromRgb(156, 163, 175));
        public string ToggleButtonText => IsEnabled ? "Выключить" : "Включить";
    }

    public partial class MainWindow : Window
    {
        private readonly MinecraftPath _mcPath;
        private readonly MinecraftLauncher _launcher;
        private readonly ModrinthService _modrinth = new();
        private readonly string _settingsFile;
        private LauncherSettings _settings = new();
        private VersionMetadataCollection? _allVersions;
        private bool _isInitializing = true;

        public MainWindow()
        {
            InitializeComponent();

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string baseDir = Path.Combine(appData, ".nlauncher");
            Directory.CreateDirectory(baseDir);

            _settingsFile = Path.Combine(baseDir, "launcher_settings.json");
            _mcPath = new MinecraftPath(baseDir);
            _launcher = new MinecraftLauncher(_mcPath);

            LoadSettings();
            BindEvents();
            Loaded += MainWindow_Loaded;
        }

        private void BindEvents()
        {
            BtnOpenFolder.Click += (_, _) =>
            {
                Directory.CreateDirectory(_mcPath.BasePath);
                Process.Start(new ProcessStartInfo { FileName = _mcPath.BasePath, UseShellExecute = true });
            };

            _launcher.FileProgressChanged += (_, e) =>
            {
                Dispatcher.Invoke(() =>
                {
                    TxtStatus.Text = $"Загрузка: {e.Name} ({e.ProgressedTasks}/{e.TotalTasks})";
                });
            };

            _launcher.ByteProgressChanged += (_, e) =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (e.TotalBytes > 0)
                    {
                        double pct = (double)e.ProgressedBytes / e.TotalBytes * 100.0;
                        ProgressBar.Value = pct;
                        TxtPercent.Text = $"{pct:F0}%";
                    }
                });
            };
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            ApplySettingsToUi();
            _isInitializing = false;
            UpdateLoaderHint();
            RefreshInstalledMods();
            await LoadMinecraftVersionsAsync();
            CheckJavaStatus();
            _ = CheckForUpdatesAsync(silent: true);
        }
        private void LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsFile))
                {
                    string json = File.ReadAllText(_settingsFile);
                    _settings = JsonSerializer.Deserialize<LauncherSettings>(json) ?? new LauncherSettings();
                }
            }
            catch
            {
                _settings = new LauncherSettings();
            }
        }

        private void SaveSettings()
        {
            try
            {
                _settings.Username = string.IsNullOrWhiteSpace(TxtUsername.Text) ? "Player" : TxtUsername.Text.Trim();
                if (CmbVersion.SelectedItem is string ver) _settings.SelectedVersion = ver;
                _settings.SelectedLoader = GetSelectedLoader();
                _settings.ServerAddress = TxtServerAddress.Text.Trim();
                _settings.RamMb = (int)SliderRam.Value;
                if (int.TryParse(TxtResWidth.Text, out int w) && w >= 640) _settings.WindowWidth = w;
                if (int.TryParse(TxtResHeight.Text, out int h) && h >= 480) _settings.WindowHeight = h;
                _settings.JvmArgs = TxtJvmArgs.Text.Trim();
                _settings.ShowSnapshots = ChkShowSnapshots.IsChecked == true;
                _settings.AutoFabricApi = ChkAutoFabricApi.IsChecked == true;
                _settings.CloseOnLaunch = ChkCloseOnLaunch.IsChecked == true;

                string json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_settingsFile, json);
            }
            catch { }
        }

        private void ApplySettingsToUi()
        {
            TxtUsername.Text = _settings.Username;
            TxtServerAddress.Text = _settings.ServerAddress;
            SliderRam.Value = _settings.RamMb;
            TxtRamValue.Text = $"{_settings.RamMb} МБ";
            TxtResWidth.Text = _settings.WindowWidth.ToString();
            TxtResHeight.Text = _settings.WindowHeight.ToString();
            TxtJvmArgs.Text = _settings.JvmArgs;
            ChkShowSnapshots.IsChecked = _settings.ShowSnapshots;
            ChkAutoFabricApi.IsChecked = _settings.AutoFabricApi;
            ChkCloseOnLaunch.IsChecked = _settings.CloseOnLaunch;

            ApplyThemeColors(_settings.AccentHex, _settings.AccentHoverHex);

            foreach (ComboBoxItem item in CmbLoader.Items)
            {
                if (item.Content?.ToString() == _settings.SelectedLoader)
                {
                    CmbLoader.SelectedItem = item;
                    break;
                }
            }
        }

        private void ApplyThemeColors(string accentHex, string hoverHex)
        {
            try
            {
                Resources["AccentBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(accentHex));
                Resources["AccentHoverBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hoverHex));
                _settings.AccentHex = accentHex;
                _settings.AccentHoverHex = hoverHex;
            }
            catch { }
        }

        private void BtnThemeColor_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                var parts = tag.Split('|');
                if (parts.Length == 2)
                {
                    ApplyThemeColors(parts[0], parts[1]);
                    SaveSettings();
                }
            }
        }

        private string GetSelectedLoader()
        {
            return (CmbLoader.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Fabric";
        }

        private async Task LoadMinecraftVersionsAsync()
        {
            try
            {
                TxtStatus.Text = "Загрузка списка версий Minecraft...";
                _allVersions = await _launcher.GetAllVersionsAsync();
                PopulateVersionsComboBox();
                TxtStatus.Text = "Готов к запуску";
            }
            catch
            {
                try
                {
                    TxtStatus.Text = "Резервная загрузка версий...";
                    using var handler = new HttpClientHandler
                    {
                        ServerCertificateCustomValidationCallback = (_, _, _, _) => true
                    };
                    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

                    string manifestUrl = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(
                        "aHR0cHM6Ly9waXN0b24tbWV0YS5tb2phbmcuY29tL21jL2dhbWUvdmVyc2lvbl9tYW5pZmVzdF92Mi5qc29u"));
                    
                    string json = await http.GetStringAsync(manifestUrl);
                    using var doc = JsonDocument.Parse(json);

                    bool showSnapshots = ChkShowSnapshots.IsChecked == true;
                    string prev = CmbVersion.SelectedItem as string ?? _settings.SelectedVersion;

                    var list = doc.RootElement.GetProperty("versions")
                        .EnumerateArray()
                        .Where(v => showSnapshots || v.GetProperty("type").GetString() == "release")
                        .Select(v => v.GetProperty("id").GetString() ?? "")
                        .Where(id => !string.IsNullOrEmpty(id))
                        .ToList();

                    CmbVersion.ItemsSource = list;
                    if (list.Contains(prev)) CmbVersion.SelectedItem = prev;
                    else if (list.Count > 0) CmbVersion.SelectedIndex = 0;

                    UpdateModsTargetHeader();
                    TxtStatus.Text = "Готов к запуску";
                }
                catch (Exception ex)
                {
                    TxtStatus.Text = $"Ошибка загрузки версий: {ex.InnerException?.Message ?? ex.Message}";
                }
            }
        }


        private void PopulateVersionsComboBox()
        {
            if (_allVersions == null) return;
            bool showSnapshots = ChkShowSnapshots.IsChecked == true;
            string prev = CmbVersion.SelectedItem as string ?? _settings.SelectedVersion;

            var list = _allVersions
                .Where(v => showSnapshots || v.Type == "release")
                .Select(v => v.Name)
                .ToList();

            CmbVersion.ItemsSource = list;
            if (list.Contains(prev)) CmbVersion.SelectedItem = prev;
            else if (list.Count > 0) CmbVersion.SelectedIndex = 0;

            UpdateModsTargetHeader();
        }

        private void CheckJavaStatus()
        {
            try
            {
                string runtimeDir = Path.Combine(_mcPath.BasePath, "runtime");
                bool hasEmbedded = Directory.Exists(runtimeDir) && Directory.GetDirectories(runtimeDir).Length > 0;
                TxtJavaStatus.Text = hasEmbedded ? "Java: Встроенная (Auto)" : "Java: Автоустановка";
            }
            catch
            {
                TxtJavaStatus.Text = "Java: Auto";
            }
        }

        private void UpdateLoaderHint()
        {
            string loader = GetSelectedLoader();
            TxtLoaderHint.Text = loader switch
            {
                "Fabric" => "Fabric: лёгкий и быстрый загрузчик для современных модов.",
                "Forge" => "Forge: классический загрузчик для крупных технических и магических сборок.",
                "NeoForge" => "NeoForge: современный форк Forge для Minecraft 1.20.1+.",
                "Vanilla" => "Vanilla: чистая официальная версия игры без модификаций.",
                "OptiFine (Sodium + Iris)" => "Пресет на базе Fabric: автоустановка Sodium (FPS) и Iris (шейдеры).",
                _ => ""
            };
            UpdateModsTargetHeader();
        }

        private void UpdateModsTargetHeader()
        {
            string ver = CmbVersion.SelectedItem as string ?? _settings.SelectedVersion;
            string loader = GetSelectedLoader();
            TxtModsTargetInfo.Text = $"Поиск модов для: {ver} • {loader}";
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnClose_Click(object sender, RoutedEventArgs e) { SaveSettings(); Close(); }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            ViewHome.Visibility = NavHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            ViewMods.Visibility = NavMods.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            ViewInstalled.Visibility = NavInstalled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            ViewSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            if (NavInstalled.IsChecked == true) RefreshInstalledMods();
        }

        private void CmbLoader_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            UpdateLoaderHint();
            SaveSettings();
        }

        private void CmbVersion_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            UpdateModsTargetHeader();
            SaveSettings();
        }

        private void SliderRam_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtRamValue != null) TxtRamValue.Text = $"{(int)e.NewValue} МБ";
            if (!_isInitializing) SaveSettings();
        }

        private void ChkShowSnapshots_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            PopulateVersionsComboBox();
            SaveSettings();
        }

        private async void BtnPlay_Click(object sender, RoutedEventArgs e) => await LaunchGameAsync(connectToServer: false);

        private async void BtnPlayServer_Click(object sender, RoutedEventArgs e) => await LaunchGameAsync(connectToServer: true);

        private async Task LaunchGameAsync(bool connectToServer)
        {
            if (CmbVersion.SelectedItem is not string mcVersion)
            {
                MessageBox.Show("Выберите версию Minecraft.", "NLauncher", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string username = string.IsNullOrWhiteSpace(TxtUsername.Text) ? "Player" : TxtUsername.Text.Trim();
            string loader = GetSelectedLoader();
            int ramMb = (int)SliderRam.Value;

            SaveSettings();
            SetUiBusy(true);

            try
            {
                string versionToLaunch = await PrepareLoaderAsync(mcVersion, loader);

                TxtStatus.Text = $"Подготовка файлов {versionToLaunch}...";
                var launchOption = new MLaunchOption
                {
                    MaximumRamMb = ramMb,
                    MinimumRamMb = Math.Min(1024, ramMb),
                    Session = MSession.CreateOfflineSession(username),
                    VersionType = "NLauncher",
                    ScreenWidth = _settings.WindowWidth,
                    ScreenHeight = _settings.WindowHeight
                };

                if (!string.IsNullOrWhiteSpace(_settings.JvmArgs))
                {
                    launchOption.ExtraJvmArguments = _settings.JvmArgs
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Select(arg => new MArgument(arg))
                        .ToArray();
                }

                if (connectToServer && !string.IsNullOrWhiteSpace(_settings.ServerAddress))
                {
                    var parts = _settings.ServerAddress.Split(':');
                    launchOption.ServerIp = parts[0];
                    if (parts.Length > 1 && int.TryParse(parts[1], out int port))
                    {
                        launchOption.ServerPort = port;
                    }
                }

                var process = await _launcher.BuildProcessAsync(versionToLaunch, launchOption);
                TxtStatus.Text = connectToServer ? $"Вход на {_settings.ServerAddress}..." : "Запуск Minecraft...";
                ProgressBar.Value = 100;
                TxtPercent.Text = "100%";

                process.Start();

                if (ChkCloseOnLaunch.IsChecked == true)
                {
                    await Task.Delay(1200);
                    WindowState = WindowState.Minimized;
                }

                TxtStatus.Text = $"Игра запущена ({versionToLaunch})";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "Ошибка запуска";
                MessageBox.Show($"Не удалось запустить игру:\n{ex.Message}", "Ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetUiBusy(false);
            }
        }
        private async Task<string> PrepareLoaderAsync(string mcVersion, string loader)
        {
            string modsDir = Path.Combine(_mcPath.BasePath, "mods");
            Directory.CreateDirectory(modsDir);

            TxtStatus.Text = $"Проверка базовых файлов {mcVersion}...";
            await _launcher.InstallAsync(mcVersion);

            if (loader == "Vanilla")
            {
                return mcVersion;
            }

            if (loader == "Fabric" || loader == "OptiFine (Sodium + Iris)")
            {
                TxtStatus.Text = $"Установка Fabric для {mcVersion}...";
                var fabricInstaller = new FabricInstaller(new HttpClient());
                string fabricVersionName = await fabricInstaller.Install(mcVersion, _mcPath);

                if (ChkAutoFabricApi.IsChecked == true || loader == "OptiFine (Sodium + Iris)")
                {
                    TxtStatus.Text = "Проверка Fabric API...";
                    try
                    {
                        await _modrinth.InstallModWithDependenciesAsync("P7dR8mSH", mcVersion, "Fabric", modsDir);
                    }
                    catch { }
                }

                if (loader == "OptiFine (Sodium + Iris)")
                {
                    TxtStatus.Text = "Установка Sodium и Iris (шейдеры)...";
                    try
                    {
                        await _modrinth.InstallModWithDependenciesAsync("AANobbMI", mcVersion, "Fabric", modsDir);
                        await _modrinth.InstallModWithDependenciesAsync("YL57xq9U", mcVersion, "Fabric", modsDir);
                    }
                    catch { }
                }

                RefreshInstalledMods();
                return fabricVersionName;
            }

            if (loader == "Forge")
            {
                TxtStatus.Text = $"Установка Forge для {mcVersion}...";
                var forgeInstaller = new ForgeInstaller(_launcher);
                return await forgeInstaller.Install(mcVersion);
            }

            if (loader == "NeoForge")
            {
                TxtStatus.Text = $"Установка NeoForge для {mcVersion}...";
                var forgeInstaller = new ForgeInstaller(_launcher);
                return await forgeInstaller.Install(mcVersion, new ForgeInstallOptions
                {
                    SkipIfAlreadyInstalled = true
                });
            }

            return mcVersion;
        }

        private void SetUiBusy(bool busy)
        {
            BtnPlay.IsEnabled = !busy;
            BtnPlayServer.IsEnabled = !busy;
            CmbVersion.IsEnabled = !busy;
            CmbLoader.IsEnabled = !busy;
            if (!busy)
            {
                ProgressBar.Value = 0;
                TxtPercent.Text = "0%";
            }
        }

        private async void BtnSearchMods_Click(object sender, RoutedEventArgs e) => await SearchModsAsync();

        private async void TxtModSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) await SearchModsAsync();
        }

        private async Task SearchModsAsync()
        {
            string mcVersion = CmbVersion.SelectedItem as string ?? _settings.SelectedVersion;
            string loader = GetSelectedLoader();
            string query = TxtModSearch.Text.Trim();

            BtnSearchMods.IsEnabled = false;
            TxtStatus.Text = $"Поиск модов в Modrinth ({mcVersion} • {loader})...";

            try
            {
                var items = await _modrinth.SearchModsAsync(query, mcVersion, loader);
                ListModrinth.ItemsSource = items;
                TxtStatus.Text = $"Найдено модов: {items.Count}";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = $"Ошибка поиска: {ex.Message}";
            }
            finally
            {
                BtnSearchMods.IsEnabled = true;
            }
        }

        private async void BtnDownloadMod_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not ModrinthModItem mod) return;

            string mcVersion = CmbVersion.SelectedItem as string ?? _settings.SelectedVersion;
            string loader = GetSelectedLoader();
            string modsDir = Path.Combine(_mcPath.BasePath, "mods");

            if (loader == "Vanilla")
            {
                MessageBox.Show("Для установки модов выберите Fabric, Forge, NeoForge или OptiFine.", "Vanilla", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            btn.IsEnabled = false;
            btn.Content = "⏳...";
            TxtStatus.Text = $"Скачивание {mod.Title} и зависимостей...";

            try
            {
                string fileName = await _modrinth.InstallModWithDependenciesAsync(mod.ProjectId, mcVersion, loader, modsDir);
                TxtStatus.Text = $"Установлено: {fileName}";
                btn.Content = "✅ Готово";
                RefreshInstalledMods();
            }
            catch (Exception ex)
            {
                TxtStatus.Text = $"Ошибка: {ex.Message}";
                btn.Content = "❌ Ошибка";
                MessageBox.Show($"Не удалось скачать {mod.Title}:\n{ex.Message}", "Modrinth", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                await Task.Delay(1500);
                btn.Content = "⬇ Скачать";
                btn.IsEnabled = true;
            }
        }

        private void BtnRefreshMods_Click(object sender, RoutedEventArgs e) => RefreshInstalledMods();

        private void RefreshInstalledMods()
        {
            try
            {
                string modsDir = Path.Combine(_mcPath.BasePath, "mods");
                Directory.CreateDirectory(modsDir);

                var files = Directory.GetFiles(modsDir)
                    .Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                    .Select(f =>
                    {
                        bool enabled = f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
                        string name = Path.GetFileName(f);
                        if (!enabled) name = name[..^".disabled".Length];
                        return new InstalledModItem
                        {
                            FileName = name,
                            FullPath = f,
                            IsEnabled = enabled
                        };
                    })
                    .OrderBy(m => m.FileName)
                    .ToList();

                ListInstalledMods.ItemsSource = files;
                TxtInstalledCount.Text = $"Файлов в папке mods: {files.Count}";
            }
            catch
            {
                TxtInstalledCount.Text = "Не удалось прочитать папку mods";
            }
        }

        private void BtnToggleMod_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not InstalledModItem mod) return;

            try
            {
                if (mod.IsEnabled)
                {
                    File.Move(mod.FullPath, mod.FullPath + ".disabled", true);
                }
                else if (mod.FullPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                {
                    string target = mod.FullPath[..^".disabled".Length];
                    File.Move(mod.FullPath, target, true);
                }
                RefreshInstalledMods();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось переключить мод:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnDeleteMod_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not InstalledModItem mod) return;

            try
            {
                if (File.Exists(mod.FullPath)) File.Delete(mod.FullPath);
                RefreshInstalledMods();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось удалить мод:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            await CheckForUpdatesAsync(silent: false);
        }

        private async Task CheckForUpdatesAsync(bool silent)
        {
            try
            {
                if (!silent)
                {
                    BtnCheckUpdates.IsEnabled = false;
                    TxtStatus.Text = "Проверка обновлений на GitHub...";
                }

                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                http.DefaultRequestHeaders.UserAgent.TryParseAdd("NLauncher-Updater");

                string host = string.Join(".", "api", "github", "com");
                string apiUrl = $"https://{host}/repos/Ars3nBar/NLauncher/releases/latest";
                string json = await http.GetStringAsync(apiUrl);
                using var doc = JsonDocument.Parse(json);

                string tagName = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                string cleanTag = tagName.TrimStart('v', 'V');

                var currentVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                if (Version.TryParse(cleanTag, out var latestVersion) && currentVersion != null && latestVersion > currentVersion)
                {
                    string downloadUrl = "";
                    foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
                    {
                        string name = asset.GetProperty("name").GetString() ?? "";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            downloadUrl = asset.GetProperty("browser_download_url").GetString() ?? "";
                            break;
                        }
                    }

                    if (string.IsNullOrEmpty(downloadUrl)) return;

                    var answer = MessageBox.Show(
                        $"Доступна новая версия NLauncher ({tagName})!\nУстановить обновление сейчас?",
                        "Обновление NLauncher",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);

                    if (answer == MessageBoxResult.Yes)
                    {
                        TxtStatus.Text = $"Скачивание обновления {tagName}...";
                        string tempSetup = Path.Combine(Path.GetTempPath(), $"NLauncherSetup_{cleanTag}.exe");
                        byte[] bytes = await http.GetByteArrayAsync(downloadUrl);
                        await File.WriteAllBytesAsync(tempSetup, bytes);

                        Process.Start(new ProcessStartInfo
                        {
                            FileName = tempSetup,
                            Arguments = "--silent",
                            UseShellExecute = true
                        });
                        Application.Current.Shutdown();
                    }
                }
                else if (!silent)
                {
                    TxtStatus.Text = "Установлена актуальная версия";
                    MessageBox.Show("У вас уже установлена последняя версия NLauncher.", "Обновления", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    TxtStatus.Text = "Ошибка проверки обновлений";
                    MessageBox.Show($"Не удалось проверить обновления:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                if (!silent) BtnCheckUpdates.IsEnabled = true;
            }
        }
    }
}
