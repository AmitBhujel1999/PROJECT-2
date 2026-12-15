using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Accounting.Core.Common;
using Accounting.Core.Security;
using Microsoft.Extensions.Hosting;

namespace Accounting.Server.Cloud;

/// <summary>
/// The online copy for phones. While a company has it switched on, this keeps a copy of its screens'
/// data in Firebase: every page the phone may open (lists, documents, ledgers, reports) is fetched
/// from this server exactly as the web screens get it, compressed, and uploaded when it changed.
/// Phones join by pairing on the local network (<see cref="StartPairing"/>) and can only read the
/// pages their user's role allows (firebase/firestore.rules).
///
/// Firestore layout: books/{book} (owner, members) and books/{book}/views/{page} (gzip+base64 JSON in
/// one or more parts), books/{book}/pairing/{code} (a phone asking to join).
/// </summary>
public sealed partial class CloudSync(CompanyRegistry companies, Firebase firebase, Func<string> serverUrl) : BackgroundService
{
    /// <summary>Lets the sync read this server's pages as the company's administrator (loopback only).</summary>
    public static readonly string InternalKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static readonly TimeSpan MinGap = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FullRefresh = TimeSpan.FromHours(6);

    /// <summary>
    /// How often the phones' outbox is checked. Each check is a Firestore read (two with the rules'
    /// owner lookup), and the free plan allows 50,000 reads a day for all companies and phones together:
    /// every 15 seconds for three companies used most of it. Right after a phone entry arrives it is
    /// checked often again for a while, since more usually follow. Idle: every 3 minutes (about 3,000
    /// reads a day for three companies left open all day).
    /// </summary>
    private static readonly TimeSpan OutboxIdle = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan OutboxBusy = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan BusyFor = TimeSpan.FromMinutes(5);

    /// <summary>Outcomes of phone entries kept in the book document for the phones (newest first, at most this many per phone).</summary>
    private const int OutcomesPerPhone = 200;

    private readonly ConcurrentDictionary<string, DateTime> _outboxDue = new();
    private readonly ConcurrentDictionary<string, DateTime> _outboxBusyUntil = new();
    private const int PartChars = 900_000;

    /// <param name="Short">Code to type on the phone ("K7P2-M9QX"), published as codes/{short} -> book + code.</param>
    private sealed record Pairing(string Slug, long UserId, string Me, string[] Perms, DateTime ExpiresUtc, string Short, bool Published = false);

    /// <summary>Pairings a phone completed (code -> when), so the PC screen can say "Linked".</summary>
    private readonly ConcurrentDictionary<string, DateTime> _linked = new();

    /// <summary>Typed codes published in Firebase, to remove when used or expired (short -> expiry).</summary>
    private readonly ConcurrentDictionary<string, DateTime> _published = new();

    private readonly ConcurrentDictionary<string, Pairing> _pairings = new();
    private readonly ConcurrentDictionary<string, FirebaseSession> _sessions = new();
    private readonly ConcurrentDictionary<string, bool> _forced = new();
    private readonly ConcurrentDictionary<string, bool> _bookReady = new();
    /// <summary>Wakes the background loop early (a phone code to publish, "Upload now").</summary>
    private readonly SemaphoreSlim _wake = new(0);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly HttpClient _self = new() { Timeout = TimeSpan.FromSeconds(60) };

    public CloudConfig Config => firebase.Config;

    // ------------------------------------------------------------------ settings (CloudApi)

    public static Dictionary<string, string> State(Database db) =>
        db.Read(tx => tx.Rows("SELECT key, value FROM cloud_state").ToDictionary(r => r.Str("key"), r => r.Str("value")));

    private static void SetState(Database db, string key, string? value) => db.Write(tx =>
    {
        if (value is null)
            tx.Execute("DELETE FROM cloud_state WHERE key = @key", new { key });
        else
            tx.Execute("INSERT INTO cloud_state (key, value) VALUES (@key, @value) ON CONFLICT (key) DO UPDATE SET value = @value", new { key, value });
        return 0;
    });

    public void SetEnabled(string slug, bool enabled)
    {
        var db = companies.Get(slug)!;
        SetState(db, "enabled", enabled ? "1" : "0");
        SetState(db, "last_error", null);
        if (enabled)
            SyncSoon(slug);
    }

    public void SyncSoon(string slug)
    {
        _forced[slug] = true;
        _wake.Release();
    }

    /// <summary>A one-time code (10 minutes) the phone of <paramref name="user"/> uses to join.</summary>
    public (string Code, string Short, string Url, DateTime ExpiresUtc) StartPairing(string slug, User user, string me, IEnumerable<string> perms)
    {
        var db = companies.Get(slug)!;
        var state = State(db);
        if (state.GetValueOrDefault("enabled") != "1" || !state.TryGetValue("book", out var book))
            throw new Core.BusinessError("The online copy is switched off. An administrator can switch it on under Settings > Phone anywhere.",
                "CLOUD_OFF");
        foreach (var old in _pairings.Where(p => p.Value.ExpiresUtc < DateTime.UtcNow).Select(p => p.Key).ToList())
            _pairings.TryRemove(old, out _);
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var expires = DateTime.UtcNow.AddMinutes(10);
        // Easy to type: no 0/O, 1/I/L.
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        var letters = RandomNumberGenerator.GetBytes(8).Select(b => alphabet[b % alphabet.Length]).ToArray();
        var shortCode = new string(letters, 0, 4) + "-" + new string(letters, 4, 4);
        _pairings[code] = new Pairing(slug, user.Id, me, perms.ToArray(), expires, shortCode);
        _wake.Release();
        return (code, shortCode, $"{firebase.Config.AppUrl}/link?b={book}&c={code}", expires);
    }

    /// <summary>True once a phone has used this pairing.</summary>
    public bool IsLinked(string code) => _linked.ContainsKey(code);

    /// <summary>Allow or stop sales and receipts made on phones.</summary>
    public void SetPhoneEntry(string slug, bool allowed)
    {
        SetState(companies.Get(slug)!, "entry", allowed ? "1" : "0");
        SyncSoon(slug);
    }

    /// <summary>Book a phone sale/receipt that failed before (after fixing the cause, e.g. stock).</summary>
    public void Retry(string slug, string number)
    {
        companies.Get(slug)!.Write(tx => tx.Execute("UPDATE cloud_inbox SET status = 'new', message = '' WHERE number = @number AND status = 'failed'", new { number }));
        SyncSoon(slug);
    }

    public void RemoveDevice(string slug, string uid)
    {
        var db = companies.Get(slug)!;
        db.Write(tx => tx.Execute("DELETE FROM cloud_devices WHERE uid = @uid", new { uid }));
        SyncSoon(slug);
    }

    // ------------------------------------------------------------------ background loop

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        while (!ct.IsCancellationRequested)
        {
            foreach (var (slug, _) in companies.List())
            {
                try
                {
                    await TickAsync(slug, wait: false, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    SetState(companies.Get(slug)!, "last_error", e is CloudError or HttpRequestException ? e.Message : e.GetType().Name + ": " + e.Message);
                }
            }
            var waiting = _pairings.Values.Any(p => p.ExpiresUtc > DateTime.UtcNow) || !_forced.IsEmpty;
            await _wake.WaitAsync(waiting ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(15), ct);
        }
    }

    /// <summary>One round for one company now (waits for a round already running): join waiting phones, upload what changed.</summary>
    public Task TickAsync(string slug, CancellationToken ct) => TickAsync(slug, wait: true, ct);

    private async Task TickAsync(string slug, bool wait, CancellationToken ct)
    {
        var gate = _locks.GetOrAdd(slug, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(wait ? Timeout.Infinite : 0, ct))
            return;
        try
        {
            var db = companies.Get(slug)!;
            var state = State(db);
            if (state.GetValueOrDefault("enabled") != "1")
                return;
            var session = await SessionAsync(slug, db, state, ct);
            var book = state.GetValueOrDefault("book") ?? NewBook(db);

            // The book must exist (us as owner) before anything under it can be read or written.
            if (!_bookReady.ContainsKey($"{slug}/{book}"))
            {
                await firebase.CommitAsync(session.IdToken, [BookDoc(db, book, session.Uid)], ct);
                _bookReady[$"{slug}/{book}"] = true;
            }

            var joined = _pairings.Any(p => p.Value.Slug == slug && p.Value.ExpiresUtc > DateTime.UtcNow)
                && await AcceptPairingsAsync(slug, db, book, session, ct);
            if (OutboxDue(slug, db, wait || joined))
            {
                var (arrived, booked) = await BookPhoneEntriesAsync(slug, db, book, session, ct);
                var nowUtc = DateTime.UtcNow;
                if (arrived)
                    _outboxBusyUntil[slug] = nowUtc + BusyFor;
                _outboxDue[slug] = nowUtc + (_outboxBusyUntil.GetValueOrDefault(slug) > nowUtc ? OutboxBusy : OutboxIdle);
                if (booked)
                    _forced[slug] = true;
            }

            var version = Version(db);
            var lastSync = DateTime.TryParse(state.GetValueOrDefault("last_sync"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
                ? t : DateTime.MinValue;
            var forced = _forced.TryRemove(slug, out _);
            var changed = version != state.GetValueOrDefault("version");
            var due = forced || joined || DateTime.UtcNow - lastSync > FullRefresh || (changed && DateTime.UtcNow - lastSync > MinGap);
            if (!due)
                return;
            await SyncAsync(slug, db, book, session, ct);
            SetState(db, "version", version);
            SetState(db, "last_sync", DateTime.UtcNow.ToString("O"));
            SetState(db, "last_error", null);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Whether to look at the phones' outbox in this round: never when no phone is linked (and nothing
    /// is waiting to be booked again), at once when asked ("Try again", a new phone), else on schedule.
    /// </summary>
    private bool OutboxDue(string slug, Database db, bool now)
    {
        if (now || _forced.ContainsKey(slug))
            return true;
        if (db.Read(tx => tx.Scalar<long>(
                $"SELECT (SELECT COUNT(*) FROM cloud_devices WHERE {FirebaseDevice}) + (SELECT COUNT(*) FROM cloud_inbox WHERE status = 'new' AND {FirebaseDevice})")) == 0)
            return false;
        return DateTime.UtcNow >= _outboxDue.GetValueOrDefault(slug);
    }

    private static string NewBook(Database db)
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyz23456789";
        var book = new string(RandomNumberGenerator.GetBytes(20).Select(b => alphabet[b % alphabet.Length]).ToArray());
        SetState(db, "book", book);
        return book;
    }

    /// <summary>Changes whenever anything in the books changes (every change is in the audit log), or the day changes.</summary>
    private static string Version(Database db) => db.Read(tx =>
        $"{tx.Scalar<long>("SELECT COALESCE(MAX(id), 0) FROM audit_log")}|{tx.Today:yyyy-MM-dd}|" +
        $"{tx.Scalar<string>("SELECT updated_at FROM business_settings WHERE id = 1")}|" +
        $"{tx.Scalar<string>("SELECT group_concat(uid) FROM (SELECT uid FROM cloud_devices ORDER BY uid)") ?? ""}");

    private async Task<FirebaseSession> SessionAsync(string slug, Database db, Dictionary<string, string> state, CancellationToken ct)
    {
        if (_sessions.TryGetValue(slug, out var s) && s.ExpiresUtc > DateTime.UtcNow)
            return s;
        s = state.TryGetValue("refresh", out var refresh)
            ? await firebase.RefreshAsync(refresh, ct)
            : await firebase.SignUpAnonymousAsync(ct);
        SetState(db, "uid", s.Uid);
        SetState(db, "refresh", s.RefreshToken);
        _sessions[slug] = s;
        return s;
    }

    // ------------------------------------------------------------------ pairing

    private async Task<bool> AcceptPairingsAsync(string slug, Database db, string book, FirebaseSession session, CancellationToken ct)
    {
        // The book document must exist (with us as owner) before phones can ask to join; typed codes
        // are published so a phone can find the book from the code alone.
        var publish = new List<JsonObject> { BookDoc(db, book, session.Uid) };
        foreach (var (code, p) in _pairings.Where(p => p.Value.Slug == slug && !p.Value.Published && p.Value.ExpiresUtc > DateTime.UtcNow).ToList())
        {
            publish.Add(firebase.Update($"codes/{p.Short}", new JsonObject
            {
                ["owner"] = Firebase.Str(session.Uid), ["book"] = Firebase.Str(book), ["code"] = Firebase.Str(code),
                ["expires"] = Firebase.Time(p.ExpiresUtc),
            }));
            _pairings[code] = p with { Published = true };
            _published[p.Short] = p.ExpiresUtc;
        }
        foreach (var (shortCode, _) in _published.Where(x => x.Value < DateTime.UtcNow).ToList())
        {
            publish.Add(firebase.Delete($"codes/{shortCode}"));
            _published.TryRemove(shortCode, out _);
        }
        await firebase.CommitAsync(session.IdToken, publish, ct);
        var requests = await firebase.ListAsync(session.IdToken, $"books/{book}/pairing", ct);
        var joined = false;
        var writes = new List<JsonObject>();
        foreach (var doc in requests)
        {
            var name = doc["name"]!.GetValue<string>();
            var code = name[(name.LastIndexOf('/') + 1)..];
            var uid = Firebase.FieldString(doc, "uid");
            var device = Firebase.FieldString(doc, "device") ?? "";
            writes.Add(firebase.Delete($"books/{book}/pairing/{code}"));
            if (uid is null || !_pairings.TryRemove(code, out var pairing) || pairing.Slug != slug || pairing.ExpiresUtc < DateTime.UtcNow)
                continue;
            _linked[code] = DateTime.UtcNow;
            if (_published.TryRemove(pairing.Short, out _))
                writes.Add(firebase.Delete($"codes/{pairing.Short}"));
            db.Write(tx =>
            {
                // Each phone gets its own invoice series: M1-000001, M2-000001, ...
                var prefix = tx.Scalar<string?>("SELECT prefix FROM cloud_devices WHERE uid = @uid", new { uid }) is { Length: > 0 } p ? p : NextPrefix(tx);
                return tx.Execute(
                    """
                    INSERT INTO cloud_devices (uid, user_id, name, me, perms, prefix) VALUES (@uid, @userId, @name, @me, @perms, @prefix)
                    ON CONFLICT (uid) DO UPDATE SET user_id = @userId, name = @name, me = @me, perms = @perms, prefix = @prefix
                    """,
                    new { uid, userId = pairing.UserId, name = device.Length > 60 ? device[..60] : device, me = pairing.Me, perms = string.Join(",", pairing.Perms), prefix });
            });
            joined = true;
        }
        if (joined)
            writes.Add(BookDoc(db, book, session.Uid));
        if (writes.Count > 0)
            await firebase.CommitAsync(session.IdToken, writes, ct);
        return joined;
    }

    /// <summary>A new phone's own series: M1, M2, ... (never one used before, also by removed phones).</summary>
    private static string NextPrefix(Tx tx) =>
        "M" + (tx.Query<string>("SELECT number FROM cloud_inbox UNION SELECT prefix || '-' FROM cloud_devices WHERE prefix <> ''")
            .Select(n => int.TryParse(n[1..n.IndexOf('-')], out var k) ? k : 0).DefaultIfEmpty(0).Max() + 1);

    /// <summary>Phones of the online copy (Firebase accounts); tablets that sync over the shop Wi-Fi have "lan-" ids.</summary>
    private const string FirebaseDevice = "uid NOT LIKE 'lan-%'";

    /// <summary>A phone allowed in, with the next free numbers of its series and what happened to its recent entries.</summary>
    private sealed record Member(string Uid, string Name, string Me, string[] Perms, string Prefix, long NextSale, long NextReceipt, long NextQueue,
        List<(string Number, string Status, string Message, long Id)> Outcomes);

    private static (string Name, List<Member> Members) Members(Database db, string where)
    {
        var (name, devices, numbers, outcomes) = db.Read(tx => (
            BusinessSettings.Get(tx).BusinessName,
            tx.Rows($"SELECT * FROM cloud_devices WHERE {where}").Select(r => (Uid: r.Str("uid"), Name: r.Str("name"), Me: r.Str("me"), Perms: r.Str("perms"), Prefix: r.Str("prefix"))).ToList(),
            tx.Query<string>("SELECT number FROM sales WHERE number LIKE 'M%' UNION ALL SELECT number FROM customer_receipts WHERE number LIKE 'M%' UNION ALL SELECT number FROM cloud_inbox").ToList(),
            // What happened to each phone's recent entries (booked or failed), newest first.
            tx.Rows(
                """
                SELECT uid, number, status, message, COALESCE(doc_id, 0) AS doc_id FROM (
                  SELECT *, ROW_NUMBER() OVER (PARTITION BY uid ORDER BY received_at DESC, number DESC) AS n
                  FROM cloud_inbox WHERE status IN ('booked', 'failed'))
                WHERE n <= @limit
                """, new { limit = OutcomesPerPhone })
                .Select(r => (Uid: r.Str("uid"), Number: r.Str("number"), Status: r.Str("status"), Message: r.Str("message"), Id: r.Long("doc_id")))
                .ToLookup(r => r.Uid)));
        // The next free number of each phone's series (after everything booked or received).
        // tag "" = sales, "R-" = receipts, "Q-" = everything else waiting under a queue number.
        long Next(string prefix, string tag) => prefix.Length == 0 ? 1 : numbers
            .Where(n => n.StartsWith(prefix + "-" + tag) && n.Length == prefix.Length + 7 + tag.Length)
            .Select(n => long.TryParse(n[^6..], out var k) ? k : 0).DefaultIfEmpty(0).Max() + 1;
        return (name, devices.Select(d => new Member(d.Uid, d.Name, d.Me, d.Perms.Split(',', StringSplitOptions.RemoveEmptyEntries), d.Prefix,
            Next(d.Prefix, ""), Next(d.Prefix, "R-"), Next(d.Prefix, "Q-"),
            outcomes[d.Uid].Select(o => (o.Number, o.Status, o.Message, o.Id)).ToList())).ToList());
    }

    /// <summary>
    /// books/{book}: owner, company name, the phones allowed in (their user, role permissions), and a
    /// short hash of every uploaded page: phones keep pages and only download one again when its hash
    /// changed, so most screens cost no Firestore read.
    /// </summary>
    private JsonObject BookDoc(Database db, string book, string ownerUid)
    {
        var pages = new JsonObject();
        foreach (var r in db.Read(tx => tx.Rows("SELECT id, hash FROM cloud_views ORDER BY id").ToList()))
            pages[r.Str("id")] = Firebase.Str(PageHash(r.Str("hash")));
        var (name, list) = Members(db, FirebaseDevice);
        var members = new JsonObject();
        foreach (var d in list)
            members[d.Uid] = Firebase.Map(new JsonObject
            {
                ["device"] = Firebase.Str(d.Name),
                ["me"] = Firebase.Str(d.Me),
                ["perms"] = Firebase.Array(d.Perms),
                ["prefix"] = Firebase.Str(d.Prefix),
                ["next_sale"] = Firebase.Int(d.NextSale),
                ["next_receipt"] = Firebase.Int(d.NextReceipt),
                ["next_queue"] = Firebase.Int(d.NextQueue),
                ["results"] = Firebase.Map(Outcomes(d.Outcomes)),
            });
        return firebase.Update($"books/{book}", new JsonObject
        {
            ["owner"] = Firebase.Str(ownerUid),
            ["name"] = Firebase.Str(name),
            ["members"] = Firebase.Map(members),
            ["entry"] = Firebase.Bool(State(db).GetValueOrDefault("entry") != "0"),
            ["pages"] = Firebase.Map(pages),
            ["updated"] = Firebase.Time(DateTime.UtcNow),
        });
    }

    /// <summary>The short page hash phones compare (12 hex digits of the page's SHA-256).</summary>
    public static string PageHash(string hash) => hash.Length > 12 ? hash[..12] : hash;

    private static JsonObject Outcomes(IEnumerable<(string Number, string Status, string Message, long Id)> rows)
    {
        var map = new JsonObject();
        foreach (var r in rows)
            map[r.Number] = Firebase.Map(new JsonObject
            {
                ["status"] = Firebase.Str(r.Status),
                ["message"] = Firebase.Str(r.Message),
                ["id"] = Firebase.Int(r.Id),
            });
        return map;
    }

    // ------------------------------------------------------------------ entries made on phones

    /// <summary>
    /// What a phone may make away from the shop, and where it is booked. Sales and receipts keep the
    /// number the phone gave them (M1-000001 / M1-R-000001, printed for the customer); everything else
    /// waits under a queue number (M1-Q-000001) and gets its own number here when booked.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> EntryPaths = new Dictionary<string, string>
    {
        ["sale"] = "sales/", ["receipt"] = "customer-receipts/", ["purchase"] = "purchases/", ["payment"] = "vendor-payments/",
        ["expense"] = "expenses/", ["journal"] = "journal/vouchers/", ["contra"] = "cash-bank/contras/",
        ["customer"] = "customers/", ["vendor"] = "vendors/", ["product"] = "products/",
    };

    /// <summary>
    /// Take the phones' new entries out of Firebase (books/{book}/outbox) into the inbox here, then book
    /// each one as the phone's user, in the order the phone made them. An entry may name another one still
    /// waiting ("p-M1-Q-000001", e.g. a purchase from a vendor added on the phone): that one is booked first
    /// and its new id put in. The result goes back to the phone (books/{book}/results/{number}).
    /// Outcomes also go into the book document (<see cref="BookDoc"/>), which phones read anyway, so a
    /// phone learns about all its entries with one read instead of one per entry.
    /// Returns whether new entries arrived and whether anything was booked.
    /// </summary>
    private async Task<(bool Arrived, bool Booked)> BookPhoneEntriesAsync(string slug, Database db, string book, FirebaseSession session, CancellationToken ct)
    {
        var docs = await firebase.ListAsync(session.IdToken, $"books/{book}/outbox", ct);
        var results = new List<JsonObject>();
        if (docs.Count > 0)
        {
            var refused = new List<(string Number, string Uid, string Message)>();
            db.Write(tx =>
            {
                foreach (var doc in docs)
                {
                    var name = doc["name"]!.GetValue<string>();
                    var number = name[(name.LastIndexOf('/') + 1)..];
                    var uid = Firebase.FieldString(doc, "uid") ?? "";
                    var userId = tx.Scalar<long?>("SELECT user_id FROM cloud_devices WHERE uid = @uid", new { uid });
                    var kind = Firebase.FieldString(doc, "kind") ?? "";
                    var message = userId is null ? "This phone is no longer linked." : !EntryPaths.ContainsKey(kind) ? "This kind of entry cannot be made on a phone." : "";
                    if (message.Length > 0 && tx.Scalar<long>("SELECT COUNT(*) FROM cloud_inbox WHERE number = @number", new { number }) == 0)
                        refused.Add((number, uid, message));
                    tx.Execute(
                        """
                        INSERT INTO cloud_inbox (number, uid, user_id, kind, body, device, status, message, created)
                        VALUES (@number, @uid, @userId, @kind, @body, @device, @status, @message, @created)
                        ON CONFLICT (number) DO NOTHING
                        """,
                        new
                        {
                            number, uid, userId, kind = kind.Length > 0 ? kind : "sale",
                            body = Firebase.FieldString(doc, "body") ?? "{}", device = Firebase.FieldString(doc, "device") ?? "",
                            status = message.Length > 0 ? "failed" : "new", message,
                            created = doc["fields"]?["created"]?["timestampValue"]?.GetValue<string>() ?? "",
                        });
                }
                return 0;
            });
            await firebase.CommitAsync(session.IdToken,
                docs.Select(d => firebase.Delete($"books/{book}/outbox/{d["name"]!.GetValue<string>().Split('/')[^1]}")).ToList(), ct);
            results.AddRange(refused.Select(r => Outcome(book, r.Number, r.Uid, false, r.Message, null)));
        }

        var outcomes = await BookWaitingAsync(slug, db, FirebaseDevice, ct);
        results.AddRange(outcomes.Select(o => Outcome(book, o.Number, o.Uid, o.Ok, o.Message, o.Id)));
        var booked = outcomes.Count(o => o.Ok);
        if (results.Count > 0)
        {
            // books/{book}/results/{number} stays for phones still running older screens.
            results.Add(BookDoc(db, book, session.Uid));
            await firebase.CommitAsync(session.IdToken, results, ct);
        }
        return (docs.Count > 0, booked > 0);
    }

    /// <summary>
    /// Book the entries waiting in the inbox (those matching <paramref name="where"/>), oldest first, each as
    /// its phone's user. Returns what happened to each.
    /// </summary>
    private async Task<List<(string Number, string Uid, bool Ok, string Message, long? Id)>> BookWaitingAsync(string slug, Database db, string where, CancellationToken ct)
    {
        var results = new List<(string Number, string Uid, bool Ok, string Message, long? Id)>();
        var waiting = db.Read(tx => tx.Rows($"SELECT * FROM cloud_inbox WHERE status = 'new' AND {where} ORDER BY created, received_at, number")
            .Select(r => (Number: r.Str("number"), Uid: r.Str("uid"), UserId: r.Long("user_id"), Kind: r.Str("kind"), Body: r.Str("body"))).ToList());
        // Oldest first; an entry that needs a newer one (e.g. its new vendor) waits for it and is then booked next.
        for (var progress = true; progress && waiting.Count > 0;)
        {
            progress = false;
            foreach (var e in waiting.ToList())
            {
                JsonObject body;
                try
                {
                    body = JsonNode.Parse(e.Body) as JsonObject ?? new JsonObject();
                }
                catch (JsonException)
                {
                    body = new JsonObject();
                }
                var (refs, missing) = Resolve(db, body, e.Number);
                if (refs == Refs.Waiting)
                    continue;
                bool ok;
                string message;
                long? id = null;
                if (refs == Refs.Failed)
                    (ok, message) = (false, $"It uses {missing}, which could not be booked. Fix that one and press Try again on both.");
                else
                {
                    if (e.Kind is "sale" or "receipt")
                        body["number"] = e.Number;
                    (ok, message, id) = await PostAsync(slug, EntryPaths.GetValueOrDefault(e.Kind, "sales/"), body, e.UserId, ct);
                    if (!ok && message.Contains("ALREADY_BOOKED"))
                        (ok, message) = (true, "Already booked.");
                }
                db.Write(tx => tx.Execute(
                    "UPDATE cloud_inbox SET status = @status, message = @message, doc_id = @id, booked_at = CASE WHEN @ok THEN strftime('%Y-%m-%dT%H:%M:%fZ', 'now') END WHERE number = @number",
                    new { status = ok ? "booked" : "failed", message = ok ? "" : message, id, ok, number = e.Number }));
                results.Add((e.Number, e.Uid, ok, message, id));
                waiting.Remove(e);
                progress = true;
                // Start again from the oldest: an entry that was waiting for this one goes before newer ones.
                break;
            }
        }
        // Still waiting on an entry that is not here at all (or on each other): tell the phone.
        foreach (var e in waiting)
        {
            const string message = "It uses an entry from the phone that has not reached the computer.";
            db.Write(tx => tx.Execute("UPDATE cloud_inbox SET status = 'failed', message = @message WHERE number = @number", new { message, number = e.Number }));
            results.Add((e.Number, e.Uid, false, message, null));
        }
        return results;
    }

    /// <summary>books/{book}/results/{number}: what happened to an entry, for the phone that made it.</summary>
    private JsonObject Outcome(string book, string number, string uid, bool ok, string message, long? id) =>
        firebase.Update($"books/{book}/results/{number}", new JsonObject
        {
            ["uid"] = Firebase.Str(uid),
            ["status"] = Firebase.Str(ok ? "booked" : "failed"),
            ["message"] = Firebase.Str(ok ? "" : message),
            ["id"] = Firebase.Int(id ?? 0),
            ["at"] = Firebase.Time(DateTime.UtcNow),
        });

    private enum Refs { Ready, Waiting, Failed }

    private static readonly System.Text.RegularExpressions.Regex PendingRef = new(@"^([a-z]+:)?p-(M\d+-[A-Z0-9-]+)$");

    /// <summary>Put the booked id in place of every "p-NUMBER" in the body (an entry made on a phone).</summary>
    private static (Refs State, string Missing) Resolve(Database db, JsonNode? node, string self)
    {
        var state = Refs.Ready;
        var missing = "";
        void Walk(JsonNode? n, Action<JsonNode> replace)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var key in o.Select(kv => kv.Key).ToList())
                        Walk(o[key], v => o[key] = v);
                    break;
                case JsonArray a:
                    for (var i = 0; i < a.Count; i++)
                    {
                        var k = i;
                        Walk(a[k], v => a[k] = v);
                    }
                    break;
                case JsonValue v when v.TryGetValue<string>(out var s) && PendingRef.Match(s) is { Success: true } m && m.Groups[2].Value != self:
                    // "p-M1-Q-000001" (a party, item, ...) or "party:p-M1-Q-000001" (a journal account key).
                    var number = m.Groups[2].Value;
                    var prefix = m.Groups[1].Value;
                    var row = db.Read(tx => tx.Rows("SELECT status, doc_id FROM cloud_inbox WHERE number = @number", new { number }).FirstOrDefault());
                    if (row is null)
                    {
                        // Not here yet (still in Firebase): wait for it, unless something already failed.
                        if (state == Refs.Ready)
                            (state, missing) = (Refs.Waiting, number);
                    }
                    else if (row.Str("status") == "booked" && row.Long("doc_id") is long id && id > 0)
                        replace(prefix.Length > 0 ? JsonValue.Create($"{prefix}{id}") : JsonValue.Create(id));
                    else if (row.Str("status") == "failed")
                        (state, missing) = (Refs.Failed, number);
                    else if (state == Refs.Ready)
                        (state, missing) = (Refs.Waiting, number);
                    break;
            }
        }
        Walk(node, _ => { });
        return (state, missing);
    }

    /// <summary>POST to this server as the given user; (ok, error message, new record id).</summary>
    private async Task<(bool Ok, string Message, long? Id)> PostAsync(string slug, string path, JsonObject body, long userId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{serverUrl().TrimEnd('/')}/api/{path}")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Internal-Key", InternalKey);
        request.Headers.Add("X-Internal-User", userId.ToString());
        // The CSRF check wants the same token in the cookie and the header.
        request.Headers.Add("X-CSRFToken", InternalKey);
        request.Headers.Add("Cookie", $"{ApiServer.CompanyCookie}={slug}; {ApiServer.CsrfCookie}={InternalKey}");
        using var response = await _self.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        try
        {
            var json = JsonNode.Parse(text);
            if (response.IsSuccessStatusCode)
                return (true, "", json?["data"]?["id"]?.GetValue<long>());
            var error = json?["error"];
            return (false, $"{error?["message"]?.GetValue<string>() ?? $"Failed ({(int)response.StatusCode})."} [{error?["code"]?.GetValue<string>()}]", null);
        }
        catch (JsonException)
        {
            return (false, $"Failed ({(int)response.StatusCode}).", null);
        }
    }

    // ------------------------------------------------------------------ uploading pages

    /// <summary>A page the phone can open: its address (as the web screens ask for it), the query used
    /// to make the copy, and the permission needed to see it.</summary>
    public sealed record View(string Path, string Query, string Perm);

    /// <summary>Every page of the online copy for this company, as of today.</summary>
    public static List<View> Views(Database db)
    {
        var today = db.Today();
        var (y, m, _) = NepaliDate.FromAd(today);
        var fyStart = NepaliDate.ToAd(m >= 4 ? y : y - 1, 4, 1);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        string d(DateOnly x) => x.ToString("yyyy-MM-dd");
        var period = $"start_date={d(fyStart)}&end_date={d(today)}";
        const string all = "page_size=all";

        var views = new List<View>
        {
            new("settings/", "", ""),
            new("dashboard/", $"start_date={d(today.AddDays(-29))}&end_date={d(today)}", "dashboard.view"),
            new("products/", all, "products.view"),
            new("customers/", all, "parties.view"),
            new("vendors/", all, "parties.view"),
            new("sales/", all, "sales.view"),
            new("purchases/", all, "purchases.view"),
            new("customer-receipts/", all, "receipts.view"),
            new("vendor-payments/", all, "payments.view"),
            new("expenses/", all, "expenses.view"),
            new("expense-categories/", all, "expenses.view"),
            new("cash-bank/accounts/", all, "cashbank.list"),
            new("cash-bank/contras/", all, "cashbank.view"),
            new("inventory/adjustments/", all, "inventory.view"),
            new("journal/vouchers/", all, "journal.view"),
            new("journal/ledgers/", all, "journal.view"),
            new("journal/ledgers/groups/", "", "journal.view"),
            new("reports/stock/", all, "inventory.view"),
            new("reports/product-profit/", $"{period}&{all}", "reports.view"),
            new("reports/sales/", all, "reports.view"),
            new("reports/purchases/", all, "reports.view"),
            new("reports/expenses/", all, "reports.view"),
            new("reports/receivables/", $"as_of={d(today)}&{all}", "reports.view"),
            new("reports/payables/", $"as_of={d(today)}&{all}", "reports.view"),
            new("reports/receivables-aging/", $"as_of={d(today)}&{all}", "reports.view"),
            new("reports/payables-aging/", $"as_of={d(today)}&{all}", "reports.view"),
            new("reports/day-book/", $"start_date={d(today)}&end_date={d(today)}", "reports.view"),
            new("reports/profit-loss/", period, "reports.view"),
            new("reports/trial-balance/", period, "reports.view"),
            new("reports/cash-flow/", period, "reports.view"),
            new("reports/balance-sheet/", $"as_of={d(today)}", "reports.view"),
            new("reports/opening-balances/", "", "reports.view"),
        };
        var ids = db.Read(tx => new Dictionary<string, List<long>>
        {
            ["products"] = tx.Query<long>("SELECT id FROM products").ToList(),
            ["customers"] = tx.Query<long>("SELECT id FROM parties WHERE type = 'CUSTOMER'").ToList(),
            ["vendors"] = tx.Query<long>("SELECT id FROM parties WHERE type = 'VENDOR'").ToList(),
            ["sales"] = tx.Query<long>("SELECT id FROM sales").ToList(),
            ["purchases"] = tx.Query<long>("SELECT id FROM purchases").ToList(),
            ["customer-receipts"] = tx.Query<long>("SELECT id FROM customer_receipts").ToList(),
            ["vendor-payments"] = tx.Query<long>("SELECT id FROM vendor_payments").ToList(),
            ["expenses"] = tx.Query<long>("SELECT id FROM expenses").ToList(),
            ["cash-bank/contras"] = tx.Query<long>("SELECT id FROM contras").ToList(),
            ["journal/vouchers"] = tx.Query<long>("SELECT id FROM journal_vouchers").ToList(),
            ["cash-bank/accounts"] = tx.Query<long>("SELECT id FROM money_accounts").ToList(),
            ["journal/ledgers"] = tx.Query<long>("SELECT id FROM ledger_accounts").ToList(),
        });
        foreach (var id in ids["products"])
        {
            views.Add(new($"products/{id}/", "", "products.view"));
            views.Add(new($"inventory/{id}/", $"as_of={d(today)}", "inventory.view"));
        }
        foreach (var side in new[] { "customers", "vendors" })
            foreach (var id in ids[side])
            {
                views.Add(new($"{side}/{id}/", "", "parties.view"));
                views.Add(new($"{side}/{id}/summary/", "", "parties.view"));
                views.Add(new($"{side}/{id}/ledger/", all, "ledgers.view"));
                views.Add(new($"{side}/{id}/statement/", period, "ledgers.view"));
                views.Add(new($"{side}/{id}/aging/", "", "ledgers.view"));
            }
        foreach (var (route, perm) in new[]
                 {
                     ("sales", "sales.view"), ("purchases", "purchases.view"), ("customer-receipts", "receipts.view"),
                     ("vendor-payments", "payments.view"), ("expenses", "expenses.view"), ("cash-bank/contras", "cashbank.view"),
                     ("journal/vouchers", "journal.view"),
                 })
            views.AddRange(ids[route].Select(id => new View($"{route}/{id}/", "", perm)));
        views.AddRange(ids["cash-bank/accounts"].Select(id => new View($"cash-bank/accounts/{id}/book/", $"start_date={d(monthStart)}", "cashbank.view")));
        views.AddRange(ids["journal/ledgers"].Select(id => new View($"journal/ledgers/{id}/book/", "", "journal.view")));
        return views;
    }

    /// <summary>Firestore document id of a page: "customers/12/ledger/" -> "customers~12~ledger".</summary>
    public static string DocId(string path) => path.Trim('/').Replace('/', '~');

    private async Task SyncAsync(string slug, Database db, string book, FirebaseSession session, CancellationToken ct)
    {
        var views = Views(db);
        var uploaded = db.Read(tx => tx.Rows("SELECT id, hash, parts FROM cloud_views").ToDictionary(r => r.Str("id"), r => (Hash: r.Str("hash"), Parts: (int)r.Long("parts"))));

        // Fetch every page from this server (a few at a time) and keep the ones that changed.
        var changed = new ConcurrentBag<(string Id, string Hash, string[] Parts, string Perm)>();
        var seen = new ConcurrentDictionary<string, bool>();
        await Parallel.ForEachAsync(views, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (view, token) =>
        {
            var json = await FetchAsync(slug, view, token);
            if (json is null)
                return;
            var id = DocId(view.Path);
            seen[id] = true;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(view.Perm + "\n" + json)));
            if (uploaded.TryGetValue(id, out var old) && old.Hash == hash)
                return;
            changed.Add((id, hash, Split(Gzip(json)), view.Perm));
        });

        var now = DateTime.UtcNow;
        var batch = new List<JsonObject>();
        var batchViews = new List<(string Id, string Hash, int Parts)>();
        var batchChars = 0;

        async Task Flush()
        {
            if (batch.Count == 0)
                return;
            await firebase.CommitAsync(session.IdToken, batch, ct);
            db.Write(tx =>
            {
                foreach (var (id, hash, parts) in batchViews)
                    if (parts < 0)
                        tx.Execute("DELETE FROM cloud_views WHERE id = @id", new { id });
                    else
                        tx.Execute("INSERT INTO cloud_views (id, hash, parts) VALUES (@id, @hash, @parts) ON CONFLICT (id) DO UPDATE SET hash = @hash, parts = @parts",
                            new { id, hash, parts });
                return 0;
            });
            batch.Clear();
            batchViews.Clear();
            batchChars = 0;
        }

        // The book first, on its own: the rules check page writes against the stored book (members may have changed).
        await firebase.CommitAsync(session.IdToken, [BookDoc(db, book, session.Uid)], ct);
        foreach (var (id, hash, parts, perm) in changed)
        {
            if (batch.Count + parts.Length > 400 || batchChars + parts.Sum(p => p.Length) > 8_000_000)
                await Flush();
            for (var i = 0; i < parts.Length; i++)
                batch.Add(firebase.Update($"books/{book}/views/{(i == 0 ? id : $"{id}~~{i + 1}")}", new JsonObject
                {
                    ["z"] = Firebase.Str(parts[i]),
                    ["parts"] = Firebase.Int(parts.Length),
                    ["perm"] = Firebase.Str(perm),
                    ["at"] = Firebase.Time(now),
                }));
            // Parts no longer needed (the page got smaller).
            if (uploaded.TryGetValue(id, out var old))
                for (var i = parts.Length; i < old.Parts; i++)
                    batch.Add(firebase.Delete($"books/{book}/views/{id}~~{i + 1}"));
            batchViews.Add((id, hash, parts.Length));
            batchChars += parts.Sum(p => p.Length);
        }
        // Pages of records that no longer exist.
        foreach (var (id, old) in uploaded.Where(u => !seen.ContainsKey(u.Key)))
        {
            if (batch.Count + old.Parts > 400)
                await Flush();
            batch.Add(firebase.Delete($"books/{book}/views/{id}"));
            for (var i = 1; i < old.Parts; i++)
                batch.Add(firebase.Delete($"books/{book}/views/{id}~~{i + 1}"));
            batchViews.Add((id, "", -1));
        }
        await Flush();
        // Again at the end, now with the hashes of the pages just uploaded.
        await firebase.CommitAsync(session.IdToken, [BookDoc(db, book, session.Uid)], ct);
        SetState(db, "pages", seen.Count.ToString());
    }

    /// <summary>The "data" of a page from this server, as JSON text; null when the page is not available.</summary>
    private async Task<string?> FetchAsync(string slug, View view, CancellationToken ct)
    {
        var url = $"{serverUrl().TrimEnd('/')}/api/{view.Path}{(view.Query.Length > 0 ? "?" + view.Query : "")}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Internal-Key", InternalKey);
        request.Headers.Add("Cookie", $"{ApiServer.CompanyCookie}={slug}");
        using var response = await _self.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            return null;
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return doc.RootElement.TryGetProperty("data", out var data) ? data.GetRawText() : null;
    }

    private static string Gzip(string json)
    {
        using var buffer = new MemoryStream();
        using (var gz = new GZipStream(buffer, CompressionLevel.SmallestSize))
            gz.Write(Encoding.UTF8.GetBytes(json));
        return Convert.ToBase64String(buffer.ToArray());
    }

    private static string[] Split(string text) =>
        Enumerable.Range(0, Math.Max(1, (text.Length + PartChars - 1) / PartChars))
            .Select(i => text.Substring(i * PartChars, Math.Min(PartChars, text.Length - i * PartChars))).ToArray();

    public override void Dispose()
    {
        _self.Dispose();
        base.Dispose();
    }
}
