using Application_Layer.Common;
using Application_Layer.Interfaces;
using FakeItEasy;

namespace Test_Layer.TestDoubles;

internal static class BookingReviewFakes
{
    internal static readonly ResolvedBusinessScope Scope = new(Guid.Parse("f5e3376f-378f-4949-a590-994a04145323"), Guid.Parse("b8919099-0042-4e13-93ae-07301305255a"), Guid.Parse("1554fcbe-3b90-431b-b963-5475574b6d48"), null, null, null, null);
    internal static IBusinessScopeAccessor Accessor()
    {
        var fake = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => fake.Current).Returns(Scope);
        return fake;
    }
    internal static IBusinessScopeResolver Resolver()
    {
        var fake = A.Fake<IBusinessScopeResolver>();
        A.CallTo(() => fake.ResolveDefaultAsync(A<string?>._, A<CancellationToken>._)).Returns(Scope);
        return fake;
    }
    internal static IPaymentReconciliationLock PaymentLock()
    {
        var fake = A.Fake<IPaymentReconciliationLock>();
        A.CallTo(() => fake.AcquireAsync(A<string>._, A<string>._, A<CancellationToken>._)).Returns(new Lease());
        return fake;
    }
    internal static IBookingMutationLock MutationLock()
    {
        var fake = A.Fake<IBookingMutationLock>();
        A.CallTo(() => fake.AcquireAsync(A<Guid>._, A<CancellationToken>._)).Returns(new Lease());
        return fake;
    }
    private sealed class Lease : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
}
