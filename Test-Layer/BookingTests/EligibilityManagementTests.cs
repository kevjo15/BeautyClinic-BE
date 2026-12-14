using Application_Layer.Commands.EligibilityCommands.GrantServiceEligibility;
using Application_Layer.Commands.EligibilityCommands.RevokeServiceEligibility;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Application_Layer.Queries.UserQueries.GetEmployees;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0012 Phase 3b/3c: grant/revoke är membership-nära känsliga operationer
/// med obligatorisk-atomisk audit (ADR 0011), self-grant kräver högre scope, och
/// personallistans servicefilter returnerar endast eligible anställda.
/// </summary>
[TestFixture]
public class EligibilityManagementTests
{
    private IEmployeeServiceEligibilityRepository _eligibility = null!;
    private IServiceRepository _serviceRepository = null!;
    private ILocationStaffRepository _locationStaff = null!;
    private IBookingAuthorizationService _authorization = null!;
    private IAuditEventWriter _audit = null!;

    [SetUp]
    public void SetUp()
    {
        _eligibility = A.Fake<IEmployeeServiceEligibilityRepository>();
        _serviceRepository = A.Fake<IServiceRepository>();
        _locationStaff = A.Fake<ILocationStaffRepository>();
        _authorization = A.Fake<IBookingAuthorizationService>();
        _audit = A.Fake<IAuditEventWriter>();
        A.CallTo(() => _locationStaff.IsActiveEmployeeAsync("employee-1")).Returns(true);
    }

    private GrantServiceEligibilityCommandHandler GrantHandler() => new(
        _eligibility, _serviceRepository, _locationStaff, _authorization, _audit);

    private RevokeServiceEligibilityCommandHandler RevokeHandler() => new(
        _eligibility, _authorization, _audit);

    [Test]
    public async Task Grant_stages_mandatory_audit_before_mutation_and_discards_on_idempotent_noop()
    {
        var serviceId = Guid.NewGuid();
        A.CallTo(() => _serviceRepository.GetServiceByIdAsync(serviceId))
            .Returns(new ServiceModel { Id = serviceId, Name = "Behandling" });
        A.CallTo(() => _eligibility.GrantAsync("employee-1", serviceId)).Returns(true);

        var result = await GrantHandler().Handle(
            new GrantServiceEligibilityCommand("employee-1", serviceId), CancellationToken.None);

        Assert.That(result.Successful, Is.True, result.Error);
        A.CallTo(() => _audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.EligibilityGranted &&
                    draft.TargetType == AuditTargetTypes.EmployeeServiceEligibility &&
                    draft.TargetId == "employee-1" &&
                    draft.Outcome == AuditOutcome.Success &&
                    draft.IncludeLocation)))
            .MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => _eligibility.GrantAsync("employee-1", serviceId))
                .MustHaveHappenedOnceExactly());
        A.CallTo(() => _audit.DiscardStaged()).MustNotHaveHappened();

        // Redan aktiv: idempotent framgång utan mutation → den stage:ade raden
        // kastas så inget falskt grant-bevis persisteras.
        A.CallTo(() => _eligibility.GrantAsync("employee-1", serviceId)).Returns(false);
        var repeat = await GrantHandler().Handle(
            new GrantServiceEligibilityCommand("employee-1", serviceId), CancellationToken.None);

        Assert.That(repeat.Successful, Is.True);
        A.CallTo(() => _audit.DiscardStaged()).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Revoke_missing_eligibility_returns_not_found_without_audit_evidence()
    {
        var serviceId = Guid.NewGuid();
        A.CallTo(() => _eligibility.RevokeAsync("employee-1", serviceId)).Returns(false);

        var result = await RevokeHandler().Handle(
            new RevokeServiceEligibilityCommand("employee-1", serviceId), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.NotFound));
        });
        A.CallTo(() => _audit.DiscardStaged()).MustHaveHappenedOnceExactly();

        A.CallTo(() => _eligibility.RevokeAsync("employee-1", serviceId)).Returns(true);
        var revoked = await RevokeHandler().Handle(
            new RevokeServiceEligibilityCommand("employee-1", serviceId), CancellationToken.None);
        Assert.That(revoked.Successful, Is.True);
    }

    [Test]
    public void Denied_management_writes_denied_audit_and_never_mutates()
    {
        var serviceId = Guid.NewGuid();
        A.CallTo(() => _authorization.EnsureCanManageEligibility("employee-1"))
            .Throws(new BusinessAccessDeniedException("self-grant or missing membership"));

        Assert.Multiple(() =>
        {
            Assert.That(
                () => GrantHandler().Handle(
                    new GrantServiceEligibilityCommand("employee-1", serviceId), CancellationToken.None),
                Throws.TypeOf<BusinessAccessDeniedException>());
            Assert.That(
                () => RevokeHandler().Handle(
                    new RevokeServiceEligibilityCommand("employee-1", serviceId), CancellationToken.None),
                Throws.TypeOf<BusinessAccessDeniedException>());
        });

        A.CallTo(() => _audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft => draft.Outcome == AuditOutcome.Denied),
                A<CancellationToken>._))
            .MustHaveHappened(2, Times.Exactly);
        A.CallTo(() => _eligibility.GrantAsync(A<string>._, A<Guid>._)).MustNotHaveHappened();
        A.CallTo(() => _eligibility.RevokeAsync(A<string>._, A<Guid>._)).MustNotHaveHappened();
    }

    /// <summary>
    /// Vem som får utföra en behandling är ett klinikbeslut. Regeln som
    /// tidigare hindrade en salongsansvarig från att ge sig själv behörighet
    /// finns inte kvar: rollen är borttagen, och en klinikadministratör som
    /// också behandlar kunder måste kunna ge sig själv behörighet — annars går
    /// hon inte att boka i sin egen klinik. Att den som bara arbetar på
    /// salongen inte får röra behörigheter alls täcks nedan.
    /// </summary>
    [Test]
    public void Staff_without_clinic_administration_cannot_manage_eligibility()
    {
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => scopeAccessor.Current).Returns(new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "employee-1", null, null, LocationMembershipRole.Employee));
        var authorization = new BookingAuthorizationService(scopeAccessor);

        Assert.Multiple(() =>
        {
            Assert.That(() => authorization.EnsureCanManageEligibility("employee-2"),
                Throws.TypeOf<BusinessAccessDeniedException>());
            Assert.That(() => authorization.EnsureCanManageEligibility("employee-1"),
                Throws.TypeOf<BusinessAccessDeniedException>());
        });
    }

    [TestCase(TenantMembershipRole.Owner)]
    [TestCase(TenantMembershipRole.Administrator)]
    public void Tenant_administrator_can_manage_own_eligibility_for_solo_business(
        TenantMembershipRole tenantRole)
    {
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => scopeAccessor.Current).Returns(new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "solo-owner", tenantRole, null, LocationMembershipRole.Employee));
        var authorization = new BookingAuthorizationService(scopeAccessor);

        Assert.That(
            () => authorization.EnsureCanManageEligibility("solo-owner"),
            Throws.Nothing,
            "Solo/Starter-ägaren måste kunna göra sig själv bokningsbar för en ny tjänst.");
    }

    [Test]
    public void Organization_administrator_can_manage_own_eligibility()
    {
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => scopeAccessor.Current).Returns(new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "org-admin", null, OrganizationMembershipRole.Administrator,
            LocationMembershipRole.Employee));
        var authorization = new BookingAuthorizationService(scopeAccessor);

        Assert.That(() => authorization.EnsureCanManageEligibility("org-admin"), Throws.Nothing);
    }

    [Test]
    public async Task Employee_discovery_filters_to_eligible_staff_when_service_filter_is_supplied()
    {
        var locationStaff = A.Fake<ILocationStaffRepository>();
        var mapper = A.Fake<IApplicationMapper>();
        var serviceId = Guid.NewGuid();
        var eligibleEmployee = new UserModel { Id = "employee-1" };
        var otherEmployee = new UserModel { Id = "employee-2" };
        A.CallTo(() => locationStaff.GetActiveEmployeesAsync())
            .Returns([eligibleEmployee, otherEmployee]);
        A.CallTo(() => _eligibility.IsEligibleAsync("employee-1", serviceId)).Returns(true);
        A.CallTo(() => _eligibility.IsEligibleAsync("employee-2", serviceId)).Returns(false);
        List<UserModel>? mapped = null;
        A.CallTo(() => mapper.ToEmployeeDtoList(A<List<UserModel>>._))
            .Invokes((List<UserModel> employees) => mapped = employees)
            .Returns([]);
        var handler = new GetEmployeesQueryHandler(locationStaff, _eligibility, mapper);

        await handler.Handle(
            new GetEmployeesQuery { EligibleForServiceId = serviceId }, CancellationToken.None);
        var filtered = mapped;

        await handler.Handle(new GetEmployeesQuery(), CancellationToken.None);
        var unfiltered = mapped;

        Assert.Multiple(() =>
        {
            Assert.That(filtered!.Select(employee => employee.Id), Is.EqualTo(new[] { "employee-1" }),
                "filtret ska bara släppa igenom eligible personal");
            Assert.That(unfiltered!.Select(employee => employee.Id),
                Is.EquivalentTo(new[] { "employee-1", "employee-2" }),
                "utan filter är kontraktet oförändrat");
        });
    }
}
