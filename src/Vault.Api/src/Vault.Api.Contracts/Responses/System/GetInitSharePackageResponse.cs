namespace Vault.Api.Contracts.Responses.System;

public sealed record GetInitSharePackageResponse(string Algorithm, byte[] Ciphertext);
