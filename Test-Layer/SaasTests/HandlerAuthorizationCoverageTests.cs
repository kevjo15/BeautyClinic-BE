using System.Reflection;
using System.Text.RegularExpressions;
using API_Layer.Controllers;
using Microsoft.AspNetCore.Authorization;

namespace Test_Layer.SaasTests;

/// <summary>
/// De endpoints som fortfarande gatar på den gamla globala Identity-rollen har
/// alla en egen behörighetskontroll i handlern bakom sig. Attributet är därför
/// ett extra lås, inte det enda.
///
/// Reglerna är väl testade var för sig, men att handlern faktiskt *anropar*
/// dem är bara bevisat för en handfull vägar. Tas raden bort ur en handler
/// fortsätter regeltesterna vara gröna — och då blir den globala rollen det
/// enda som står kvar. Den rollen säger "administratör", inte "administratör i
/// den här kliniken", så den skiljer inte på kliniker.
///
/// Testet läser källkoden, eftersom en metods kropp inte går att inspektera
/// med reflektion.
/// </summary>
[TestFixture]
public sealed class HandlerAuthorizationCoverageTests
{
    private static readonly Regex RequestTypeInBody =
        new(@"new\s+(\w+(?:Command|Query))\s*[\(\{]", RegexOptions.Compiled);

    private static readonly Regex AuthorizationCall =
        new(@"\.Ensure\w+\(", RegexOptions.Compiled);

    [Test]
    public void Every_role_guarded_endpoint_has_its_own_authorization_check_behind_it()
    {
        var solutionRoot = FindSolutionRoot();
        var handlerSources = LoadHandlerSources(solutionRoot);
        var guarded = RoleGuardedRequestTypes(solutionRoot).ToList();

        Assert.That(guarded, Is.Not.Empty,
            "hittade inga rollskyddade endpoints — sökningen har slutat fungera");

        var failures = new List<string>();
        foreach (var (controller, action, requestType) in guarded)
        {
            if (!handlerSources.TryGetValue(requestType, out var handler))
            {
                failures.Add($"{controller}.{action}: hittade ingen handler för {requestType}");
                continue;
            }

            if (!AuthorizationCall.IsMatch(handler.Source))
            {
                failures.Add(
                    $"{controller}.{action} -> {requestType}: handlern " +
                    $"({handler.FileName}) har ingen behörighetskontroll. Den globala " +
                    "Identity-rollen är då det enda låset.");
            }
        }

        Assert.That(failures, Is.Empty, string.Join("\n", failures));
    }

    /// <summary>
    /// Kontrollprov. Utan det skulle testet ovan gå igenom även om sökningen
    /// efter behörighetsanrop slutade hitta någonting alls.
    /// </summary>
    [Test]
    public void The_authorization_check_search_recognises_a_handler_that_really_has_one()
    {
        var handlers = LoadHandlerSources(FindSolutionRoot());

        Assert.That(handlers.ContainsKey("CreateServiceCommand"), Is.True,
            "CreateServiceCommand borde ha en handler");
        Assert.That(AuthorizationCall.IsMatch(handlers["CreateServiceCommand"].Source), Is.True);
        Assert.That(AuthorizationCall.IsMatch("var x = service.Something();"), Is.False);
    }

    private static IEnumerable<(string Controller, string Action, string RequestType)>
        RoleGuardedRequestTypes(string solutionRoot)
    {
        var controllers = Directory.GetFiles(
            Path.Combine(solutionRoot, "API-Layer", "Controllers"), "*.cs");

        foreach (var file in controllers)
        {
            var source = File.ReadAllText(file);
            var controllerName = Path.GetFileNameWithoutExtension(file);
            var classGuarded = Regex.IsMatch(
                source, @"^\[Authorize\(Roles[^\]]*\]\s*(\r?\n\[[^\]]*\])*\r?\npublic\s",
                RegexOptions.Multiline);

            foreach (var action in Actions(source))
            {
                var guarded = action.Attributes.Contains("Authorize(Roles")
                    || (classGuarded && !action.Attributes.Contains("AllowAnonymous"));
                if (!guarded)
                {
                    continue;
                }

                foreach (Match match in RequestTypeInBody.Matches(action.Body))
                {
                    yield return (controllerName, action.Name, match.Groups[1].Value);
                }
            }
        }
    }

    private static IEnumerable<(string Attributes, string Name, string Body)> Actions(string source)
    {
        var pattern = new Regex(
            @"((?:[ \t]*\[[^\]]+\][ \t]*\r?\n)+)[ \t]*public\s+(?:async\s+)?" +
            @"(?:Task<[^>]+>|IActionResult|ActionResult<[^>]*>)\s+(\w+)\s*\([^)]*\)\s*\{",
            RegexOptions.Singleline);

        foreach (Match match in pattern.Matches(source))
        {
            var bodyStart = match.Index + match.Length;
            var depth = 1;
            var index = bodyStart;
            while (index < source.Length && depth > 0)
            {
                if (source[index] == '{') depth++;
                else if (source[index] == '}') depth--;
                index++;
            }

            yield return (match.Groups[1].Value, match.Groups[2].Value,
                source[bodyStart..Math.Max(bodyStart, index - 1)]);
        }
    }

    private static Dictionary<string, (string FileName, string Source)> LoadHandlerSources(
        string solutionRoot)
    {
        var handlers = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var files = Directory.GetFiles(
            Path.Combine(solutionRoot, "Application-Layer"), "*.cs", SearchOption.AllDirectories);

        foreach (var file in files)
        {
            var source = File.ReadAllText(file);
            var match = Regex.Match(source, @"IRequestHandler<\s*(\w+)");
            if (match.Success)
            {
                handlers[match.Groups[1].Value] = (Path.GetFileName(file), source);
            }
        }

        return handlers;
    }

    private static string FindSolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null &&
               !Directory.Exists(Path.Combine(directory.FullName, "API-Layer")))
        {
            directory = directory.Parent;
        }

        Assert.That(directory, Is.Not.Null, "hittade inte lösningens rot från testbinären");
        return directory!.FullName;
    }
}
