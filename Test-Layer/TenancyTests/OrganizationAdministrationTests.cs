using Application_Layer.Commands.OrganizationAdministration.CreateLocation;
using Application_Layer.Commands.OrganizationAdministration.InviteStaff;
using Application_Layer.Commands.OrganizationAdministration.SetEmployeeLocationMembership;
using Application_Layer.Commands.OrganizationAdministration.UpdateLocation;
using Application_Layer.Commands.OrganizationAdministration.UpdateOrganizationProfile;
using Application_Layer.Commands.OrganizationAdministration.UploadOrganizationLogo;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.TenancyTests;

public sealed class OrganizationAdministrationTests
{
    [TestCase(TenantMembershipRole.Owner)]
    [TestCase(TenantMembershipRole.Administrator)]
    public void Tenant_administrators_can_manage_organization(TenantMembershipRole role)
    {
        var service = CreateAuthorization(role, organizationRole: null, locationRole: null);

        Assert.DoesNotThrow(service.EnsureCanManageOrganization);
    }

    [Test]
    public void Organization_administrator_can_manage_organization()
    {
        var service = CreateAuthorization(
            tenantRole: null,
            OrganizationMembershipRole.Administrator,
            locationRole: null);

        Assert.DoesNotThrow(service.EnsureCanManageOrganization);
    }

    [TestCase(LocationMembershipRole.Employee)]
    public void Location_only_membership_cannot_manage_organization(LocationMembershipRole role)
    {
        var service = CreateAuthorization(tenantRole: null, organizationRole: null, role);

        Assert.Throws<BusinessAccessDeniedException>(service.EnsureCanManageOrganization);
    }

    [Test]
    public async Task Location_creation_uses_server_scope_complete_profile_and_stages_audit_before_save()
    {
        var tenantId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        var currentLocationId = Guid.NewGuid();
        var repository = A.Fake<IOrganizationAdministrationRepository>();
        var authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        var contextReader = A.Fake<IBusinessContextReader>();
        var audit = A.Fake<IAuditEventWriter>();
        A.CallTo(() => scopeAccessor.Current).Returns(new ResolvedBusinessScope(
            tenantId,
            organizationId,
            currentLocationId,
            "admin-1",
            TenantMembershipRole.Owner,
            null,
            null));
        A.CallTo(() => contextReader.GetActiveHierarchyAsync(
                A<BusinessScopeCoordinates>.That.Matches(coordinates =>
                    coordinates.TenantId == tenantId &&
                    coordinates.OrganizationId == organizationId &&
                    coordinates.LocationId == currentLocationId),
                A<CancellationToken>._))
            .Returns(new BusinessHierarchySnapshot(
                tenantId,
                "Tenant",
                "tenant",
                organizationId,
                "Organization",
                "organization",
                currentLocationId,
                "Current",
                "current",
                "Europe/Stockholm"));

        var handler = new CreateLocationCommandHandler(
            repository,
            authorization,
            scopeAccessor,
            contextReader,
            audit);
        var result = await handler.Handle(
            new CreateLocationCommand(
                "Göteborg Centrum",
                null,
                "Europe/Stockholm",
                "Kungsgatan 1",
                null,
                "411 19",
                "Göteborg",
                "SE",
                "centrum@example.test",
                "+4631123456",
                "Entré från gården"),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(result.Data!.Name, Is.EqualTo("Göteborg Centrum"));
            Assert.That(result.Data.TimeZoneId, Is.EqualTo("Europe/Stockholm"));
            Assert.That(result.Data.AddressLine1, Is.EqualTo("Kungsgatan 1"));
            Assert.That(result.Data.City, Is.EqualTo("Göteborg"));
            Assert.That(result.Data.IsPublic, Is.False);
            // Sluggen är platsens publika adress — salong.se/salonger/<slug> —
            // så den ska vara läsbar. Tidigare hängdes åtta tecken ur ett GUID
            // på slutet, vilket ingen kan säga i telefon.
            Assert.That(result.Data.Slug, Is.EqualTo("goteborg-centrum"));
        });
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.LocationCreated &&
                    draft.TargetType == AuditTargetTypes.Location &&
                    draft.Outcome == AuditOutcome.Success &&
                    !draft.IncludeLocation)))
            .MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => repository.AddLocationAsync(
                    A<LocationModel>.That.Matches(location =>
                        location.TenantId == tenantId &&
                        location.OrganizationId == organizationId &&
                        !location.IsDefault &&
                        location.IsActive),
                    A<CancellationToken>._))
                .MustHaveHappenedOnceExactly());
    }

    [Test]
    public async Task Membership_change_is_audited_idempotent_and_returns_not_found_without_false_evidence()
    {
        var repository = A.Fake<IOrganizationAdministrationRepository>();
        var authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        var handler = new SetEmployeeLocationMembershipCommandHandler(
            repository,
            authorization,
            audit);
        var locationId = Guid.NewGuid();
        var command = new SetEmployeeLocationMembershipCommand(locationId, "employee-1", true);

        A.CallTo(() => repository.SetEmployeeLocationMembershipAsync(
                locationId, "employee-1", true, A<CancellationToken>._))
            .Returns(ScopedMembershipMutation.Changed);
        var changed = await handler.Handle(command, CancellationToken.None);

        Assert.That(changed.Successful, Is.True, changed.Error);
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.LocationMembershipGranted &&
                    draft.TargetId == "employee-1" &&
                    draft.Outcome == AuditOutcome.Success)))
            .MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => repository.SetEmployeeLocationMembershipAsync(
                    locationId, "employee-1", true, A<CancellationToken>._))
                .MustHaveHappenedOnceExactly());

        A.CallTo(() => repository.SetEmployeeLocationMembershipAsync(
                locationId, "employee-1", true, A<CancellationToken>._))
            .Returns(ScopedMembershipMutation.NoChange);
        var repeated = await handler.Handle(command, CancellationToken.None);
        Assert.That(repeated.Successful, Is.True);
        A.CallTo(() => audit.DiscardStaged()).MustHaveHappenedOnceExactly();

        A.CallTo(() => repository.SetEmployeeLocationMembershipAsync(
                locationId, "employee-1", true, A<CancellationToken>._))
            .Returns(ScopedMembershipMutation.NotFound);
        var outsideScope = await handler.Handle(command, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(outsideScope.Successful, Is.False);
            Assert.That(outsideScope.FailureType, Is.EqualTo(OperationFailureType.NotFound));
        });
        A.CallTo(() => audit.DiscardStaged()).MustHaveHappened(2, Times.Exactly);
    }

    [Test]
    public async Task Location_cannot_be_public_until_booking_setup_is_complete()
    {
        var repository = A.Fake<IOrganizationAdministrationRepository>();
        var authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        var locationId = Guid.NewGuid();
        var location = new LocationModel
        {
            Id = locationId,
            TenantId = Guid.NewGuid(),
            OrganizationId = Guid.NewGuid(),
            Name = "Centrum",
            Slug = "centrum",
            TimeZoneId = "Europe/Stockholm",
            IsActive = true,
        };
        A.CallTo(() => repository.GetLocationAsync(locationId, A<CancellationToken>._))
            .Returns(location);
        A.CallTo(() => repository.GetLocationReadinessAsync(locationId, A<CancellationToken>._))
            .Returns(new LocationReadinessDTO(
                locationId, "Centrum", 1, 1, 1, 0, 0, false, ["future_work_day"]));
        var handler = new UpdateLocationCommandHandler(repository, authorization, audit);

        var result = await handler.Handle(new UpdateLocationCommand(
            locationId,
            "Centrum",
            null,
            "Europe/Stockholm",
            "Kungsgatan 1",
            null,
            "111 22",
            "Stockholm",
            "SE",
            null,
            null,
            null,
            true), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Validation));
            Assert.That(location.IsPublic, Is.False);
        });
        A.CallTo(() => repository.SaveLocationAsync(
            A<LocationModel>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => audit.StageMandatory(A<AuditEventDraft>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Booking_ready_location_can_be_published_with_complete_customer_details()
    {
        var repository = A.Fake<IOrganizationAdministrationRepository>();
        var authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        var locationId = Guid.NewGuid();
        var location = new LocationModel
        {
            Id = locationId,
            TenantId = Guid.NewGuid(),
            OrganizationId = Guid.NewGuid(),
            Name = "Centrum",
            Slug = "centrum",
            TimeZoneId = "Europe/Stockholm",
            IsActive = true,
        };
        A.CallTo(() => repository.GetLocationAsync(locationId, A<CancellationToken>._))
            .Returns(location);
        A.CallTo(() => repository.GetLocationReadinessAsync(locationId, A<CancellationToken>._))
            .Returns(new LocationReadinessDTO(
                locationId, "Centrum", 1, 1, 1, 1, 1, true, []));
        A.CallTo(() => repository.GetLocationsAsync(A<CancellationToken>._))
            .Returns([
                new ManagedLocationDTO(
                    locationId, "Centrum", "centrum", "Europe/Stockholm",
                    "Kungsgatan 1", null, "111 22", "Stockholm", "SE",
                    "centrum@example.test", "+468123456", null, true,
                    false, true, 2)
            ]);
        var handler = new UpdateLocationCommandHandler(repository, authorization, audit);

        var result = await handler.Handle(new UpdateLocationCommand(
            locationId,
            " Centrum ",
            null,
            "Europe/Stockholm",
            " Kungsgatan 1 ",
            null,
            "111 22",
            "Stockholm",
            "se",
            " CENTRUM@EXAMPLE.TEST ",
            " +468123456 ",
            null,
            true), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(location.IsPublic, Is.True);
            Assert.That(location.AddressLine1, Is.EqualTo("Kungsgatan 1"));
            Assert.That(location.CountryCode, Is.EqualTo("SE"));
            Assert.That(location.ContactEmail, Is.EqualTo("centrum@example.test"));
        });
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.LocationUpdated &&
                    draft.TargetId == locationId.ToString())))
            .MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => repository.SaveLocationAsync(
                    location, A<CancellationToken>._))
                .MustHaveHappenedOnceExactly());
    }

    [Test]
    public async Task Organization_profile_update_normalizes_customer_contact_details_and_is_audited()
    {
        var repository = A.Fake<IOrganizationAdministrationRepository>();
        var authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        var files = A.Fake<IFileService>();
        var organization = new OrganizationModel
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Name = "Elsa Beauty",
            Slug = "elsa-beauty",
            IsActive = true,
        };
        A.CallTo(() => repository.GetOrganizationAsync(A<CancellationToken>._))
            .Returns(organization);
        var handler = new UpdateOrganizationProfileCommandHandler(
            repository, authorization, audit, files);

        var originalPrimary = organization.PrimaryColor;
        var originalAccent = organization.AccentColor;

        var result = await handler.Handle(new UpdateOrganizationProfileCommand(
            " Elsa Beauty Studio ",
            " KONTAKT@EXAMPLE.TEST ",
            " +468123456 "), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(organization.Name, Is.EqualTo("Elsa Beauty Studio"));
            // Ägarbeslut 2026-08-16: varumärkets färger ingår i den design
            // studion levererar och ska inte gå att ändra av kliniken — varken
            // via formuläret eller via API:et.
            Assert.That(organization.PrimaryColor, Is.EqualTo(originalPrimary));
            Assert.That(organization.AccentColor, Is.EqualTo(originalAccent));
            Assert.That(organization.ContactEmail, Is.EqualTo("kontakt@example.test"));
            Assert.That(organization.ContactPhone, Is.EqualTo("+468123456"));
        });
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.OrganizationProfileUpdated &&
                    draft.TargetType == AuditTargetTypes.Organization)))
            .MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => repository.SaveOrganizationAsync(
                    organization, A<CancellationToken>._))
                .MustHaveHappenedOnceExactly());
    }

    [Test]
    public void Logo_upload_rolls_back_reference_and_deletes_new_blob_when_profile_save_fails()
    {
        var repository = A.Fake<IOrganizationAdministrationRepository>();
        var authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        var files = A.Fake<IFileService>();
        var organization = new OrganizationModel
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Name = "Elsa Beauty",
            Slug = "elsa-beauty",
            LogoPath = "images/tenants/old/logo.png",
            IsActive = true,
        };
        var newPath =
            $"images/tenants/{organization.TenantId:N}/organizations/{organization.Id:N}/branding/new.png";
        A.CallTo(() => repository.GetOrganizationAsync(A<CancellationToken>._))
            .Returns(organization);
        A.CallTo(() => files.UploadOrganizationLogoAsync(
                A<OrganizationLogoOwner>._,
                A<FileUploadRequest>._,
                A<CancellationToken>._))
            .Returns((newPath, "https://example.test/new-logo"));
        A.CallTo(() => repository.SaveOrganizationAsync(
                organization, A<CancellationToken>._))
            .ThrowsAsync(new InvalidOperationException("save failed"));
        var handler = new UploadOrganizationLogoCommandHandler(
            repository,
            authorization,
            audit,
            files,
            NullLogger<UploadOrganizationLogoCommandHandler>.Instance);

        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await handler.Handle(
                new UploadOrganizationLogoCommand(
                    new FileUploadRequest("logo.png", "image/png", [1, 2, 3])),
                CancellationToken.None));
        Assert.That(organization.LogoPath, Is.EqualTo("images/tenants/old/logo.png"));
        A.CallTo(() => files.DeleteOrganizationLogoAsync(
                A<OrganizationLogoOwner>.That.Matches(owner =>
                    owner.TenantId == organization.TenantId &&
                    owner.OrganizationId == organization.Id),
                newPath,
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public void Denied_membership_change_audits_denial_and_never_calls_repository()
    {
        var repository = A.Fake<IOrganizationAdministrationRepository>();
        var authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        A.CallTo(() => authorization.EnsureCanManageOrganization())
            .Throws(new BusinessAccessDeniedException("denied"));
        var handler = new SetEmployeeLocationMembershipCommandHandler(
            repository,
            authorization,
            audit);

        Assert.That(
            () => handler.Handle(
                new SetEmployeeLocationMembershipCommand(Guid.NewGuid(), "employee-1", true),
                CancellationToken.None),
            Throws.TypeOf<BusinessAccessDeniedException>());
        A.CallTo(() => audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft => draft.Outcome == AuditOutcome.Denied),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => repository.SetEmployeeLocationMembershipAsync(
                A<Guid>._, A<string>._, A<bool>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Staff_invitation_validates_location_before_identity_and_commits_scoped_access()
    {
        var repository = A.Fake<IOrganizationAdministrationRepository>();
        var authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        var identity = A.Fake<IStaffIdentityService>();
        var email = A.Fake<IStaffInvitationEmailService>();
        var transactions = A.Fake<IApplicationTransactionManager>();
        var transaction = A.Fake<IApplicationTransaction>();
        var audit = A.Fake<IAuditEventWriter>();
        var locationId = Guid.NewGuid();
        var command = new InviteStaffCommand(locationId, "Ada", "Lovelace", "ada@example.test");
        A.CallTo(() => transactions.BeginAsync(
                ApplicationTransactionIsolation.Serializable, A<CancellationToken>._))
            .Returns(transaction);
        A.CallTo(() => repository.GetLocationReadinessAsync(locationId, A<CancellationToken>._))
            .ReturnsNextFromSequence(
                null,
                new Application_Layer.DTOs.LocationReadinessDTO(
                    locationId, "Centrum", 1, 0, 0, 0, 0, false, ["assigned_employee"]));
        var handler = new InviteStaffCommandHandler(
            repository,
            authorization,
            identity,
            email,
            transactions,
            audit,
            NullLogger<InviteStaffCommandHandler>.Instance);

        var missing = await handler.Handle(command, CancellationToken.None);
        Assert.That(missing.FailureType, Is.EqualTo(OperationFailureType.NotFound));
        A.CallTo(() => identity.ProvisionStaffAsync(
            A<string>._, A<string>._, A<string>._, A<StaffInvitationRole>._, A<CancellationToken>._)).MustNotHaveHappened();

        A.CallTo(() => identity.ProvisionStaffAsync(
                command.Email, command.FirstName, command.LastName,
                StaffInvitationRole.Employee, A<CancellationToken>._))
            .Returns(OperationResult<StaffIdentityProvisioning>.Success(new StaffIdentityProvisioning(
                "employee-new", command.Email, command.FirstName,
                StaffIdentityDelivery.Invitation, "secret-token")));
        A.CallTo(() => repository.EnsureInvitedStaffMembershipAsync(
                locationId, "employee-new", StaffInvitationRole.Employee, A<CancellationToken>._))
            .Returns(ScopedMembershipMutation.Changed);

        var invited = await handler.Handle(command, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(invited.Successful, Is.True, invited.Error);
            Assert.That(invited.Data!.EmailSent, Is.True);
        });
        A.CallTo(() => audit.AppendRequiredAsync(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.StaffAccessProvisioned &&
                    draft.TargetId == "employee-new" &&
                    draft.Metadata != null && draft.Metadata.Contains(locationId.ToString())),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => transaction.CommitAsync(A<CancellationToken>._))
                .MustHaveHappenedOnceExactly())
            .Then(A.CallTo(() => email.SendInvitationAsync(
                    command.Email, command.FirstName, "employee-new", "secret-token", "Centrum",
                    A<CancellationToken>._))
                .MustHaveHappenedOnceExactly());
    }

    [Test]
    public async Task Provisioned_staff_access_survives_retryable_email_delivery_failure()
    {
        var repository = A.Fake<IOrganizationAdministrationRepository>();
        var authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        var identity = A.Fake<IStaffIdentityService>();
        var email = A.Fake<IStaffInvitationEmailService>();
        var transactions = A.Fake<IApplicationTransactionManager>();
        var transaction = A.Fake<IApplicationTransaction>();
        var audit = A.Fake<IAuditEventWriter>();
        var locationId = Guid.NewGuid();
        A.CallTo(() => repository.GetLocationReadinessAsync(locationId, A<CancellationToken>._))
            .Returns(new Application_Layer.DTOs.LocationReadinessDTO(
                locationId, "Centrum", 1, 1, 0, 0, 0, false, ["service_eligibility"]));
        A.CallTo(() => identity.ProvisionStaffAsync(
                A<string>._, A<string>._, A<string>._, A<StaffInvitationRole>._, A<CancellationToken>._))
            .Returns(OperationResult<StaffIdentityProvisioning>.Success(new StaffIdentityProvisioning(
                "existing", "existing@example.test", "Existing",
                StaffIdentityDelivery.AccessGranted, null)));
        A.CallTo(() => repository.EnsureInvitedStaffMembershipAsync(
                locationId, "existing", A<StaffInvitationRole>._, A<CancellationToken>._))
            .Returns(ScopedMembershipMutation.NoChange);
        A.CallTo(() => transactions.BeginAsync(
                ApplicationTransactionIsolation.Serializable, A<CancellationToken>._))
            .Returns(transaction);
        A.CallTo(() => email.SendAccessGrantedAsync(
                A<string>._, A<string?>._, A<string>._, A<CancellationToken>._))
            .ThrowsAsync(new InvalidOperationException("mail unavailable"));
        var handler = new InviteStaffCommandHandler(
            repository, authorization, identity, email, transactions, audit,
            NullLogger<InviteStaffCommandHandler>.Instance);

        var result = await handler.Handle(
            new InviteStaffCommand(locationId, "Existing", "Person", "existing@example.test"),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(result.Data!.EmailSent, Is.False);
        });
        A.CallTo(() => transaction.CommitAsync(A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    private static OrganizationAdministrationAuthorizationService CreateAuthorization(
        TenantMembershipRole? tenantRole,
        OrganizationMembershipRole? organizationRole,
        LocationMembershipRole? locationRole)
    {
        var accessor = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => accessor.Current).Returns(new ResolvedBusinessScope(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "user-1",
            tenantRole,
            organizationRole,
            locationRole));
        return new OrganizationAdministrationAuthorizationService(accessor);
    }
}
