using Vault.Sdk;

var address = Environment.GetEnvironmentVariable("VAULT_ADDR") ?? "http://localhost:5010";
using var vault = new VaultClient(address);
var status = await vault.System.GetSealStatusAsync();
Console.WriteLine($"Initialized = {status.Initialized}, sealed = {status.Sealed}");
