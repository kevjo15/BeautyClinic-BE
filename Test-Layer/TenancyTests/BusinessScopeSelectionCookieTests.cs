using API_Layer.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

namespace Test_Layer.TenancyTests;

[TestFixture]
public sealed class BusinessScopeSelectionCookieTests
{
    [Test]
    public void Protected_selection_is_bound_to_the_authenticated_user()
    {
        var selectionCookie = new BusinessScopeSelectionCookie(
            new EphemeralDataProtectionProvider());
        var locationId = Guid.NewGuid();
        var writeContext = new DefaultHttpContext();
        writeContext.Request.Scheme = "https";

        selectionCookie.WriteLocation(writeContext, "user-a", locationId);
        var setCookie = writeContext.Response.Headers.SetCookie.Single()
            ?? throw new InvalidOperationException("Expected a location selection cookie.");
        var protectedValue = ExtractCookieValue(setCookie);

        Assert.Multiple(() =>
        {
            Assert.That(
                selectionCookie.ReadLocationId(RequestWithCookie(protectedValue), "user-a"),
                Is.EqualTo(locationId));
            Assert.That(
                selectionCookie.ReadLocationId(RequestWithCookie(protectedValue), "user-b"),
                Is.Null);
            Assert.That(setCookie, Does.Contain("httponly").IgnoreCase);
            Assert.That(setCookie, Does.Contain("secure").IgnoreCase);
        });
    }

    [Test]
    public void Tampered_selection_is_ignored()
    {
        var selectionCookie = new BusinessScopeSelectionCookie(
            new EphemeralDataProtectionProvider());

        Assert.That(
            selectionCookie.ReadLocationId(
                RequestWithCookie("not-a-protected-payload"),
                "user-a"),
            Is.Null);
    }

    private static DefaultHttpContext RequestWithCookie(string value)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie =
            $"{BusinessScopeSelectionCookie.CookieName}={value}";
        return context;
    }

    private static string ExtractCookieValue(string setCookie)
    {
        var pair = setCookie.Split(';', 2)[0];
        return pair[(pair.IndexOf('=') + 1)..];
    }
}
