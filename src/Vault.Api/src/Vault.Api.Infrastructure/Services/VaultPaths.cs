using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Infrastructure.Services;

public static class VaultPaths
{
    public static bool IsName(string? value) => value is { Length: > 0 and <= 64 } &&
        IsAlphaNumeric(value[0]) && value.All(c => IsAlphaNumeric(c) || c is '.' or '_' or '-');

    public static bool IsPath(string? value, int maxLength = 512) => value is { Length: > 0 } &&
        value.Length <= maxLength && value.Split('/').All(IsName);

    public static string Name(string value) => IsName(value) ? value :
        throw new AccessException(AccessError.Invalid, "Invalid resource identifier.");

    public static (string Key, string CanonicalPath) ResolveSecret(string mount, string? path, bool allowRoot)
    {
        Name(mount);
        var key = path ?? "";
        var canonicalPath = key.Length == 0 ? mount : $"{mount}/{key}";
        if ((key.Length == 0 && !allowRoot) || !IsPath(canonicalPath))
            throw new AccessException(AccessError.Invalid, "Invalid secret path.");
        return (key, canonicalPath);
    }

    public static bool IsPolicyPath(string? value) => value == "*" ||
        (value?.EndsWith("/*", StringComparison.Ordinal) == true ? IsPath(value[..^2]) : IsPath(value));

    public static bool Allows(IEnumerable<PolicyRule> rules, string path, Capability capability) => rules.Any(rule =>
        (rule.Capabilities & capability) == capability && Matches(rule.Path, path, capability));

    private static bool Matches(string pattern, string path, Capability capability)
    {
        if (pattern == "*" || pattern == path) return true;
        if (!pattern.EndsWith("/*", StringComparison.Ordinal)) return false;
        return path.StartsWith(pattern[..^1], StringComparison.Ordinal) ||
               (capability == Capability.List && path == pattern[..^2]);
    }

    private static bool IsAlphaNumeric(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9';
}
