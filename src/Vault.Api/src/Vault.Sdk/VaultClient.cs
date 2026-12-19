using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Vault.Sdk;

public sealed class VaultClient : IDisposable
{
    private readonly HttpClient http;
    private readonly bool ownsClient;
    private readonly Uri root;
    private volatile string? token;
    private bool disposed;

    public VaultClient(string address, string? token = null)
        : this(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { BaseAddress = new Uri(address, UriKind.Absolute) }, token)
    {
        ownsClient = true;
    }

    public VaultClient(HttpClient client, string? token = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (client.BaseAddress is not { Scheme: "http" or "https", Query: "", Fragment: "", UserInfo: "" } address)
            throw new ArgumentException("Expected an HTTP(S) base address without credentials, query or fragment.", nameof(client));
        http = client;
        root = new Uri(address.AbsoluteUri.TrimEnd('/') + "/v1/");
        if (token != null) SetToken(token);
        Auth = new(this);
        Kv = new(this, "kv");
        Users = new(this);
        Roles = new(this);
        Policies = new(this);
        System = new(this);
        Audit = new(this);
    }

    public AuthClient Auth { get; }
    public KvClient Kv { get; }
    public KvClient AtMount(string mount) => new(this, Name(mount));
    public UsersClient Users { get; }
    public RolesClient Roles { get; }
    public PoliciesClient Policies { get; }
    public SystemClient System { get; }
    public AuditClient Audit { get; }

    public void SetToken(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Any(c => c < '!' || c > '~')) throw new ArgumentException("Expected a bearer token.", nameof(value));
        token = value;
    }

    public void ClearToken() => token = null;

    internal static string Name(string value)
    {
        if (value is not { Length: > 0 and <= 64 } || !char.IsAsciiLetterOrDigit(value[0]) ||
            value.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not ('.' or '_' or '-')))
            throw new ArgumentException("Invalid Vault path segment.", nameof(value));
        return value;
    }

    internal async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, CancellationToken cancellationToken,
        object? body = null, bool authenticated = true, (string Name, string Value)? header = null, bool readiness = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using var request = new HttpRequestMessage(method, new Uri(root, path));
        if (authenticated && token is { } bearer)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (header is { } h) request.Headers.Add(h.Name, h.Value);
        if (body != null) request.Content = JsonContent.Create(body);
        var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode || (readiness && response.StatusCode == HttpStatusCode.ServiceUnavailable &&
            response.Content.Headers.ContentType?.MediaType == "application/json")) return response;
        using (response)
        {
            Problem? problem = null;
            if (response.Content.Headers.ContentType?.MediaType == "application/problem+json")
            {
                try { problem = await response.Content.ReadFromJsonAsync<Problem>(cancellationToken).ConfigureAwait(false); }
                catch (JsonException) { /* Keep the HTTP status when an intermediary returns malformed JSON. */ }
            }
            throw new VaultException(response.StatusCode, problem?.Type, problem?.Detail);
        }
    }

    private sealed record Problem(string? Type, string? Detail);

    internal async Task<T> JsonAsync<T>(HttpMethod method, string path, CancellationToken cancellationToken,
        object? body = null, bool authenticated = true, (string, string)? header = null, bool readiness = false)
    {
        using var response = await SendAsync(method, path, cancellationToken, body, authenticated, header, readiness)
            .ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken).ConfigureAwait(false)
            ?? throw new JsonException("Missing Vault response.");
    }

    internal async Task EmptyAsync(HttpMethod method, string path, CancellationToken cancellationToken,
        object? body = null, bool authenticated = true, (string, string)? header = null)
    {
        using var response = await SendAsync(method, path, cancellationToken, body, authenticated, header).ConfigureAwait(false);
    }

    public void Dispose()
    {
        disposed = true;
        ClearToken();
        if (ownsClient) http.Dispose();
    }
}

public sealed class VaultException(HttpStatusCode statusCode, string? type, string? detail)
    : HttpRequestException(detail ?? $"Vault returned HTTP {(int)statusCode}.", null, statusCode)
{
    public string? ProblemType { get; } = type;
    public string? Detail { get; } = detail;
}
