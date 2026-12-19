using System.Globalization;
using System.Text;
using System.Text.Json;
using Vault.Sdk;

namespace Vault.Cli;

internal sealed class Commands(VaultClient vault, Arguments input, CancellationToken ct)
{
    private string First => input.First;
    private string Second => input.Second;

    public async Task<object> RunAsync()
    {
        switch (input.Command)
        {
            case "status": return await vault.System.GetSealStatusAsync(ct);
            case "ready": return await vault.System.GetReadinessAsync(ct);
            case "login": return await LoginAsync();
            case "init":
                var shares = Count("shares");
                var threshold = Count("threshold");
                if (threshold > shares) throw new UsageException("Порог превышает количество долей.");
                return await vault.System.InitializeAsync(ReadSecret("Bootstrap-токен"), shares, threshold, ct);
            case "unseal": return await vault.System.UnsealAsync(ReadSecret("Доля ключа"), ct);
            case "seal": await vault.System.SealAsync(ct); break;
            case "bootstrap-admin": return await vault.System.BootstrapAdministratorAsync(ReadSecret("Bootstrap-токен администратора"), ct);
            case "recover":
                var quorum = new string[Count("shares")];
                for (int i = 0; i < quorum.Length; i++) quorum[i] = ReadSecret($"Доля {i + 1}");
                return await vault.System.RecoverAdministratorAsync(quorum, ct);
            case "capabilities":
                return await vault.System.GetCapabilitiesAsync(First.Length == 0 ? null : First, input.Has("directory"), ct);
            case "audit list":
                var query = new AuditQuery(input.Integer("limit") ?? 100, input.Get("before"), input.Get("through"),
                    input.Get("subject"), input.Get("method"), input.Get("path"), input.Integer("status"), Date("from"), Date("to"));
                return await vault.Audit.SearchAsync(query, ct);
            default:
                if (input.Command.StartsWith("kv ", StringComparison.Ordinal)) return await KvAsync();
                return await AccessAsync();
        }
        return new { ok = true };
    }

    private int Count(string option) => input.Integer(option) is int n and >= 1 and <= 255
        ? n : throw new UsageException("Укажите число от 1 до 255.");

    private DateTimeOffset? Date(string key)
    {
        if (input.Get(key) is not { } value) return null;
        string[] formats = ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];
        if ((!value.EndsWith('Z') && (value.Length < 6 || value[^6] is not ('+' or '-'))) ||
            !DateTimeOffset.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new UsageException("Укажите дату ISO 8601 с часовым поясом.");
        return date;
    }

    private async Task<object> LoginAsync()
    {
        var method = input.Get("method") ?? "token";
        if (input.Has("username") && method != "userpass")
            throw new UsageException("--username используется только с Userpass.");
        if (input.Has("token-only") && (method == "token" || input.Has("json")))
            throw new UsageException("--token-only используется с Userpass или AppRole без --json.");
        switch (method)
        {
            case "token":
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VAULT_TOKEN")))
                    vault.SetToken(ReadSecret("Bearer-токен"));
                return await vault.System.GetCapabilitiesAsync(cancellationToken: ct);
            case "userpass":
                var username = input.Get("username") ?? ReadSecret("Имя пользователя");
                return await vault.Auth.Userpass.LoginAsync(username, ReadSecret("Пароль"), ct);
            case "approle":
                return await vault.Auth.AppRole.LoginAsync(ReadSecret("RoleID"), ReadSecret("SecretID"), ct);
            default: throw new UsageException("Допустимые методы входа: token, userpass, approle.");
        }
    }

    private async Task<object> KvAsync()
    {
        var kv = input.Get("mount") is { } mount ? vault.AtMount(mount) : vault.Kv;
        var version = input.Number("version");
        var directory = First.EndsWith('/') ? First[..^1] : First;
        switch (input.Command)
        {
            case "kv get": return await kv.ReadAsync(First, version, ct);
            case "kv list": return await kv.ListAsync(directory, ct);
            case "kv browse": return await kv.BrowseAsync(directory, ct);
            case "kv history": return await kv.HistoryAsync(First, input.Integer("limit"), input.Get("before"), ct);
            case "kv delete": await kv.DeleteAsync(First, version, ct); break;
            case "kv undelete": await kv.UndeleteAsync(First, version!.Value, ct); break;
            case "kv destroy": await kv.DestroyAsync(First, version!.Value, ct); break;
            default:
                var cas = input.Number("cas");
                var data = await ReadObjectAsync();
                return new { version = await WriteAsync(kv, data, cas) };
        }
        return new { ok = true };
    }

    private async Task<long?> WriteAsync(KvClient kv, JsonElement data, long? cas)
    {
        if (input.Command == "kv update") return await kv.UpdateAsync(First, data, cas, ct);
        try
        {
            return await kv.CreateAsync(First, data, cas, ct);
        }
        catch (VaultException error) when (input.Command == "kv put" &&
            error.ProblemType == "urn:vault-api:problem:secret-exists")
        {
            return await kv.UpdateAsync(First, data, cas, ct);
        }
    }

    private async Task<object> AccessAsync()
    {
        var appRole = vault.Auth.AppRole;
        switch (input.Command)
        {
            case "approle list": return await appRole.ListAsync(ct);
            case "approle get": return await appRole.GetAsync(First, ct);
            case "approle create": return await appRole.CreateAsync(First, input.Integer("ttl") ?? 900, ct);
            case "approle enable": await appRole.SetEnabledAsync(First, true, ct); break;
            case "approle disable": await appRole.SetEnabledAsync(First, false, ct); break;
            case "approle secret-id": return await appRole.IssueSecretIdAsync(First, input.Integer("ttl") ?? 3600, input.Integer("uses") ?? 1, ct);
            case "approle revoke": await appRole.RevokeSecretIdAsync(First, Guid.Parse(Second), ct); break;
            case "user list": return await vault.Users.ListAsync(ct);
            case "user get": return await vault.Users.GetAsync(First, ct);
            case "user create": return await vault.Users.CreateAsync(First, ct);
            case "user enable": await vault.Users.UpdateAsync(First, true, cancellationToken: ct); break;
            case "user disable": await vault.Users.UpdateAsync(First, false, cancellationToken: ct); break;
            case "user delete": await vault.Users.DeleteAsync(First, ct); break;
            case "user rotate": return await vault.Users.RotateTokenAsync(First, ct);
            case "user revoke": await vault.Users.RevokeTokenAsync(First, ct); break;
            case "user password": await vault.Auth.Userpass.SetPasswordAsync(First, ReadSecret("Новый пароль"), ct); break;
            case "user delete-password": await vault.Auth.Userpass.DeletePasswordAsync(First, ct); break;
            case "role list": return await vault.Roles.ListAsync(ct);
            case "role get": return await vault.Roles.GetAsync(First, ct);
            case "role create": await vault.Roles.CreateAsync(First, ct); break;
            case "role update": await vault.Roles.UpdateAsync(First, Second, ct); break;
            case "role delete": await vault.Roles.DeleteAsync(First, ct); break;
            case "role bind-policy": await vault.Roles.BindPolicyAsync(First, Second, ct); break;
            case "role unbind-policy": await vault.Roles.UnbindPolicyAsync(First, Second, ct); break;
            case "role bind-subject": await vault.Roles.BindSubjectAsync(First, ParseSubject(), ct); break;
            case "role unbind-subject": await vault.Roles.UnbindSubjectAsync(First, ParseSubject(), ct); break;
            case "policy list": return await vault.Policies.ListAsync(ct);
            case "policy get": return await vault.Policies.GetAsync(First, ct);
            case "policy delete": await vault.Policies.DeleteAsync(First, ct); break;
            case "policy write":
                var body = await ReadObjectAsync();
                if (!body.TryGetProperty("rules", out var rules) || rules.ValueKind != JsonValueKind.Array)
                    throw new UsageException("Ожидается объект с массивом rules.");
                await vault.Policies.WriteAsync(First, rules.Deserialize<PolicyRule[]>(JsonSerializerOptions.Web)!, ct);
                break;
            default: throw new UsageException("Неизвестная команда.");
        }
        return new { ok = true };
    }

    private Subject ParseSubject() => Second.Split('/') is [var type, var name]
        ? new Subject(type, name) : throw new UsageException("Укажите субъект в формате user/name или approle/name.");

    private async Task<JsonElement> ReadObjectAsync()
    {
        string json;
        if (Second.StartsWith('@') && Second.Length > 1) json = await File.ReadAllTextAsync(Second[1..], ct);
        else if (Second == "-") json = Console.IsInputRedirected
            ? await Console.In.ReadToEndAsync(ct) : ReadSecret("Объект JSON");
        else throw new UsageException("Для JSON укажите @файл или - для stdin.");
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new UsageException("Ожидается объект JSON.");
        return document.RootElement.Clone();
    }

    private string ReadSecret(string prompt)
    {
        ct.ThrowIfCancellationRequested();
        if (Console.IsInputRedirected)
            return Console.ReadLine() ?? throw new UsageException("Недостаточно строк во входном потоке.");
        Console.Error.Write($"{prompt}: ");
        var text = new StringBuilder();
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter) return text.ToString();
                if (key.Key == ConsoleKey.Backspace && text.Length > 0) text.Length--;
                else if (!char.IsControl(key.KeyChar)) text.Append(key.KeyChar);
            }
        }
        finally { Console.Error.WriteLine(); }
    }
}
