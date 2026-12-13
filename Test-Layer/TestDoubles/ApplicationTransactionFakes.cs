using Application_Layer.Interfaces;
using FakeItEasy;

namespace Test_Layer.TestDoubles;

internal static class ApplicationTransactionFakes
{
    public static IApplicationTransactionManager Create()
    {
        return Create(out _);
    }

    public static IApplicationTransactionManager Create(out IApplicationTransaction transaction)
    {
        var manager = A.Fake<IApplicationTransactionManager>();
        transaction = A.Fake<IApplicationTransaction>();
        A.CallTo(() => manager.BeginAsync(
                A<ApplicationTransactionIsolation>._,
                A<CancellationToken>._))
            .Returns(transaction);
        return manager;
    }

    public static ApplicationTransactionFakeContext CreateContext()
    {
        var manager = Create(out var transaction);
        return new ApplicationTransactionFakeContext(manager, transaction);
    }
}

internal sealed class ApplicationTransactionFakeContext
{
    private readonly IApplicationTransaction _transaction;

    public ApplicationTransactionFakeContext(
        IApplicationTransactionManager manager,
        IApplicationTransaction transaction)
    {
        Manager = manager;
        _transaction = transaction;
    }

    public IApplicationTransactionManager Manager { get; }

    public IApplicationTransaction GetTransaction() => _transaction;
}
