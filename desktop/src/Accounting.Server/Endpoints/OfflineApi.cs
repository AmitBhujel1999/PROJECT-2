using System.Text.Json;
using Accounting.Core;
using Accounting.Core.Security;
using Accounting.Server.Cloud;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Accounting.Server.Endpoints;

/// <summary>
/// /api/offline/: the tablet copy (<see cref="CloudSync"/>, LanSync.cs). The Android app calls these from
/// its own built-in screens (https://appassets.androidplatform.net), so they take a bearer token instead of
/// the session cookie and answer cross-origin requests from that address only (see ApiServer).
/// </summary>
public static class OfflineApi
{
    /// <summary>Where the Android app's built-in screens run.</summary>
    public const string AppOrigin = "https://appassets.androidplatform.net";

    public static void Map(RouteGroupBuilder api)
    {
        var anon = new AnonymousApi();

        // Link a tablet: username + password of a user of the company (and which company, when there are several).
        api.MapPost("offline/link", async (HttpContext h) =>
        {
            var a = Api.Of(h);
            var sync = ApiServer.Cloud(h) ?? throw new BusinessError("The tablet copy is not available in this program.", "OFFLINE_OFF", 404);
            ApiServer.CheckLoginRate(h);
            var body = await a.BodyAsync();
            var username = body.ReqStr("username");
            var password = body.Str("password") ?? throw new ValidationError("password", "This field is required.");
            var device = body.Str("device") ?? "Tablet";
            var registry = ApiServer.Companies(h);
            var list = registry.List();
            var slug = body.Str("company") is { Length: > 0 } wanted ? wanted : list.Count == 1 ? list[0].Slug : null;
            if (slug is null)
                return Api.Ok(new { choose = list.Select(c => new { slug = c.Slug, name = c.Name }) }, "Choose the company.");
            var db = registry.Get(slug) ?? throw new BusinessError("Unknown company.", "UNKNOWN_COMPANY");
            var ip = h.Connection.RemoteIpAddress?.ToString();
            var user = db.Write(tx => UserService.TryAuthenticate(tx, username, password, ip));
            if (user is null)
            {
                ApiServer.RecordFailedLogin(h);
                throw new BusinessError("Invalid username or password.", "INVALID_CREDENTIALS");
            }
            var (token, uid) = sync.LinkTablet(slug, db, user, device);
            var name = list.First(c => c.Slug == slug).Name;
            return Api.Ok(new { token, uid, company = name }, "Tablet linked.");
        }).WithMetadata(anon);

        // Send the tablet's waiting entries; get the company document and the hash of every page.
        api.MapPost("offline/sync", async (HttpContext h) =>
        {
            var (sync, tablet, user) = Tablet(h);
            var body = await Api.Of(h).BodyAsync();
            var entries = new List<(string Number, string Kind, string Body, string Created)>();
            if (body.TryGetProperty("entries", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var e in list.EnumerateArray().Take(1000))
                    entries.Add((e.ReqStr("number"), e.ReqStr("kind"), e.Str("body") ?? "{}", e.Str("created") ?? ""));
            var answer = await sync.SyncTabletAsync(tablet, user, entries, h.RequestAborted);
            return Results.Text($$"""{"success":true,"data":{{answer.ToJsonString()}},"message":""}""", "application/json");
        }).WithMetadata(anon);

        // The data of pages whose hash changed (at most 200 a call).
        api.MapPost("offline/pages", async (HttpContext h) =>
        {
            var (sync, tablet, user) = Tablet(h);
            var body = await Api.Of(h).BodyAsync();
            var ids = body.TryGetProperty("ids", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(x => x.GetString() ?? "").ToList()
                : [];
            var pages = await sync.TabletPagesAsync(tablet, user, ids, h.RequestAborted);
            return Results.Text($$"""{"success":true,"data":{{pages.ToJsonString()}},"message":""}""", "application/json");
        }).WithMetadata(anon);
    }

    private static (CloudSync Sync, CloudSync.Tablet Tablet, User User) Tablet(HttpContext h)
    {
        var sync = ApiServer.Cloud(h) ?? throw new BusinessError("The tablet copy is not available in this program.", "OFFLINE_OFF", 404);
        var auth = h.Request.Headers.Authorization.ToString();
        var token = auth.StartsWith("Bearer ", StringComparison.Ordinal) ? auth["Bearer ".Length..].Trim() : "";
        var tablet = token.Length > 0 ? sync.FindTablet(token) : null;
        var user = tablet is null ? null : tablet.Db.Read(tx => UserService.Get(tx, tablet.UserId));
        if (tablet is null || user is null || !user.IsActive)
            throw new BusinessError("This tablet is not linked any more. Link it again.", "NOT_LINKED", 401);
        return (sync, tablet, user);
    }
}
