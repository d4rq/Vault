using System.Globalization;

namespace Vault.Sdk;

internal static class Query
{
    internal static string Build(params (string Name, object? Value)[] parameters)
    {
        var parts = new List<string>();
        foreach (var (name, value) in parameters)
        {
            if (value is null) continue;
            var text = value is DateTimeOffset instant ? instant.ToString("O", CultureInfo.InvariantCulture)
                : Convert.ToString(value, CultureInfo.InvariantCulture)!;
            parts.Add(name + "=" + Uri.EscapeDataString(text));
        }
        return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
    }
}

public sealed record AuditQuery(int Limit = 100, string? Before = null, string? Through = null,
    string? Subject = null, string? Method = null, string? Path = null, int? StatusCode = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null);

public sealed class AuditClient
{
    private readonly VaultClient client;
    internal AuditClient(VaultClient client) => this.client = client;

    public Task<AuditPage> SearchAsync(AuditQuery? query = null, CancellationToken cancellationToken = default)
    {
        query ??= new();
        var filter = Query.Build(("limit", query.Limit), ("before", query.Before), ("through", query.Through),
            ("subject", query.Subject), ("method", query.Method), ("path", query.Path), ("statusCode", query.StatusCode),
            ("from", query.From), ("to", query.To));
        return client.JsonAsync<AuditPage>(HttpMethod.Get, "sys/audit" + filter, cancellationToken);
    }
}
