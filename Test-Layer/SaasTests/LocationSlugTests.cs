using Application_Layer.Common;

namespace Test_Layer.SaasTests;

/// <summary>
/// Platsens slug är dess publika adress. Testerna skyddar två saker: att den
/// går att säga i telefon, och att den aldrig gömmer en av applikationens
/// egna sidor.
/// </summary>
[TestFixture]
public sealed class LocationSlugTests
{
    [TestCase("Majorna", "majorna")]
    [TestCase("Göteborg Centrum", "goteborg-centrum")]
    [TestCase("  Frölunda  ", "frolunda")]
    [TestCase("Salong 2 – Väst", "salong-2-vast")]
    [TestCase("Ö", "o")]
    public void A_name_becomes_a_readable_address(string name, string expected)
    {
        Assert.That(LocationSlug.FromName(name), Is.EqualTo(expected));
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("!!!")]
    [TestCase(null)]
    public void A_name_with_nothing_usable_still_produces_a_slug(string? name)
    {
        Assert.That(LocationSlug.FromName(name), Is.EqualTo("plats"));
    }

    /// <summary>
    /// Adressen skrivs för hand av administratören, så formatet valideras.
    /// </summary>
    [TestCase("majorna")]
    [TestCase("goteborg-centrum")]
    [TestCase("salong2")]
    public void A_usable_address_is_accepted(string slug)
    {
        Assert.That(LocationSlug.IsWellFormed(slug), Is.True);
    }

    [TestCase("Majorna", Description = "versaler")]
    [TestCase("majorna centrum", Description = "mellanslag")]
    [TestCase("majorna/boka", Description = "snedstreck")]
    [TestCase("-majorna", Description = "inledande bindestreck")]
    [TestCase("majorna-", Description = "avslutande bindestreck")]
    [TestCase("majorna--centrum", Description = "dubbla bindestreck")]
    [TestCase("majörna", Description = "icke-ascii")]
    [TestCase("", Description = "tom")]
    public void An_unusable_address_is_rejected(string slug)
    {
        Assert.That(LocationSlug.IsWellFormed(slug), Is.False);
    }

    /// <summary>
    /// Det som härleds ur ett namn måste självt vara giltigt — annars kunde
    /// systemet skapa en adress administratören sedan inte får spara.
    /// </summary>
    [TestCase("Göteborg Centrum")]
    [TestCase("Salong 2 – Väst")]
    [TestCase("!!!")]
    public void A_derived_address_is_always_well_formed(string name)
    {
        Assert.That(LocationSlug.IsWellFormed(LocationSlug.FromName(name)), Is.True);
    }

    [Test]
    public async Task A_free_name_keeps_its_plain_slug()
    {
        var slug = await LocationSlug.ReserveAsync(
            "Majorna",
            (_, _) => Task.FromResult(false),
            CancellationToken.None);

        Assert.That(slug, Is.EqualTo("majorna"));
    }

    /// <summary>
    /// Två filialer får heta samma sak. Administratören ska inte behöva veta
    /// vad en slug är för att kunna skapa den andra.
    /// </summary>
    [Test]
    public async Task A_taken_name_gets_a_counting_suffix()
    {
        var taken = new HashSet<string> { "majorna", "majorna-2" };

        var slug = await LocationSlug.ReserveAsync(
            "Majorna",
            (candidate, _) => Task.FromResult(taken.Contains(candidate)),
            CancellationToken.None);

        Assert.That(slug, Is.EqualTo("majorna-3"));
    }

    [Test]
    public async Task A_very_long_name_stays_within_the_column()
    {
        var slug = await LocationSlug.ReserveAsync(
            new string('a', 300),
            (candidate, _) => Task.FromResult(candidate.Length > LocationSlug.MaxLength - 2),
            CancellationToken.None);

        Assert.That(slug, Has.Length.LessThanOrEqualTo(LocationSlug.MaxLength));
    }
}
