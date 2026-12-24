# Changelog

All notable changes to this package. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## Unreleased

## 2.3.12 (2026-12-24)

No SDK changes. Version moved in lockstep with revnix-app release 2b4a252; the package contents are identical to 2.3.11.

## 2.3.11 (2026-12-22)

No SDK changes. Version moved in lockstep with revnix-app release 42d0d61; the package contents are identical to 2.3.10.

## 2.3.10 (2026-12-21)

### Added

- Block paywalls can branch between intro screens. A `next` block with `goto` set to a screen number opens that screen, and `goto: "paywall"` opens the paywall. `back` returns to the screen the customer came from. `PaywallBlock` gains `GoTo`, `BlockRenderContext` gains `ScreenHistory`, and `PaywallBlockDoc.StepScreen` holds the rule.
- Customer Center. `RevnixCustomerCenterView.Create` lists active subscriptions, restores purchases and runs a cancel flow. It asks for a reason, can show an offer paywall and then opens the store's subscription page. `RevnixClient.CancelReasons()` reads the reasons from `/v1/config`, and `RevnixSdk.ShowManageSubscriptions()` opens the App Store or Google Play page.
- `RedeemWebPurchase(linkOrCode)` gives a purchase made on a Revnix paywall link to the current customer. Pass the URL your app was opened from the link's Open button (`Application.absoluteURL` or `Application.deepLinkActivated`), or the bare `rvx_web_` code. It returns false when the URL carries no Revnix code, retries for a few seconds while the payment is still on its way, adopts the server's customer id and waits for the entitlement. A code another customer already redeemed throws `RevnixPurchaseBlockedException`. Needs the `/v1/web-purchases/redeem` route on the server.

### Changed

- `RevnixImplicitConfig.Parse` is now internal and returns the configured keys together with the cancel reasons. Code outside the SDK that called it no longer compiles; read `RevnixClient.CancelReasons()` instead.

## 2.3.9 (2026-12-19)

No SDK changes. Version moved in lockstep with revnix-app release 4d5a3a8; the package contents are identical to 2.3.8.

## 2.3.8 (2026-12-18)

No SDK changes. Version moved in lockstep with revnix-app release 56fd66e; the package contents are identical to 2.3.7.

## 2.3.7 (2026-12-16)

### Added

- `RevnixClient.Checkout(productId, successUrl, cancelUrl)` starts a Stripe web checkout for the current customer and returns the Stripe Checkout URL for your app to open. Selling digital goods through a web checkout inside an iOS or Android app is subject to App Store and Google Play rules.

## 2.3.6 (2026-12-14)

No SDK changes. Version moved in lockstep with revnix-app release 7d64a1a; the package contents are identical to 2.3.5.

## 2.3.5 (2026-12-12)

No SDK changes. Version moved in lockstep with revnix-app release b9a9992; the package contents are identical to 2.3.4.

## 2.3.4 (2026-12-10)

No SDK changes. Version moved in lockstep with revnix-app release 56f1d90; the package contents are identical to 2.3.3.

## 2.3.3 (2026-12-08)

No SDK changes. Version moved in lockstep with revnix-app release c49a6ff; the package contents are identical to 2.3.2.

## 2.3.2 (2026-12-07)

No SDK changes. Version moved in lockstep with revnix-app release 890f710; the package contents are identical to 2.3.1.

## 2.3.1 (2026-12-04)

No SDK changes. Version moved in lockstep with revnix-app release ec1e183; the package contents are identical to 2.3.0.

## 2.3.0 (2026-12-04)

No SDK changes. Version moved in lockstep with revnix-app release 75bfaae; the package contents are identical to 2.2.0.

## 2.2.0 (2026-12-01)

### Added

- Entitlement reads send `If-None-Match`; when nothing changed the server answers with a signed 304 and no body, and the stored copy is reused. `RevnixHttpResponse` gains an optional `ETagHeader` (custom `IRevnixHttp` implementations should pass the ETag response header through).

## 2.1.0 (2026-12-01)

Ship this release after the Revnix server signs entitlement responses (`ENTITLEMENT_SIGNING_KEY` set on the deployment). Against an unsigned server every entitlement read fails.

### Added

- `RevnixHttpResponse.SignedAtHeader` and `SignatureHeader`, plus a constructor that takes them. A custom `IRevnixHttp` must pass the `Revnix-Signed-At` and `Revnix-Signature` response headers through, or every entitlement read is rejected. The existing constructor is unchanged.

### Changed

- Entitlements are now signature-checked, like the native SDKs. The live `GET /v1/customers/{id}/entitlements` response must carry a valid `Revnix-Signature` from a pinned Revnix key; otherwise it is rejected as a retryable `RevnixBadResponseException` and the last verified cached snapshot serves (within the offline window). With no cache the call throws and `IsEntitled` is false. The check is managed C# and does not depend on the platform's `ECDsa` support.
- The PlayerPrefs cache now stores the signed body and is re-verified on every read. Entries written by older versions are ignored, so the first offline launch after upgrading has no cache.

## 2.0.0 (2026-11-25)

No SDK changes. Version moved in lockstep with revnix-app release 55ceaf4; the package contents are identical to 1.11.0.

## 1.11.0 (2026-10-29)

### Added

- `LogPaywallDisplay` takes an optional `productsShown` list (`RevnixPaywallProductShown`: `ProductId`, `PriceLabel`, `AmountMinor`, `Currency`) and `RevnixPaywallView` sends the products on screen with the display beacon. Capped at 20 entries and 64-character price labels; omitted when empty.

## 1.10.0 (2026-10-23)

### Added

- `string Identify(string userId)`: adopts the given customer id on the device with no network call. Trims the id; an empty id or one over 200 characters is ignored and the current id is returned. Your backend must still call `POST /v1/identify` with a secret key to merge the anonymous history.

## 1.9.0 (2026-10-22)

### Changed

- `HandleDeepLink` reports only scheme, host, path and known attribution query params (utm_*, campaign_id, pid, gclid, gbraid, wbraid, ttclid, sccid, twclid, revnix_link, web_id and similar). Other query params, the fragment and credentials are dropped before upload. `ResolveDeepLink` still sends the full URL.
- Unity IAP 5: `RevnixUnityIap.Register(client, product)` and `InputFrom(product)` are marked `[Obsolete]` (a compiler warning) in favour of the `Order` overloads, which send Apple's signed transaction so iOS purchases are verified on arrival.
- An Apple purchase registered without the signed transaction (a Unity IAP 4 `Product`, or an `Order` with no `jwsRepresentation`) logs one warning per session: it stays provisional until Apple confirms it, and apps with Require purchase proof reject it. Registration itself is unchanged.

## 1.8.0 (2026-10-14)

### Added

- Paywall blocks: onboarding `screens` shown in order before the paywall, with `next` / `back` tap actions and progress dots. A document without `screens` renders as before.

## 1.7.0 (2026-10-13)

### Added

- Google Advertising ID: `Configure(..., advertisingId: true)` (or `RevnixConfig.AdvertisingId`) stores it on the customer as `gps_adid` on Android after `RegisterInstall`, resent only when it changes and deleted after an opt-out. The Android build needs `com.google.android.gms:play-services-ads-identifier` and the `com.google.android.gms.permission.AD_ID` permission in the app; without them, or after an opt-out, nothing is stored.
- Device integrity: `Configure(..., deviceIntegrity: true)` (or `RevnixConfig.DeviceIntegrity`) attaches Apple App Attest / Google Play Integrity evidence to install and attribution reports. Ships an iOS plugin and an EDM4U `Editor/RevnixDependencies.xml` for `com.google.android.play:integrity`.
- Paywall blocks: `timer` (countdown to a date or from when the paywall opens), `video` (muted looping clip with a poster), `toggle` (free-trial switch that flips the selected package) and the card `carousel` layout (swipeable pages with dots and optional auto-advance). Declares the built-in `com.unity.modules.video` module.

## 1.6.0 (2026-10-12)

### Added

- `FlushEvents()` sends queued events now. `Track` and `LogPaywallEvent` are
  queued in storage (up to 1000) and sent in batches: at 20 queued, 10 s after
  the first, when the app pauses, and on the next launch. A transient failure
  keeps them. Paywall events now always carry `eventId` (defaults to the view
  id) and `occurredAt`.
- `Preload(placementKeys)` fetches placements ahead of time.

### Changed

- `ResolvePlacement` answers from a cache under 24 h old and refreshes it in
  the background, so a paywall opens without waiting on the network.
  `SetAttributes` and purchases invalidate that cache.
- Entitlement reads with a cached snapshot time out after 3 s instead of the
  configured timeout.
- The purchase retry queue keeps at most 100 purchases and drops ones queued
  more than 30 days ago.
- `RevnixSdk.Configure` always creates the hidden lifecycle object (it used to
  only with implicit placements on), so a pause flushes queued events.

## 1.5.0

The Unity SDK now shares its version number with the other Revnix SDKs (iOS, React Native, Capacitor). This release follows 0.3.0.

### Added

- **Unity IAP 5 `Order` bridge.** `RevnixUnityIap.Register(client, order)` /
  `InputFrom(order)` (com.unity.purchasing 5.0.0+, define
  `REVNIX_UNITY_IAP_5`) sends the StoreKit 2 JWS
  (`Order.Info.Apple.jwsRepresentation`) as `SignedTransactionInfo`, so iOS
  purchases are verified immediately instead of landing provisional. The
  4.x `Product` overloads are unchanged.
- **`SetPushToken`.** `RevnixSdk.Client.SetPushToken(token)` registers the
  device push token for uninstall measurement (ios/android only),
  fire-and-forget, deduped per customer+token.
- **`RevnixSdk.SetLocale(tag)` and localized footer labels.** Forces every
  paywall built afterwards into that language; `RevnixLocale.LinkLabels`
  renders Restore/Terms/Privacy in 43 languages.
- **`Track`.** `RevnixSdk.Client.Track(eventName, properties:, eventId:)`
  reports a custom in-app event (not a purchase) to `POST /v1/events`.
  Fire-and-forget like `LogAdRevenue`; the event name must match
  `^[a-z0-9_]{1,64}$` or it's dropped locally with a diagnostic; the server
  validates `properties`.
- **`LogAdRevenue`.** `RevnixSdk.Client.LogAdRevenue(revenue, currency, network:,
  mediation:, adUnit:, placement:, format:, eventId:)` reports impression-level
  ad revenue from your mediation SDK's paid-event callback (AdMob
  `OnPaidEvent`, AppLovin MAX `OnAdRevenuePaidEvent`) to `POST /v1/ad-revenue`.
  Fire-and-forget like the other beacons; a non-finite or non-positive
  `revenue` is dropped locally rather than sent.
- **`SetAttribution`.** `RevnixSdk.Client.SetAttribution(provider, network,
  campaign:, adGroup:, creative:)` forwards an MMP's attribution callback
  (Adjust, AppsFlyer, Singular, Branch, Kochava, Tenjin, Airbridge) to
  `POST /v1/attribution` so Revnix credits revenue to the right
  network/campaign. Fire-and-forget like `LogAdRevenue`.
- **`GetAttribution()` / `onAttribution`.** `RevnixSdk.Client.GetAttribution()`
  returns the install-attribution verdict, `RevnixAttribution(InstallMatch,
  AttributedAt, ReattributedAt, LinkToken, ReferrerSource, MatchSignals,
  Source, Medium, Campaign, Term, Content)`, or null when no install has
  been attributed yet or the read failed; it never throws.
  `RevnixSdk.Configure(onAttribution:)` / `RevnixConfig.OnAttribution`
  delivers the verdict whenever it CHANGES, from a background continuation
  like `onDeferredDeepLink`, and is also what makes the SDK refresh it by
  itself after `RegisterInstall`, `HandleInstallReferrer` and
  `HandleAttributionToken`.

### Changed

- **`DeviceKey` on install reports.** `RegisterInstall`, `HandleInstallReferrer`
  and `HandleAttributionToken` now send `DeviceKey` (from
  `SystemInfo.deviceUniqueIdentifier`) so the server can flag a reinstall.
- **`previousSessionMs` on `session_start`.** Every `session_start` implicit
  trigger after the first now reports how long the previous session lasted,
  in milliseconds, so the server can stamp it onto that session's
  `session.started` event.

## 0.3.0

### Added

- **`GetLastDeepLink()`.** `RevnixSdk.Client.GetLastDeepLink()` returns the most
  recent link seen by `HandleDeepLink` or a delivered deferred deep link, as
  `LastDeepLink(Url, ReceivedAt)` or null, persisted on the device so it can
  be read again after login or onboarding.
- **`onDeferredDeepLink`.** `RevnixSdk.Configure(onDeferredDeepLink:)` /
  `RevnixConfig.OnDeferredDeepLink` delivers the link a player clicked before
  installing: exact on Android (from the install referrer), probabilistic
  on iOS (same-network click within the last hour), at most once per
  install, from `RegisterInstall`'s response or from the new
  `HandleInstallReferrer(referrer)` (Android; called from the main thread,
  like the rest of the SDK; the callback itself is a background
  continuation, same as `onImplicitPaywall`). `RegisterInstall` now reports
  the install platform (`"ios"`/`"android"`) automatically.

- **`ResolveDeepLink`.** `RevnixSdk.ResolveDeepLink(url)` /
  `RevnixClient.ResolveDeepLink(url)` unwraps a link an email service
  provider (Mailchimp, SendGrid…) rewrote through its own click-tracking
  domain, returning the underlying deep link so it can be routed and handed
  to `HandleDeepLink`. A null, empty, or whitespace URL, or any failure,
  returns the input unchanged.

- **Dashboard QR/link paywall preview.** `HandleDeepLink` now recognises
  `<scheme>://revnix-preview?revnix_preview=<token>`, fetches the draft
  paywall from `GET /v1/paywalls/preview/{token}` and hands it to
  `onImplicitPaywall` (`Resolution.PlacementKey == "revnix_preview"`) without
  ever firing `deeplink_open`. A preview never sends paywall analytics and
  disables purchases in the UI.

- **Device attribute contract.** `ResolvePlacement` sends the device facts
  (platform, OS version, app version, locale, currency, model, install date,
  SDK version, sandbox, first open) as `X-Revnix-Device`, so targeting rules
  and audiences can use them from the first launch and the dashboard shows
  them on the customer as `device.*` attributes. `RevnixSdk.Configure` fills
  `RevnixConfig.Device` from `UnityDeviceFacts.Detect()`; a partial
  `Device` you set keeps its fields; `SendDeviceFacts = false` disables. Unity
  IAP exposes no storefront, so set `Device.Storefront` yourself if the app
  knows it.

- **`LogPaywallEvent`, the six paywall interactions** (`Selected`,
  `PurchaseStarted`, `PurchaseAbandoned`, `PurchaseFailed`, `Restore`,
  `Error`), i.e. what the customer did BETWEEN the display and the close.
  `RevnixPaywallView` sends all but the purchase outcome, which only your game
  can see. All six are pure history: over-reporting skews a report, it never
  grants or revokes access.
- **`LogPaywallDisplay` and `LogPaywallClosed`** complete the impression.
  `LogPaywallDisplay` is the same beacon as `LogPaywallShown` but hands back
  the view id it minted; pass that id to `LogPaywallClosed` and
  `LogPaywallEvent` so the halves of one display pair up. `LogPaywallClosed` is
  idempotent per view id, so a retry or a double-dismiss cannot count two.
- **The selected plan is drawn from the design.** Every block carries
  `SelectedStyle` and `Visibility`, so a plan card can change its fill, border
  and text when its package is the selected one, and a block can be drawn only
  while selected (a filled radio dot) or only while not.

### Changed

- **Deep links always record their attribution.** `HandleDeepLink` reports
  every ordinary link, so its `link.*` attributes land on the customer with
  no `OnImplicitPaywall` handler and no `deeplink_open` placement. A paywall
  still presents only when implicit placements are on and `deeplink_open`
  is configured; otherwise the report carries `resolve: false` and the
  server stores the link facts only. A null or empty URL is ignored, and
  `StartImplicitPlacements` after `StopImplicitPlacements` resumes
  deep-link reporting even without a handler.

### Fixed

- **`IsEntitled` honours a revoked key.** A deliberate rejection
  (401/403/404/409) now answers false instead of the cached snapshot;
  transient failures still serve the cache.
- **Three style fields the designs use now reach the renderer.** `translate`,
  `clipPath` and `fillSize` were named by no field on the block style, so the
  decoder dropped them before the renderer ever saw them. `translate` is now
  drawn, folded into the UGUI pivot, so a badge pinned with `left: 50%` plus
  `translate: "-50% 0"` centres instead of sitting half its own width to the
  right. `clipPath` and `fillSize` are decoded and reported through
  `onDiagnostic` rather than silently ignored: UGUI allows one graphic per
  element, so an arbitrary polygon clip needs a mask mesh and a tiled gradient
  needs a repeating material. `filter` is reported the same way. `textWrap` is
  decoded but not reported: it moves a line break, not the design.
- **Element gradients paint on every block**, keeping their transparency, and
  a `text` element paints no fill of its own (UGUI's one-graphic limit; give a
  text badge a card behind it).

## 0.2.0

A/B experiments.

### Added

- `PlacementResolution.Experiment` (`PlacementExperiment`: `Key`,
  `VariantId`) identifies the assignment for attribution; null when no
  experiment applies or the server predates experiments
- `SetAttributes(Dictionary<string, object>)`, the write half of
  audience targeting. String/number values upsert, `null` deletes; anything
  else throws `ArgumentException` before a request goes out. Awaits the
  write and throws on failure, unlike the fire-and-forget beacons, since the
  next `ResolvePlacement` may depend on it. `email`/`username` are reserved
  (secret key only) and a server-set attribute cannot be changed from a
  device; both reject the whole batch

### Changed

- `ResolvePlacement` sends the customer id (`?customer=`) so the server can
  assign a sticky experiment variant; the served offering/paywall are
  already the variant's
- Cached placement resolutions round-trip the experiment through the
  offline fallback

## 0.1.0

Initial release: client-contract parity with revnix-swift 0.1.0,
revnix-kotlin 0.1.0, and revnix_flutter 0.1.0.

### Added

- `RevnixSdk.Configure` facade (UnityWebRequest transport, PlayerPrefs
  storage, launch-time queue drain + install beacon)
- Entitlements: `Entitlements()` (network-first, offline cache with `Stale`,
  soft TTL, in-flight coalescing, clock-rollback defense),
  `CachedEntitlements()`, fail-closed `IsEntitled()`,
  read-your-writes `WaitForEntitlements(seq)`
- Purchases: `RegisterPurchase` with durable PlayerPrefs retry queue
  (`RetryPendingPurchases`, `PendingPurchaseCount`), canonical-id adoption
- Placements: `ResolvePlacement` with offline fallback; typed remote paywall
  contract (`PlacementPaywall`/`PaywallConfig`: 9 layout templates, mode,
  review + offer blocks, footer links); `LogPaywallShown`,
  `RegisterInstall` beacons
- Typed error taxonomy (`RevnixException` subclasses), retryable vs
  deliberate, `Retry-After` support
- Optional Unity IAP bridge (`RevnixUnityIap`) behind
  `com.unity.purchasing` version defines
