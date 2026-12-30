using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayProof.Domain.Common;

namespace PayProof.Api.Endpoints;

public static class Http
{
    /// <summary>One place decides which status code each kind of failure gets.</summary>
    public static IResult ToHttp<T>(this Result<T> result, Func<T, IResult>? onSuccess = null) =>
        result.IsSuccess ? (onSuccess ?? (v => TypedResults.Ok(v)))(result.Value) : Problem(result.Error!);

    public static IResult Problem(Error error) => Results.Problem(
        title: error.Message,
        statusCode: error.Kind switch
        {
            ErrorKind.Validation => StatusCodes.Status400BadRequest,
            ErrorKind.Unauthorized => StatusCodes.Status401Unauthorized,
            ErrorKind.Forbidden => StatusCodes.Status403Forbidden,
            ErrorKind.NotFound => StatusCodes.Status404NotFound,
            ErrorKind.Conflict => StatusCodes.Status409Conflict,
            ErrorKind.Stale => StatusCodes.Status412PreconditionFailed,
            _ => StatusCodes.Status500InternalServerError
        },
        extensions: new Dictionary<string, object?> { ["code"] = error.Code });

    public static string ToETag(byte[] version) => $"\"{Convert.ToBase64String(version)}\"";

    /// <summary>Reads If-Match. Returns false when it is missing, so nobody can approve without saying which version they saw.</summary>
    public static bool TryGetVersion(this HttpRequest request, out byte[] version)
    {
        version = new byte[8];
        var header = request.Headers.IfMatch.ToString().Trim('"');
        return Convert.TryFromBase64String(header, version, out var length) && length == 8;
    }

    public static IResult VersionRequired() => Results.Problem(
        title: "Send the If-Match header with the ETag you received.", statusCode: StatusCodes.Status428PreconditionRequired);
}

/// <summary>Turns known exceptions into clear answers. Everything else becomes a plain 500 without internal details.</summary>
public sealed class ExceptionToProblem : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        IResult? result = exception switch
        {
            ValidationException v => Results.ValidationProblem(v.Errors.GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray())),
            DbUpdateConcurrencyException => Http.Problem(Error.Stale()),
            // 2601 and 2627: a unique index refused the row, so another request got there first.
            DbUpdateException { InnerException: SqlException { Number: 2601 or 2627 } } =>
                Http.Problem(Error.Conflict("ALREADY_EXISTS", "The same thing was saved a moment ago. Reload to see it.")),
            BadHttpRequestException bad => Results.Problem(title: "The request could not be read.", statusCode: bad.StatusCode),
            _ => null
        };
        if (result is null) return false;
        await result.ExecuteAsync(http);
        return true;
    }
}
