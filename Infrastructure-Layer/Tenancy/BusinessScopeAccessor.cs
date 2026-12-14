using Application_Layer.Common;
using Application_Layer.Interfaces;

namespace Infrastructure_Layer.Tenancy;

public sealed class BusinessScopeAccessor : IBusinessScopeAccessor, IBusinessScopeInitializer
{
    private ResolvedBusinessScope? _current;

    public ResolvedBusinessScope Current => _current
        ?? throw new BusinessScopeUnavailableException(
            "A server-resolved business scope is required for this operation.");

    public bool IsInitialized => _current != null;

    public void Initialize(ResolvedBusinessScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        if (_current == scope)
        {
            return;
        }

        if (_current != null)
        {
            throw new InvalidOperationException("The business scope has already been initialized.");
        }

        _current = scope;
    }
}
