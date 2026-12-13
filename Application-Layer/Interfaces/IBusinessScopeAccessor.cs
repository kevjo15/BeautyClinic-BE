using Application_Layer.Common;

namespace Application_Layer.Interfaces;

public interface IBusinessScopeAccessor
{
    ResolvedBusinessScope Current { get; }
}

public interface IBusinessScopeInitializer
{
    bool IsInitialized { get; }
    void Initialize(ResolvedBusinessScope scope);
}
