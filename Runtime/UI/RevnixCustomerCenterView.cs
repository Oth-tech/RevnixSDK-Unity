using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace Revnix.Unity.UI
{
    public sealed class RevnixCustomerCenterView : MonoBehaviour
    {
        private const float MinTapHeight = 48f;

        public static RevnixCustomerCenterView Create(Transform parent, RevnixCustomerCenterOptions options)
        {
            if (parent == null) throw new ArgumentNullException(nameof(parent));
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.Client == null) throw new ArgumentException("options.Client is required", nameof(options));
            if (options.OnClose == null) throw new ArgumentException("options.OnClose is required", nameof(options));
            var go = new GameObject("RevnixCustomerCenter", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RevnixPaywallView.Fill((RectTransform)go.transform);
            var view = go.AddComponent<RevnixCustomerCenterView>();
            view.Initialize(options);
            return view;
        }

        public void Dismiss()
        {
            if (gameObject != null) Destroy(gameObject);
        }

        private RevnixCustomerCenterOptions _options;
        private Font _font;
        private Transform _column;
        private RevnixPaywallView _offer;
        private int _screen;
        private bool _busy;
        private bool _left;
        private long _cursor;

        private Color _textPrimary;
        private Color _textSecondary;
        private Color _border;
        private Color _accent;
        private Color _accentInk;

        private void Initialize(RevnixCustomerCenterOptions options)
        {
            _options = options;
            _font = RevnixPaywallView.LoadLegacyFont();
            var theme = RevnixPaywallTheme.Dark();
            _textPrimary = RevnixPaywallView.Hex(theme.TextPrimary, Color.white);
            _textSecondary = RevnixPaywallView.Hex(theme.TextSecondary, Color.gray);
            _border = RevnixPaywallView.Hex(theme.Border, Color.gray);
            _accent = RevnixPaywallView.Hex(RevnixPaywallLogic.DefaultAccent, Color.blue);
            _accentInk = RevnixPaywallView.Hex(theme.AccentInk, Color.black);

            var background = gameObject.AddComponent<Image>();
            background.color = RevnixPaywallView.Hex(theme.Background, Color.black);

            var column = RevnixPaywallView.NewUI("Column", transform);
            RevnixPaywallView.Fill((RectTransform)column.transform);
            var layout = column.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(24, 24, 56, 24);
            layout.spacing = 12f;
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            _column = column.transform;

            ShowMain(null, false);
        }

        private async void ShowMain(string notice, bool fresh)
        {
            var screen = ++_screen;
            Clear();
            AddText("Loading", 17, false, _textSecondary);
            AddButton("Close", _options.OnClose, true);
            var active = new List<Entitlement>();
            var failed = false;
            try
            {
                var snapshot = fresh
                    ? await _options.Client.WaitForEntitlements(_cursor + 1)
                    : await _options.Client.Entitlements();
                _cursor = snapshot.Cursor;
                active = snapshot.Entitlements.FindAll(e => e.IsActive);
            }
            catch (Exception)
            {
                failed = true;
            }
            if (this == null || screen != _screen) return;

            Clear();
            AddText("Your subscription", 24, true, _textPrimary);
            if (failed)
            {
                AddText("Could not load your subscription. Try again later.", 17, false, _textSecondary);
                AddButton("Close", _options.OnClose, true);
                return;
            }
            if (active.Count == 0) AddText("You have no active subscription.", 17, false, _textSecondary);
            foreach (var entitlement in active)
            {
                AddText(entitlement.EntitlementId, 17, true, _textPrimary);
                AddText(ActiveLine(entitlement.ExpiresAt), 15, false, _textSecondary);
            }
            if (notice != null)
            {
                var line = AddText(notice, 15, false, _textPrimary);
                StartCoroutine(HideLater(line.gameObject));
            }
            if (_options.OnRestore != null) AddButton("Restore purchases", Restore, false);
            if (active.Exists(e => e.Sources.Exists(s => s.IsActive && s.Kind == "subscription")))
            {
                AddButton("Cancel subscription", StartCancel, false);
            }
            AddButton("Close", _options.OnClose, true);
        }

        private static string ActiveLine(long? expiresAt)
        {
            if (expiresAt == null) return "Active";
            var date = DateTimeOffset.FromUnixTimeMilliseconds(expiresAt.Value).LocalDateTime;
            return "Active until " + date.ToString("d", CultureInfo.CurrentCulture);
        }

        private async void Restore()
        {
            if (_busy) return;
            _busy = true;
            var restored = 0;
            try
            {
                restored = await _options.OnRestore();
            }
            catch (Exception)
            {
            }
            _busy = false;
            if (this == null) return;
            ShowMain(restored > 0 ? "Purchases restored." : "Nothing to restore.", restored > 0);
        }

        private async void StartCancel()
        {
            if (_busy) return;
            _busy = true;
            var screen = ++_screen;
            _ = _options.Client.Track(CancelReason.EventName("started"));
            var reasons = await _options.Client.CancelReasons();
            _busy = false;
            if (this == null || screen != _screen) return;
            if (reasons.Count == 0)
            {
                RevnixSdk.ShowManageSubscriptions();
                _options.OnClose();
                return;
            }

            Clear();
            AddText("Why do you want to cancel?", 24, true, _textPrimary);
            foreach (var reason in reasons)
            {
                var picked = reason;
                AddButton(reason.Label, () => PickReason(picked), false);
            }
            AddButton("Back", () => ShowMain(null, false), true);
        }

        private async void PickReason(CancelReason reason)
        {
            if (_busy) return;
            _busy = true;
            var screen = ++_screen;
            _ = _options.Client.Track(CancelReason.EventName("reason", reason.Id));
            PlacementResolution resolution = null;
            if (reason.PlacementKey != null && _options.OnPurchase != null && Application.platform != RuntimePlatform.Android)
            {
                try
                {
                    resolution = await _options.Client.ResolvePlacement(reason.PlacementKey);
                }
                catch (Exception)
                {
                }
            }
            _busy = false;
            if (this == null || screen != _screen) return;
            if (resolution?.Paywall?.Config == null)
            {
                Leave(reason);
                return;
            }

            List<RevnixPaywallPackage> packages;
            try
            {
                packages = _options.Packages?.Invoke(resolution) ?? new List<RevnixPaywallPackage>();
            }
            catch (Exception)
            {
                Leave(reason);
                return;
            }

            Clear();
            _offer = RevnixPaywallView.Create(transform, new RevnixPaywallOptions
            {
                Config = resolution.Paywall.Config,
                Packages = packages,
                OnPurchase = packageId => Buy(reason, packageId),
                OnClose = () =>
                {
                    if (!_busy) Leave(reason);
                },
                Client = _options.Client,
                PlacementKey = reason.PlacementKey,
                PaywallId = resolution.Paywall.PaywallId,
            });
        }

        private async void Buy(CancelReason reason, string packageId)
        {
            if (_busy || _offer == null) return;
            _busy = true;
            _offer.SetLoading(true);
            var bought = false;
            try
            {
                bought = await _options.OnPurchase(packageId);
            }
            catch (Exception)
            {
            }
            _busy = false;
            if (bought) _ = _options.Client.Track(CancelReason.EventName("saved", reason.Id));
            if (this == null || _offer == null) return;
            _offer.SetLoading(false);
            if (!bought) return;

            DismissOffer();
            ++_screen;
            Clear();
            AddText("Thanks for staying.", 24, true, _textPrimary);
            AddButton("Done", _options.OnClose, true);
        }

        private void Leave(CancelReason reason)
        {
            if (_left) return;
            _left = true;
            DismissOffer();
            _ = _options.Client.Track(CancelReason.EventName("left", reason.Id));
            RevnixSdk.ShowManageSubscriptions();
            _options.OnClose();
        }

        private void DismissOffer()
        {
            if (_offer != null) _offer.Dismiss();
            _offer = null;
        }

        private void Clear()
        {
            foreach (Transform child in _column) Destroy(child.gameObject);
        }

        private static IEnumerator HideLater(GameObject target)
        {
            yield return new WaitForSeconds(3f);
            if (target != null) target.SetActive(false);
        }

        private Text AddText(string content, int size, bool bold, Color color)
        {
            var go = RevnixPaywallView.NewUI("Text", _column);
            var text = go.AddComponent<Text>();
            if (_font != null) text.font = _font;
            text.text = content;
            text.fontSize = size;
            text.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            text.color = color;
            text.alignment = TextAnchor.MiddleLeft;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            text.supportRichText = false;
            return text;
        }

        private void AddButton(string label, Action onClick, bool primary)
        {
            var go = RevnixPaywallView.NewUI(label, _column);
            go.AddComponent<LayoutElement>().minHeight = MinTapHeight;
            var image = go.AddComponent<Image>();
            var sprite = RevnixPaywallSprites.Rounded(12);
            if (sprite != null)
            {
                image.sprite = sprite;
                image.type = Image.Type.Sliced;
            }
            image.color = primary ? _accent : _border;
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(() => onClick());

            var textGo = RevnixPaywallView.NewUI("Label", go.transform);
            RevnixPaywallView.Fill((RectTransform)textGo.transform);
            var text = textGo.AddComponent<Text>();
            if (_font != null) text.font = _font;
            text.text = label;
            text.fontSize = 17;
            text.fontStyle = FontStyle.Bold;
            text.color = primary ? _accentInk : _textPrimary;
            text.alignment = TextAnchor.MiddleCenter;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            text.supportRichText = false;
        }
    }
}
