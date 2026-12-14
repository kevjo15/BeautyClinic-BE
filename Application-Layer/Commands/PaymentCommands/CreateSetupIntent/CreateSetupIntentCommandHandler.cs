using Application_Layer.DTOs;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.PaymentCommands.CreateSetupIntent
{
    public class CreateSetupIntentCommandHandler
        : IRequestHandler<CreateSetupIntentCommand, OperationResult<SetupIntentResponseDTO>>
    {
        private readonly IUserRepository _userRepository;
        private readonly IStripePaymentService _stripe;
        private readonly ILogger<CreateSetupIntentCommandHandler> _logger;
        private readonly IMerchantPaymentContext _merchant;
        private readonly IPaymentCustomerProvider _paymentCustomers;

        public CreateSetupIntentCommandHandler(
            IUserRepository userRepository,
            IStripePaymentService stripe,
            ILogger<CreateSetupIntentCommandHandler> logger,
            IMerchantPaymentContext merchant,
            IPaymentCustomerProvider paymentCustomers)
        {
            _userRepository = userRepository;
            _stripe = stripe;
            _logger = logger;
            _merchant = merchant;
            _paymentCustomers = paymentCustomers;
        }

        public async Task<OperationResult<SetupIntentResponseDTO>> Handle(
            CreateSetupIntentCommand request, CancellationToken cancellationToken)
        {
            // ADR 0005: klinikens anslutna konto krävs. Saknas det misslyckas
            // betalningen synligt i stället för att gå till plattformen.
            var connectedAccount = await _merchant.RequireConnectedAccountAsync();
            if (!connectedAccount.Successful)
            {
                return OperationResult<SetupIntentResponseDTO>.Failure(
                    connectedAccount.Error!, connectedAccount.FailureType!.Value);
            }

            var user = await _userRepository.FindByIdAsync(request.UserId);
            if (user == null)
            {
                return OperationResult<SetupIntentResponseDTO>.Failure("User not found.", OperationFailureType.NotFound);
            }

            try
            {
                var customerId = await _paymentCustomers.EnsureAsync(
                    connectedAccount.Data!, user, cancellationToken);
                var clientSecret = await _stripe.CreateSetupIntentAsync(
                    connectedAccount.Data!, customerId, cancellationToken);
                return OperationResult<SetupIntentResponseDTO>.Success(
                    new SetupIntentResponseDTO
                    {
                        ClientSecret = clientSecret,
                        ConnectedAccountId = connectedAccount.Data!,
                    });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create Stripe SetupIntent for user {UserId}", request.UserId);
                return OperationResult<SetupIntentResponseDTO>.Failure("Kunde inte förbereda kortbetalning. Försök igen.");
            }
        }
    }
}
