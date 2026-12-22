namespace Hydrotronics.TimersService.Exceptions;

public sealed class TimersNotFoundException(string message) : Exception(message);

public sealed class TimersConflictException(string message) : Exception(message);

public sealed class TimersValidationException(string message) : Exception(message);
