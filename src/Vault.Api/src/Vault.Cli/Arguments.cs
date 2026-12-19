using System.Globalization;

namespace Vault.Cli;

internal sealed class UsageException(string message) : ArgumentException(message);

internal sealed class Arguments
{
    // One line per command. Optional values are in brackets.
    private const string Usage = """
        status
        ready
        init --shares N --threshold N
        unseal
        seal
        bootstrap-admin
        recover --shares N
        capabilities [PATH] [--directory]
        login [--method token|userpass|approle] [--username NAME] [--token-only]
        kv get PATH [--version N] [--mount NAME]
        kv list [DIR] [--mount NAME]
        kv browse [DIR] [--mount NAME]
        kv put PATH DATA [--cas N] [--mount NAME]
        kv create PATH DATA [--cas N] [--mount NAME]
        kv update PATH DATA [--cas N] [--mount NAME]
        kv history PATH [--limit N] [--before N] [--mount NAME]
        kv delete PATH [--version N] [--mount NAME]
        kv undelete PATH --version N [--mount NAME]
        kv destroy PATH --version N [--mount NAME]
        approle list
        approle create NAME [--ttl N]
        approle get NAME
        approle enable NAME
        approle disable NAME
        approle secret-id NAME [--ttl N] [--uses N]
        approle revoke NAME ACCESSOR
        user list
        user get NAME
        user create NAME
        user enable NAME
        user disable NAME
        user delete NAME
        user rotate NAME
        user revoke NAME
        user password NAME
        user delete-password NAME
        role list
        role get NAME
        role create NAME
        role update NAME DESCRIPTION
        role delete NAME
        role bind-policy ROLE POLICY
        role unbind-policy ROLE POLICY
        role bind-subject ROLE TYPE/NAME
        role unbind-subject ROLE TYPE/NAME
        policy list
        policy get NAME
        policy write NAME DATA
        policy delete NAME
        audit list [--limit N] [--before N] [--through N] [--subject NAME] [--method VERB] [--path PATH] [--status N] [--from DATE] [--to DATE]
        """;

    public const string Help = """
        vault КОМАНДА [--json]
        VAULT_ADDR задаёт адрес API (http://localhost:5010), VAULT_TOKEN — bearer.
        DATA принимает @файл.json или - для чтения JSON из stdin.
        Пароли, доли и реквизиты входа вводятся скрыто или построчно через stdin.
        Сроки задаются в секундах. Справка доступна через --help.

        """ + "\n" + Usage;

    private readonly Dictionary<string, string> options = new();
    public string Command { get; private set; } = "";
    public string First { get; private set; } = "";
    public string Second { get; private set; } = "";
    public bool Has(string key) => options.ContainsKey(key);
    public string? Get(string key) => options.GetValueOrDefault(key);
    public long? Number(string key) => Get(key) is { } text
        ? long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture) : null;
    public int? Integer(string key) => checked((int?)Number(key));

    public static Arguments Parse(string[] args)
    {
        var input = new Arguments();
        var words = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith('-') || arg == "-")
            {
                words.Add(arg);
                continue;
            }
            var parts = arg.TrimStart('-').Split('=', 2);
            var key = parts[0];
            if (key == "format" && parts is [_, "json"])
            {
                input.options["json"] = "";
                continue;
            }
            if (key.Length == 0) throw new UsageException("Пропущено имя параметра.");
            var flag = key is "json" or "token-only" or "directory";
            if (flag && parts.Length > 1) throw new UsageException("Флаг указан с лишним значением.");
            string value = "";
            if (!flag)
            {
                if (parts.Length == 2) value = parts[1];
                else if (++i < args.Length && !args[i].StartsWith('-')) value = args[i];
                if (value.Length == 0) throw new UsageException("Пропущено значение параметра.");
            }
            if (!input.options.TryAdd(key, value)) throw new UsageException("Параметр указан дважды.");
        }

        var count = words.FirstOrDefault() is "kv" or "approle" or "role" or "user" or "policy" or "audit" ? 2 : 1;
        input.Command = string.Join(' ', words.Take(count));
        foreach (var line in Usage.Split('\n', StringSplitOptions.TrimEntries))
        {
            var fields = line.Split(' ');
            if (words.Count < count || string.Join(' ', fields.Take(count)) != input.Command) continue;
            var parameters = fields.Skip(count).TakeWhile(f => !f.Contains("--")).ToArray();
            var allowed = fields.Where(f => f.Contains("--")).Select(f => f.Trim('[', ']', '-')).Append("json");
            if (words.Count - count < parameters.Count(f => !f.StartsWith('[')) ||
                words.Count - count > parameters.Length || input.options.Keys.Except(allowed).Any() ||
                fields.Where(f => f.StartsWith("--")).Any(f => !input.Has(f[2..])))
                throw new UsageException($"Использование: vault {line}");
            input.First = words.ElementAtOrDefault(count) ?? "";
            input.Second = words.ElementAtOrDefault(count + 1) ?? "";
            return input;
        }
        throw new UsageException("Неизвестная команда. См. vault --help.");
    }
}
