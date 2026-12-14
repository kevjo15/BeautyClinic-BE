using Application_Layer.Commands.UserCommands.DeleteMyAccount;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;
using Test_Layer.TestDoubles;

namespace Test_Layer.UserTests.UserUnitTests;

[TestFixture]
public class DeleteMyAccountCommandHandlerTests
{
    private IUserRepository _userRepository = null!;
    private IFileService _fileService = null!;
    private IRefreshTokenService _refreshTokenService = null!;
    private IAuditEventWriter _audit = null!;
    private ApplicationTransactionFakeContext _transactionContext = null!;
    private DeleteMyAccountCommandHandler _handler = null!;

    [SetUp]
    public void SetUp()
    {
        _userRepository = A.Fake<IUserRepository>();
        _fileService = A.Fake<IFileService>();
        _refreshTokenService = A.Fake<IRefreshTokenService>();
        _audit = A.Fake<IAuditEventWriter>();
        _transactionContext = ApplicationTransactionFakes.CreateContext();
        _handler = new DeleteMyAccountCommandHandler(
            _userRepository, _fileService, _refreshTokenService,
            NullLogger<DeleteMyAccountCommandHandler>.Instance, _audit, _transactionContext.Manager);
    }

    [Test]
    public async Task Handle_RevokesSessions_DeletesAvatar_AndAnonymizes()
    {
        var user = new UserModel { Id = "user-1", AvatarUrl = "images/avatars/user-1" };
        A.CallTo(() => _userRepository.FindByIdAsync("user-1")).Returns(user);
        A.CallTo(() => _userRepository.AnonymizeAndDeactivateAsync("user-1"))
            .Returns(OperationResult.Success());

        var result = await _handler.Handle(new DeleteMyAccountCommand("user-1"), CancellationToken.None);

        Assert.That(result.Successful, Is.True);
        A.CallTo(() => _fileService.DeleteUserAvatarAsync(
                A<UserAvatarOwner>.That.Matches(owner => owner.UserId == "user-1"),
                "images/avatars/user-1",
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _refreshTokenService.RevokeAllUserTokensAsync("user-1", A<string>._, A<string>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _userRepository.AnonymizeAndDeactivateAsync("user-1"))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _transactionContext.GetTransaction().CommitAsync(A<CancellationToken>._))
            .MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => _fileService.DeleteUserAvatarAsync(
                    A<UserAvatarOwner>._, A<string>._, A<CancellationToken>._))
                .MustHaveHappenedOnceExactly());
    }

    [Test]
    public async Task Handle_WhenUserMissing_ReturnsNotFound_AndDoesNothing()
    {
        A.CallTo(() => _userRepository.FindByIdAsync("missing")).Returns((UserModel?)null);

        var result = await _handler.Handle(new DeleteMyAccountCommand("missing"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.NotFound));
        });
        A.CallTo(() => _refreshTokenService.RevokeAllUserTokensAsync(A<string>._, A<string>._, A<string>._))
            .MustNotHaveHappened();
        A.CallTo(() => _userRepository.AnonymizeAndDeactivateAsync(A<string>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenAvatarDeletionFails_StillRevokesAndAnonymizes()
    {
        var user = new UserModel { Id = "user-1", AvatarUrl = "images/avatars/user-1" };
        A.CallTo(() => _userRepository.FindByIdAsync("user-1")).Returns(user);
        A.CallTo(() => _fileService.DeleteUserAvatarAsync(
                A<UserAvatarOwner>._,
                A<string>._,
                A<CancellationToken>._))
            .Throws(new InvalidOperationException("storage down"));
        A.CallTo(() => _userRepository.AnonymizeAndDeactivateAsync("user-1"))
            .Returns(OperationResult.Success());

        var result = await _handler.Handle(new DeleteMyAccountCommand("user-1"), CancellationToken.None);

        Assert.That(result.Successful, Is.True, "en trasig blob-radering får inte fälla kontoraderingen");
        A.CallTo(() => _refreshTokenService.RevokeAllUserTokensAsync("user-1", A<string>._, A<string>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _userRepository.AnonymizeAndDeactivateAsync("user-1"))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Handle_WhenNoAvatar_SkipsFileDeletion()
    {
        var user = new UserModel { Id = "user-1", AvatarUrl = null };
        A.CallTo(() => _userRepository.FindByIdAsync("user-1")).Returns(user);
        A.CallTo(() => _userRepository.AnonymizeAndDeactivateAsync("user-1"))
            .Returns(OperationResult.Success());

        var result = await _handler.Handle(new DeleteMyAccountCommand("user-1"), CancellationToken.None);

        Assert.That(result.Successful, Is.True);
        A.CallTo(() => _fileService.DeleteUserAvatarAsync(
                A<UserAvatarOwner>._,
                A<string>._,
                A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => _userRepository.AnonymizeAndDeactivateAsync("user-1")).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Account_deletion_audit_contains_user_id_and_no_pii_fields()
    {
        var user = new UserModel
        {
            Id = "user-1",
            FirstName = "Karin",
            LastName = "Karlsson",
            Email = "karin@example.com",
        };
        A.CallTo(() => _userRepository.FindByIdAsync("user-1")).Returns(user);
        A.CallTo(() => _userRepository.AnonymizeAndDeactivateAsync("user-1"))
            .Returns(OperationResult.Success());

        AuditEventDraft? required = null;
        A.CallTo(() => _audit.AppendRequiredAsync(A<AuditEventDraft>._, A<CancellationToken>._))
            .Invokes((AuditEventDraft draft, CancellationToken _) => required = draft);

        var result = await _handler.Handle(new DeleteMyAccountCommand("user-1"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(required, Is.Not.Null, "lyckad anonymisering måste skriva ett obligatoriskt auditbevis");
            Assert.That(required!.Action, Is.EqualTo(AuditActions.AccountAnonymized));
            Assert.That(required.TargetType, Is.EqualTo(AuditTargetTypes.ApplicationUser));
            Assert.That(required.TargetId, Is.EqualTo("user-1"));
            Assert.That(required.Metadata, Is.Null, "auditraden får inte bevara den PII som raderas");
            Assert.That(required.PlatformScoped, Is.True);
        });

        // PlatformScoped nollar tenant-stämpeln även när ett ambient scope finns —
        // kontoidentiteten är plattformsägd, inte tenantägd (ADR 0010/0011).
        var ambientScope = new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "user-1", null, null, null);
        var row = AuditEventFactory.Create(required!, ambientScope, null, DateTime.UtcNow, null);

        Assert.Multiple(() =>
        {
            Assert.That(row.TenantId, Is.Null);
            Assert.That(row.OrganizationId, Is.Null);
            Assert.That(row.LocationId, Is.Null);
            Assert.That(row.ActorId, Is.EqualTo("user-1"));
            Assert.That(row.Metadata, Is.Null);
        });
    }

    [Test]
    public void Handle_WhenAuditWriteFails_DoesNotCommitTheDatabaseMutation()
    {
        var user = new UserModel { Id = "user-1" };
        A.CallTo(() => _userRepository.FindByIdAsync("user-1")).Returns(user);
        A.CallTo(() => _userRepository.AnonymizeAndDeactivateAsync("user-1"))
            .Returns(OperationResult.Success());
        A.CallTo(() => _audit.AppendRequiredAsync(A<AuditEventDraft>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("audit insert failed"));

        Assert.ThrowsAsync<InvalidOperationException>(
            () => _handler.Handle(new DeleteMyAccountCommand("user-1"), CancellationToken.None));
        A.CallTo(() => _transactionContext.GetTransaction().CommitAsync(A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => _fileService.DeleteUserAvatarAsync(
            A<UserAvatarOwner>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }
}
