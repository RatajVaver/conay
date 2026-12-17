using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Conay.Data;

namespace Conay.Services;

public interface IPresetService
{
    public string GetProviderName();
    public List<ServerInfo> GetCachedServerList() => [];
    public Task<List<ServerInfo>> GetServerList();
    public Task<List<ServerInfo>> GetUnlistedServers(List<string> names);
    public Task<ServerData?> FetchServerData(string fileName);
    public void SaveModlistFromPreset(string fileName);
    public event Action<List<ServerInfo>>? ServerListUpdated;
}