namespace MoneyTransfer.Api.Endpoints;

/// <summary>Every endpoint that moves money refuses requests without a usable Idempotency-Key header.</summary>
public sealed class IdempotencyKeyFilter : IEndpointFilter
{
    public const string Header = "Idempotency-Key";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var key = context.HttpContext.Request.Headers[Header].ToString();
        if (key.Length is < 8 or > 64 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return Problems.Create(
                StatusCodes.Status400BadRequest,
                "idempotency_key_required",
                $"Send an {Header} header with 8 to 64 letters, digits, '-' or '_'. A UUID is a good choice.");
        }

        return await next(context);
    }
}