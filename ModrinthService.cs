using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace NLauncher
{
    public class ModrinthModItem
    {
        public string ProjectId { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string DownloadsText { get; set; } = "";
    }

    public class ModrinthService
    {
        private readonly HttpClient _http;

        public ModrinthService()
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Ars3nBar/NLauncher/2.2");
        }

        public async Task<List<ModrinthModItem>> SearchModsAsync(string query, string mcVersion, bool isFabric)
        {
            var result = new List<ModrinthModItem>();
            string loaderFacet = isFabric ? ",[\"categories:fabric\"]" : "";
            string facets = Uri.EscapeDataString($"[[\"project_type:mod\"],[\"versions:{mcVersion}\"]{loaderFacet}]");
            string q = Uri.EscapeDataString(query ?? "");

            string url = $"https://api.modrinth.com/v2/search?query={q}&limit=20&facets={facets}";
            string json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);

            foreach (var hit in doc.RootElement.GetProperty("hits").EnumerateArray())
            {
                int downloads = hit.TryGetProperty("downloads", out var dl) ? dl.GetInt32() : 0;
                string dlText = downloads >= 1_000_000 ? $"{downloads / 1_000_000.0:F1}M"
                              : downloads >= 1_000 ? $"{downloads / 1_000.0:F0}K"
                              : downloads.ToString();

                result.Add(new ModrinthModItem
                {
                    ProjectId = hit.GetProperty("project_id").GetString() ?? "",
                    Title = hit.GetProperty("title").GetString() ?? "",
                    Description = hit.GetProperty("description").GetString() ?? "",
                    DownloadsText = $"⬇ {dlText}"
                });
            }
            return result;
        }

        public async Task<string> InstallModWithDependenciesAsync(string projectId, string mcVersion, bool isFabric, string modsDir, HashSet<string>? visited = null)
        {
            visited ??= new HashSet<string>();
            if (!visited.Add(projectId)) return "";

            string loadersParam = isFabric ? "&loaders=[\"fabric\"]" : "";
            string url = $"https://api.modrinth.com/v2/project/{projectId}/version?game_versions=[\"{mcVersion}\"]{loadersParam}";

            string json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.GetArrayLength() == 0)
                throw new Exception($"Нет подходящей версии мода для {mcVersion}");

            var latestVersion = doc.RootElement[0];

            // Сначала скачиваем обязательные зависимости (например, Fabric API)
            if (latestVersion.TryGetProperty("dependencies", out var deps))
            {
                foreach (var dep in deps.EnumerateArray())
                {
                    string depType = dep.TryGetProperty("dependency_type", out var dt) ? dt.GetString() ?? "" : "";
                    string depProjId = dep.TryGetProperty("project_id", out var pid) ? pid.GetString() ?? "" : "";
                    if (depType == "required" && !string.IsNullOrEmpty(depProjId))
                    {
                        try { await InstallModWithDependenciesAsync(depProjId, mcVersion, isFabric, modsDir, visited); }
                        catch { }
                    }
                }
            }

            // Скачиваем основной .jar файл
            var files = latestVersion.GetProperty("files");
            string fileUrl = "";
            string fileName = "";

            foreach (var f in files.EnumerateArray())
            {
                bool primary = f.TryGetProperty("primary", out var pr) && pr.GetBoolean();
                fileUrl = f.GetProperty("url").GetString() ?? "";
                fileName = f.GetProperty("filename").GetString() ?? "";
                if (primary) break;
            }

            if (string.IsNullOrEmpty(fileUrl) || string.IsNullOrEmpty(fileName))
                throw new Exception("Файл загрузки не найден");

            Directory.CreateDirectory(modsDir);
            string targetPath = Path.Combine(modsDir, fileName);

            // Если мод уже был выключен (.disabled), удаляем старую выключенную копию
            if (File.Exists(targetPath + ".disabled"))
                File.Delete(targetPath + ".disabled");

            byte[] bytes = await _http.GetByteArrayAsync(fileUrl);
            await File.WriteAllBytesAsync(targetPath, bytes);
            return fileName;
        }
    }
}