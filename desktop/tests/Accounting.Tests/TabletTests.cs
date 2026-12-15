using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Accounting.Server;
using Accounting.Server.Cloud;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Accounting.Tests;

/// <summary>The tablet copy: a tablet keeps its own copy and syncs with the computer over the shop Wi-Fi (no Firebase).</summary>
public sealed class TabletTests : IAsyncLifetime
{
    private const string Origin = "https://appassets.androidplatform.net";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acct-tablet-" + Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private readonly CookieContainer _cookies = new();

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        // Firebase is never called for tablets: an address that does not answer.
        var config = new CloudConfig("key", "p", "https://example.web.app", "http://127.0.0.1:9/auth", "http://127.0.0.1:9/token", "http://127.0.0.1:9/fs");
        _app = ApiServer.Build(new ServerOptions(Path.Combine(_folder, "company.db"), null, ["http://127.0.0.1:0"], Cloud: config));
        await _app.StartAsync();
        _http = new HttpClient(new HttpClientHandler { CookieContainer = _cookies }) { BaseAddress = new Uri(_app.Urls.First()) };
        await _http.GetAsync("/api/auth/csrf/");
        var csrf = _cookies.GetCookies(_http.BaseAddress!)[ApiServer.CsrfCookie]!.Value;
        using var setup = new HttpRequestMessage(HttpMethod.Post, "/api/companies/")
        {
            Content = JsonContent.Create(new { name = "Himal Traders", setup = true, admin_username = "admin", admin_password = "Admin@12345", demo = true }),
        };
        setup.Headers.Add("X-CSRFToken", csrf);
        (await _http.SendAsync(setup)).EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    /// <summary>A call as the tablet's built-in screens make it: other origin, no cookies, bearer token.</summary>
    private async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> Tablet(string path, object body, string? token = null)
    {
        using var client = new HttpClient { BaseAddress = _http.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Origin", Origin);
        if (token is not null)
            request.Headers.Authorization = new("Bearer", token);
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone(), response);
    }

    private async Task<string> LinkAsync()
    {
        var (status, body, _) = await Tablet("/api/offline/link/", new { username = "admin", password = "Admin@12345", device = "2410CRP4CG" });
        Assert.Equal(HttpStatusCode.OK, status);
        return body.GetProperty("data").GetProperty("token").GetString()!;
    }

    [Fact]
    public async Task LinksOnlyWithTheRightPassword()
    {
        var (status, body, response) = await Tablet("/api/offline/link/", new { username = "admin", password = "wrong", device = "Tab" });
        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.Equal("INVALID_CREDENTIALS", body.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(Origin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());

        var (s2, b2, _) = await Tablet("/api/offline/sync/", new { entries = Array.Empty<object>() }, "main.not-a-real-token");
        Assert.Equal(HttpStatusCode.Unauthorized, s2);
        Assert.Equal("NOT_LINKED", b2.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task PreflightFromTheAppIsAllowed()
    {
        using var client = new HttpClient { BaseAddress = _http.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/offline/sync/");
        request.Headers.Add("Origin", Origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
        request.Headers.Add("Access-Control-Request-Private-Network", "true");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(Origin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("Authorization", response.Headers.GetValues("Access-Control-Allow-Headers").Single());
        Assert.Equal("true", response.Headers.GetValues("Access-Control-Allow-Private-Network").Single());

        // Another site gets no CORS permission.
        using var other = new HttpRequestMessage(HttpMethod.Options, "/api/offline/sync/");
        other.Headers.Add("Origin", "https://evil.example");
        Assert.False((await client.SendAsync(other)).Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task SyncBooksEntriesAndGivesChangedPages()
    {
        var token = await LinkAsync();

        // First sync: nothing to send; the tablet gets its series and the hash of every page.
        var (_, first, _) = await Tablet("/api/offline/sync/", new { entries = Array.Empty<object>() }, token);
        var book = first.GetProperty("data").GetProperty("book");
        var prefix = book.GetProperty("prefix").GetString()!;
        Assert.Matches("^M[0-9]+$", prefix);
        Assert.Equal("Himal Traders", book.GetProperty("name").GetString());
        Assert.Equal(1, book.GetProperty("next_queue").GetInt64());
        var hashes = book.GetProperty("pages").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        Assert.True(hashes.Count > 30);
        Assert.True(hashes.ContainsKey("vendors"));

        var (_, pages, _) = await Tablet("/api/offline/pages/", new { ids = new[] { "vendors", "products", "no-such-page" } }, token);
        var vendors = JsonDocument.Parse(pages.GetProperty("data").GetProperty("vendors").GetProperty("json").GetString()!).RootElement;
        Assert.True(vendors.GetProperty("results").GetArrayLength() > 0);
        Assert.False(pages.GetProperty("data").TryGetProperty("no-such-page", out _));

        // Made offline: a new vendor and a purchase from it (uses the vendor's queue number).
        var date = DateTime.Today.ToString("yyyy-MM-dd");
        var entries = new object[]
        {
            new { number = $"{prefix}-Q-000001", kind = "vendor", created = "2026-01-01T10:00:00Z",
                  body = JsonSerializer.Serialize(new { name = "Tablet Vendor", credit_terms = "DAYS_30", credit_days = 30 }) },
            new { number = $"{prefix}-Q-000002", kind = "product", created = "2026-01-01T10:01:00Z",
                  body = JsonSerializer.Serialize(new { name = "Tablet Item", unit = "PCS", purchase_price = "100", selling_price = "150", tax_rate = "13" }) },
            new { number = $"{prefix}-Q-000003", kind = "purchase", created = "2026-01-01T10:02:00Z",
                  body = JsonSerializer.Serialize(new { party = $"p-{prefix}-Q-000001", date, vendor_bill_number = "TB-1",
                      items = new[] { new { product = $"p-{prefix}-Q-000002", quantity = "5", unit_price = "100" } } }) },
            // Not this tablet's series: refused.
            new { number = "M99-Q-000001", kind = "vendor", created = "2026-01-01T10:03:00Z", body = "{}" },
        };
        var (status, second, _) = await Tablet("/api/offline/sync/", new { entries }, token);
        Assert.Equal(HttpStatusCode.OK, status);
        var data = second.GetProperty("data");
        Assert.Equal(4, data.GetProperty("received").GetArrayLength());
        var results = data.GetProperty("book").GetProperty("results");
        foreach (var n in new[] { "Q-000001", "Q-000002", "Q-000003" })
            Assert.True(results.GetProperty($"{prefix}-{n}").GetProperty("status").GetString() == "booked",
                results.GetProperty($"{prefix}-{n}").GetProperty("message").GetString());
        Assert.Equal("failed", results.GetProperty("M99-Q-000001").GetProperty("status").GetString());
        Assert.Equal(4, data.GetProperty("book").GetProperty("next_queue").GetInt64());

        // Sending the same entries again books nothing twice.
        await Tablet("/api/offline/sync/", new { entries }, token);
        var (_, vendorsAgain, _) = await Tablet("/api/offline/pages/", new { ids = new[] { "vendors" } }, token);
        var list = JsonDocument.Parse(vendorsAgain.GetProperty("data").GetProperty("vendors").GetProperty("json").GetString()!).RootElement;
        Assert.Single(list.GetProperty("results").EnumerateArray(), v => v.GetProperty("name").GetString() == "Tablet Vendor");

        // The vendors page changed, so its hash did; an untouched page kept its hash.
        var after = data.GetProperty("book").GetProperty("pages").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        Assert.NotEqual(hashes["vendors"], after["vendors"]);
        Assert.Equal(hashes["settings"], after["settings"]);
    }

    [Fact]
    public async Task RemovedTabletCannotSync()
    {
        var token = await LinkAsync();
        var sync = _app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<CloudSync>().Single();
        var tablet = sync.FindTablet(token)!;
        sync.RemoveDevice("main", tablet.Uid);
        var (status, _, _) = await Tablet("/api/offline/sync/", new { entries = Array.Empty<object>() }, token);
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }
}
