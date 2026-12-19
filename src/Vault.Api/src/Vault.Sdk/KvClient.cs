using System.Globalization;
using System.Text.Json;

namespace Vault.Sdk;

public sealed class KvClient
{
    private readonly VaultClient client;
    private readonly string mount;

    internal KvClient(VaultClient client, string mount)
    {
        this.client = client;
        this.mount = mount;
    }

    private string Key(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length + mount.Length + 1 > 512) throw new ArgumentOutOfRangeException(nameof(path));
        return string.Join('/', path.Split('/').Select(VaultClient.Name));
    }

    private string Directory(string path) => path == "" ? mount : $"{mount}/{Key(path)}";

    private static string Version(long? version) => version.HasValue
        ? "?version=" + version.Value.ToString(CultureInfo.InvariantCulture) : "";

    public Task<Secret<T>> ReadAsync<T>(string path, long? version = null, CancellationToken cancellationToken = default) =>
        client.JsonAsync<Secret<T>>(HttpMethod.Get, $"secrets/{mount}/{Key(path)}{Version(version)}", cancellationToken);

    public Task<Secret<JsonElement>> ReadAsync(string path, long? version = null, CancellationToken cancellationToken = default) =>
        ReadAsync<JsonElement>(path, version, cancellationToken);

    public async Task<IReadOnlyList<string>> ListAsync(string directory = "", CancellationToken cancellationToken = default) =>
        (await client.JsonAsync<KeysResponse>(HttpMethod.Get, $"secrets/{Directory(directory)}?list=true", cancellationToken)
            .ConfigureAwait(false)).Keys;

    public async Task<IReadOnlyList<string>> BrowseAsync(string directory = "", CancellationToken cancellationToken = default) =>
        (await client.JsonAsync<KeysResponse>(HttpMethod.Get, $"secrets/{Directory(directory)}?browse=true", cancellationToken)
            .ConfigureAwait(false)).Keys;

    public Task<long?> CreateAsync<T>(string path, T data, long? cas = null, CancellationToken cancellationToken = default) =>
        WriteAsync(HttpMethod.Post, path, data, cas, cancellationToken);

    public Task<long?> UpdateAsync<T>(string path, T data, long? cas = null, CancellationToken cancellationToken = default) =>
        WriteAsync(HttpMethod.Put, path, data, cas, cancellationToken);

    private async Task<long?> WriteAsync<T>(HttpMethod method, string path, T data, long? cas, CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(method, $"secrets/{mount}/{Key(path)}", cancellationToken,
            new { data, cas }).ConfigureAwait(false);
        if (!response.Headers.TryGetValues("X-Vault-Secret-Version", out var versions))
        {
            if (mount == "kv") throw new InvalidDataException("Missing KV version header.");
            return null;
        }
        if (!long.TryParse(versions.Single(), NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
            throw new InvalidDataException("Invalid KV version header.");
        return version;
    }

    public Task DeleteAsync(string path, long? version = null, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Delete, $"secrets/{mount}/{Key(path)}{Version(version)}", cancellationToken);

    public Task<SecretHistory> HistoryAsync(string path, int? limit = null, string? before = null,
        CancellationToken cancellationToken = default) =>
        client.JsonAsync<SecretHistory>(HttpMethod.Get, $"secret-versions/{mount}/{Key(path)}" +
            Query.Build(("limit", limit), ("before", before)), cancellationToken);

    public Task UndeleteAsync(string path, long version, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Post, $"secret-versions/{mount}/{version.ToString(CultureInfo.InvariantCulture)}/{Key(path)}", cancellationToken);

    public Task DestroyAsync(string path, long version, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Delete, $"secret-versions/{mount}/{version.ToString(CultureInfo.InvariantCulture)}/{Key(path)}", cancellationToken);
}
