using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Accounting.Core.Common;
using Accounting.Core.Security;

namespace Accounting.Server.Cloud;

/// <summary>
/// Tablets that work without internet ("tablet copy"): the Android app keeps the screens and a copy of
/// every page on the tablet, and entries made there wait on the tablet. Whenever the tablet can reach this
/// computer (shop Wi-Fi or Tailscale) it sends its waiting entries, which are booked here exactly like
/// the online copy's (same inbox, same order, same "p-NUMBER" references), and fetches the pages that
/// changed. Nothing goes through Firebase, so Google's daily limit does not apply.
///
/// A tablet is linked once with a username and password; it gets its own number series (M3, ...) and a
/// secret token. It is listed with the phones under Phone Anywhere ("lan-" id) and removed there.
/// </summary>
public sealed partial class CloudSync
{
    /// <summary>The last copy of every page made for tablets, per company, and the books' version it was made at.</summary>
    private readonly ConcurrentDictionary<string, (string Version, Dictionary<string, LanPage> Pages)> _lanPages = new();

    private sealed record LanPage(string Hash, string Perm, string Json);

    /// <summary>A linked tablet, found by its token.</summary>
    public sealed record Tablet(string Slug, Database Db, string Uid, long UserId, string Name, string Prefix);

    /// <summary>Link a tablet to this company as <paramref name="user"/>. Returns its token (kept on the tablet only).</summary>
    public (string Token, string Uid) LinkTablet(string slug, Database db, User user, string device)
    {
        var uid = "lan-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var token = slug + "." + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var me = JsonSerializer.Serialize(Endpoints.AuthApi.UserJson(user), Json.Options);
        var perms = string.Join(",", Permissions.For(user.ToActor()));
        db.Write(tx => tx.Execute(
            """
            INSERT INTO cloud_devices (uid, user_id, name, me, perms, prefix, token_hash)
            VALUES (@uid, @userId, @name, @me, @perms, @prefix, @hash)
            """,
            new { uid, userId = user.Id, name = device.Length > 60 ? device[..60] : device, me, perms, prefix = NextPrefix(tx), hash = TokenHash(token) }));
        return (token, uid);
    }

    /// <summary>The tablet holding this token, or null (unknown, removed on the computer, or its user switched off).</summary>
    public Tablet? FindTablet(string token)
    {
        var dot = token.IndexOf('.');
        if (dot <= 0 || !companies.Exists(token[..dot]))
            return null;
        var slug = token[..dot];
        var db = companies.Get(slug)!;
        var hash = TokenHash(token);
        var row = db.Read(tx => tx.Rows(
            """
            SELECT d.uid, d.user_id, d.name, d.prefix FROM cloud_devices d JOIN users u ON u.id = d.user_id
            WHERE d.token_hash = @hash AND d.uid LIKE 'lan-%' AND u.is_active = 1
            """, new { hash }).FirstOrDefault());
        return row is null ? null : new Tablet(slug, db, row.Str("uid"), row.Long("user_id"), row.Str("name"), row.Str("prefix"));
    }

    private static string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>What each kind of entry needs (as the online copy's rules), and the number it must have.</summary>
    private static string? Refusal(string number, string kind, string prefix, ISet<string> perms, bool entryAllowed)
    {
        if (!entryAllowed)
            return "Entries on phones are switched off on the computer.";
        var m = Regex.Match(number, $"^{Regex.Escape(prefix)}-(R-|Q-)?[0-9]{{6}}$");
        if (prefix.Length == 0 || !m.Success)
            return "This number is not in this tablet's series.";
        var tag = m.Groups[1].Value;
        var perm = (tag, kind) switch
        {
            ("", "sale") => "sales.create",
            ("R-", "receipt") => "receipts.create",
            ("Q-", "purchase") => "purchases.create",
            ("Q-", "payment") => "payments.create",
            ("Q-", "expense") => "expenses.create",
            ("Q-", "journal") => "journal.create",
            ("Q-", "contra") => "contra.create",
            ("Q-", "customer" or "vendor") => "parties.create",
            ("Q-", "product") => "products.manage",
            _ => null,
        };
        if (perm is null || !EntryPaths.ContainsKey(kind))
            return "This kind of entry cannot be made on a phone.";
        return perms.Contains(perm) ? null : "You are not allowed to do this from a phone.";
    }

    /// <summary>
    /// One sync of a tablet: take its waiting entries into the inbox and book them, then answer with the
    /// company document (user, number series, outcomes) and the hash of every page it may open.
    /// </summary>
    public async Task<JsonObject> SyncTabletAsync(Tablet t, User user, IReadOnlyList<(string Number, string Kind, string Body, string Created)> entries, CancellationToken ct)
    {
        var db = t.Db;
        // The user's details and permissions as they are now (role may have changed since linking).
        var me = JsonSerializer.Serialize(Endpoints.AuthApi.UserJson(user), Json.Options);
        var perms = Permissions.For(user.ToActor()).ToHashSet();
        db.Write(tx => tx.Execute("UPDATE cloud_devices SET me = @me, perms = @perms WHERE uid = @uid",
            new { me, perms = string.Join(",", perms.Order()), uid = t.Uid }));

        var gate = _locks.GetOrAdd(t.Slug, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var entryAllowed = State(db).GetValueOrDefault("entry") != "0";
            db.Write(tx =>
            {
                foreach (var e in entries)
                {
                    var refusal = Refusal(e.Number, e.Kind, t.Prefix, perms, entryAllowed);
                    tx.Execute(
                        """
                        INSERT INTO cloud_inbox (number, uid, user_id, kind, body, device, status, message, created)
                        VALUES (@number, @uid, @userId, @kind, @body, @device, @status, @message, @created)
                        ON CONFLICT (number) DO NOTHING
                        """,
                        new
                        {
                            number = e.Number, uid = t.Uid, userId = t.UserId, kind = e.Kind, body = e.Body, device = t.Name,
                            status = refusal is null ? "new" : "failed", message = refusal ?? "", created = e.Created,
                        });
                }
                return 0;
            });
            await BookWaitingAsync(t.Slug, db, $"uid = '{t.Uid}'", ct);
            var pages = await TabletPagesAsync(t.Slug, db, ct);

            var (name, members) = Members(db, $"uid = '{t.Uid}'");
            var m = members.Single();
            var results = new JsonObject();
            foreach (var o in m.Outcomes)
                results[o.Number] = new JsonObject { ["status"] = o.Status, ["message"] = o.Message, ["id"] = o.Id };
            var hashes = new JsonObject();
            foreach (var (id, page) in pages.Where(p => p.Value.Perm.Length == 0 || perms.Contains(p.Value.Perm)).OrderBy(p => p.Key, StringComparer.Ordinal))
                hashes[id] = page.Hash;
            return new JsonObject
            {
                ["received"] = new JsonArray([.. entries.Select(e => (JsonNode)e.Number)]),
                ["book"] = new JsonObject
                {
                    ["name"] = name,
                    ["updated"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                    ["me"] = m.Me,
                    ["prefix"] = m.Prefix,
                    ["next_sale"] = m.NextSale,
                    ["next_receipt"] = m.NextReceipt,
                    ["next_queue"] = m.NextQueue,
                    ["entry"] = entryAllowed,
                    ["results"] = results,
                    ["pages"] = hashes,
                },
            };
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The data of the pages asked for (only those the tablet's user may open), as JSON text.</summary>
    public async Task<JsonObject> TabletPagesAsync(Tablet t, User user, IEnumerable<string> ids, CancellationToken ct)
    {
        var perms = Permissions.For(user.ToActor()).ToHashSet();
        var pages = _lanPages.TryGetValue(t.Slug, out var made) ? made.Pages : await TabletPagesAsync(t.Slug, t.Db, ct);
        var answer = new JsonObject();
        foreach (var id in ids.Distinct().Take(200))
            if (pages.TryGetValue(id, out var p) && (p.Perm.Length == 0 || perms.Contains(p.Perm)))
                answer[id] = new JsonObject { ["hash"] = p.Hash, ["json"] = p.Json };
        return answer;
    }

    /// <summary>Every page of the company, made again only when something in the books changed.</summary>
    private async Task<Dictionary<string, LanPage>> TabletPagesAsync(string slug, Database db, CancellationToken ct)
    {
        var version = Version(db);
        if (_lanPages.TryGetValue(slug, out var made) && made.Version == version)
            return made.Pages;
        var pages = new ConcurrentDictionary<string, LanPage>();
        await Parallel.ForEachAsync(Views(db), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (view, token) =>
        {
            var json = await FetchAsync(slug, view, token);
            if (json is null)
                return;
            var hash = PageHash(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(view.Perm + "\n" + json))));
            pages[DocId(view.Path)] = new LanPage(hash, view.Perm, json);
        });
        var result = new Dictionary<string, LanPage>(pages);
        _lanPages[slug] = (version, result);
        return result;
    }
}
