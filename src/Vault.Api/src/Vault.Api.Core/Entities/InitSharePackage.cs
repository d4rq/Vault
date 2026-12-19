namespace Vault.Api.Core.Entities;

public sealed record InitShareRecipient(Guid Id, string PublicKey, string RetrievalToken);

public sealed record InitSharePackage(Guid RecipientId, byte[] RetrievalHash, byte[] AcknowledgementHash, byte[]? Ciphertext);
