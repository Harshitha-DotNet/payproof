namespace PayProof.Domain.Common;

/// <summary>What kind of failure happened. The API turns each kind into one HTTP status code.</summary>
public enum ErrorKind { Validation, NotFound, Conflict, Forbidden, Stale, Unauthorized }

public sealed record Error(string Code, string Message, ErrorKind Kind)
{
    public static Error Validation(string code, string message) => new(code, message, ErrorKind.Validation);
    public static Error NotFound(string what) => new("NOT_FOUND", $"{what} was not found.", ErrorKind.NotFound);
    public static Error Conflict(string code, string message) => new(code, message, ErrorKind.Conflict);
    public static Error Forbidden(string code, string message) => new(code, message, ErrorKind.Forbidden);
    public static Error Unauthorized(string message) => new("UNAUTHORIZED", message, ErrorKind.Unauthorized);
    public static Error Stale() => new("STALE", "Someone changed this record after you opened it. Reload and try again.", ErrorKind.Stale);
}

/// <summary>
/// The outcome of an operation that can fail for an expected business reason.
/// Exceptions are kept for unexpected faults such as a lost database connection.
/// </summary>
public class Result
{
    protected Result(Error? error) => Error = error;

    public Error? Error { get; }
    public bool IsSuccess => Error is null;
    public bool IsFailure => Error is not null;

    public static Result Success() => new(null);
    public static implicit operator Result(Error error) => new(error);
}

public sealed class Result<T> : Result
{
    private readonly T? _value;

    private Result(T value) : base(null) => _value = value;
    private Result(Error error) : base(error) { }

    public T Value => IsSuccess ? _value! : throw new InvalidOperationException($"No value: {Error!.Code}");

    public static implicit operator Result<T>(T value) => new(value);
    public static implicit operator Result<T>(Error error) => new(error);
}
