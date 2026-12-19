namespace Vault.Api.Web;

internal static class BootstrapDelivery
{
    public static void Deliver(string? file, string? initToken, string? adminToken)
    {
        if (initToken is null && adminToken is null) return;
        if (file is null)
        {
            Write(Console.Out, initToken, adminToken);
            return;
        }

        if (!Path.IsPathFullyQualified(file))
            throw new InvalidOperationException("Vault:BootstrapFile must be an absolute path.");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(new FileStream(file, options));
        Write(writer, initToken, adminToken);
    }

    private static void Write(TextWriter output, string? init, string? admin)
    {
        if (init is not null) output.WriteLine($"Vault bootstrap token (single use, valid until restart): {init}");
        if (admin is not null) output.WriteLine($"Vault admin bootstrap token (single use, valid until restart): {admin}");
    }
}
