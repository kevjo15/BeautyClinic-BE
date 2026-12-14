namespace Application_Layer.Common;

public sealed class BusinessScopeUnavailableException : Exception
{
    public BusinessScopeUnavailableException(string message) : base(message)
    {
    }
}

public sealed class BusinessAccessDeniedException : Exception
{
    public BusinessAccessDeniedException(string message) : base(message)
    {
    }
}

public sealed class BusinessConflictException(string message) : Exception(message);
