using Application_Layer.Common;
using Domain_Layer.Common;
using FakeItEasy;

namespace Test_Layer.TestDoubles;

/// <summary>
/// ADR 0005: klinikens anslutna Stripe-konto. Testerna använder ett fast konto
/// så att varje penningrörande anrop kan kontrolleras mot det.
/// </summary>
internal static class MerchantPaymentFakes
{
    public const string ConnectedAccountId = "acct_test_clinic";

    /// <summary>En klinik som får ta emot betalningar.</summary>
    public static IMerchantPaymentContext Connected()
    {
        var merchant = A.Fake<IMerchantPaymentContext>();
        A.CallTo(() => merchant.RequireConnectedAccountAsync())
            .Returns(OperationResult<string>.Success(ConnectedAccountId));
        return merchant;
    }

    /// <summary>En klinik utan aktivt konto — varje betalning ska stoppas.</summary>
    public static IMerchantPaymentContext NotConnected()
    {
        var merchant = A.Fake<IMerchantPaymentContext>();
        A.CallTo(() => merchant.RequireConnectedAccountAsync())
            .Returns(OperationResult<string>.Failure(
                MerchantPaymentContext.UnavailableMessage, OperationFailureType.Validation));
        return merchant;
    }
}
