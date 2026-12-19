using System.ComponentModel.DataAnnotations;

namespace Vault.Api.Contracts.Requests.System;

public sealed record PostInitDeliveryRequest(
    [Range(1, 255)] int Threshold,
    [Required, MinLength(1), MaxLength(255)] InitShareRecipientRequest[] Recipients);

public sealed record InitShareRecipientRequest(
    Guid Id,
    [Required, MaxLength(1024)] string PublicKey,
    [Required, RegularExpression("[0-9a-f]{64}")] string RetrievalToken);

public sealed record PostAcknowledgeShareRequest(
    [Required, RegularExpression("[0-9a-f]{64}")] string Proof);
