using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Conay.Data;
using Conay.Utils;
using Microsoft.Extensions.Logging;

namespace Conay.Services;

public class RemotePresets(
    ILogger<RemotePresets> logger,
    LauncherConfig config,
    HttpService http,
    ModList modList,
    string name,
    string indexUrl,
    string serversDirectory,
    bool supportsUnlisted = false) : IPresetService
{
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30)
    ];

    private readonly Dictionary<string, ServerData> _presetsCache = [];
    private readonly Lock _cacheLock = new();

    public string GetProviderName() => name;

    public event Action<List<ServerInfo>>? ServerListUpdated;

    public async Task<List<ServerInfo>> GetServerList()
    {
        string json = await http.Get(indexUrl);
        List<ServerInfo>? servers = json != string.Empty ? ParseServerList(json) : null;
        if (servers != null) return servers;

        logger.LogWarning("Falling back to cached server list for: {URL}", indexUrl);
        _ = RetryServerListInBackground();
        return GetCachedServerList();
    }

    public async Task<List<ServerInfo>> GetUnlistedServers(List<string> names)
    {
        if (names.Count == 0 || !supportsUnlisted) return [];

        string query = string.Join(",", names.Select(Uri.EscapeDataString));
        string baseUrl = indexUrl[..(indexUrl.LastIndexOf('/') + 1)];
        string url = $"{baseUrl}unlisted.json?s={query}";

        string json = await http.Get(url);
        if (json != string.Empty) return ParseServerList(json, saveToCache: false, sourceUrl: url) ?? [];
        logger.LogWarning("Failed to load unlisted servers from: {URL}", url);
        return [];
    }

    private async Task RetryServerListInBackground()
    {
        foreach (TimeSpan delay in RetryDelays)
        {
            await Task.Delay(delay);

            string json = await http.Get(indexUrl);
            if (json == string.Empty) continue;

            List<ServerInfo>? servers = ParseServerList(json);
            if (servers == null) continue;

            logger.LogInformation("Recovered server list from: {URL}", indexUrl);
            ServerListUpdated?.Invoke(servers);
            return;
        }

        logger.LogError("Failed to load server list from: {URL}", indexUrl);
    }

    private List<ServerInfo>? ParseServerList(string json, bool saveToCache = true, string? sourceUrl = null)
    {
        List<ServerInfo> servers;
        try
        {
            servers = JsonSerializer.Deserialize<List<ServerInfo>>(json) ?? [];
        }
        catch (Exception ex)
        {
            logger.LogError("Failed to parse server list from: {URL}: {Error}", sourceUrl ?? indexUrl, ex.Message);
            return null;
        }

        foreach (ServerInfo server in servers)
        {
            server.Provider = this;
        }

        if (saveToCache) SaveToCache(json);

        return servers;
    }

    public async Task<ServerData?> FetchServerData(string fileName)
    {
        lock (_cacheLock)
        {
            if (_presetsCache.TryGetValue(fileName, out ServerData? cached)) return cached;
        }

        string json = await FetchServerJsonWithRetry(fileName);

        if (json == string.Empty)
        {
            logger.LogError("Failed to fetch server data for: {File}", fileName);
            return null;
        }

        ServerData? preset;
        try
        {
            preset = JsonSerializer.Deserialize<ServerData>(json);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to parse: {File}", fileName);
            return null;
        }

        if (preset == null) return null;

        preset.FileName = fileName;
        if (preset.Ip != "singleplayer")
            preset.Ip = await DnsHelper.ResolveToIpv4Async(preset.Ip, logger);
        lock (_cacheLock) _presetsCache[fileName] = preset;

        return preset;
    }

    private async Task<string> FetchServerJsonWithRetry(string fileName)
    {
        const int maxAttempts = 2;
        string url = $"{serversDirectory}/{fileName}.json";

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            string json = await http.Get(url);
            if (json != string.Empty || attempt == maxAttempts) return json;

            logger.LogWarning("Retrying server data fetch for: {File}", fileName);
            await Task.Delay(TimeSpan.FromSeconds(1));
        }

        return string.Empty;
    }

    public void SaveModlistFromPreset(string fileName)
    {
        ServerData? data;
        lock (_cacheLock)
            _presetsCache.TryGetValue(fileName, out data);

        if (data == null)
            return;

        modList.SaveModList(data.Mods.ToArray(), data.GameVersion);
    }

    public List<ServerInfo> GetCachedServerList()
    {
        string cachePath = Path.Combine(AppContext.BaseDirectory, "cache", $"{name}.json");
        if (!config.Data.UseCache || !File.Exists(cachePath)) return [];

        List<ServerInfo> servers;
        try
        {
            servers = JsonSerializer.Deserialize<List<ServerInfo>>(File.ReadAllText(cachePath)) ?? [];
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load '{Name}' server list from cache!", name);
            return [];
        }

        foreach (ServerInfo server in servers)
        {
            server.Provider = this;
        }

        return servers;
    }

    private void SaveToCache(string jsonData)
    {
        if (!config.Data.UseCache) return;

        try
        {
            string cacheDir = Path.Combine(AppContext.BaseDirectory, "cache");
            if (!Directory.Exists(cacheDir))
                Directory.CreateDirectory(cacheDir);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create cache folder!");
            return;
        }

        try
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "cache", $"{name}.json"), jsonData);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to save '{Name}' server list into cache!", name);
        }
    }
}