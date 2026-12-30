using System.Diagnostics;
using FluentValidation;
using Microsoft.Extensions.Logging;

namespace PayProof.Application.Behaviors;

// MediatR runs these around every handler, in the order they are registered:
// Logging -> Validation -> Transaction -> your handler.

public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> log)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var response = await next(ct);
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        // Only the request type is logged. Its content may hold passwords or money details.
        if (response is Result { IsFailure: true } failed)
            log.LogInformation("{Request} refused with {Code} in {Elapsed:0} ms", typeof(TRequest).Name, failed.Error!.Code, elapsed);
        else
            log.LogInformation("{Request} finished in {Elapsed:0} ms", typeof(TRequest).Name, elapsed);
        return response;
    }
}

public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var failures = new List<FluentValidation.Results.ValidationFailure>();
        foreach (var validator in validators)
            failures.AddRange((await validator.ValidateAsync(request, ct)).Errors);

        return failures.Count > 0 ? throw new ValidationException(failures) : await next(ct);
    }
}

public sealed class TransactionBehavior<TRequest, TResponse>(IPayProofDb db)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct) =>
        request is ICommand<TResponse>
            ? db.InTransactionAsync(() => next(ct), ct)
            : next(ct);
}
