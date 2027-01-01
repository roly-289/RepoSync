using System.Text.Json;

namespace RepoSync;

/// <summary>
/// RepoSync's own copy of each repo's workflow contract (<c>%APPDATA%\RepoSync\contracts.json</c>), used for repos that have no
/// <c>reposync.workflow.json</c> of their own. Keyed by repo folder name.
/// </summary>
public sealed class ContractStore(string path)
{
    readonly object _gate = new();
    Dictionary<string, WorkflowContract>? _all;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static ContractStore Default() => new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RepoSync", "contracts.json"));

    Dictionary<string, WorkflowContract> All()
    {
        if (_all != null) return _all;
        try { _all = new(JsonSerializer.Deserialize<Dictionary<string, WorkflowContract>>(File.ReadAllText(path), Json) ?? [], StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _all = new(StringComparer.OrdinalIgnoreCase); }
        return _all;
    }

    public WorkflowContract? Get(string repo) { lock (_gate) return All().GetValueOrDefault(repo); }

    public void Put(string repo, WorkflowContract contract)
    {
        lock (_gate)
        {
            All()[repo] = contract;
            try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!); File.WriteAllText(path, JsonSerializer.Serialize(All(), Json)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
