namespace Campuchia;

public sealed record ReceivingRequest(long Revision, string Environment);

public sealed record RecipientEdit(long Revision, string Environment, string? Beneficiary, string? AccountNumber);

public sealed record CredentialEdit(long Revision, string Environment, string? ApiToken, string? WebhookSecret);

public sealed record RecipientConfirmation(long Revision, string Environment, string AttemptId);
