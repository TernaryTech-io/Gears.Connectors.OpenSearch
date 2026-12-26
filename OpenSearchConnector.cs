using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Gears.Connectors;
using Gears.Connectors.OpenSearch;

[assembly: GearsConnector("OpenSearch", Key = OpenSearchConnector.Key, Icon = "search",
    Description = "An OpenSearch cluster as an environment's search engine: ranked, typo-tolerant search of its records and files.",
    DocsUrl = "https://docs.opensearch.org/latest/")]

namespace Gears.Connectors.OpenSearch;

/// <summary>The OpenSearch connector's names, and the versions it works with.</summary>
public static class OpenSearchConnector
{
    /// <summary>The connector's key.</summary>
    public const string Key = "opensearch";

    /// <summary>The credential shape's key.</summary>
    public const string Credential = "opensearch";

    /// <summary>The search engine kind's key: what Index for search's Engine names.</summary>
    public const string EngineKind = "OpenSearch";

    /// <summary>The oldest version it works with (Search-Plan decision 9): 2.19, and 3.x on.</summary>
    public static readonly Version Oldest = new(2, 19);

    /// <summary>
    /// Whether an address may be used: HTTPS, or plain HTTP to this machine only (localhost, a
    /// loopback address, or Docker's host.docker.internal), for a cluster run for testing.
    /// </summary>
    public static bool Allowed(Uri address, out string? why) => SearchEngineAddresses.Allowed(address, out why);
}

/// <summary>Where an OpenSearch cluster is, and how to sign in to it.</summary>
[CredentialShape(OpenSearchConnector.Credential, "OpenSearch", Description = "An OpenSearch cluster's address, with a user and password (none for one on this machine without security).")]
public sealed class OpenSearchCredentials
{
    /// <summary>The cluster's address.</summary>
    [Required, Display(Name = "Address", Description = "https://search.example.com:9200; http://localhost:9200 for one on this machine.")]
    public string Url { get; set; } = "";

    /// <summary>The user; empty for a cluster without security (on this machine only).</summary>
    [Display(Name = "User", Description = "An internal user, or one the cluster's security maps. Empty for a cluster without security.")]
    public string Username { get; set; } = "";

    /// <summary>The user's password.</summary>
    [Display(Name = "Password"), CredentialField(Secret = true)]
    public string Password { get; set; } = "";
}

/// <summary>OpenSearch's dialect of the engines' shared REST calls: an object of text values is a <c>flat_object</c>.</summary>
public sealed class OpenSearchEngine(HttpClient http) : RestSearchEngine(http)
{
    /// <inheritdoc/>
    protected override string EngineName => "OpenSearch";

    /// <inheritdoc/>
    protected override string FlattenedType => "flat_object";

    /// <summary>A client for the credentials: their address, basic sign-in when there's a user, Gears' retries and logging.</summary>
    /// <exception cref="GearsException">The address isn't one, or isn't allowed.</exception>
    public static OpenSearchEngine For(OpenSearchCredentials credentials, IServiceProvider services, HttpMessageHandler? inner = null)
    {
        if (!Uri.TryCreate(credentials.Url?.Trim(), UriKind.Absolute, out var address))
            throw new GearsException(GearsError.Validation, $"{credentials.Url} isn't an address: https://search.example.com:9200.");
        if (!OpenSearchConnector.Allowed(address, out var why))
            throw new GearsException(GearsError.Validation, why!);
        AuthenticationHeaderValue? auth = string.IsNullOrEmpty(credentials.Username) ? null
            : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.Username}:{credentials.Password}")));
        var http = ConnectorHttp.Create(auth is null ? null : (request, _) => { request.Headers.Authorization = auth; return ValueTask.CompletedTask; },
            new ConnectorHttpOptions { BaseAddress = new Uri(address.GetLeftPart(UriPartial.Authority)), Timeout = TimeSpan.FromSeconds(30), MaxAttempts = 3 },
            services.GetService<ILoggerFactory>()?.CreateLogger<OpenSearchEngine>(), inner);
        return new OpenSearchEngine(http);
    }
}

/// <summary>The Search capability: OpenSearch as a search engine, for its credential.</summary>
public sealed class OpenSearchCapability : SearchCapability<NoSearchSettings, OpenSearchCredentials>
{
    /// <inheritdoc/>
    public override string Kind => OpenSearchConnector.EngineKind;

    /// <inheritdoc/>
    public override string Name => "OpenSearch";

    /// <inheritdoc/>
    public override string? Description => "An OpenSearch cluster, 2.19 or 3.x.";

    /// <inheritdoc/>
    protected override ISearchEngine Create(NoSearchSettings settings, OpenSearchCredentials credentials, IServiceProvider services)
        => OpenSearchEngine.For(credentials, services);
}

/// <summary>A credential's Test: the cluster answers, signed in, at a version Gears works with, and lets the user list its indexes.</summary>
public sealed class OpenSearchCredentialTest : ICredentialTest<OpenSearchCredentials>
{
    /// <inheritdoc/>
    public async Task<CredentialTestResult> TestAsync(OpenSearchCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            var engine = OpenSearchEngine.For(credentials, services);
            var (distribution, version) = await engine.AboutAsync(token);
            if (version is null || !string.Equals(distribution, "opensearch", StringComparison.OrdinalIgnoreCase))
                return CredentialTestResult.Failure(version is null ? $"{credentials.Url} answered, but not as OpenSearch does."
                    : $"{credentials.Url} is {distribution ?? "Elasticsearch"} {version}, not OpenSearch.");
            if (version < OpenSearchConnector.Oldest)
                return CredentialTestResult.Failure($"It's OpenSearch {version}: Gears works with 2.19, and 3.x on.");
            await engine.IndexesAsync("gears", token);
            return CredentialTestResult.Success($"Signed in to OpenSearch {version}.");
        }
        catch (GearsException e)
        {
            return CredentialTestResult.Failure(e.Message);
        }
        catch (HttpRequestException e)
        {
            return CredentialTestResult.Failure(e.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                ? "OpenSearch refused the user and password." : $"OpenSearch couldn't be reached: {e.Message}");
        }
    }
}
