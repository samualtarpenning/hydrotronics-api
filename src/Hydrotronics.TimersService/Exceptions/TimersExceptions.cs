namespace Hydrotronics.TimersService.Exceptions;

public sealed class TimersNotFoundException(string message) : Exception(message);

public sealed class TimersConflictException : Exception
{
    public TimersConflictException(string message, IReadOnlyList<Guid>? conflictingRuleIds = null, IReadOnlyDictionary<string, string[]>? errors = null)
        : base(message)
    {
        ConflictingRuleIds = conflictingRuleIds ?? [];
        Errors = errors;
    }

    public IReadOnlyList<Guid> ConflictingRuleIds { get; }
    public IReadOnlyDictionary<string, string[]>? Errors { get; }
}

public sealed class TimersValidationException : Exception
{
    public TimersValidationException(string message, IReadOnlyDictionary<string, string[]>? errors = null)
        : base(message)
    {
        Errors = errors;
    }

    public IReadOnlyDictionary<string, string[]>? Errors { get; }
}
