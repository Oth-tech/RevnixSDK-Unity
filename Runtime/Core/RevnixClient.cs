using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

[assembly: InternalsVisibleTo("Revnix.Sdk.Tests")]

namespace Revnix
{
    /// <summary>A product on screen when a paywall displayed.</summary>
    public sealed class RevnixPaywallProductShown
    {
        public string ProductId;
        public string PriceLabel;
        public long? AmountMinor;
        public string Currency;
    }

    /// <summary>
    /// Core client — a faithful port of revnix-react's resilience policy
    /// (revnix-sdk `resilience.test.ts` is the behavioral spec, matching the
    /// Swift/Kotlin/Flutter ports):
    /// - entitlements are network-first; TRANSIENT failures serve the cache
    ///   flagged `stale`, DELIBERATE rejections (401/403/404/409) always throw;
    /// - cached entitlements past expiry by &gt;3 days serve inactive; snapshots
    ///   older than OfflineMaxCacheAge (14 d) or behind a &gt;5 min clock rollback
    ///   serve all-inactive;
    /// - a soft TTL plus in-flight coalescing keeps a screen of gates to one
    ///   fetch;
    /// - failed purchase registrations persist to a retry queue keyed
    ///   `source:token:transactionId` and drain idempotently (the server
    ///   dedupes on the shared purchaseKey).
    /// </summary>
    public sealed class RevnixClient
    {
        public const string SdkVersion = "2.3.12";

        private const long ExpiryGraceMs = 3L * 24 * 3600 * 1000;
        private const long RollbackToleranceMs = 5L * 60 * 1000;
        private const int CacheCustomers = 4;
        private const int EventQueueCap = 1000;
        private const int EventBatchSize = 100;
        private const int EventFlushThreshold = 20;
        private const int EventFlushDelayMs = 10_000;
        private const long EventRetryHoldMs = 30_000;
        private const long PlacementFreshMs = 24L * 3600 * 1000;
        private const int CachedEntitlementsTimeoutMs = 3000;
        private const int PurchaseQueueCap = 100;
        private const long PurchaseMaxAgeMs = 30L * 24 * 3600 * 1000;
        private const int IntegrityTimeoutMs = 10_000;
        private const int AdvertisingIdTimeoutMs = 10_000;

        private static readonly Regex PreviewTokenRe =
            new Regex(@"[?&]revnix_preview=([0-9a-f]{64})(?:[&#]|$)");

        private const string KeyCustomerId = "revnix.customerId";
        private const string KeyWallClock = "revnix.lastWallClock";
        private const string KeyQueue = "revnix.pendingPurchases";
        private const string KeyCacheIndex = "revnix.entIndex";
        private const string KeyInstalledAt = "revnix.installedAt";
        private const string KeyDeferredDeepLinkDelivered = "revnix.deferredDeepLinkDelivered";
        private const string KeyLastDeepLink = "revnix.lastDeepLink";
        private const string KeyAttribution = "revnix.attribution";
        private const string KeyLastAttribution = "revnix.lastAttribution";
        private const string KeyLastPushToken = "revnix.lastPushToken";
        private const string KeyLastAdId = "revnix.lastAdId";
        private const string KeySessionStartedAt = "revnix.sessionStartedAt";
        private const string KeyLastBackgroundAt = "revnix.lastBackgroundAt";
        private const string KeyEventQueue = "revnix.eventQueue";
        private const string KeyPlacementsInvalidatedAt = "revnix.placementsInvalidatedAt";

        private static readonly string[] PinnedEntitlementKeys =
        {
            "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEsVQ+iVnl3H7IWe6uma8VASdqlJ09SrtOIKpxB5vF1xF7f3nD+SBzXlse1+skTi/jv/CLa4fUz9qGfZ4T8M+Nhw==",
            "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEzGACMgBMy29LVcpzlmUFBRi4aiCB0FSitlLcO0k8fJ9q3foy22k2twy2U/qL0yVJHKQWWIEmt96dchyGlgDZHQ==",
        };

        private readonly RevnixConfig _config;
        private readonly RevnixP256Key[] _signingKeys;
        private readonly string _apiKeyHash;
        private Tuple<string, string> _verifiedCache;
        private readonly object _lock = new object();
        private readonly Random _random = new Random();
        private Task<CustomerEntitlements> _inflight;
        private Task _eventFlush;
        private bool _eventTimerArmed;
        private long _eventRetryAt;
        private int _bgFailures;
        // REV-268: the encoded X-Revnix-Device value, built on the first
        // resolve and kept for the client's lifetime (so firstOpen holds for
        // the whole first session). _deviceHeaderBuilt distinguishes "built,
        // nothing to send" from "not built yet".
        private string _deviceHeader;
        private bool _deviceHeaderBuilt;
        private Task<Dictionary<string, object>> _integrity;
        private string _integrityCid;

        // REV-272: implicit placements. Off unless the host said what to do
        // with a paywall — without a handler there is nothing to do with the
        // answer, and firing anyway would spend requests and ledger rows on
        // nobody's behalf.
        private bool ImplicitEnabled => _config.ImplicitPlacementsEnabled;
        /// <summary>Which of the six this app has configured. One in-flight
        /// task, coalesced; a SUCCESS is memoised for the client's lifetime, a
        /// FAILURE clears the field so the next moment asks again — an offline
        /// cold start must not disable every implicit moment until the next
        /// launch. <see cref="_implicitConfigRetryAt"/> keeps that retry from
        /// happening on every paywall close of an offline session: one probe
        /// per minute.</summary>
        private Task<(HashSet<string> Keys, List<CancelReason> CancelReasons)> _implicitConfig;
        private long _implicitConfigRetryAt = long.MinValue;
        private const long ImplicitConfigRetryHoldMs = 60_000;
        private Action _lifecycleCancel;
        /// <summary>When the app last went to the BACKGROUND, or null while it
        /// has not. A return after <c>SessionTimeout</c> away is a new session;
        /// sooner is an app switch. Measured from the background transition,
        /// not from the last return — the latter would mint a session after 35
        /// minutes of continuous play plus a three-second switch.</summary>
        private long? _lastBackgroundAt;
        /// <summary>LOOP GUARD: view ids of displays that came FROM an implicit
        /// trigger. A paywall shown because a paywall was dismissed must not
        /// itself fire `paywall_decline`, or the player is handed the same
        /// screen forever. Never released — a double-tapped close reports two
        /// closes on one id, and releasing on the first would let the second
        /// re-enter the loop. Bounded by implicit displays per process.</summary>
        private readonly HashSet<string> _implicitViewIds = new HashSet<string>();
        private bool _implicitStarted;
        /// <summary>Set by <see cref="StopImplicitPlacements"/>. Checked after
        /// every await on the implicit paths — a launch batch mid-flight when
        /// the client was retired must not hand a paywall to a host that has
        /// moved on.</summary>
        private volatile bool _implicitStopped;
        /// <summary>The cold-start batch while it runs, completing with whether
        /// it presented. A deep link delivered on the first frame waits for it,
        /// or the player gets the launch paywall AND the link paywall.</summary>
        private Task<bool> _launchBatch;
        /// <summary>True when <see cref="CustomerId"/> minted the id on THIS
        /// launch — the install signal, the same one /v1/installs uses. In
        /// memory on purpose: a stored "seen this id" marker would fire
        /// <c>app_install</c> for the entire existing base on the first launch
        /// after an SDK upgrade, and again after every <see cref="Logout"/>.</summary>
        private volatile bool _mintedThisLaunch;

        public RevnixClient(RevnixConfig config)
        {
            if (string.IsNullOrEmpty(config.ApiKey)) throw new ArgumentException("ApiKey is required");
            if (string.IsNullOrEmpty(config.BaseUrl)) throw new ArgumentException("BaseUrl is required");
            if (config.Http == null) throw new ArgumentException("Http transport is required");
            _config = config;
            _signingKeys = (config.EntitlementSigningKeys ?? PinnedEntitlementKeys)
                .Select(RevnixP256Key.FromSpki).Where(key => key != null).ToArray();
            _apiKeyHash = Sha256Hex(config.ApiKey.Trim());
            SubscribeLifecycle();
            if (config.Storage.Get(KeyEventQueue) != null) StartEventFlush();
        }

        private void SubscribeLifecycle()
        {
            if (_config.Lifecycle == null || _lifecycleCancel != null) return;
            try
            {
                _lifecycleCancel = _config.Lifecycle.OnStateChange(OnAppState);
            }
            catch (Exception err)
            {
                Diagnostic("lifecycleSubscribe", err.Message);
            }
        }

        // ── Implicit placements (REV-272) ────────────────────────────────────

        /// <summary>
        /// Begin watching for the six implicit moments. The Unity facade calls
        /// this after Configure; idempotent, and <see cref="StopImplicitPlacements"/>
        /// makes it callable again. A no-op when implicit placements are off.
        ///
        /// A cold start is always both a launch AND a session — an operator who
        /// configured only <c>session_start</c> still wants the first one — and
        /// it is an install too when this launch minted the customer id. The
        /// three run in order, most specific first, and only the first that
        /// resolves to a paywall is handed to the host. All are still REPORTED
        /// — a launch is a launch whether or not a paywall showed — but a game
        /// that configured all three must not have three paywalls pushed onto
        /// its first frame.
        /// </summary>
        public async Task StartImplicitPlacements()
        {
            _implicitStopped = false;
            if (!ImplicitEnabled || _implicitStarted) return;
            _implicitStarted = true;

            SubscribeLifecycle();

            // CustomerId() is what sets _mintedThisLaunch, so it runs first.
            CustomerId();
            var moments = new List<RevnixImplicitPlacement>();
            if (_mintedThisLaunch) moments.Add(RevnixImplicitPlacement.AppInstall);
            moments.Add(RevnixImplicitPlacement.AppLaunch);
            moments.Add(RevnixImplicitPlacement.SessionStart);
            var sessionExtra = BeginSession(_config.Now());

            var batch = RunLaunchBatch(moments, sessionExtra);
            _launchBatch = batch;
            await batch;
            _launchBatch = null;
        }

        private async Task<bool> RunLaunchBatch(
            List<RevnixImplicitPlacement> moments, Dictionary<string, object> sessionExtra)
        {
            var presented = false;
            foreach (var placement in moments)
            {
                var extra = placement == RevnixImplicitPlacement.SessionStart ? sessionExtra : null;
                var shown = await FireImplicit(placement, extra, !presented);
                presented = presented || shown;
            }
            return presented;
        }

        /// <summary>Stop watching. A replaced client would otherwise keep a
        /// foreground observer alive and mint a session on every return
        /// alongside its successor. Anything mid-flight is told to hand
        /// nothing over.</summary>
        public void StopImplicitPlacements()
        {
            _implicitStopped = true;
            _implicitStarted = false;
            var cancel = _lifecycleCancel;
            _lifecycleCancel = null;
            if (cancel != null) cancel();
        }

        private static readonly HashSet<string> AttributionQueryParams = new HashSet<string>
        {
            "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content",
            "pid", "source", "af_channel", "medium", "c", "campaign", "term",
            "af_ad", "content", "gclid", "gbraid", "wbraid", "ttclid", "sccid",
            "twclid", "revnix_link", "web_id", "utm_id", "campaign_id",
        };

        private static readonly Regex UserinfoRe = new Regex(@"^([A-Za-z][A-Za-z0-9+.-]*://)[^/\\]*@");

        public static string SanitizeDeepLinkUrl(string url)
        {
            url = url.Trim();
            var hash = url.IndexOf('#');
            if (hash >= 0) url = url.Substring(0, hash);
            var query = "";
            var q = url.IndexOf('?');
            if (q >= 0)
            {
                query = url.Substring(q + 1);
                url = url.Substring(0, q);
            }
            url = UserinfoRe.Replace(url, "$1");
            var kept = query.Split('&').Where(pair =>
            {
                var eq = pair.IndexOf('=');
                var name = eq >= 0 ? pair.Substring(0, eq) : pair;
                try { name = Uri.UnescapeDataString(name); } catch (UriFormatException) { }
                return AttributionQueryParams.Contains(name.ToLowerInvariant());
            }).ToArray();
            var result = kept.Length > 0 ? url + "?" + string.Join("&", kept) : url;
            return result.Length > 1024 ? result.Substring(0, 1024) : result;
        }

        /// <summary>
        /// REV-272: hand the SDK the URL that opened your game, from wherever
        /// you already receive it (<c>Application.deepLinkActivated</c>,
        /// <c>Application.absoluteURL</c>).
        ///
        /// This is the one implicit moment the SDK cannot see for itself — the
        /// URL reaches your own entry point. An ordinary link is always
        /// reported so its <c>link.*</c> attribution facts land on the
        /// customer; a paywall presents only when implicit placements are on
        /// AND <c>deeplink_open</c> is configured in the dashboard. A dashboard QR/link
        /// preview (<c>&lt;scheme&gt;://revnix-preview?revnix_preview=&lt;token&gt;</c>)
        /// is always fetched and handed to <see cref="RevnixConfig.OnImplicitPaywall"/>
        /// — it never fires <c>deeplink_open</c>. Delivered on the first
        /// frame, while the cold-start batch is still deciding what to show,
        /// both paths wait for the batch first. An empty or null URL is
        /// ignored.
        /// </summary>
        public async Task HandleDeepLink(string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            var previewMatch = PreviewTokenRe.Match(url);
            if (previewMatch.Success)
            {
                await PresentPreview(previewMatch.Groups[1].Value);
                return;
            }
            StoreLastDeepLink(url);
            var extra = new Dictionary<string, object>
            {
                ["url"] = SanitizeDeepLinkUrl(url),
            };
            var batch = _launchBatch;
            var present = batch == null || !(await batch);
            await FireImplicit(RevnixImplicitPlacement.DeeplinkOpen, extra, present);
        }

        /// <summary>
        /// Unwraps a link an email service provider (Mailchimp, SendGrid…)
        /// rewrote through its own click-tracking domain — e.g.
        /// <c>https://click.mailchimp.com/track/abc</c> back to
        /// <c>com.voigu.app://promo?utm_source=email&amp;utm_campaign=summer50</c>.
        /// Route the result yourself and hand it to <see cref="HandleDeepLink"/>;
        /// the result may still be an http(s) URL if the chain could not be
        /// unwrapped, so check its scheme before routing. A null, empty, or
        /// whitespace URL, a URL over 1024 characters, a URL that is not
        /// http(s), or any failure, returns the input unchanged instead of
        /// throwing.
        /// </summary>
        public async Task<string> ResolveDeepLink(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;
            if (url.Length > 1024) return url;
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return url;
            }
            try
            {
                var raw = await Request("GET", new[] { "v1", "links", "resolve" },
                    query: new Dictionary<string, string> { ["url"] = url });
                var map = RevnixJson.ParseObject(raw);
                var resolved = RevnixJson.GetString(map, "url", null);
                return string.IsNullOrEmpty(resolved) ? url : resolved;
            }
            catch (Exception ex)
            {
                Diagnostic("resolveDeepLink", ex.Message);
                return url;
            }
        }

        /// <summary>The most recently seen deep link (an ordinary
        /// <see cref="HandleDeepLink"/> URL or a delivered deferred deep
        /// link), persisted across launches — null when nothing has been
        /// recorded yet, or the stored value is malformed. Never throws.</summary>
        public LastDeepLink GetLastDeepLink()
        {
            try
            {
                var raw = _config.Storage.Get(KeyLastDeepLink);
                if (raw == null) return null;
                var map = RevnixJson.ParseObject(raw);
                var url = RevnixJson.GetString(map, "url");
                if (string.IsNullOrEmpty(url)) return null;
                return new LastDeepLink(url, RevnixJson.GetLong(map, "receivedAt"));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>AT11: the install-attribution verdict for this customer
        /// — which signal the install was matched on, and the campaign facts
        /// that came with it. Null when none has been recorded yet (a normal
        /// cold-start race: the install report and this read can cross) or
        /// when the read fails. Fetches fresh on every call rather than
        /// caching in memory. A CHANGED answer also reaches
        /// <see cref="RevnixConfig.OnAttribution"/>, so a game that only
        /// wants updates need not call this at all. Never throws.</summary>
        public async Task<RevnixAttribution> GetAttribution()
        {
            try
            {
                var raw = await Request("GET",
                    new[] { "v1", "customers", CustomerId(), "attribution" });
                var verdict = RevnixAttribution.FromJson(RevnixJson.ParseObject(raw));
                if (string.IsNullOrEmpty(verdict.InstallMatch) || verdict.InstallMatch == "unknown")
                {
                    return null;
                }
                DeliverAttribution(verdict);
                return verdict;
            }
            catch (Exception err)
            {
                _bgFailures += 1;
                Diagnostic("getAttribution", err.Message);
                return null;
            }
        }

        private void RefreshAttribution()
        {
            if (_config.OnAttribution == null) return;
            _ = GetAttribution();
        }

        private void DeliverAttribution(RevnixAttribution attribution)
        {
            var serialized = attribution.ToJson();
            string cached = null;
            try
            {
                cached = _config.Storage.Get(KeyAttribution);
            }
            catch (Exception err)
            {
                Diagnostic("onAttribution", err.Message);
            }
            if (cached == serialized) return;
            try
            {
                _config.Storage.Set(KeyAttribution, serialized);
            }
            catch (Exception err)
            {
                Diagnostic("onAttribution", err.Message);
            }
            var handler = _config.OnAttribution;
            if (handler == null) return;
            try
            {
                handler(attribution);
            }
            catch (Exception err)
            {
                Diagnostic("onAttribution", err.Message);
            }
        }

        private void StoreLastDeepLink(string url)
        {
            try
            {
                var map = new Dictionary<string, object>
                {
                    ["url"] = url,
                    ["receivedAt"] = _config.Now(),
                };
                _config.Storage.Set(KeyLastDeepLink, RevnixJson.Serialize(map));
            }
            catch (Exception err)
            {
                Diagnostic("lastDeepLink", err.Message);
            }
        }

        private async Task PresentPreview(string token)
        {
            try
            {
                var batch = _launchBatch;
                if (batch != null) await batch;
                if (_implicitStopped) return;
                var raw = await Request("GET", new[] { "v1", "paywalls", "preview", token });
                if (_implicitStopped) return;
                var handler = _config.OnImplicitPaywall;
                if (handler == null) return;
                var resolution = Decode(raw, PlacementResolution.FromJson);
                handler(new RevnixImplicitTrigger
                {
                    Placement = RevnixImplicitPlacement.DeeplinkOpen,
                    Resolution = resolution,
                });
            }
            catch (Exception err)
            {
                _bgFailures += 1;
                Diagnostic("preview", err.Message);
            }
        }

        private async void OnAppState(RevnixAppState state)
        {
            try
            {
                if (state == RevnixAppState.Background) _ = StartEventFlush();
                if (!_implicitStarted || _implicitStopped) return;
                if (state == RevnixAppState.Background)
                {
                    // First report wins: a platform that repeats "background"
                    // (pause AND focus-loss both firing) must not keep resetting
                    // the clock forward.
                    if (_lastBackgroundAt == null)
                    {
                        _lastBackgroundAt = _config.Now();
                        _config.Storage.Set(
                            KeyLastBackgroundAt,
                            _lastBackgroundAt.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    return;
                }
                // A foreground with no background before it is the launch
                // itself, which the batch already counted.
                var since = _lastBackgroundAt;
                _lastBackgroundAt = null;
                if (since == null) return;
                // An app switch is not a session.
                if (_config.Now() - since.Value >= (long)_config.SessionTimeout.TotalMilliseconds)
                {
                    // A new session is also when the memoised config is
                    // re-asked: the server promises an operator's change shows
                    // up within ~30 s, and a process backgrounded for days would
                    // otherwise keep firing a moment the operator turned off —
                    // or never fire one they turned on — until the next launch.
                    lock (_lock) { _implicitConfig = null; }
                    var extra = BeginSession(_config.Now());
                    await FireImplicit(RevnixImplicitPlacement.SessionStart, extra);
                }
            }
            catch (Exception err)
            {
                // async void: an escaping exception would be an unobserved
                // crash rather than a diagnostic.
                Diagnostic("implicitForeground", err.Message);
            }
        }

        private Dictionary<string, object> BeginSession(long now)
        {
            Dictionary<string, object> extra = null;
            var startedRaw = _config.Storage.Get(KeySessionStartedAt);
            var lastBgRaw = _config.Storage.Get(KeyLastBackgroundAt);
            if (startedRaw != null && lastBgRaw != null &&
                long.TryParse(startedRaw, out var started) &&
                long.TryParse(lastBgRaw, out var lastBg) &&
                lastBg >= started)
            {
                extra = new Dictionary<string, object> { ["previousSessionMs"] = lastBg - started };
            }
            _config.Storage.Set(
                KeySessionStartedAt, now.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _config.Storage.Remove(KeyLastBackgroundAt);
            return extra;
        }

        /// <summary>Which of the six this game has configured. See
        /// <see cref="_implicitConfig"/>.</summary>
        private Task<(HashSet<string> Keys, List<CancelReason> CancelReasons)> ImplicitConfig()
        {
            lock (_lock)
            {
                if (_implicitConfig != null) return _implicitConfig;
                // Inside the hold after a failure: answer "none" without a
                // request.
                if (_config.Now() < _implicitConfigRetryAt)
                {
                    return Task.FromResult((new HashSet<string>(), new List<CancelReason>()));
                }
                _implicitConfig = LoadImplicitConfig();
                return _implicitConfig;
            }
        }

        private async Task<(HashSet<string> Keys, List<CancelReason> CancelReasons)> LoadImplicitConfig()
        {
            try
            {
                // The id does not change the answer — this route is
                // customer-independent — it only picks the server's rate-limit
                // bucket, so one busy game cannot 429 its own fleet off the
                // feature.
                var raw = await Request(
                    "GET",
                    new[] { "v1", "config" },
                    null,
                    new Dictionary<string, string> { ["customer"] = CustomerId() });
                return RevnixImplicitConfig.Parse(raw);
            }
            catch (Exception err)
            {
                Diagnostic("implicitConfig", err.Message);
                // Only a SUCCESSFUL read is memoised: an offline cold start
                // must not disable every implicit moment for the rest of the
                // session. Retried after a short hold rather than on the very
                // next moment, so an offline burst of paywall interactions
                // costs one probe, not one each.
                lock (_lock)
                {
                    _implicitConfig = null;
                    _implicitConfigRetryAt = _config.Now() + ImplicitConfigRetryHoldMs;
                }
                return (new HashSet<string>(), new List<CancelReason>());
            }
        }

        public async Task<IReadOnlyList<CancelReason>> CancelReasons() => (await ImplicitConfig()).CancelReasons;

        /// <summary>Report one implicit moment and present whatever it resolves
        /// to. Returns true when a paywall was handed to the host.
        /// <c>present</c> false still reports the moment (its ledger event is a
        /// fact either way) but hands nothing over — how the launch batch keeps
        /// a cold start to ONE paywall. Never throws: this runs on a launch and
        /// on every return to the foreground.</summary>
        private async Task<bool> FireImplicit(
            RevnixImplicitPlacement placement,
            Dictionary<string, object> extra = null,
            bool present = true)
        {
            if (_implicitStopped) return false;
            var key = RevnixImplicitPlacements.KeyOf(placement);
            var resolve = ImplicitEnabled && (await ImplicitConfig()).Keys.Contains(key);
            if ((!resolve && placement != RevnixImplicitPlacement.DeeplinkOpen) || _implicitStopped)
            {
                return false;
            }

            var body = new Dictionary<string, object>
            {
                ["customerId"] = CustomerId(),
                ["placement"] = key,
                // One id per occurrence: retries of the same launch are
                // absorbed, a genuine second launch counts separately.
                // Required server-side for the three that append an event.
                ["occurrenceId"] = Guid.NewGuid().ToString("D").ToLowerInvariant(),
                ["occurredAt"] = _config.Now(),
                ["sdkVersion"] = SdkVersion,
            };
            if (extra != null)
            {
                foreach (var pair in extra) body[pair.Key] = pair.Value;
            }
            if (!resolve) body["resolve"] = false;
            var header = DeviceHeader();
            var headers = header == null
                ? null
                : new Dictionary<string, string> { ["X-Revnix-Device"] = header };
            try
            {
                var raw = await Request(
                    "POST", new[] { "v1", "placements", "triggered" }, body, null, headers);
                // The route's own body shape, read before the model decode: an
                // unconfigured moment answers 200 with `paywall: null` and no
                // `status` at all — a normal state, not a failure to count
                // against the server.
                if (!RevnixImplicitConfig.Resolved(raw) || !present || !resolve || _implicitStopped)
                {
                    return false;
                }
                var resolution = Decode(raw, PlacementResolution.FromJson);
                if (resolution.Paywall == null) return false;
                var handler = _config.OnImplicitPaywall;
                if (handler == null) return false;
                handler(new RevnixImplicitTrigger
                {
                    Placement = placement,
                    Resolution = resolution,
                });
                return true;
            }
            catch (Exception err)
            {
                _bgFailures += 1;
                Diagnostic("implicit:" + key, err.Message);
                return false;
            }
        }

        /// <summary>The two moments that happen ON a paywall, with the loop
        /// guard applied. <c>fromPaywallId</c> travels so the server can refuse
        /// to hand back the very paywall being dismissed.</summary>
        private async Task FireImplicitFromPaywall(
            RevnixImplicitPlacement placement, string viewId, string paywallId)
        {
            if (!ImplicitEnabled) return;
            lock (_lock)
            {
                // One hop, never a chain: this display was itself implicit.
                if (_implicitViewIds.Contains(viewId)) return;
            }
            var extra = new Dictionary<string, object> { ["fromViewId"] = viewId };
            if (paywallId != null) extra["fromPaywallId"] = paywallId;
            await FireImplicit(placement, extra);
        }

        // ── Identity ─────────────────────────────────────────────────────────

        /// <summary>Anonymous id, minted and persisted on first call.</summary>
        public string CustomerId()
        {
            var existing = _config.Storage.Get(KeyCustomerId);
            if (existing != null) return existing;
            var minted = RevnixIdentity.GenerateAnonymousId();
            _config.Storage.Set(KeyCustomerId, minted);
            // REV-272: the install signal. Logout() below deliberately does not
            // set it — a new anonymous session is not a new install.
            _mintedThisLaunch = true;
            return minted;
        }

        /// <summary>Adopt <paramref name="userId"/> as this device's customer id
        /// locally (no network call); your backend merges history via
        /// <c>POST /v1/identify</c>. Empty or over 200 chars is ignored.</summary>
        public string Identify(string userId)
        {
            var current = CustomerId();
            var trimmed = userId == null ? "" : userId.Trim();
            if (trimmed.Length == 0 || trimmed.Length > 200) return current;
            _config.Storage.Set(KeyCustomerId, trimmed);
            return trimmed;
        }

        /// <summary>Fresh anonymous identity. Call at sign-out, or the next
        /// user inherits the previous one's cached entitlements. Per-customer
        /// caches age out via LRU.</summary>
        public string Logout()
        {
            var minted = RevnixIdentity.GenerateAnonymousId();
            _config.Storage.Set(KeyCustomerId, minted);
            return minted;
        }

        // ── Entitlements ─────────────────────────────────────────────────────

        public Task<CustomerEntitlements> Entitlements()
        {
            var cid = CustomerId();
            var nowMs = _config.Now();
            var rolledBack = UpdateWallClock(nowMs);

            // Soft TTL: a live snapshot this fresh is authoritative. A TTL of
            // zero disables the shortcut entirely (always-fetch).
            var ttlMs = (long)_config.EntitlementsTtl.TotalMilliseconds;
            if (ttlMs > 0 && !rolledBack)
            {
                var entry = CacheEntryFor(cid);
                if (entry != null && nowMs - entry.FetchedAt <= ttlMs)
                {
                    var fresh = entry.Snapshot;
                    fresh.Stale = false;
                    fresh.FetchedAt = entry.FetchedAt;
                    return Task.FromResult(fresh);
                }
            }

            // In-flight coalescing: a screen full of gates shares one request.
            Task<CustomerEntitlements> deferred;
            lock (_lock)
            {
                deferred = _inflight;
                if (deferred == null)
                {
                    var started = FetchEntitlements(cid, nowMs, rolledBack);
                    _inflight = started;
                    deferred = started;
                    // The field must clear even when no one awaits the failure.
                    // NOTE: with a synchronously-completing transport this
                    // continuation can run DURING ContinueWith (reentrant on
                    // this thread) — everything it touches must already be
                    // consistent, hence assigning `deferred` first and the
                    // identity check before clearing.
                    started.ContinueWith(t =>
                    {
                        lock (_lock)
                        {
                            if (_inflight == started) _inflight = null;
                        }
                        _ = t.Exception; // observed; callers get it via their await
                    }, TaskContinuationOptions.ExecuteSynchronously);
                }
            }
            return deferred;
        }

        /// <summary>Network-only read — no TTL shortcut, no cache fallback.
        /// Throws on any failure. The read-your-writes poll needs a genuinely
        /// fresh cursor.</summary>
        private async Task<CustomerEntitlements> FetchFreshEntitlements(
            string cid, long nowMs, int? timeoutMs = null)
        {
            var stored = CacheEntryFor(cid);
            var response = await Send(
                "GET", new[] { "v1", "customers", cid, "entitlements" },
                extraHeaders: stored?.ETag == null ? null : new Dictionary<string, string> { ["If-None-Match"] = stored.ETag },
                timeoutMs: timeoutMs);
            var notModified = response.Status == 304;
            var body = notModified ? stored?.Body : response.Body;
            if (!IsValidSignature(cid, body, response.SignedAtHeader, response.SignatureHeader))
            {
                if (notModified && stored?.ETag != null)
                {
                    var map = RevnixJson.ParseObject(_config.Storage.Get(CacheKey(cid)));
                    map.Remove("etag");
                    _config.Storage.Set(CacheKey(cid), RevnixJson.Serialize(map));
                }
                throw new RevnixBadResponseException("entitlements response has a missing or invalid signature");
            }
            var snapshot = DecodeEntitlements(body);
            snapshot.Stale = false;
            snapshot.FetchedAt = nowMs;
            StoreCacheEntry(cid, body, response.SignedAtHeader, response.SignatureHeader, nowMs,
                (response.ETagHeader != null && Regex.IsMatch(response.ETagHeader, "^(W/)?\"[0-9a-f]{32}\"$") ? response.ETagHeader : null)
                ?? (notModified ? stored.ETag : null));
            return snapshot;
        }

        private async Task<CustomerEntitlements> FetchEntitlements(string cid, long nowMs, bool rolledBack)
        {
            var timeoutMs = CacheEntryFor(cid) == null ? (int?)null : CachedEntitlementsTimeoutMs;
            try
            {
                return await FetchFreshEntitlements(cid, nowMs, timeoutMs);
            }
            catch (RevnixException err)
            {
                // Deliberate rejections rethrow: a kill-switch must not be
                // defeated by the cache.
                if (!err.IsRetryable) throw;
                var entry = CacheEntryFor(cid);
                if (entry == null) throw;
                return ApplyOfflinePolicy(entry, nowMs, rolledBack);
            }
        }

        /// <summary>Last cached snapshot with the offline policy applied; null
        /// when the customer has never had a live read.</summary>
        public CustomerEntitlements CachedEntitlements()
        {
            var cid = CustomerId();
            var nowMs = _config.Now();
            var entry = CacheEntryFor(cid);
            if (entry == null) return null;
            return ApplyOfflinePolicy(entry, nowMs, UpdateWallClock(nowMs));
        }

        /// <summary>Gate helper: never throws. A transient failure answers from the offline cache; a deliberate rejection (401/403/404/409), an unknown id, or no cache answers false.</summary>
        public async Task<bool> IsEntitled(string entitlementId)
        {
            CustomerEntitlements snapshot;
            try
            {
                snapshot = await Entitlements();
            }
            catch (RevnixException)
            {
                snapshot = null;
            }
            return snapshot != null && snapshot.IsEntitled(entitlementId);
        }

        /// <summary>Read-your-writes: poll entitlements until the response's
        /// ledger cursor is at least <paramref name="seq"/>, then return it.
        /// Resolves with the LAST read if the schedule runs out or reads only
        /// come from the stale cache — it never spins forever and never throws
        /// a timeout, so a slow ledger degrades to "not unlocked yet" rather
        /// than an error the app has to handle.</summary>
        public async Task<CustomerEntitlements> WaitForEntitlements(long seq)
        {
            var cid = CustomerId();
            var last = await Entitlements();
            foreach (var delayFor in _config.ReadYourWritesDelays)
            {
                if (last.Stale != true && last.Cursor >= seq) return last;
                // ±20% jitter: promo pushes synchronize a fleet's purchases,
                // and identical schedules keep every device's poll in lockstep
                // against our own rate limiter.
                await _config.Delay(Jittered((int)delayFor.TotalMilliseconds));
                try
                {
                    // TTL-bypassing: the point of this poll is a FRESH cursor,
                    // so the soft TTL must not answer it from the last snapshot.
                    last = await FetchFreshEntitlements(cid, _config.Now());
                }
                catch (RevnixException err)
                {
                    // The server said exactly how long to back off — honor it
                    // instead of fighting our own rate limiter.
                    if (err is RevnixRateLimitException rate && rate.RetryAfterMs is long retryAfter && retryAfter > 0)
                    {
                        await _config.Delay((int)Math.Min(retryAfter, int.MaxValue));
                    }
                    // Transient failure: keep the last read, let the schedule run.
                }
            }
            return last;
        }

        private CustomerEntitlements ApplyOfflinePolicy(CacheEntry entry, long nowMs, bool rolledBack)
        {
            var snapshot = entry.Snapshot;
            var tooOld = nowMs - entry.FetchedAt > (long)_config.OfflineMaxCacheAge.TotalMilliseconds;
            var entitlements = new List<Entitlement>();
            foreach (var ent in snapshot.Entitlements)
            {
                if (tooOld || rolledBack)
                {
                    entitlements.Add(ent.Inactive());
                }
                else if (ent.IsActive && ent.ExpiresAt.HasValue && nowMs > ent.ExpiresAt.Value + ExpiryGraceMs)
                {
                    entitlements.Add(ent.Inactive());
                }
                else
                {
                    entitlements.Add(ent);
                }
            }
            return new CustomerEntitlements
            {
                CustomerId = snapshot.CustomerId,
                Cursor = snapshot.Cursor,
                Entitlements = entitlements,
                Stale = true,
                FetchedAt = entry.FetchedAt,
            };
        }

        // ── Purchases ────────────────────────────────────────────────────────

        public async Task<RegisterPurchaseResult> RegisterPurchase(RegisterPurchaseInput input)
        {
            var cid = CustomerId();
            try
            {
                var result = await PostPurchase(input, cid);
                if (result.CustomerId != cid && !string.IsNullOrEmpty(result.CustomerId))
                {
                    // Identity resolution merged us — adopt the canonical id.
                    _config.Storage.Set(KeyCustomerId, result.CustomerId);
                }
                RemoveQueued(QueueKey(input));
                MarkPlacementsInvalidated();
                return result;
            }
            catch (RevnixException err)
            {
                if (err.IsRetryable) Enqueue(input);
                throw;
            }
        }

        /// <summary>Drain the persisted queue. Safe to call on every launch and
        /// foreground — the server dedupes on the shared purchaseKey. Returns
        /// the number delivered.</summary>
        public async Task<int> RetryPendingPurchases()
        {
            var cid = CustomerId();
            var now = _config.Now();
            var items = QueuedItems();
            if (items.Exists(item => item.QueuedAt == null))
            {
                foreach (var item in items) item.QueuedAt = item.QueuedAt ?? now;
                PersistQueue(items);
            }
            var delivered = 0;
            foreach (var item in items)
            {
                if (now - item.QueuedAt > PurchaseMaxAgeMs)
                {
                    RemoveQueued(item.Key);
                    Diagnostic("retryPendingPurchases", "expired " + item.Key);
                    continue;
                }
                try
                {
                    await PostPurchase(item.ToInput(), cid);
                    RemoveQueued(item.Key);
                    delivered += 1;
                    MarkPlacementsInvalidated();
                }
                catch (RevnixException err)
                {
                    if (!err.IsRetryable)
                    {
                        // The server refused on purpose — retrying forever is noise.
                        RemoveQueued(item.Key);
                        Diagnostic("retryPendingPurchases", "dropped " + item.Key + ": " + err.Message);
                    }
                    else
                    {
                        _bgFailures += 1;
                        Diagnostic("retryPendingPurchases", "kept " + item.Key + ": " + err.Message);
                    }
                }
            }
            return delivered;
        }

        public int PendingPurchaseCount() => QueuedItems().Count;

        private async Task<RegisterPurchaseResult> PostPurchase(RegisterPurchaseInput input, string cid)
        {
            var body = new Dictionary<string, object>
            {
                ["customerId"] = cid,
                ["source"] = input.Source.Wire(),
                ["token"] = input.Token,
                ["productId"] = input.ProductId,
                ["transactionId"] = input.TransactionId,
            };
            if (input.OccurredAt.HasValue) body["occurredAt"] = input.OccurredAt.Value;
            if (input.ExpiresAt.HasValue) body["expiresAt"] = input.ExpiresAt.Value;
            if (input.SignedTransactionInfo != null) body["signedTransactionInfo"] = input.SignedTransactionInfo;
            if (input.RawPayload != null) body["rawPayload"] = input.RawPayload;

            var raw = await Request("POST", new[] { "v1", "purchases" }, body);
            return Decode(raw, RegisterPurchaseResult.FromJson);
        }

        public static string ManageSubscriptionsUrl(string platform, string packageId, string productId = null)
        {
            switch (platform)
            {
                case "ios":
                    return "https://apps.apple.com/account/subscriptions";
                case "android":
                    var url = "https://play.google.com/store/account/subscriptions?package=" + Uri.EscapeDataString(packageId ?? "");
                    return string.IsNullOrEmpty(productId) ? url : url + "&sku=" + Uri.EscapeDataString(productId);
                default:
                    return null;
            }
        }

        /// <summary>Starts a Stripe Checkout session for the current customer and
        /// returns its URL. Open it yourself, for example with
        /// <c>Application.OpenURL</c>. Selling digital goods through a web
        /// checkout inside an iOS or Android app is subject to App Store and
        /// Google Play rules. Both return URLs must be https.</summary>
        public async Task<string> Checkout(string productId, string successUrl, string cancelUrl)
        {
            if (string.IsNullOrEmpty(productId)) throw new ArgumentException("productId is required");
            if (string.IsNullOrEmpty(successUrl)) throw new ArgumentException("successUrl is required");
            if (string.IsNullOrEmpty(cancelUrl)) throw new ArgumentException("cancelUrl is required");
            var body = new Dictionary<string, object>
            {
                ["customerId"] = CustomerId(),
                ["productId"] = productId,
                ["successUrl"] = successUrl,
                ["cancelUrl"] = cancelUrl,
            };
            var raw = await Request("POST", new[] { "v1", "checkout" }, body);
            return Decode(raw, map => RevnixJson.GetString(map, "url"))
                ?? throw new RevnixBadResponseException();
        }

        private static readonly Regex WebCode = new Regex("[?&#]revnix_web=([^&#]+)");

        /// <summary>Gives a purchase made on a Revnix paywall link to the
        /// current customer. Pass the URL your app was opened with (the link's
        /// Open button adds <c>revnix_web=&lt;code&gt;</c> to your app link,
        /// see <c>Application.absoluteURL</c> and
        /// <c>Application.deepLinkActivated</c>) or the bare code. Returns
        /// false when it carries no Revnix code. A 404 (the payment has not
        /// reached Revnix yet) is retried on <c>ReadYourWritesDelays</c>
        /// before it is thrown; a 409 means another customer already
        /// redeemed the code.</summary>
        public async Task<bool> RedeemWebPurchase(string linkOrCode)
        {
            var code = WebPurchaseCode(linkOrCode);
            if (code == null) return false;
            var cid = CustomerId();
            var body = new Dictionary<string, object> { ["customerId"] = cid, ["code"] = code };
            string raw = null;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    raw = await Request("POST", new[] { "v1", "web-purchases", "redeem" }, body);
                    break;
                }
                catch (RevnixNotFoundException) when (attempt < _config.ReadYourWritesDelays.Count)
                {
                    await _config.Delay(Jittered((int)_config.ReadYourWritesDelays[attempt].TotalMilliseconds));
                }
            }
            var map = Decode(raw, m => m);
            var canonical = RevnixJson.GetString(map, "customerId") ?? throw new RevnixBadResponseException();
            if (canonical != cid) _config.Storage.Set(KeyCustomerId, canonical);
            MarkPlacementsInvalidated();
            var seq = RevnixJson.GetNullableLong(map, "seq");
            if (seq.HasValue && _config.ReadYourWritesDelays.Count > 0)
            {
                try
                {
                    await WaitForEntitlements(seq.Value);
                }
                catch (RevnixException err)
                {
                    Diagnostic("redeemWebPurchase", err.Message);
                }
            }
            return true;
        }

        internal static string WebPurchaseCode(string linkOrCode)
        {
            var text = (linkOrCode ?? "").Trim();
            var found = WebCode.Match(text);
            var code = text;
            if (found.Success) code = Uri.UnescapeDataString(found.Groups[1].Value);
            return code.StartsWith("rvx_web_", StringComparison.Ordinal) ? code : null;
        }

        // ── Placements & telemetry ───────────────────────────────────────────

        /// <summary>Served from a cache under 24 h old when there is one,
        /// refreshed in the background; otherwise network first, with a cache
        /// of any age as the fallback on a transient failure. A deliberate
        /// rejection seen by the background refresh drops the cache, so the
        /// next resolve throws it.</summary>
        public async Task<PlacementResolution> ResolvePlacement(string key)
        {
            var fresh = FreshCachedPlacement(key);
            if (fresh != null)
            {
                _ = RefreshPlacement(key);
                return fresh;
            }
            try
            {
                return await FetchPlacement(key);
            }
            catch (RevnixException err)
            {
                if (!err.IsRetryable) throw;
                var cached = CachedPlacement(key);
                if (cached == null) throw;
                return cached;
            }
        }

        /// <summary>Fetch these placements now so the next
        /// <see cref="ResolvePlacement"/> answers from the cache. Never throws;
        /// failures report to <see cref="RevnixConfig.OnDiagnostic"/>.</summary>
        public Task Preload(IEnumerable<string> placementKeys)
            => Task.WhenAll(placementKeys.Select(RefreshPlacement));

        private async Task<PlacementResolution> FetchPlacement(string key)
        {
            var cid = CustomerId();
            var fetchedAt = _config.Now();
            // REV-219: the customer id lets the server assign a sticky
            // experiment variant; older servers ignore the parameter.
            var query = new Dictionary<string, string> { ["customer"] = cid };
            // REV-268: the device facts ride along so targeting rules see THIS
            // device on THIS request, and the server stores them as device.*
            // attributes. Older servers ignore the header.
            var header = DeviceHeader();
            var headers = header == null
                ? null
                : new Dictionary<string, string> { ["X-Revnix-Device"] = header };
            var raw = await Request("GET", new[] { "v1", "placements", key, "offering" }, null, query, headers);
            var resolution = Decode(raw, PlacementResolution.FromJson);
            _config.Storage.Set(PlacementKey(key), raw);
            _config.Storage.Set(PlacementStampKey(key), RevnixJson.Serialize(new Dictionary<string, object>
            {
                ["customerId"] = cid,
                ["fetchedAt"] = fetchedAt,
            }));
            return resolution;
        }

        private async Task<PlacementResolution> RefreshPlacement(string key)
        {
            try
            {
                return await FetchPlacement(key);
            }
            catch (Exception err)
            {
                _bgFailures += 1;
                if (err is RevnixException revnixErr && !revnixErr.IsRetryable)
                {
                    _config.Storage.Remove(PlacementKey(key));
                    _config.Storage.Remove(PlacementStampKey(key));
                }
                Diagnostic("resolvePlacement", err.Message);
                return null;
            }
        }

        private PlacementResolution FreshCachedPlacement(string key)
        {
            var raw = _config.Storage.Get(PlacementStampKey(key));
            if (raw == null) return null;
            Dictionary<string, object> stamp;
            try
            {
                stamp = RevnixJson.ParseObject(raw);
            }
            catch (FormatException)
            {
                return null;
            }
            var fetchedAt = RevnixJson.GetLong(stamp, "fetchedAt");
            var age = _config.Now() - fetchedAt;
            long.TryParse(_config.Storage.Get(KeyPlacementsInvalidatedAt), out var invalidatedAt);
            if (RevnixJson.GetString(stamp, "customerId") != CustomerId() ||
                fetchedAt <= invalidatedAt || age < 0 || age > PlacementFreshMs)
            {
                return null;
            }
            return CachedPlacement(key);
        }

        private PlacementResolution CachedPlacement(string key)
        {
            var cached = _config.Storage.Get(PlacementKey(key));
            if (cached == null) return null;
            try
            {
                return Decode(cached, PlacementResolution.FromJson);
            }
            catch (RevnixException)
            {
                return null;
            }
        }

        private void MarkPlacementsInvalidated()
        {
            _config.Storage.Set(
                KeyPlacementsInvalidatedAt, _config.Now().ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>REV-268: assemble the device facts once. installedAt is the
        /// first launch this storage ever saw — written then, read back on every
        /// later one — and firstOpen is true for the whole of that first
        /// session.</summary>
        private string DeviceHeader()
        {
            lock (_lock)
            {
                if (_deviceHeaderBuilt) return _deviceHeader;
                _deviceHeaderBuilt = true;
                if (!_config.SendDeviceFacts || _config.Device == null) return null;
                long installedAt;
                bool firstOpen;
                var stored = _config.Storage.Get(KeyInstalledAt);
                if (stored != null && long.TryParse(stored, out var parsed) && parsed > 0)
                {
                    installedAt = parsed;
                    firstOpen = false;
                }
                else
                {
                    installedAt = _config.Now();
                    firstOpen = true;
                    _config.Storage.Set(KeyInstalledAt, installedAt.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                _deviceHeader = _config.Device.EncodedHeader(SdkVersion, installedAt, firstOpen);
                return _deviceHeader;
            }
        }

        /// <summary>Fire-and-forget install beacon; once per customer id.</summary>
        public async Task RegisterInstall(string platform = null, string appVersion = null)
        {
            await PostInstall(platform, appVersion);
            if (_config.AdvertisingId != null) _ = ReportAdvertisingId(_config.AdvertisingId);
        }

        private async Task ReportAdvertisingId(Func<Task<string>> source)
        {
            string id;
            try
            {
                var read = source();
                if (await Task.WhenAny(read, _config.Delay(AdvertisingIdTimeoutMs)) != read)
                {
                    _ = read.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    return;
                }
                id = await read;
            }
            catch (Exception err)
            {
                Diagnostic("advertisingId", err.Message);
                return;
            }
            var stored = _config.Storage.Get(KeyLastAdId);
            var payload = string.Join("\u0001", CustomerId(), id ?? "");
            if (payload == stored || (id == null && stored == null)) return;
            try
            {
                await SetAttributes(new Dictionary<string, object> { ["gps_adid"] = id });
                _config.Storage.Set(KeyLastAdId, payload);
            }
            catch (RevnixException err)
            {
                _bgFailures += 1;
                Diagnostic("advertisingId", err.Message);
            }
        }

        private async Task PostInstall(string platform, string appVersion)
        {
            var cid = CustomerId();
            if (_config.Storage.Get(InstallReportedKey(cid)) != null) return;
            var body = new Dictionary<string, object>
            {
                ["customerId"] = cid,
                ["sdkVersion"] = SdkVersion,
            };
            if (platform != null) body["platform"] = platform;
            if (appVersion != null) body["appVersion"] = appVersion;
            if (_config.Device?.DeviceKey != null) body["deviceKey"] = _config.Device.DeviceKey;
            await AttachIntegrity(body, cid);
            try
            {
                var raw = await Request("POST", new[] { "v1", "installs" }, body);
                _config.Storage.Set(InstallReportedKey(cid), "1");
                RefreshAttribution();
                DeliverDeferredDeepLink(raw);
            }
            catch (RevnixException err)
            {
                _bgFailures += 1;
                Diagnostic("registerInstall", err.Message);
            }
        }

        /// <summary>Reports the raw Android Play Install Referrer string
        /// (e.g. <c>utm_source=instagram&amp;utm_medium=cpc</c>), read by the
        /// caller via the Play Install Referrer library. <paramref name="platform"/>
        /// and <paramref name="appVersion"/> mirror <see cref="RegisterInstall"/> —
        /// pass them here too, since whichever of the two calls reaches the
        /// server first is the one that creates the install row, and the
        /// other's fields are discarded as a duplicate. Call from the main
        /// thread, like the rest of the SDK. Safe to call late or twice;
        /// fire-and-forget, never throws.</summary>
        public async Task HandleInstallReferrer(string referrer, string platform = null, string appVersion = null)
        {
            if (string.IsNullOrWhiteSpace(referrer)) return;
            var cid = CustomerId();
            var body = new Dictionary<string, object>
            {
                ["customerId"] = cid,
                ["occurredAt"] = _config.Now(),
                ["sdkVersion"] = SdkVersion,
                ["installReferrer"] = referrer.Length > 1024 ? referrer.Substring(0, 1024) : referrer,
            };
            if (platform != null) body["platform"] = platform;
            if (appVersion != null) body["appVersion"] = appVersion;
            if (_config.Device?.DeviceKey != null) body["deviceKey"] = _config.Device.DeviceKey;
            await AttachIntegrity(body, cid);
            try
            {
                var raw = await Request("POST", new[] { "v1", "installs" }, body);
                RefreshAttribution();
                DeliverDeferredDeepLink(raw);
            }
            catch (Exception err)
            {
                _bgFailures += 1;
                Diagnostic("handleInstallReferrer", err.Message);
            }
        }

        /// <summary>Reports the Apple AdServices attribution token (minted by
        /// the caller's own native iOS plugin — this package ships no
        /// AdServices bridge, so there is nothing here to call
        /// <c>AAAttribution</c> from) so the server can resolve which Apple
        /// Search Ads campaign, if any, drove the install. <paramref
        /// name="platform"/> and <paramref name="appVersion"/> mirror
        /// <see cref="RegisterInstall"/>, same reasoning as
        /// <see cref="HandleInstallReferrer"/>. Returns the server's
        /// <c>appleAttribution</c> verdict: <c>"resolved"</c> (a campaign was
        /// named) or <c>"organic"</c> (Apple answered, not an ASA install) are
        /// final; <c>"pending"</c> means Apple could not yet answer — a
        /// freshly minted token is unregistered on Apple's side for a few
        /// seconds — and is worth retrying with a fresh token on the next
        /// cold start, the way the native iOS SDK retries internally. Returns
        /// null on a blank token or a failed request. Call from the main
        /// thread, like the rest of the SDK. Safe to call late or twice;
        /// fire-and-forget, never throws.</summary>
        public async Task<string> HandleAttributionToken(string attributionToken, string platform = null, string appVersion = null)
        {
            if (string.IsNullOrWhiteSpace(attributionToken)) return null;
            var cid = CustomerId();
            var body = new Dictionary<string, object>
            {
                ["customerId"] = cid,
                ["occurredAt"] = _config.Now(),
                ["sdkVersion"] = SdkVersion,
                ["attributionToken"] = attributionToken.Length > 2048 ? attributionToken.Substring(0, 2048) : attributionToken,
            };
            if (platform != null) body["platform"] = platform;
            if (appVersion != null) body["appVersion"] = appVersion;
            if (_config.Device?.DeviceKey != null) body["deviceKey"] = _config.Device.DeviceKey;
            await AttachIntegrity(body, cid);
            try
            {
                var raw = await Request("POST", new[] { "v1", "installs" }, body);
                RefreshAttribution();
                DeliverDeferredDeepLink(raw);
                return RevnixJson.GetString(RevnixJson.ParseObject(raw), "appleAttribution");
            }
            catch (Exception err)
            {
                _bgFailures += 1;
                Diagnostic("handleAttributionToken", err.Message);
                return null;
            }
        }

        private async Task AttachIntegrity(Dictionary<string, object> body, string cid)
        {
            var hook = _config.DeviceIntegrity;
            if (hook == null) return;
            Task<Dictionary<string, object>> evidence;
            lock (_lock) evidence = _integrityCid == cid ? _integrity : null;
            if (evidence == null)
            {
                evidence = IntegrityEvidence(hook, cid);
                lock (_lock)
                {
                    _integrity = evidence;
                    _integrityCid = cid;
                }
            }
            var integrity = await evidence;
            if (integrity != null) body["integrity"] = integrity;
        }

        private async Task<Dictionary<string, object>> IntegrityEvidence(
            Func<string, Task<Dictionary<string, object>>> hook, string cid)
        {
            try
            {
                var attest = hook(cid);
                if (await Task.WhenAny(attest, _config.Delay(IntegrityTimeoutMs)) != attest)
                {
                    _ = attest.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    Diagnostic("deviceIntegrity", "attestation timed out");
                    return null;
                }
                var integrity = await attest;
                if (integrity == null) Diagnostic("deviceIntegrity", "evidence unavailable");
                return integrity;
            }
            catch (Exception err)
            {
                Diagnostic("deviceIntegrity", err.Message);
                return null;
            }
        }

        private void DeliverDeferredDeepLink(string raw)
        {
            try
            {
                var handler = _config.OnDeferredDeepLink;
                if (handler == null) return;
                var map = RevnixJson.ParseObject(raw);
                var dlMap = RevnixJson.GetObject(map, "deferredDeepLink");
                if (dlMap == null) return;
                var url = RevnixJson.GetString(dlMap, "url");
                if (string.IsNullOrEmpty(url)) return;
                DeferredDeepLinkMatch match;
                switch (RevnixJson.GetString(dlMap, "match"))
                {
                    case "exact": match = DeferredDeepLinkMatch.Exact; break;
                    case "probabilistic": match = DeferredDeepLinkMatch.Probabilistic; break;
                    default: return;
                }
                lock (_lock)
                {
                    if (_config.Storage.Get(KeyDeferredDeepLinkDelivered) != null) return;
                    _config.Storage.Set(KeyDeferredDeepLinkDelivered, "1");
                }
                StoreLastDeepLink(url);
                handler(url, match);
            }
            catch (Exception err)
            {
                Diagnostic("deferredDeepLink", err.Message);
            }
        }

        /// <summary>Fire-and-forget impression beacon (feeds funnels + view
        /// conversions). Call when the paywall becomes visible.</summary>
        public async Task LogPaywallShown(string placementKey = null, string paywallId = null)
        {
            await LogPaywallDisplay(placementKey, paywallId);
        }

        /// <summary>
        /// The same beacon, returning the view id it generated (REV-252).
        ///
        /// Hand that id to <see cref="LogPaywallClosed"/> when the customer
        /// dismisses THIS display: the two events sharing one view id is what
        /// lets the ledger pair a close with the display it ended, and the gap
        /// between their timestamps is the customer's dwell on the screen. The
        /// id comes back even when delivery fails — the caller's pairing must
        /// not depend on the network, and the close beacon carries its own
        /// idempotency key.
        /// </summary>
        public async Task<string> LogPaywallDisplay(
            string placementKey = null,
            string paywallId = null,
            IReadOnlyList<RevnixPaywallProductShown> productsShown = null)
        {
            var viewId = Guid.NewGuid().ToString("D").ToLowerInvariant();
            if (placementKey == RevnixImplicitPlacements.PreviewPlacementKey) return viewId;
            // REV-272 LOOP GUARD: a display whose placement is one of the six
            // came FROM an implicit trigger, so its dismissal must not fire
            // another one — otherwise "show a win-back when a paywall is
            // declined" hands the player the same screen until they quit.
            // Recognised from the placementKey the caller reports; a caller
            // that reports none cannot be protected here, which is why the
            // server keeps its own same-paywall backstop.
            if (ImplicitEnabled && RevnixImplicitPlacements.FromKey(placementKey) != null)
            {
                lock (_lock) { _implicitViewIds.Add(viewId); }
            }
            var body = new Dictionary<string, object>
            {
                ["customerId"] = CustomerId(),
                ["viewId"] = viewId,
                ["sdkVersion"] = SdkVersion,
            };
            if (placementKey != null) body["placementKey"] = placementKey;
            if (paywallId != null) body["paywallId"] = paywallId;
            if (productsShown != null)
            {
                var shown = new List<object>();
                foreach (var p in productsShown)
                {
                    if (p == null || p.ProductId == null || shown.Count >= 20) continue;
                    var entry = new Dictionary<string, object> { ["productId"] = p.ProductId };
                    if (p.PriceLabel != null)
                        entry["priceLabel"] = p.PriceLabel.Length > 64 ? p.PriceLabel.Substring(0, 64) : p.PriceLabel;
                    if (p.AmountMinor != null) entry["amountMinor"] = p.AmountMinor.Value;
                    if (p.Currency != null) entry["currency"] = p.Currency;
                    shown.Add(entry);
                }
                if (shown.Count > 0) body["productsShown"] = shown;
            }
            try
            {
                await Request("POST", new[] { "v1", "paywalls", "viewed" }, body);
            }
            catch (RevnixException err)
            {
                _bgFailures += 1;
                Diagnostic("logPaywallShown", err.Message);
            }
            return viewId;
        }

        /// <summary>
        /// Fire-and-forget dismissal beacon (REV-252) — the other half of a
        /// display's life. Idempotent per view id, exactly like the view
        /// report. Pass the id <see cref="LogPaywallDisplay"/> returned.
        ///
        /// A close is a DECLINE. Do not report one for a display that ended in
        /// a purchase — with implicit placements on, a close is also the
        /// <c>paywall_decline</c> moment, and a win-back offer seconds after a
        /// successful purchase is the one thing an operator never means.
        /// </summary>
        public async Task LogPaywallClosed(string viewId, string placementKey = null, string paywallId = null)
        {
            if (placementKey == RevnixImplicitPlacements.PreviewPlacementKey) return;
            var body = new Dictionary<string, object>
            {
                ["customerId"] = CustomerId(),
                ["viewId"] = viewId ?? "",
                ["sdkVersion"] = SdkVersion,
            };
            if (placementKey != null) body["placementKey"] = placementKey;
            if (paywallId != null) body["paywallId"] = paywallId;
            try
            {
                await Request("POST", new[] { "v1", "paywalls", "closed" }, body);
            }
            catch (RevnixException err)
            {
                _bgFailures += 1;
                Diagnostic("logPaywallClosed", err.Message);
            }
            // REV-272: the dismissal IS the `paywall_decline` moment. No second
            // ledger event — the server reuses the paywall.closed just reported
            // — so this is only the resolve that decides what is attached.
            await FireImplicitFromPaywall(
                RevnixImplicitPlacement.PaywallDecline, viewId ?? "", paywallId);
        }

        /// <summary>
        /// Report one of the six paywall interactions (REV-263) — what the
        /// customer DID on a display, between the
        /// <see cref="LogPaywallDisplay"/> that opened it and the
        /// <see cref="LogPaywallClosed"/> (or purchase) that ended it.
        ///
        /// Fire-and-forget like the other beacons: never throws.
        ///
        /// <paramref name="viewId"/> is the id
        /// <see cref="LogPaywallDisplay"/> returned for THIS display. Passing
        /// it is what threads the whole life of one impression together and
        /// puts the event on the paywall's own analytics row.
        ///
        /// RevnixPaywallView reports Selected, PurchaseStarted, Restore and a
        /// no-products Error for you. The purchase OUTCOME is yours: only your
        /// game performs the IAP call, so report PurchaseAbandoned /
        /// PurchaseFailed from your own Unity IAP failure callbacks
        /// (<c>PurchaseFailureReason.UserCancelled</c> is an abandonment,
        /// anything else is a failure).
        ///
        /// <paramref name="eventId"/> is the idempotency key and defaults to
        /// the view id, which caps the report at one per display per event.
        /// Pass one per occurrence — and reuse it across your own retries — to
        /// record each occurrence.
        /// </summary>
        public async Task LogPaywallEvent(
            RevnixPaywallEvent evt,
            string viewId,
            string placementKey = null,
            string paywallId = null,
            string productId = null,
            string code = null,
            string message = null,
            string eventId = null)
        {
            if (placementKey == RevnixImplicitPlacements.PreviewPlacementKey) return;
            var body = new Dictionary<string, object>
            {
                ["viewId"] = viewId ?? "",
                ["event"] = RevnixPaywallEventNames.Wire(evt),
                ["eventId"] = eventId ?? viewId ?? "",
                ["occurredAt"] = _config.Now(),
                ["sdkVersion"] = SdkVersion,
            };
            if (placementKey != null) body["placementKey"] = placementKey;
            if (paywallId != null) body["paywallId"] = paywallId;
            if (productId != null) body["productId"] = productId;
            if (code != null) body["code"] = code;
            // The server bounds `message` at 1024; trimming here keeps a long
            // localized store error from turning the whole report into a 400.
            if (message != null)
            {
                body["message"] = message.Length > 1024 ? message.Substring(0, 1024) : message;
            }
            EnqueueEvent("/v1/paywalls/events", body);
            // REV-272: backing out of the store sheet is the
            // `transaction_abandon` moment. Reuses the
            // paywall.purchase_abandoned just reported.
            if (evt == RevnixPaywallEvent.PurchaseAbandoned)
            {
                await FireImplicitFromPaywall(
                    RevnixImplicitPlacement.TransactionAbandon, viewId ?? "", paywallId);
            }
        }

        /// <summary>Report impression-level ad revenue from your mediation SDK's paid-event
        /// callback (AdMob OnPaidEvent, AppLovin MAX OnAdRevenuePaidEvent). Fire-and-forget.</summary>
        public async Task LogAdRevenue(
            double revenue,
            string currency,
            string network = null,
            string mediation = null,
            string adUnit = null,
            string placement = null,
            string format = null,
            string eventId = null)
        {
            if (double.IsNaN(revenue) || double.IsInfinity(revenue) || revenue <= 0)
            {
                Diagnostic("logAdRevenue", "revenue must be a positive finite number");
                return;
            }
            var body = new Dictionary<string, object>
            {
                ["customerId"] = CustomerId(),
                ["revenue"] = revenue,
                ["currency"] = currency,
                ["sdkVersion"] = SdkVersion,
            };
            if (network != null) body["network"] = Truncate(network);
            if (mediation != null) body["mediation"] = Truncate(mediation);
            if (adUnit != null) body["adUnit"] = Truncate(adUnit);
            if (placement != null) body["placement"] = Truncate(placement);
            if (format != null) body["format"] = Truncate(format);
            if (eventId != null) body["eventId"] = Truncate(eventId);
            try
            {
                await Request("POST", new[] { "v1", "ad-revenue" }, body);
            }
            catch (RevnixException err)
            {
                _bgFailures += 1;
                Diagnostic("logAdRevenue", err.Message);
            }
        }

        private static readonly Regex TrackEventNameRe = new Regex(@"^[a-z0-9_]{1,64}\z");

        /// <summary>Report a custom in-app event (not a purchase; purchases go through
        /// <see cref="RegisterPurchase"/>). Fire-and-forget.</summary>
        public Task Track(
            string eventName,
            IDictionary<string, object> properties = null,
            string eventId = null)
        {
            if (eventName == null || !TrackEventNameRe.IsMatch(eventName))
            {
                Diagnostic("track", "event must match ^[a-z0-9_]{1,64}$");
                return Task.CompletedTask;
            }
            var body = new Dictionary<string, object>
            {
                ["event"] = eventName,
                ["eventId"] = eventId ?? Guid.NewGuid().ToString("D").ToLowerInvariant(),
                ["occurredAt"] = _config.Now(),
            };
            if (properties != null)
            {
                var props = new Dictionary<string, object>();
                foreach (var pair in properties)
                {
                    switch (pair.Value)
                    {
                        case string _: case bool _: case int _: case long _:
                        case double d when !double.IsNaN(d) && !double.IsInfinity(d):
                        case float f when !float.IsNaN(f) && !float.IsInfinity(f):
                            props[pair.Key] = pair.Value;
                            break;
                    }
                }
                body["properties"] = props;
            }
            EnqueueEvent("/v1/events", body);
            return Task.CompletedTask;
        }

        /// <summary>Send every queued <see cref="Track"/> and
        /// <see cref="LogPaywallEvent"/> event now. Events are otherwise sent
        /// in batches: at 20 queued, 10 s after the first, when the app goes
        /// to the background, and on the next launch. Never throws; a
        /// transient failure keeps the events for the next flush.</summary>
        public async Task FlushEvents()
        {
            Task running;
            lock (_lock) running = _eventFlush;
            if (running != null) await running;
            await StartEventFlush();
        }

        // ponytail: the whole queue is re-serialized per event; keep it in memory if 1000-item offline queues show up in profiles.
        private List<Dictionary<string, object>> QueuedEvents()
        {
            var raw = _config.Storage.Get(KeyEventQueue);
            var result = new List<Dictionary<string, object>>();
            if (raw == null) return result;
            object parsed;
            try
            {
                parsed = RevnixJson.Parse(raw);
            }
            catch (FormatException)
            {
                return result;
            }
            if (parsed is List<object> list)
            {
                foreach (var item in list)
                {
                    if (item is Dictionary<string, object> map) result.Add(map);
                }
            }
            return result;
        }

        private void PersistEvents(List<Dictionary<string, object>> events)
        {
            if (events.Count == 0)
            {
                _config.Storage.Remove(KeyEventQueue);
                return;
            }
            _config.Storage.Set(KeyEventQueue, RevnixJson.Serialize(new List<object>(events)));
        }

        private void EnqueueEvent(string path, Dictionary<string, object> body)
        {
            bool dropped;
            int count;
            try
            {
                body["customerId"] = CustomerId();
                lock (_lock)
                {
                    var events = QueuedEvents();
                    dropped = events.Count >= EventQueueCap;
                    if (dropped) events.RemoveRange(0, events.Count - EventQueueCap + 1);
                    events.Add(new Dictionary<string, object> { ["path"] = path, ["body"] = body });
                    PersistEvents(events);
                    count = events.Count;
                }
            }
            catch (Exception err)
            {
                Diagnostic("eventQueue", err.Message);
                return;
            }
            if (dropped) Diagnostic("eventQueue", "queue full, dropped the oldest event");
            if (count >= EventFlushThreshold) _ = StartEventFlush();
            else ArmEventTimer(EventFlushDelayMs);
        }

        private void ArmEventTimer(long delayMs)
        {
            lock (_lock)
            {
                if (_eventTimerArmed) return;
                _eventTimerArmed = true;
            }
            _ = FireEventTimer(delayMs);
        }

        private async Task FireEventTimer(long delayMs)
        {
            await _config.Delay((int)Math.Min(delayMs, int.MaxValue));
            lock (_lock) _eventTimerArmed = false;
            await StartEventFlush();
        }

        private Task StartEventFlush()
        {
            TaskCompletionSource<bool> done = null;
            long hold;
            lock (_lock)
            {
                if (_eventFlush != null) return _eventFlush;
                hold = _eventRetryAt - _config.Now();
                if (hold <= 0)
                {
                    done = new TaskCompletionSource<bool>();
                    _eventFlush = done.Task;
                }
            }
            if (done == null)
            {
                ArmEventTimer(hold);
                return Task.CompletedTask;
            }
            _ = RunEventFlush(done);
            return done.Task;
        }

        private async Task RunEventFlush(TaskCompletionSource<bool> done)
        {
            try
            {
                foreach (var group in QueuedEvents().GroupBy(e => RevnixJson.GetString(e, "path", "")))
                {
                    var events = group.ToList();
                    for (var start = 0; start < events.Count; start += EventBatchSize)
                    {
                        var chunk = events.GetRange(start, Math.Min(EventBatchSize, events.Count - start));
                        if (await KeptForRetry(group.Key, chunk)) return;
                    }
                }
            }
            catch (Exception err)
            {
                Diagnostic("eventQueue", err.Message);
            }
            finally
            {
                lock (_lock) _eventFlush = null;
                done.SetResult(true);
            }
        }

        private async Task<bool> KeptForRetry(string path, List<Dictionary<string, object>> chunk)
        {
            try
            {
                var bodies = chunk.ConvertAll(e => (object)RevnixJson.GetObject(e, "body"));
                var raw = await Request(
                    "POST",
                    path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries),
                    new Dictionary<string, object> { ["events"] = bodies });
                var results = Decode(raw, BatchResults);
                for (var i = 0; i < Math.Min(chunk.Count, results.Count); i++)
                {
                    var status = RevnixJson.GetLong(results[i], "status");
                    if (status < 400) continue;
                    var eventId = RevnixJson.GetString(RevnixJson.GetObject(chunk[i], "body"), "eventId");
                    Diagnostic("eventQueue", "dropped " + path + " event " + eventId + ": " + status + " " +
                        RevnixJson.GetString(results[i], "error", ""));
                }
                RemoveEvents(chunk);
                return false;
            }
            catch (RevnixException err) when (err.IsRetryable)
            {
                _bgFailures += 1;
                lock (_lock) _eventRetryAt = _config.Now() + EventRetryHoldMs;
                Diagnostic("eventQueue", "kept " + chunk.Count + " events: " + err.Message);
                return true;
            }
            catch (Exception err)
            {
                _bgFailures += 1;
                RemoveEvents(chunk);
                Diagnostic("eventQueue", "dropped " + chunk.Count + " events: " + err.Message);
                return false;
            }
        }

        private static List<Dictionary<string, object>> BatchResults(Dictionary<string, object> map)
        {
            if (!(map.TryGetValue("results", out var value) && value is List<object> list))
            {
                throw new RevnixBadResponseException();
            }
            var results = new List<Dictionary<string, object>>();
            foreach (var item in list)
            {
                if (!(item is Dictionary<string, object> result && result.TryGetValue("status", out var status) && status is long))
                {
                    throw new RevnixBadResponseException();
                }
                results.Add(result);
            }
            return results;
        }

        private void RemoveEvents(List<Dictionary<string, object>> sent)
        {
            var sentJson = new HashSet<string>(sent.Select(RevnixJson.Serialize));
            lock (_lock)
            {
                var events = QueuedEvents();
                events.RemoveAll(e => sentJson.Contains(RevnixJson.Serialize(e)));
                PersistEvents(events);
            }
        }

        /// <summary>PT11: forward an MMP's attribution callback (Adjust, AppsFlyer, …) so
        /// Revnix credits revenue to the right network/campaign. Fire-and-forget.</summary>
        public async Task SetAttribution(
            string provider,
            string network,
            string campaign = null,
            string adGroup = null,
            string creative = null)
        {
            var payload = string.Join(
                "\u0001", provider, network, campaign ?? "", adGroup ?? "", creative ?? "");
            if (_config.Storage.Get(KeyLastAttribution) == payload) return;
            var cid = CustomerId();
            var body = new Dictionary<string, object>
            {
                ["customerId"] = cid,
                ["provider"] = Truncate(provider),
                ["network"] = Truncate(network),
                ["sdkVersion"] = SdkVersion,
            };
            if (campaign != null) body["campaign"] = Truncate(campaign);
            if (adGroup != null) body["adGroup"] = Truncate(adGroup);
            if (creative != null) body["creative"] = Truncate(creative);
            await AttachIntegrity(body, cid);
            try
            {
                await Request("POST", new[] { "v1", "attribution" }, body);
                _config.Storage.Set(KeyLastAttribution, payload);
            }
            catch (RevnixException err)
            {
                _bgFailures += 1;
                Diagnostic("setAttribution", err.Message);
            }
        }

        /// <summary>Register this device's push token for uninstall
        /// measurement: Revnix sends a daily silent probe and records
        /// <c>app.uninstalled</c> when APNs/FCM report the token dead.
        /// iOS/Android only, fire-and-forget.</summary>
        public async Task SetPushToken(string token)
        {
            var trimmed = token?.Trim() ?? "";
            if (trimmed.Length == 0) return;
            var platform = _config.Device?.Platform;
            if (platform != "ios" && platform != "android")
            {
                Diagnostic("setPushToken", $"unsupported platform: {platform}");
                return;
            }
            var payload = string.Join("\u0001", CustomerId(), trimmed);
            if (_config.Storage.Get(KeyLastPushToken) == payload) return;
            var body = new Dictionary<string, object>
            {
                ["customerId"] = CustomerId(),
                ["platform"] = platform,
                ["token"] = trimmed,
                ["sdkVersion"] = SdkVersion,
            };
            try
            {
                await Request("POST", new[] { "v1", "push-token" }, body);
                _config.Storage.Set(KeyLastPushToken, payload);
            }
            catch (RevnixException err)
            {
                _bgFailures += 1;
                Diagnostic("setPushToken", err.Message);
            }
        }

        private static string Truncate(string value) =>
            value.Length > 100 ? value.Substring(0, 100) : value;

        // ── Transport ────────────────────────────────────────────────────────

        /// <summary>Set attributes on the current customer (REV-033 v2).
        /// Attributes are what A/B-test audiences target — set
        /// <c>country</c>, <c>app_version</c>, <c>locale</c>, or any custom
        /// key you want to segment on. A null value deletes the key.
        ///
        /// Throws, unlike the fire-and-forget beacons: the next placement
        /// resolve may depend on these, so a silent failure would look like
        /// broken targeting. <c>email</c> and <c>username</c> are reserved
        /// (secret key only), and an attribute your backend already set
        /// cannot be changed from a device.</summary>
        public async Task SetAttributes(Dictionary<string, object> attributes)
        {
            foreach (var entry in attributes)
            {
                if (entry.Value != null && !(entry.Value is string) &&
                    !(entry.Value is int || entry.Value is long ||
                      entry.Value is float || entry.Value is double))
                {
                    throw new ArgumentException(
                        $"Attribute \"{entry.Key}\" must be a string, number, or null");
                }
            }
            var body = new Dictionary<string, object> { ["attributes"] = attributes };
            await Request("POST",
                new[] { "v1", "customers", CustomerId(), "attributes" }, body);
            MarkPlacementsInvalidated();
        }

        private async Task<string> Request(string method, string[] segments,
            Dictionary<string, object> body = null, Dictionary<string, string> query = null,
            Dictionary<string, string> extraHeaders = null, int? timeoutMs = null)
            => (await Send(method, segments, body, query, extraHeaders, timeoutMs)).Body;

        private async Task<RevnixHttpResponse> Send(string method, string[] segments,
            Dictionary<string, object> body = null, Dictionary<string, string> query = null,
            Dictionary<string, string> extraHeaders = null, int? timeoutMs = null)
        {
            var url = BuildUrl(segments, query);
            var headers = new Dictionary<string, string>
            {
                ["Authorization"] = "Bearer " + _config.ApiKey,
                ["X-Revnix-SDK"] = "revnix-unity/" + SdkVersion,
            };
            if (extraHeaders != null)
            {
                foreach (var pair in extraHeaders) headers[pair.Key] = pair.Value;
            }
            if (body != null) headers["Content-Type"] = "application/json";
            if (_bgFailures > 0)
            {
                // Server-visible client pain with zero app wiring.
                headers["X-Revnix-Bg-Failures"] = _bgFailures.ToString();
                _bgFailures = 0;
            }

            var jsonBody = body != null ? RevnixJson.Serialize(body) : null;
            var response = await _config.Http.Send(
                method, url, jsonBody, headers, timeoutMs ?? (int)_config.Timeout.TotalMilliseconds);

            var notModified = response.Status == 304 && extraHeaders != null && extraHeaders.ContainsKey("If-None-Match");
            if (!notModified && (response.Status < 200 || response.Status >= 300))
            {
                var message = "";
                try
                {
                    message = RevnixJson.GetString(RevnixJson.ParseObject(response.Body), "error", "");
                }
                catch (FormatException)
                {
                    // status alone will have to do
                }
                throw RevnixException.FromHttp(response.Status, message, response.RetryAfterHeader);
            }
            return response;
        }

        private string BuildUrl(string[] segments, Dictionary<string, string> query = null)
        {
            var sb = new System.Text.StringBuilder(_config.BaseUrl.TrimEnd('/'));
            foreach (var segment in segments)
            {
                sb.Append('/').Append(Uri.EscapeDataString(segment));
            }
            if (query != null)
            {
                var separator = '?';
                foreach (var pair in query)
                {
                    sb.Append(separator)
                      .Append(Uri.EscapeDataString(pair.Key))
                      .Append('=')
                      .Append(Uri.EscapeDataString(pair.Value));
                    separator = '&';
                }
            }
            return sb.ToString();
        }

        private CustomerEntitlements DecodeEntitlements(string raw)
            => Decode(raw, CustomerEntitlements.FromJson);

        private static T Decode<T>(string raw, Func<Dictionary<string, object>, T> fromJson)
        {
            Dictionary<string, object> map;
            try
            {
                map = RevnixJson.ParseObject(raw);
            }
            catch (FormatException)
            {
                // A 200 that is not our JSON = captive portal / interception —
                // retryable, so callers fall back to cache instead of
                // unlocking nothing forever.
                throw new RevnixBadResponseException();
            }
            return fromJson(map);
        }

        /// <summary>±20% jitter around a delay.</summary>
        private int Jittered(int ms)
        {
            double factor;
            lock (_random) factor = 0.8 + _random.NextDouble() * 0.4;
            return (int)(ms * factor);
        }

        // ── Cache plumbing ───────────────────────────────────────────────────

        private sealed class CacheEntry
        {
            public CustomerEntitlements Snapshot;
            public long FetchedAt;
            public string Body;
            public string ETag;
        }

        private sealed class QueuedPurchase
        {
            public string Key;
            public string Source;
            public string Token;
            public string ProductId;
            public string TransactionId;
            public long? OccurredAt;
            public long? ExpiresAt;
            public string SignedTransactionInfo;
            public Dictionary<string, object> RawPayload;
            public long? QueuedAt;

            public RegisterPurchaseInput ToInput() => new RegisterPurchaseInput
            {
                Source = RevnixStoreWire.FromWire(Source),
                Token = Token,
                ProductId = ProductId,
                TransactionId = TransactionId,
                OccurredAt = OccurredAt,
                ExpiresAt = ExpiresAt,
                SignedTransactionInfo = SignedTransactionInfo,
                RawPayload = RawPayload,
            };
        }

        private static string CacheKey(string cid) => "revnix.ent." + cid;
        private static string PlacementKey(string key) => "revnix.placement." + key;
        private static string PlacementStampKey(string key) => "revnix.placementAt." + key;
        private static string InstallReportedKey(string cid) => "revnix.installReported." + cid;

        /// <summary>Persist the high-water wall clock; report whether the clock
        /// has been rolled back past tolerance (defeats "set the clock back to
        /// stay subscribed offline").</summary>
        private bool UpdateWallClock(long nowMs)
        {
            var raw = _config.Storage.Get(KeyWallClock);
            long stored = 0;
            if (raw != null) long.TryParse(raw, out stored);
            if (nowMs > stored) _config.Storage.Set(KeyWallClock, nowMs.ToString());
            return nowMs + RollbackToleranceMs < stored;
        }

        private CacheEntry CacheEntryFor(string cid)
        {
            var raw = _config.Storage.Get(CacheKey(cid));
            if (raw == null) return null;
            try
            {
                var map = RevnixJson.ParseObject(raw);
                var body = RevnixJson.GetString(map, "body");
                var signedAt = RevnixJson.GetString(map, "signedAt");
                var fetchedAt = RevnixJson.GetNullableLong(map, "fetchedAt");
                if (fetchedAt == null) return null;
                var verified = _verifiedCache;
                if (verified == null || verified.Item1 != cid || verified.Item2 != raw)
                {
                    if (!IsValidSignature(cid, body, signedAt, RevnixJson.GetString(map, "signature"))) return null;
                    _verifiedCache = Tuple.Create(cid, raw);
                }
                return new CacheEntry
                {
                    Snapshot = CustomerEntitlements.FromJson(RevnixJson.ParseObject(body)),
                    FetchedAt = Math.Min(fetchedAt.Value, long.Parse(signedAt, CultureInfo.InvariantCulture)),
                    Body = body,
                    ETag = RevnixJson.GetString(map, "etag"),
                };
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private bool IsValidSignature(string cid, string body, string signedAt, string signature)
        {
            if (body == null || signature == null ||
                !long.TryParse(signedAt, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                return false;
            }
            byte[] der;
            try
            {
                der = Convert.FromBase64String(signature);
            }
            catch (FormatException)
            {
                return false;
            }
            var message = Encoding.UTF8.GetBytes(
                signedAt + "." + _apiKeyHash + "." + Sha256Hex(cid) + "." + body);
            return _signingKeys.Any(key => key.Verify(message, der));
        }

        private static string Sha256Hex(string value)
        {
            byte[] digest;
            using (var sha = SHA256.Create()) digest = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
            var hex = new StringBuilder(digest.Length * 2);
            foreach (var b in digest) hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return hex.ToString();
        }

        private void StoreCacheEntry(string cid, string body, string signedAt, string signature, long fetchedAt, string etag)
        {
            var fields = new Dictionary<string, object>
            {
                ["body"] = body,
                ["signedAt"] = signedAt,
                ["signature"] = signature,
                ["fetchedAt"] = fetchedAt,
            };
            if (etag != null) fields["etag"] = etag;
            var raw = RevnixJson.Serialize(fields);
            _config.Storage.Set(CacheKey(cid), raw);
            _verifiedCache = Tuple.Create(cid, raw);

            // LRU over recent customers so a shared device can't grow unbounded.
            var index = ReadIndex();
            index.Remove(cid);
            index.Insert(0, cid);
            while (index.Count > CacheCustomers)
            {
                var evicted = index[index.Count - 1];
                index.RemoveAt(index.Count - 1);
                _config.Storage.Remove(CacheKey(evicted));
            }
            var serialized = new List<object>();
            foreach (var id in index) serialized.Add(id);
            _config.Storage.Set(KeyCacheIndex, RevnixJson.Serialize(serialized));
        }

        private List<string> ReadIndex()
        {
            var raw = _config.Storage.Get(KeyCacheIndex);
            var result = new List<string>();
            if (raw == null) return result;
            try
            {
                if (RevnixJson.Parse(raw) is List<object> list)
                {
                    foreach (var item in list)
                    {
                        if (item is string s) result.Add(s);
                    }
                }
            }
            catch (FormatException)
            {
                // corrupt index = start over
            }
            return result;
        }

        private static string QueueKey(RegisterPurchaseInput input)
            => input.Source.Wire() + ":" + input.Token + ":" + input.TransactionId;

        private List<QueuedPurchase> QueuedItems()
        {
            var raw = _config.Storage.Get(KeyQueue);
            var result = new List<QueuedPurchase>();
            if (raw == null) return result;
            try
            {
                if (RevnixJson.Parse(raw) is List<object> list)
                {
                    foreach (var item in list)
                    {
                        if (!(item is Dictionary<string, object> map)) continue;
                        result.Add(new QueuedPurchase
                        {
                            Key = RevnixJson.GetString(map, "key", ""),
                            Source = RevnixJson.GetString(map, "source", "apple"),
                            Token = RevnixJson.GetString(map, "token", ""),
                            ProductId = RevnixJson.GetString(map, "productId", ""),
                            TransactionId = RevnixJson.GetString(map, "transactionId", ""),
                            OccurredAt = RevnixJson.GetNullableLong(map, "occurredAt"),
                            ExpiresAt = RevnixJson.GetNullableLong(map, "expiresAt"),
                            SignedTransactionInfo = RevnixJson.GetString(map, "signedTransactionInfo"),
                            RawPayload = RevnixJson.GetObject(map, "rawPayload"),
                            QueuedAt = RevnixJson.GetNullableLong(map, "queuedAt"),
                        });
                    }
                }
            }
            catch (FormatException)
            {
                // corrupt queue = drop it rather than crash every launch
            }
            return result;
        }

        private void PersistQueue(List<QueuedPurchase> items)
        {
            var list = new List<object>();
            foreach (var item in items)
            {
                var map = new Dictionary<string, object>
                {
                    ["key"] = item.Key,
                    ["source"] = item.Source,
                    ["token"] = item.Token,
                    ["productId"] = item.ProductId,
                    ["transactionId"] = item.TransactionId,
                };
                if (item.OccurredAt.HasValue) map["occurredAt"] = item.OccurredAt.Value;
                if (item.ExpiresAt.HasValue) map["expiresAt"] = item.ExpiresAt.Value;
                if (item.SignedTransactionInfo != null) map["signedTransactionInfo"] = item.SignedTransactionInfo;
                if (item.RawPayload != null) map["rawPayload"] = item.RawPayload;
                if (item.QueuedAt.HasValue) map["queuedAt"] = item.QueuedAt.Value;
                list.Add(map);
            }
            _config.Storage.Set(KeyQueue, RevnixJson.Serialize(list));
        }

        private void Enqueue(RegisterPurchaseInput input)
        {
            var items = QueuedItems();
            var key = QueueKey(input);
            foreach (var item in items)
            {
                if (item.Key == key) return;
            }
            while (items.Count >= PurchaseQueueCap)
            {
                Diagnostic("registerPurchase", "queue full, dropped " + items[0].Key);
                items.RemoveAt(0);
            }
            items.Add(new QueuedPurchase
            {
                Key = key,
                Source = input.Source.Wire(),
                Token = input.Token,
                ProductId = input.ProductId,
                TransactionId = input.TransactionId,
                OccurredAt = input.OccurredAt,
                ExpiresAt = input.ExpiresAt,
                SignedTransactionInfo = input.SignedTransactionInfo,
                RawPayload = input.RawPayload,
                QueuedAt = _config.Now(),
            });
            PersistQueue(items);
        }

        private void RemoveQueued(string key)
        {
            var items = QueuedItems();
            items.RemoveAll(item => item.Key == key);
            PersistQueue(items);
        }

        /// <summary>
        /// A block paywall reporting a paint string it could not read. Routed
        /// to the same sink as every other swallowed failure, so a host that
        /// already wired <c>OnDiagnostic</c> needs no new wiring to see render
        /// fallbacks.
        /// </summary>
        public void ReportRenderDiagnostic(string message)
        {
            Diagnostic("paywall.render", message);
        }

        private void Diagnostic(string op, string message)
        {
            _config.OnDiagnostic?.Invoke(new RevnixDiagnostic(op, message));
        }
    }
}
