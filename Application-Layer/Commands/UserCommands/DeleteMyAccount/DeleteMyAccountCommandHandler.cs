using Application_Layer.Interfaces;
using Application_Layer.Common;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.UserCommands.DeleteMyAccount
{
    public class DeleteMyAccountCommandHandler : IRequestHandler<DeleteMyAccountCommand, OperationResult>
    {
        private readonly IUserRepository _userRepository;
        private readonly IFileService _fileService;
        private readonly IRefreshTokenService _refreshTokenService;
        private readonly ILogger<DeleteMyAccountCommandHandler> _logger;
        private readonly IAuditEventWriter _audit;
        private readonly IApplicationTransactionManager _transactions;

        public DeleteMyAccountCommandHandler(
            IUserRepository userRepository,
            IFileService fileService,
            IRefreshTokenService refreshTokenService,
            ILogger<DeleteMyAccountCommandHandler> logger,
            IAuditEventWriter audit,
            IApplicationTransactionManager transactions)
        {
            _userRepository = userRepository;
            _fileService = fileService;
            _refreshTokenService = refreshTokenService;
            _logger = logger;
            _audit = audit;
            _transactions = transactions;
        }

        public async Task<OperationResult> Handle(DeleteMyAccountCommand request, CancellationToken cancellationToken)
        {
            var user = await _userRepository.FindByIdAsync(request.UserId);
            if (user == null)
            {
                return OperationResult.Failure("User not found.", OperationFailureType.NotFound);
            }

            await using (var transaction = await _transactions.BeginAsync(
                ApplicationTransactionIsolation.ReadCommitted, cancellationToken))
            {
                // Identity, refresh tokens och audit använder samma scoped DbContext.
                // ADR 0015 gör hela databasmutationen atomisk trots flera SaveChanges.
                await _refreshTokenService.RevokeAllUserTokensAsync(
                    request.UserId, ipAddress: null, reason: "Account deleted");

                var result = await _userRepository.AnonymizeAndDeactivateAsync(request.UserId);
                if (!result.Successful)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return result;
                }

                await _audit.AppendRequiredAsync(new AuditEventDraft(
                    AuditActions.AccountAnonymized,
                    AuditTargetTypes.ApplicationUser,
                    request.UserId,
                    AuditOutcome.Success,
                    PlatformScoped: true), cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }

            // Blob Storage kan inte delta i SQL-transaktionen. Databasen är nu säkert
            // anonymiserad; blobben städas best-effort utan att återöppna kontot.
            if (!string.IsNullOrWhiteSpace(user.AvatarUrl))
            {
                try
                {
                    if (!OwnedFilePathPolicy.IsExternalUrl(user.AvatarUrl))
                    {
                        await _fileService.DeleteUserAvatarAsync(
                            new UserAvatarOwner(request.UserId),
                            user.AvatarUrl,
                            cancellationToken);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Could not delete avatar blob {BlobPath} after account deletion for {UserId}",
                        user.AvatarUrl, request.UserId);
                }
            }

            return OperationResult.Success();
        }
    }
}
