using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Test_Layer.SaasTests;

/// <summary>
/// ADR 0023 steg 3: en skrivning som glömt kliniken ska avvisas, inte tilldelas
/// en klinik av databasen. Testet läser modellen direkt, så det fångar ett
/// återinfört defaultvärde långt innan någon rad hamnar hos fel klinik.
/// </summary>
[TestFixture]
public sealed class BusinessScopeColumnStructureTests
{
    private static readonly Type[] OrganizationScopedEntities =
    [
        typeof(CategoryModel),
        typeof(ServiceModel),
        typeof(ConversationModel),
        typeof(NotificationModel),
    ];

    private static readonly Type[] LocationScopedEntities =
    [
        typeof(BookingModel),
        typeof(EmployeeScheduleModel),
        typeof(EmployeeWorkDayModel),
    ];

    [Test]
    public void Every_scoped_table_requires_its_clinic_and_carries_no_default()
    {
        using var context = new ElsaBeautyDbContext(
            new DbContextOptionsBuilder<ElsaBeautyDbContext>()
                .UseSqlServer("Server=model-only;Database=model-only;")
                .Options);

        var failures = new List<string>();

        foreach (var entityType in OrganizationScopedEntities)
        {
            Inspect(context, entityType, "TenantId", failures);
            Inspect(context, entityType, "OrganizationId", failures);
        }

        foreach (var entityType in LocationScopedEntities)
        {
            Inspect(context, entityType, "TenantId", failures);
            Inspect(context, entityType, "OrganizationId", failures);
            Inspect(context, entityType, "LocationId", failures);
        }

        Assert.That(failures, Is.Empty, string.Join("\n", failures));
    }

    /// <summary>
    /// Kontrollprov. Utan det skulle testet ovan gå igenom även om
    /// anteckningsuppslaget slutade hitta defaultvärden över huvud taget.
    /// </summary>
    [Test]
    public void The_default_value_check_detects_a_column_that_really_has_one()
    {
        using var context = new ElsaBeautyDbContext(
            new DbContextOptionsBuilder<ElsaBeautyDbContext>()
                .UseSqlServer("Server=model-only;Database=model-only;")
                .Options);

        var knownDefault = context.Model
            .FindEntityType(typeof(Domain_Layer.Models.SaaS.OrganizationModel))!
            .FindProperty(nameof(Domain_Layer.Models.SaaS.OrganizationModel.PrimaryColor))!
            .FindAnnotation(RelationalAnnotationNames.DefaultValue)?.Value;

        Assert.That(knownDefault, Is.EqualTo("#8E3F58"));
    }

    private static void Inspect(
        ElsaBeautyDbContext context,
        Type entityType,
        string columnName,
        List<string> failures)
    {
        var property = context.Model.FindEntityType(entityType)?.FindProperty(columnName);

        if (property is null)
        {
            failures.Add($"{entityType.Name}.{columnName} is missing from the model.");
            return;
        }

        if (property.IsNullable)
        {
            failures.Add(
                $"{entityType.Name}.{columnName} is nullable. A row without a clinic " +
                "must be rejected, not stored.");
        }

        // Anteckningen, inte GetDefaultValue(): för en icke-nullbar Guid svarar
        // GetDefaultValue() med Guid.Empty även när inget default är satt, så den
        // frågan kan inte skilja ett riktigt defaultvärde från CLR-nollan.
        var defaultValue = property.FindAnnotation(RelationalAnnotationNames.DefaultValue)?.Value;
        if (defaultValue is not null)
        {
            failures.Add(
                $"{entityType.Name}.{columnName} has default value '{defaultValue}'. " +
                "A default silently assigns one clinic's identity to a write that " +
                "forgot the scope.");
        }

        if (property.GetDefaultValueSql() is not null)
        {
            failures.Add($"{entityType.Name}.{columnName} has a default value SQL expression.");
        }
    }
}
