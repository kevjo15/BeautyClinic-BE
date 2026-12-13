using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.PaymentCommands.CreatePaymentIntent
{
    public class CreatePaymentIntentCommandHandler
        : IRequestHandler<CreatePaymentIntentCommand, OperationResult<PaymentIntentResponseDTO>>
    {
        private readonly IUserRepository _userRepository;
        private readonly IServiceRepository _serviceRepository;
        private readonly IStripePaymentService _stripe;
        private readonly IConfiguration _configuration;
        private readonly ILogger<CreatePaymentIntentCommandHandler> _logger;

        public CreatePaymentIntentCommandHandler(
            IUserRepository userRepository,
            IServiceRepository serviceRepository,
            IStripePaymentService stripe,
            IConfiguration configuration,
            ILogger<CreatePaymentIntentCommandHandler> logger,
            IMerchantPaymentContext merchant,
            IPaymentCustomerProvider paymentCustomers,
            IBusinessScopeAccessor scopeAccessor, ILocationStaffRepository staff,
            IEmployeeServiceEligibilityRepository eligibility, IWorkingTimeService workingTime)
        {
            _userRepository = userRepository;
            _serviceRepository = serviceRepository;
            _stripe = stripe;
            _configuration = configuration;
            _logger = logger;
            _merchant = merchant;
            _paymentCustomers = paymentCustomers;
            _scopeAccessor = scopeAccessor;
            _staff = staff; _eligibility = eligibility; _workingTime = workingTime;
        }

        private readonly IMerchantPaymentContext _merchant;
        private readonly IPaymentCustomerProvider _paymentCustomers;
        private readonly IBusinessScopeAccessor _scopeAccessor;
        private readonly ILocationStaffRepository _staff;
        private readonly IEmployeeServiceEligibilityRepository _eligibility;
        private readonly IWorkingTimeService _workingTime;

        public async Task<OperationResult<PaymentIntentResponseDTO>> Handle(
            CreatePaymentIntentCommand request, CancellationToken cancellationToken)
        {
            // ADR 0005: klinikens anslutna konto krävs för direct charges.
            var connectedAccount = await _merchant.RequireConnectedAccountAsync();
            if (!connectedAccount.Successful)
            {
                return OperationResult<PaymentIntentResponseDTO>.Failure(
                    connectedAccount.Error!, connectedAccount.FailureType!.Value);
            }

            var user = await _userRepository.FindByIdAsync(request.UserId);
            if (user == null)
            {
                return OperationResult<PaymentIntentResponseDTO>.Failure("User not found.", OperationFailureType.NotFound);
            }

            var service = await _serviceRepository.GetServiceByIdAsync(request.ServiceId);
            if (service == null)
            {
                return OperationResult<PaymentIntentResponseDTO>.Failure("Behandlingen hittades inte.", OperationFailureType.NotFound);
            }

            if (service.Duration <= TimeSpan.Zero || string.IsNullOrWhiteSpace(request.EmployeeId) ||
                request.StartTime <= SwedishTime.Now || !await _staff.IsActiveEmployeeAsync(request.EmployeeId) ||
                !await _eligibility.IsEligibleAsync(request.EmployeeId, service.Id) ||
                !await _workingTime.IsWithinWorkingTimeAsync(request.EmployeeId, request.StartTime, request.StartTime.Add(service.Duration)))
                return OperationResult<PaymentIntentResponseDTO>.Failure("Den valda tiden är inte längre tillgänglig.");

            try
            {
                var customerId = await _paymentCustomers.EnsureAsync(
                    connectedAccount.Data!, user, cancellationToken);

                var currency = _configuration["Stripe:Currency"] ?? "sek";
                var amountKr = service.Price;

                var intent = await _stripe.CreatePaymentIntentAsync(
                    connectedAccount.Data!, customerId, PaymentAmounts.ToMinorUnit(amountKr), currency,
                    $"Betalning för {service.Name}",
                    // Bokningsuppgifter i metadatan → betalningen kan stämmas av till en
                    // bokning via /payment-return ELLER webhook (orphan-skydd).
                    new Dictionary<string, string>
                    {
                        ["userId"] = user.Id,
                        ["serviceId"] = service.Id.ToString(),
                        ["employeeId"] = request.EmployeeId ?? string.Empty,
                        ["startTime"] = request.StartTime.ToString("o"),
                        ["endTime"] = request.StartTime.Add(service.Duration).ToString("o"),
                        ["tenantId"] = _scopeAccessor.Current.TenantId.ToString(),
                        ["organizationId"] = _scopeAccessor.Current.OrganizationId.ToString(),
                        // Salongen kunden faktiskt bokar på. Servern stämplar den
                        // ur det upplösta scopet — klienten väljer den aldrig, lika
                        // lite som den väljer pris. Webhooken bär ingen
                        // X-Booking-Location och skulle annars falla tillbaka på
                        // standardsalongen.
                        ["locationId"] = _scopeAccessor.Current.LocationId.ToString(),
                    },
                    cancellationToken);

                return OperationResult<PaymentIntentResponseDTO>.Success(new PaymentIntentResponseDTO
                {
                    ClientSecret = intent.ClientSecret,
                    Amount = amountKr,
                    ConnectedAccountId = connectedAccount.Data!,
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create Stripe PaymentIntent for user {UserId}", request.UserId);
                return OperationResult<PaymentIntentResponseDTO>.Failure("Kunde inte förbereda betalningen. Försök igen.");
            }
        }
    }
}
