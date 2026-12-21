// The paywall block model — a portable description of a designed paywall.
//
// A paywall built in the dashboard's block builder publishes a TREE of styled
// elements on `PaywallConfig.Blocks`, and that tree takes precedence over the
// classic `template` layouts. This file is the model, its parser, the tag
// resolver and the colour maths; the Unity UI renderer that draws it lives in
// Runtime/UI/RevnixPaywallBlockRenderer.cs.
//
// Mirrors revnix-app's src/lib/paywall-blocks/types.ts one-for-one. The two
// must stay in lockstep: the dashboard preview and this SDK renderer are two
// interpreters of the SAME document, and a field only one side knows is a
// design that ships looking different from the design that was approved.
//
// It lives in Core, which carries NO UnityEngine dependency, for the same
// reason the rest of Core does: it is ordinary C# that can be compiled and
// tested without the editor, and that is where the parsing bugs live.
//
// Parsing is deliberately TOTAL — nothing here throws. A shipped app cannot be
// patched from our side, so a document from a newer dashboard has to parse to
// "the parts this SDK understands": an unknown block type becomes
// PaywallBlockKind.Unknown and is skipped when drawing, leaving the rest of
// the screen intact.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Revnix
{
    /// <summary>
    /// A length the design may write either as a number of pixels or as a CSS
    /// string ("50%", "auto", "16/9").
    ///
    /// Kept as both so a percentage survives parsing instead of being dropped
    /// for not being a number — a rail sized at 78% of its parent is a real
    /// design, and silently discarding it would collapse the box.
    /// </summary>
    public struct BlockDimension
    {
        /// <summary>The value in px, when it is one.</summary>
        public double? Px;

        /// <summary>The raw string, when the design wrote one.</summary>
        public string Text;

        /// <summary>The value as a fraction of the parent, when a percentage.</summary>
        public double? Fraction
        {
            get
            {
                if (Text == null || !Text.EndsWith("%", StringComparison.Ordinal)) return null;
                var body = Text.Substring(0, Text.Length - 1);
                return double.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    ? n / 100
                    : (double?)null;
            }
        }

        public bool IsAuto => Text == "auto";

        /// <summary>An aspect ratio, from either a number or a "16/9" string.</summary>
        public double? Ratio
        {
            get
            {
                if (Px.HasValue) return Px.Value > 0 ? Px : null;
                if (Text == null) return null;
                var parts = Text.Split('/');
                if (parts.Length == 2
                    && double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                    && double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
                    && h != 0)
                {
                    return w / h;
                }
                return double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var single)
                    ? single
                    : (double?)null;
            }
        }

        internal static BlockDimension? From(Dictionary<string, object> map, string key)
        {
            if (map == null || !map.TryGetValue(key, out var v)) return null;
            if (v is long l) return new BlockDimension { Px = l };
            if (v is double d) return new BlockDimension { Px = d };
            if (v is string s)
            {
                if (s.EndsWith("px", StringComparison.Ordinal)
                    && double.TryParse(s.Substring(0, s.Length - 2), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var px))
                {
                    return new BlockDimension { Px = px, Text = s };
                }
                return new BlockDimension { Text = s };
            }
            return null;
        }
    }

    /// <summary>
    /// Per-block visual style. Everything optional — a block draws sensibly
    /// with no style at all. Sizes are px; colors are any hex/rgb string, or a
    /// palette token (<c>@accent</c>, <c>@text</c>, <c>@bg</c>,
    /// <c>@accentInk</c>, optionally with an alpha percentage: <c>@text/12</c>).
    /// </summary>
    public sealed class BlockStyle
    {
        public string Fill;

        /// <summary>
        /// Sizing for a <c>Fill</c> that is an image or a REPEATING gradient —
        /// the CSS <c>background-size</c> value ("cover", "24px 24px"). The
        /// grid and hatch washes several designs use are a tiled gradient.
        /// </summary>
        public string FillSize;

        public string TextColor;

        /// <summary>0–100, like the dashboard's opacity inputs.</summary>
        public double? Opacity;

        public string BorderColor;
        public double? BorderWidth;

        /// <summary>Per-side rules, as a CSS border shorthand ("1px solid @text/12").</summary>
        public string BorderTop;
        public string BorderRight;
        public string BorderBottom;
        public string BorderLeft;

        public double? Radius;
        public double? Padding;
        public double? PaddingX;
        public double? PaddingY;
        public double? PaddingTop;
        public double? PaddingRight;
        public double? PaddingBottom;
        public double? PaddingLeft;
        public double? Margin;
        public BlockDimension? MarginTop;
        public BlockDimension? MarginRight;
        public BlockDimension? MarginBottom;
        public BlockDimension? MarginLeft;
        public double? FontSize;
        public double? FontWeight;

        /// <summary>A design font family name. Drawn only when the host project
        /// ships that font; otherwise the default face is used, so copy never
        /// vanishes.</summary>
        public string FontFamily;

        public string FontStyle;
        public string Align;

        /// <summary>In em, like CSS. Converted against the block's font size.</summary>
        public double? LetterSpacing;

        /// <summary>Unitless multiplier, like CSS.</summary>
        public double? LineHeight;

        public string TextTransform;
        public string Decoration;

        /// <summary>
        /// Line-breaking preference for headlines ("balance", "pretty").
        /// Carried so the field survives a round trip; UGUI has no balanced-
        /// wrap strategy, so it does not change layout here.
        /// </summary>
        public string TextWrap;

        public bool? Nowrap;

        /// <summary>Gap between a container's children.</summary>
        public double? Gap;

        public BlockDimension? Height;
        public double? MinHeight;
        public BlockDimension? Width;
        public BlockDimension? MaxWidth;

        /// <summary>Width-to-height ratio; "16/9" strings are parsed.</summary>
        public BlockDimension? AspectRatio;

        /// <summary>flex-grow inside a row/column container.</summary>
        public double? Flex;

        /// <summary>flex-shrink; 0 stops a row item from being squashed.</summary>
        public double? Shrink;

        /// <summary>flex-basis in px.</summary>
        public double? Basis;

        public bool? Wrap;
        public string Justify;
        public string Items;
        public string SelfAlign;
        public string Shadow;
        public double? Blur;

        /// <summary>
        /// Raw CSS filter — the designs use it for soft glows. Carried and
        /// reported; UGUI has no per-element filter stack.
        /// </summary>
        public string Filter;

        /// <summary>
        /// Raw CSS clip-path — starbursts and ticket notches. Carried and
        /// reported; clipping an arbitrary polygon needs a mask mesh, which
        /// UGUI cannot do without a second graphic per block.
        /// </summary>
        public string ClipPath;

        public double? Rotate;

        /// <summary>
        /// CSS <c>translate</c> ("-50% 0") — the designs centre pinned badges
        /// with left:50% + translateX(-50%). Resolved against the block's OWN
        /// size, so a percentage means what CSS means by it.
        /// </summary>
        public string Translate;

        /// <summary>Placement inside a `stack` container. `inset` fills the
        /// stack; the individual offsets pin an edge. Ignored elsewhere.</summary>
        public bool? Inset;

        public BlockDimension? Top;
        public BlockDimension? Right;
        public BlockDimension? Bottom;
        public BlockDimension? Left;
        public double? ZIndex;
        public string Overflow;

        /// <summary>
        /// Merges another style over this one, field by field — how a plan
        /// card's <c>selectedStyle</c> is applied on top of its base style.
        /// </summary>
        public BlockStyle Merging(BlockStyle other)
        {
            if (other == null) return this;
            return new BlockStyle
            {
                Fill = other.Fill ?? Fill,
                FillSize = other.FillSize ?? FillSize,
                TextColor = other.TextColor ?? TextColor,
                Opacity = other.Opacity ?? Opacity,
                BorderColor = other.BorderColor ?? BorderColor,
                BorderWidth = other.BorderWidth ?? BorderWidth,
                BorderTop = other.BorderTop ?? BorderTop,
                BorderRight = other.BorderRight ?? BorderRight,
                BorderBottom = other.BorderBottom ?? BorderBottom,
                BorderLeft = other.BorderLeft ?? BorderLeft,
                Radius = other.Radius ?? Radius,
                Padding = other.Padding ?? Padding,
                PaddingX = other.PaddingX ?? PaddingX,
                PaddingY = other.PaddingY ?? PaddingY,
                PaddingTop = other.PaddingTop ?? PaddingTop,
                PaddingRight = other.PaddingRight ?? PaddingRight,
                PaddingBottom = other.PaddingBottom ?? PaddingBottom,
                PaddingLeft = other.PaddingLeft ?? PaddingLeft,
                Margin = other.Margin ?? Margin,
                MarginTop = other.MarginTop ?? MarginTop,
                MarginRight = other.MarginRight ?? MarginRight,
                MarginBottom = other.MarginBottom ?? MarginBottom,
                MarginLeft = other.MarginLeft ?? MarginLeft,
                FontSize = other.FontSize ?? FontSize,
                FontWeight = other.FontWeight ?? FontWeight,
                FontFamily = other.FontFamily ?? FontFamily,
                FontStyle = other.FontStyle ?? FontStyle,
                Align = other.Align ?? Align,
                LetterSpacing = other.LetterSpacing ?? LetterSpacing,
                LineHeight = other.LineHeight ?? LineHeight,
                TextTransform = other.TextTransform ?? TextTransform,
                Decoration = other.Decoration ?? Decoration,
                TextWrap = other.TextWrap ?? TextWrap,
                Nowrap = other.Nowrap ?? Nowrap,
                Gap = other.Gap ?? Gap,
                Height = other.Height ?? Height,
                MinHeight = other.MinHeight ?? MinHeight,
                Width = other.Width ?? Width,
                MaxWidth = other.MaxWidth ?? MaxWidth,
                AspectRatio = other.AspectRatio ?? AspectRatio,
                Flex = other.Flex ?? Flex,
                Shrink = other.Shrink ?? Shrink,
                Basis = other.Basis ?? Basis,
                Wrap = other.Wrap ?? Wrap,
                Justify = other.Justify ?? Justify,
                Items = other.Items ?? Items,
                SelfAlign = other.SelfAlign ?? SelfAlign,
                Shadow = other.Shadow ?? Shadow,
                Blur = other.Blur ?? Blur,
                Filter = other.Filter ?? Filter,
                ClipPath = other.ClipPath ?? ClipPath,
                Rotate = other.Rotate ?? Rotate,
                Translate = other.Translate ?? Translate,
                Inset = other.Inset ?? Inset,
                Top = other.Top ?? Top,
                Right = other.Right ?? Right,
                Bottom = other.Bottom ?? Bottom,
                Left = other.Left ?? Left,
                ZIndex = other.ZIndex ?? ZIndex,
                Overflow = other.Overflow ?? Overflow,
            };
        }

        /// <summary>
        /// Reads a style object. Every field is read independently and only
        /// when its type matches — RevnixJson's accessors answer with the
        /// fallback rather than throwing — which is what lets a design authored
        /// against a newer dashboard draw here minus the one effect this SDK
        /// does not know, rather than failing.
        /// </summary>
        public static BlockStyle FromJson(Dictionary<string, object> map)
        {
            if (map == null) return null;
            return new BlockStyle
            {
                Fill = RevnixJson.GetString(map, "fill"),
                FillSize = RevnixJson.GetString(map, "fillSize"),
                TextColor = RevnixJson.GetString(map, "textColor"),
                Opacity = RevnixJson.GetNullableDouble(map, "opacity"),
                BorderColor = RevnixJson.GetString(map, "borderColor"),
                BorderWidth = RevnixJson.GetNullableDouble(map, "borderWidth"),
                BorderTop = RevnixJson.GetString(map, "borderTop"),
                BorderRight = RevnixJson.GetString(map, "borderRight"),
                BorderBottom = RevnixJson.GetString(map, "borderBottom"),
                BorderLeft = RevnixJson.GetString(map, "borderLeft"),
                Radius = RevnixJson.GetNullableDouble(map, "radius"),
                Padding = RevnixJson.GetNullableDouble(map, "padding"),
                PaddingX = RevnixJson.GetNullableDouble(map, "paddingX"),
                PaddingY = RevnixJson.GetNullableDouble(map, "paddingY"),
                PaddingTop = RevnixJson.GetNullableDouble(map, "paddingTop"),
                PaddingRight = RevnixJson.GetNullableDouble(map, "paddingRight"),
                PaddingBottom = RevnixJson.GetNullableDouble(map, "paddingBottom"),
                PaddingLeft = RevnixJson.GetNullableDouble(map, "paddingLeft"),
                Margin = RevnixJson.GetNullableDouble(map, "margin"),
                MarginTop = BlockDimension.From(map, "marginTop"),
                MarginRight = BlockDimension.From(map, "marginRight"),
                MarginBottom = BlockDimension.From(map, "marginBottom"),
                MarginLeft = BlockDimension.From(map, "marginLeft"),
                FontSize = RevnixJson.GetNullableDouble(map, "fontSize"),
                FontWeight = RevnixJson.GetNullableDouble(map, "fontWeight"),
                FontFamily = RevnixJson.GetString(map, "fontFamily"),
                FontStyle = RevnixJson.GetString(map, "fontStyle"),
                Align = RevnixJson.GetString(map, "align"),
                LetterSpacing = RevnixJson.GetNullableDouble(map, "letterSpacing"),
                LineHeight = RevnixJson.GetNullableDouble(map, "lineHeight"),
                TextTransform = RevnixJson.GetString(map, "textTransform"),
                Decoration = RevnixJson.GetString(map, "decoration"),
                TextWrap = RevnixJson.GetString(map, "textWrap"),
                Nowrap = RevnixJson.GetNullableBool(map, "nowrap"),
                Gap = RevnixJson.GetNullableDouble(map, "gap"),
                Height = BlockDimension.From(map, "height"),
                MinHeight = RevnixJson.GetNullableDouble(map, "minHeight"),
                Width = BlockDimension.From(map, "width"),
                MaxWidth = BlockDimension.From(map, "maxWidth"),
                AspectRatio = BlockDimension.From(map, "aspectRatio"),
                Flex = RevnixJson.GetNullableDouble(map, "flex"),
                Shrink = RevnixJson.GetNullableDouble(map, "shrink"),
                Basis = RevnixJson.GetNullableDouble(map, "basis"),
                Wrap = RevnixJson.GetNullableBool(map, "wrap"),
                Justify = RevnixJson.GetString(map, "justify"),
                Items = RevnixJson.GetString(map, "items"),
                SelfAlign = RevnixJson.GetString(map, "selfAlign"),
                Shadow = RevnixJson.GetString(map, "shadow"),
                Blur = RevnixJson.GetNullableDouble(map, "blur"),
                Filter = RevnixJson.GetString(map, "filter"),
                ClipPath = RevnixJson.GetString(map, "clipPath"),
                Rotate = RevnixJson.GetNullableDouble(map, "rotate"),
                Translate = RevnixJson.GetString(map, "translate"),
                Inset = RevnixJson.GetNullableBool(map, "inset"),
                Top = BlockDimension.From(map, "top"),
                Right = BlockDimension.From(map, "right"),
                Bottom = BlockDimension.From(map, "bottom"),
                Left = BlockDimension.From(map, "left"),
                ZIndex = RevnixJson.GetNullableDouble(map, "zIndex"),
                Overflow = RevnixJson.GetString(map, "overflow"),
            };
        }
    }

    /// <summary>Which kind of node a <see cref="PaywallBlock"/> is.</summary>
    public enum PaywallBlockKind
    {
        /// <summary>A block type this SDK does not know. Skipped when drawing.</summary>
        Unknown = 0,
        Text,
        Image,
        List,
        Products,
        Button,
        Links,
        Line,
        Spacer,
        Card,
        Timer,
        Video,
        Toggle,
    }

    /// <summary>
    /// What tapping a block does. <see cref="BlockAction.None"/> means the
    /// block is decoration.
    ///
    /// A FIELD on the existing block types rather than a new block type: an
    /// SDK older than this one drops the field and still draws the element
    /// exactly as it does today, so a design carrying a close chip degrades to
    /// inert. A new block type would have landed as
    /// <see cref="PaywallBlockKind.Unknown"/> and vanished from the screen
    /// instead — worse than the bug this fixes.
    /// </summary>
    public enum BlockAction
    {
        /// <summary>Decoration, or an action this SDK does not know.</summary>
        None = 0,

        /// <summary>Tapping the block dismisses the paywall.</summary>
        Close,

        /// <summary>Tapping the block shows the following screen.</summary>
        Next,

        /// <summary>Tapping the block shows the previous screen.</summary>
        Back,
    }

    /// <summary>One entry of a list block.</summary>
    public sealed class BlockListItem
    {
        public string Icon;
        public string Title;
        public string Description;
    }

    /// <summary>
    /// One node of the tree.
    ///
    /// A single type with a <see cref="Kind"/> discriminator rather than a
    /// class hierarchy: the renderer switches on the kind, and a block type
    /// introduced after this SDK shipped lands as
    /// <see cref="PaywallBlockKind.Unknown"/> and is skipped — the screen
    /// loses that one element rather than failing to draw.
    /// </summary>
    public sealed class PaywallBlock
    {
        public PaywallBlockKind Kind = PaywallBlockKind.Unknown;
        public string Id = "";
        public BlockStyle Style;

        /// <summary>
        /// Merged over <see cref="Style"/>, field by field, while the block is
        /// in SELECTED context (render contract v2, REV-262). Valid on every
        /// block kind: a plan card's ring, dot and caption change with the
        /// card, not just the card itself. Ignored outside any package card.
        /// See <see cref="RevnixPaywallSelection"/>.
        /// </summary>
        public BlockStyle SelectedStyle;

        /// <summary>
        /// "selected" draws the block only in selected context, "unselected"
        /// only outside it; null draws it always. Ignored outside any package
        /// card — a root-level block is never hidden. An unknown value parses
        /// to null, so a document from a newer dashboard keeps its elements.
        /// </summary>
        public string Visibility;

        /// <summary>What tapping this block does — text, image and button
        /// blocks only; every other kind ignores it. See
        /// <see cref="BlockAction"/>.</summary>
        public BlockAction Action = BlockAction.None;

        /// <summary>Where a <see cref="BlockAction.Next"/> tap goes: an
        /// <c>int</c> index into <see cref="PaywallBlockDoc.Screens"/>, the
        /// string <c>"paywall"</c>, or null for the next screen in order. JSON
        /// key <c>goto</c>.</summary>
        public object GoTo;

        // text / button
        public string Text;
        public string Label;

        // image
        public string Url;
        public string Shape;
        public string Fit;
        public string Placeholder;
        public string Poster;

        public string EndsAt;
        public long? Duration;
        public string Format;
        public string ExpiredText;

        public int? OnPackageIndex;
        public int? OffPackageIndex;

        // list
        public List<BlockListItem> Items;
        public string IconColor;

        // products
        public string Direction;
        public string TitleTpl;
        public string PriceTpl;
        public string HighlightSub;
        public string BadgeText;
        public BlockStyle CardStyle;
        public BlockStyle HighlightStyle;

        // links
        public bool? ShowRestore;
        public bool? ShowTerms;
        public bool? ShowPrivacy;
        public string TermsUrl;
        public string PrivacyUrl;

        // spacer
        public bool? Flex;

        // card
        public string Layout;

        /// <summary>Renders this container once per package ("packages").</summary>
        public string Repeat;

        /// <summary>"This card describes package N of the offering". A card
        /// whose index the offering does not reach is hidden.</summary>
        public int? PackageIndex;

        /// <summary>grid only; defaults to 2.</summary>
        public int? Columns;

        /// <summary>grid only — a CSS track list ("1fr 60px 66px").</summary>
        public string GridColumns;

        /// <summary>carousel only — seconds between automatic page turns.</summary>
        public double? AutoAdvance;

        public List<PaywallBlock> Children;

        /// <summary>
        /// A field-for-field copy. REV-271 localizes into copies rather than
        /// editing in place: a parsed document can be rendered more than once,
        /// and overwriting its strings would make the first language drawn
        /// permanent for the life of the document.
        /// </summary>
        public PaywallBlock ShallowCopy()
        {
            return (PaywallBlock)MemberwiseClone();
        }

        /// <summary>
        /// This block drawn with another style — how the renderer hands a
        /// block its effective (selected-context) style without mutating the
        /// document, which is redrawn on every selection change. A shallow
        /// copy: the children list is shared, which is fine because nothing
        /// writes to it.
        /// </summary>
        public PaywallBlock WithStyle(BlockStyle style)
        {
            if (ReferenceEquals(style, Style)) return this;
            var copy = (PaywallBlock)MemberwiseClone();
            copy.Style = style;
            return copy;
        }
    }

    /// <summary>
    /// The published document: screen palette plus the block tree.
    ///
    /// Build one with <see cref="Parse"/>, which never throws: a null result
    /// means "this is not a designed paywall", and the caller falls back to the
    /// classic layouts.
    /// </summary>
    public sealed class PaywallBlockDoc
    {
        /// <summary>The device screen `canvas` designs are authored against.</summary>
        public const float CanvasWidth = 393f;
        public const float CanvasHeight = 852f;

        public int Version = 1;

        /// <summary>"canvas" designs are authored against a fixed device screen
        /// and scale as a whole; "flow" designs lay out in a scrolling
        /// column.</summary>
        public string Layout;

        /// <summary>
        /// The ground paint — a colour or a CSS gradient string. Kept flat
        /// because it is what `@bg` resolves against and what every unedited
        /// paywall has.
        /// </summary>
        public string Background = "#000000";

        /// <summary>
        /// The background exactly as published, so the photo and scrim layers
        /// can be resolved. Null for a document whose background is a plain
        /// string.
        /// </summary>
        public object BackgroundSpec;
        public string TextColor = "#FFFFFF";
        public string Accent = "#6478ff";
        public string AccentInk = "#FFFFFF";
        public string FontFamily;
        public List<PaywallBlock> Blocks = new List<PaywallBlock>();

        /// <summary>Intro screens shown in order before <see cref="Blocks"/>,
        /// which is always the last screen. Empty for a single-screen
        /// paywall.</summary>
        public List<List<PaywallBlock>> Screens = new List<List<PaywallBlock>>();

        /// <summary>
        /// REV-271: the design's translations. Empty for a paywall published
        /// in one language, which is every paywall written before this shipped
        /// — <see cref="RevnixLocale.Localize"/> is then a no-op and the tree
        /// renders exactly as authored.
        /// </summary>
        public PaywallLocalization Localization = new PaywallLocalization();

        /// <summary>Field-for-field copy; see
        /// <see cref="PaywallBlock.ShallowCopy"/> for why localization needs
        /// one.</summary>
        public PaywallBlockDoc ShallowCopy()
        {
            return (PaywallBlockDoc)MemberwiseClone();
        }

        /// <summary>The screen a <see cref="BlockAction.Next"/> or
        /// <see cref="BlockAction.Back"/> tap on intro screen
        /// <paramref name="index"/> leads to, where the count of
        /// <see cref="Screens"/> is the paywall. Null when the tap goes
        /// nowhere. <paramref name="history"/> holds the screens visited
        /// before this one, newest last.</summary>
        public int? StepScreen(int index, BlockAction action, object goTo, IReadOnlyList<int> history)
        {
            var count = Screens.Count;
            if (index >= count) return null;
            switch (action)
            {
                case BlockAction.Next:
                    if ((goTo as string) == "paywall") return count;
                    if (goTo is int n && n >= 0 && n < count) return n;
                    return index + 1;
                case BlockAction.Back:
                    if (history != null && history.Count > 0) return history[history.Count - 1];
                    return index > 0 ? index - 1 : (int?)null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Turns the raw <c>config.blocks</c> into a document, or null when it
        /// is not one. Never throws — a malformed tree costs the DESIGN, and
        /// the caller still shows the classic paywall the customer can buy
        /// from.
        /// </summary>
        public static PaywallBlockDoc Parse(object value)
        {
            if (!(value is Dictionary<string, object> map)) return null;
            if (!map.TryGetValue("blocks", out var rawBlocks) || !(rawBlocks is List<object> list)) return null;
            if (list.Count == 0) return null;

            var doc = new PaywallBlockDoc
            {
                Version = (int)RevnixJson.GetLong(map, "version", 1),
                Layout = RevnixJson.GetString(map, "layout"),
                TextColor = RevnixJson.GetString(map, "textColor", "#FFFFFF"),
                Accent = RevnixJson.GetString(map, "accent", "#6478ff"),
                AccentInk = RevnixJson.GetString(map, "accentInk", "#FFFFFF"),
                FontFamily = RevnixJson.GetString(map, "fontFamily"),
                Localization = PaywallLocalization.Parse(map),
            };
            // `background` is a plain string in the original form and an object
            // in the layered one. The object's ground field is `color` —
            // `ground` is the name of the RESOLVED layer, and reading that off
            // the wire is what used to paint every edited paywall black.
            map.TryGetValue("background", out var backgroundSpec);
            doc.BackgroundSpec = backgroundSpec;
            doc.Background = RevnixBackground.Ground(backgroundSpec) ?? "#000000";
            foreach (var item in list) doc.Blocks.Add(ParseBlock(item));
            foreach (var raw in RevnixJson.GetList(map, "screens"))
            {
                if (!(raw is List<object> entries) || entries.Count == 0) continue;
                var screen = new List<PaywallBlock>();
                foreach (var item in entries) screen.Add(ParseBlock(item));
                doc.Screens.Add(screen);
            }
            return doc;
        }

        private static PaywallBlock ParseBlock(object value)
        {
            if (!(value is Dictionary<string, object> map)) return new PaywallBlock();
            // Selection fields are read for EVERY kind (render contract v2):
            // a caption or a ring inside a plan card carries them as readily
            // as the card does.
            var visibility = RevnixJson.GetString(map, "visibility");
            var block = new PaywallBlock
            {
                Id = RevnixJson.GetString(map, "id", ""),
                Style = BlockStyle.FromJson(RevnixJson.GetObject(map, "style")),
                SelectedStyle = BlockStyle.FromJson(RevnixJson.GetObject(map, "selectedStyle")),
                Visibility = visibility == RevnixPaywallSelection.VisibilitySelected
                    || visibility == RevnixPaywallSelection.VisibilityUnselected
                    ? visibility
                    : null,
                Action = ParseAction(RevnixJson.GetString(map, "action")),
                GoTo = ParseGoTo(map),
            };
            switch (RevnixJson.GetString(map, "type"))
            {
                case "text":
                    block.Kind = PaywallBlockKind.Text;
                    block.Text = RevnixJson.GetString(map, "text", "");
                    break;
                case "image":
                    block.Kind = PaywallBlockKind.Image;
                    block.Url = RevnixJson.GetString(map, "url");
                    block.Shape = RevnixJson.GetString(map, "shape");
                    block.Fit = RevnixJson.GetString(map, "fit");
                    block.Placeholder = RevnixJson.GetString(map, "placeholder");
                    break;
                case "list":
                    block.Kind = PaywallBlockKind.List;
                    block.Items = new List<BlockListItem>();
                    foreach (var item in RevnixJson.GetList(map, "items"))
                    {
                        if (!(item is Dictionary<string, object> row)) continue;
                        block.Items.Add(new BlockListItem
                        {
                            Icon = RevnixJson.GetString(row, "icon"),
                            Title = RevnixJson.GetString(row, "title", ""),
                            Description = RevnixJson.GetString(row, "description"),
                        });
                    }
                    block.IconColor = RevnixJson.GetString(map, "iconColor");
                    break;
                case "products":
                    block.Kind = PaywallBlockKind.Products;
                    block.Direction = RevnixJson.GetString(map, "direction");
                    block.TitleTpl = RevnixJson.GetString(map, "titleTpl");
                    block.PriceTpl = RevnixJson.GetString(map, "priceTpl");
                    block.HighlightSub = RevnixJson.GetString(map, "highlightSub");
                    block.BadgeText = RevnixJson.GetString(map, "badgeText");
                    block.CardStyle = BlockStyle.FromJson(RevnixJson.GetObject(map, "cardStyle"));
                    block.HighlightStyle = BlockStyle.FromJson(RevnixJson.GetObject(map, "highlightStyle"));
                    break;
                case "button":
                    block.Kind = PaywallBlockKind.Button;
                    block.Label = RevnixJson.GetString(map, "label", "");
                    break;
                case "links":
                    block.Kind = PaywallBlockKind.Links;
                    block.ShowRestore = RevnixJson.GetNullableBool(map, "showRestore");
                    block.ShowTerms = RevnixJson.GetNullableBool(map, "showTerms");
                    block.ShowPrivacy = RevnixJson.GetNullableBool(map, "showPrivacy");
                    block.TermsUrl = RevnixJson.GetString(map, "termsUrl");
                    block.PrivacyUrl = RevnixJson.GetString(map, "privacyUrl");
                    break;
                case "line":
                    block.Kind = PaywallBlockKind.Line;
                    break;
                case "spacer":
                    block.Kind = PaywallBlockKind.Spacer;
                    block.Flex = RevnixJson.GetNullableBool(map, "flex");
                    break;
                case "card":
                    block.Kind = PaywallBlockKind.Card;
                    block.Layout = RevnixJson.GetString(map, "layout");
                    block.Repeat = RevnixJson.GetString(map, "repeat");
                    var index = RevnixJson.GetNullableLong(map, "packageIndex");
                    block.PackageIndex = index.HasValue ? (int)index.Value : (int?)null;
                    var columns = RevnixJson.GetNullableLong(map, "columns");
                    block.Columns = columns.HasValue ? (int)columns.Value : (int?)null;
                    block.GridColumns = RevnixJson.GetString(map, "gridColumns");
                    block.AutoAdvance = RevnixJson.GetNullableDouble(map, "autoAdvance");
                    block.Children = new List<PaywallBlock>();
                    foreach (var child in RevnixJson.GetList(map, "children")) block.Children.Add(ParseBlock(child));
                    break;
                case "timer":
                    block.Kind = PaywallBlockKind.Timer;
                    block.EndsAt = RevnixJson.GetString(map, "endsAt");
                    block.Duration = RevnixJson.GetNullableLong(map, "duration");
                    block.Format = RevnixJson.GetString(map, "format");
                    block.ExpiredText = RevnixJson.GetString(map, "expiredText");
                    break;
                case "video":
                    block.Kind = PaywallBlockKind.Video;
                    block.Url = RevnixJson.GetString(map, "url");
                    block.Poster = RevnixJson.GetString(map, "poster");
                    block.Fit = RevnixJson.GetString(map, "fit");
                    break;
                case "toggle":
                    block.Kind = PaywallBlockKind.Toggle;
                    block.Label = RevnixJson.GetString(map, "label", "");
                    var on = RevnixJson.GetNullableLong(map, "onPackageIndex");
                    block.OnPackageIndex = on.HasValue ? (int)on.Value : (int?)null;
                    var off = RevnixJson.GetNullableLong(map, "offPackageIndex");
                    block.OffPackageIndex = off.HasValue ? (int)off.Value : (int?)null;
                    break;
                default:
                    // A block type from a newer dashboard. Skipped when drawing.
                    block.Kind = PaywallBlockKind.Unknown;
                    break;
            }
            return block;
        }

        private static object ParseGoTo(Dictionary<string, object> map)
        {
            map.TryGetValue("goto", out var goTo);
            if ((goTo as string) == "paywall") return "paywall";
            if (goTo is long n && n >= 0 && n <= int.MaxValue) return (int)n;
            return null;
        }

        private static BlockAction ParseAction(string action)
        {
            switch (action)
            {
                case "close": return BlockAction.Close;
                case "next": return BlockAction.Next;
                case "back": return BlockAction.Back;
                default: return BlockAction.None;
            }
        }
    }

    /// <summary>The countdown a <see cref="PaywallBlockKind.Timer"/> block draws.</summary>
    public static class RevnixPaywallTimer
    {
        public const string DefaultFormat = "{hh}:{mm}:{ss}";

        /// <summary>
        /// Whole seconds left, never negative. A <c>duration</c> counts from
        /// <paramref name="displayedAt"/>, the moment the paywall was first
        /// shown; an <c>endsAt</c> that does not parse is already expired.
        /// </summary>
        public static long Remaining(PaywallBlock block, DateTime displayedAt, DateTime now)
        {
            DateTime deadline;
            if (block.Duration.HasValue)
            {
                deadline = displayedAt.ToUniversalTime().AddSeconds(block.Duration.Value);
            }
            else if (DateTimeOffset.TryParse(block.EndsAt, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var endsAt))
            {
                deadline = endsAt.UtcDateTime;
            }
            else
            {
                return 0;
            }
            return Math.Max(0, (long)Math.Floor((deadline - now.ToUniversalTime()).TotalSeconds));
        }

        /// <summary>Fills <c>{d}</c>, <c>{hh}</c>, <c>{mm}</c> and <c>{ss}</c>.</summary>
        public static string Format(string format, long remaining)
        {
            var text = format ?? DefaultFormat;
            var afterDays = text.Contains("{d}") ? remaining % 86400 : remaining;
            var afterHours = text.Contains("{hh}") ? afterDays % 3600 : afterDays;
            var afterMinutes = text.Contains("{mm}") ? afterHours % 60 : afterHours;
            return text
                .Replace("{d}", (remaining / 86400).ToString(CultureInfo.InvariantCulture))
                .Replace("{hh}", (afterDays / 3600).ToString("00", CultureInfo.InvariantCulture))
                .Replace("{mm}", (afterHours / 60).ToString("00", CultureInfo.InvariantCulture))
                .Replace("{ss}", afterMinutes.ToString("00", CultureInfo.InvariantCulture));
        }

        /// <summary>What the block shows with <paramref name="remaining"/>
        /// seconds left; null when it has expired and names no
        /// <c>expiredText</c>, and is not drawn.</summary>
        public static string Text(PaywallBlock block, long remaining)
            => remaining > 0 ? Format(block.Format, remaining) : block.ExpiredText;
    }

    /// <summary>
    /// One purchasable row, as the block renderer needs it.
    ///
    /// The money fields are optional: without them the price tags stay visible
    /// rather than resolving to a number the store would not charge.
    /// </summary>
    public sealed class BlockPackage
    {
        public string PackageId;
        public string Title;
        public string PriceLabel;

        /// <summary>Renewal cycle from the product ("annual", "monthly", …).</summary>
        public string Period;

        public long? AmountMinor;
        public string Currency;
    }

    /// <summary>
    /// Tag variables — the vocabulary a designed paywall's copy uses to talk
    /// about the packages attached to it.
    /// </summary>
    /// <summary>Close-affordance rules shared by the whole tree.</summary>
    public static class RevnixPaywallClose
    {
        /// <summary>
        /// Does this tree author a dismiss affordance that is CERTAIN to render?
        ///
        /// The renderer draws its own close button only when this is false, so
        /// a design published before close existed becomes dismissible without
        /// being re-authored, and a design that DOES author a close chip never
        /// shows two. The same predicate exists in every Revnix SDK — keep
        /// them identical.
        ///
        /// A block with <see cref="PaywallBlock.Visibility"/> set is skipped
        /// for the same reason a conditional container is: it draws only in
        /// one selection state, so a close authored on it MIGHT not appear,
        /// and counting it would suppress the fallback chip.
        /// </summary>
        public static bool HasCloseAction(List<PaywallBlock> blocks)
        {
            if (blocks == null) return false;
            foreach (var block in blocks)
            {
                if (block == null) continue;
                if (block.Visibility != null) continue;
                switch (block.Kind)
                {
                    case PaywallBlockKind.Text:
                    case PaywallBlockKind.Image:
                    case PaywallBlockKind.Button:
                        if (block.Action == BlockAction.Close) return true;
                        break;
                    case PaywallBlockKind.Card:
                        // Conditional containers are deliberately not searched:
                        // a `repeat` card renders once per package (none, when
                        // the offering is empty) and a `packageIndex` card is
                        // hidden when the offering does not reach that index, so
                        // a close authored inside one MIGHT not appear.
                        // Counting it would suppress the fallback and leave the
                        // customer with no way out — the exact bug this feature
                        // exists to fix.
                        if (block.Repeat == null && block.PackageIndex == null &&
                            block.Layout != "carousel" &&
                            HasCloseAction(block.Children)) return true;
                        break;
                }
            }
            return false;
        }
    }

    public static class RevnixPaywallTags
    {
        /// <summary>Renewal cycles, in months. Lifetime and one-time products
        /// have no cycle.</summary>
        private static readonly Dictionary<string, double> Months = new Dictionary<string, double>
        {
            { "weekly", 1 / 4.345 },
            { "monthly", 1 },
            { "two_months", 2 },
            { "three_months", 3 },
            { "six_months", 6 },
            { "annual", 12 },
        };

        private static readonly Dictionary<string, string> PeriodWord = new Dictionary<string, string>
        {
            { "weekly", "week" }, { "monthly", "month" }, { "two_months", "2 months" },
            { "three_months", "3 months" }, { "six_months", "6 months" },
            { "annual", "year" }, { "lifetime", "lifetime" },
        };

        private static readonly Dictionary<string, string> PeriodShort = new Dictionary<string, string>
        {
            { "weekly", "wk" }, { "monthly", "mo" }, { "two_months", "2mo" },
            { "three_months", "3mo" }, { "six_months", "6mo" },
            { "annual", "yr" }, { "lifetime", "once" },
        };

        /// <summary>Currencies whose smallest unit IS the major unit.</summary>
        private static readonly HashSet<string> ZeroDecimal = new HashSet<string>
        {
            "BIF", "CLP", "DJF", "GNF", "ISK", "JPY", "KMF", "KRW", "PYG",
            "RWF", "UGX", "UYI", "VND", "VUV", "XAF", "XOF", "XPF",
        };

        /// <summary>Currencies with three decimal places rather than two.</summary>
        private static readonly HashSet<string> ThreeDecimal = new HashSet<string>
        {
            "BHD", "IQD", "JOD", "KWD", "LYD", "OMR", "TND",
        };

        /// <summary>
        /// Minor units per major unit.
        ///
        /// Not every currency is a hundredth: JPY and KRW have no minor unit at
        /// all, so dividing by 100 would understate a price by 100×, and the
        /// Gulf currencies have three. The table is ISO 4217's exponent for the
        /// exceptions; everything else is the usual hundredth.
        /// </summary>
        public static double MinorUnits(string currency)
        {
            if (string.IsNullOrEmpty(currency)) return 100;
            var code = currency.ToUpperInvariant();
            if (ZeroDecimal.Contains(code)) return 1;
            if (ThreeDecimal.Contains(code)) return 1000;
            return 100;
        }

        private static double? PerMonthMinor(BlockPackage pkg)
        {
            if (pkg?.Period == null || !pkg.AmountMinor.HasValue) return null;
            if (!Months.TryGetValue(pkg.Period, out var months) || months <= 0) return null;
            return pkg.AmountMinor.Value / months;
        }

        /// <summary>
        /// Formats a computed amount the way the STORE formatted this package's
        /// own price.
        ///
        /// The store already localized <c>PriceLabel</c> — symbol, placement,
        /// separators and all — so the per-month figure is produced by
        /// substituting the number inside that label rather than reformatting
        /// from scratch. That keeps "¥1,000" next to "¥12,000" instead of
        /// pairing it with a differently built string.
        /// </summary>
        private static string Money(double amountMinor, string currency, string priceLabel)
        {
            var per = MinorUnits(currency);
            var major = amountMinor / per;
            var decimals = per == 1 ? 0 : (per == 1000 ? 3 : 2);
            // A whole amount reads better without its ".00".
            var digits = Math.Abs(amountMinor % per) < 1e-9 ? 0 : decimals;

            if (!string.IsNullOrEmpty(priceLabel))
            {
                var start = -1;
                var end = -1;
                for (var i = 0; i < priceLabel.Length; i++)
                {
                    var c = priceLabel[i];
                    var isNumeric = char.IsDigit(c) || ((c == '.' || c == ',' || c == ' ') && start >= 0);
                    if (isNumeric)
                    {
                        if (start < 0) start = i;
                        if (char.IsDigit(c)) end = i;
                    }
                    else if (start >= 0)
                    {
                        break;
                    }
                }
                if (start >= 0 && end >= start)
                {
                    var sample = priceLabel.Substring(start, end - start + 1);
                    var grouped = Group(major, digits, SeparatorIn(sample));
                    return priceLabel.Substring(0, start) + grouped + priceLabel.Substring(end + 1);
                }
            }
            return major.ToString("F" + digits, CultureInfo.InvariantCulture) + " " + currency;
        }

        /// <summary>The thousands separator the store used, so the substituted
        /// number groups the same way.</summary>
        private static string SeparatorIn(string sample)
        {
            var comma = sample.LastIndexOf(',');
            var dot = sample.LastIndexOf('.');
            if (comma >= 0 && comma < dot) return ",";
            if (dot >= 0 && dot < comma) return ".";
            if (comma >= 0) return ",";
            return sample.IndexOf(' ') >= 0 ? " " : ",";
        }

        private static string Group(double value, int digits, string separator)
        {
            var fixedText = value.ToString("F" + digits, CultureInfo.InvariantCulture);
            var dot = fixedText.IndexOf('.');
            var intPart = dot < 0 ? fixedText : fixedText.Substring(0, dot);
            var rest = dot < 0 ? "" : fixedText.Substring(dot);
            var builder = new StringBuilder();
            for (var i = 0; i < intPart.Length; i++)
            {
                if (i > 0 && (intPart.Length - i) % 3 == 0) builder.Append(separator);
                builder.Append(intPart[i]);
            }
            return builder + rest;
        }

        /// <summary>
        /// Fills a copy template from one package. <paramref name="all"/> is the
        /// rest of the offering, which <c>{save_percent}</c> needs to have
        /// something to compare against.
        ///
        /// A tag this cannot answer from real package data is left in place,
        /// VISIBLE. That is deliberate: a design that says <c>{price}</c> and
        /// renders a stale sample is worse than one that visibly did not
        /// resolve.
        /// </summary>
        public static string Resolve(string text, BlockPackage pkg, IList<BlockPackage> all = null)
        {
            if (text == null || pkg == null || text.IndexOf('{') < 0) return text;
            var builder = new StringBuilder();
            var i = 0;
            while (i < text.Length)
            {
                var open = text.IndexOf('{', i);
                if (open < 0)
                {
                    builder.Append(text, i, text.Length - i);
                    break;
                }
                var close = text.IndexOf('}', open);
                if (close < 0)
                {
                    // An unclosed brace is copy, not a tag — leave the rest.
                    builder.Append(text, i, text.Length - i);
                    break;
                }
                builder.Append(text, i, open - i);
                var name = text.Substring(open + 1, close - open - 1);
                builder.Append(ResolveOne(name, "{" + name + "}", pkg, all));
                i = close + 1;
            }
            return builder.ToString();
        }

        private static string ResolveOne(string name, string raw, BlockPackage pkg, IList<BlockPackage> all)
        {
            switch (name)
            {
                case "title":
                    return pkg.Title ?? raw;
                case "price":
                    return pkg.PriceLabel ?? raw;
                case "period":
                    return pkg.Period != null && PeriodWord.TryGetValue(pkg.Period, out var word) ? word : raw;
                case "period_short":
                    return pkg.Period != null && PeriodShort.TryGetValue(pkg.Period, out var abbr) ? abbr : raw;
                case "price_per_month":
                {
                    var per = PerMonthMinor(pkg);
                    if (!per.HasValue || string.IsNullOrEmpty(pkg.Currency)) return raw;
                    return Money(Math.Round(per.Value), pkg.Currency, pkg.PriceLabel);
                }
                case "save_percent":
                {
                    var mine = PerMonthMinor(pkg);
                    if (!mine.HasValue || mine.Value <= 0) return raw;
                    var dearest = 0.0;
                    if (all != null)
                    {
                        foreach (var other in all)
                        {
                            var value = PerMonthMinor(other);
                            if (value.HasValue && value.Value > dearest) dearest = value.Value;
                        }
                    }
                    if (dearest <= mine.Value) return raw;
                    return (int)Math.Round((1 - mine.Value / dearest) * 100) + "%";
                }
                default:
                    // Unknown tag: leave it visible rather than guess.
                    return raw;
            }
        }
    }

    /// <summary>
    /// Colour handling for block paywalls — palette tokens and CSS colour
    /// strings, resolved to plain RGBA components so Core stays free of
    /// UnityEngine types.
    /// </summary>
    public static class RevnixBlockColor
    {
        /// <summary>An RGBA colour, each channel 0–1.</summary>
        public struct Rgba
        {
            public float R;
            public float G;
            public float B;
            public float A;
        }

        /// <summary>
        /// Expands a palette token (<c>@accent</c>, <c>@text/12</c>) and parses
        /// the result. Returns null for anything it cannot parse — a gradient, a
        /// named colour — so the caller keeps its own default rather than
        /// painting a wrong one.
        /// </summary>
        public static Rgba? Resolve(string value, PaywallBlockDoc doc)
        {
            if (string.IsNullOrEmpty(value)) return null;
            var raw = value.Trim();
            if (raw.Length == 0) return null;
            var alpha = 1.0;
            if (raw[0] == '@')
            {
                var body = raw.Substring(1);
                var slash = body.IndexOf('/');
                var name = slash >= 0 ? body.Substring(0, slash) : body;
                if (slash >= 0
                    && double.TryParse(body.Substring(slash + 1), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var pct))
                {
                    alpha = Math.Max(0, Math.Min(100, pct)) / 100;
                }
                if (doc == null) return null;
                switch (name)
                {
                    case "accent": raw = doc.Accent; break;
                    case "accentInk": raw = doc.AccentInk; break;
                    // The ground's FLAT base colour, which is what the
                    // dashboard answers `@bg` with: it feeds the token into
                    // color-mix(), which cannot take a gradient, so it collapses
                    // a gradient ground to one colour first. Handing the raw
                    // gradient here instead made every `@bg` stop inside a
                    // gradient drop out — and a gradient left with one stop does
                    // not parse at all, so the whole fill was lost.
                    case "bg": raw = RevnixBackground.BaseColor(doc.Background); break;
                    case "text": raw = doc.TextColor; break;
                    default: return null;
                }
            }
            var parsed = ParseColor(raw);
            if (!parsed.HasValue) return null;
            if (alpha == 1.0) return parsed;
            var c = parsed.Value;
            c.A = (float)Math.Max(0, Math.Min(1, c.A * alpha));
            return c;
        }

        /// <summary>
        /// A field that can only ever be ONE colour — a border, text, an icon.
        /// <para>
        /// A gradient there has no native form (nor a CSS one: border-color
        /// takes no gradient, so the dashboard drops the declaration outright).
        /// Collapsing it to the colour it stands for keeps the stroke or the
        /// glyph visible, which is nearer the design's intent than losing it.
        /// </para>
        /// </summary>
        public static Rgba? ResolveFlat(string value, PaywallBlockDoc doc, Action<string> onDiagnostic = null)
        {
            if (string.IsNullOrEmpty(value)) return null;
            // Whitespace is "no value", not "a value we failed to read": the
            // fallback below answers an EMPTY string with the default ground,
            // which is black — the very outcome this whole path exists to stop.
            var raw = value.Trim();
            if (raw.Length == 0) return null;
            var resolved = Resolve(value, doc);
            if (resolved.HasValue) return resolved;
            var gradients = RevnixBackground.ParseGradients(raw, v => Resolve(v, doc).HasValue);
            var baseStop = GradientBaseColor(gradients, doc);
            if (baseStop.HasValue)
            {
                if (onDiagnostic != null)
                {
                    onDiagnostic("gradient flattened in a colour-only field: " + raw);
                }
                return baseStop;
            }
            if (onDiagnostic != null) onDiagnostic("unreadable colour " + raw);
            // A pattern paints nothing rather than a stripe colour spread over
            // the whole box.
            if (RevnixBackground.IsRepeatingPattern(raw)) return null;
            return Resolve(RevnixBackground.BaseColor(raw), doc);
        }

        /// <summary>
        /// The flat colour a parsed gradient stack stands in for: the first stop
        /// of the BOTTOM layer that is not fully transparent. It is what shows
        /// through a translucent stop, and what stays on screen if a layer fails
        /// to bake.
        /// </summary>
        public static Rgba? GradientBaseColor(List<RevnixGradient> gradients, PaywallBlockDoc doc)
        {
            if (gradients == null || gradients.Count == 0) return null;
            var stops = gradients[0].Stops;
            Rgba? first = null;
            foreach (var stop in stops)
            {
                var parsed = Resolve(stop.Color, doc);
                if (!parsed.HasValue) continue;
                if (!first.HasValue) first = parsed;
                if (parsed.Value.A > 0f) return parsed;
            }
            return first;
        }

        /// <summary>
        /// Parses "#rgb", "#rrggbb", "#rrggbbaa", "rgb()", "rgba()" and
        /// <c>transparent</c>.
        /// </summary>
        public static Rgba? ParseColor(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            var s = value.Trim();
            // `transparent` appears in the shipped designs' gradient stops.
            // Rejecting it dropped the stop, and a gradient left with one stop
            // does not parse at all.
            if (string.Equals(s, "transparent", StringComparison.OrdinalIgnoreCase))
            {
                return new Rgba { R = 0f, G = 0f, B = 0f, A = 0f };
            }
            if (s.Length > 0 && s[0] == '#')
            {
                var hex = s.Substring(1);
                if (hex.Length == 3 || hex.Length == 4)
                {
                    var expanded = new StringBuilder();
                    foreach (var c in hex) expanded.Append(c).Append(c);
                    hex = expanded.ToString();
                }
                if (hex.Length != 6 && hex.Length != 8) return null;
                if (!ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
                var hasAlpha = hex.Length == 8;
                return new Rgba
                {
                    R = (float)((v >> (hasAlpha ? 24 : 16)) & 0xFF) / 255f,
                    G = (float)((v >> (hasAlpha ? 16 : 8)) & 0xFF) / 255f,
                    B = (float)((v >> (hasAlpha ? 8 : 0)) & 0xFF) / 255f,
                    A = hasAlpha ? (float)(v & 0xFF) / 255f : 1f,
                };
            }
            if (!s.StartsWith("rgb", StringComparison.OrdinalIgnoreCase)) return null;
            var open = s.IndexOf('(');
            var close = s.IndexOf(')');
            if (open < 0 || close < 0 || close < open) return null;
            var parts = s.Substring(open + 1, close - open - 1)
                .Split(new[] { ',', '/', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return null;
            var numbers = new double[Math.Min(4, parts.Length)];
            for (var i = 0; i < numbers.Length; i++)
            {
                if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]))
                {
                    return null;
                }
            }
            return new Rgba
            {
                R = (float)(numbers[0] / 255),
                G = (float)(numbers[1] / 255),
                B = (float)(numbers[2] / 255),
                A = numbers.Length > 3 ? (float)numbers[3] : 1f,
            };
        }
    }
}
