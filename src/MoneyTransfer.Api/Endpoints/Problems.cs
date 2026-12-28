using System.Text.Json;

using Microsoft.AspNetCore.Http.HttpResults;

using MoneyTransfer.Domain;

namespace MoneyTransfer.Api.Endpoints;

/// <summary>RFC 9457 problem details with a stable, machine-readable <c>code</c>.</summary>
public static class Problems
{
    public static ProblemHttpResult Create(
        int status, string code, string detail, Dictionary<string, object?>? extensions = null)
    {
        extensions ??= [];
        extensions["code"] = code;
        return TypedResults.Problem(detail, statusCode: status, extensions: extensions);
    }

    /// <summary>Also used for accounts of other customers, so that the API does not reveal which ids exist.</summary>
    public static ProblemHttpResult NotFound(string what) =>
        Create(StatusCodes.Status404NotFound, $"{what}_not_found", $"This {what} does not exist or is not yours.");

    public static ProblemHttpResult Rejected(Transfer transfer)
    {
        var reason = transfer.RejectionReason!.Value;
        return Create(
            StatusCodes.Status422UnprocessableEntity,
            JsonNamingPolicy.SnakeCaseLower.ConvertName(reason.ToString()),
            Describe(reason),
            new Dictionary<string, object?> { ["transferId"] = transfer.Id });
    }

    private static string Describe(RejectionReason reason) => reason switch
    {
        RejectionReason.DestinationNotFound => "No account has this IBAN.",
        RejectionReason.SameAccount => "The source and destination accounts are the same.",
        RejectionReason.CurrencyMismatch => "Both accounts must use the currency of the transfer.",
        RejectionReason.SourceAccountFrozen => "The source account is frozen.",
        RejectionReason.DestinationAccountFrozen => "The destination account cannot receive money.",
        RejectionReason.PerTransferLimitExceeded => "The amount is above the limit for one transfer.",
        RejectionReason.DailyLimitExceeded => "The amount is above the remaining daily limit.",
        RejectionReason.InsufficientFunds => "The balance does not cover the amount.",
        RejectionReason.AlreadyReversed => "This transfer was already reversed.",
        _ => "The transfer was rejected.",
    };
}