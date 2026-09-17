using CommonPluginsShared;
using CommonPluginsShared.Extensions;
using Playnite.SDK;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace MetadataLocal.Models
{
    /// <summary>
    /// Epic metadata resolved for a single game, shaped for direct use by the metadata provider.
    /// </summary>
    public class EpicGameMetadata
    {
        /// <summary>Offer title as published on the store.</summary>
        public string Name { get; set; }

        /// <summary>Full description converted to Playnite-ready HTML.</summary>
        public string DescriptionHtml { get; set; }

        /// <summary>Names from tags bucketed as <c>genre</c>.</summary>
        public List<string> Genres { get; set; } = new List<string>();

        /// <summary>Names from tags bucketed as <c>feature</c> or <c>epicfeature</c>.</summary>
        public List<string> Features { get; set; } = new List<string>();

        /// <summary>Remaining community / editorial tag names.</summary>
        public List<string> Tags { get; set; } = new List<string>();

        /// <summary>Developer display name, when Epic publishes one.</summary>
        public List<string> Developers { get; set; } = new List<string>();

        /// <summary>Publisher display name, when Epic publishes one.</summary>
        public List<string> Publishers { get; set; } = new List<string>();

        /// <summary>Release date, falling back to the offer's effective date.</summary>
        public DateTime? ReleaseDate { get; set; }

        /// <summary>Portrait store art, used for the Playnite cover.</summary>
        public string CoverImageUrl { get; set; }

        /// <summary>Landscape screenshot used as the Playnite background.</summary>
        public string BackgroundImageUrl { get; set; }
    }

    /// <summary>
    /// Retrieves full Epic Games Store metadata (long description, tags, companies, release date
    /// and media) for a catalog namespace.
    /// <para>
    /// The shared <c>EpicApi.GetGameInfosAnonymous</c> helper only surfaces the short
    /// <c>description</c> field, and its GraphQL query does not request tags or the
    /// <c>*DisplayName</c> company fields, so this client issues its own catalog query.
    /// </para>
    /// </summary>
    public static class EpicMetadataClient
    {
        private static ILogger Logger => LogManager.GetLogger();

        private const string GraphQlEndpoint = "https://launcher.store.epicgames.com/graphql";
        private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) EpicGamesLauncher";

        private const string BaseGameCategory = "games/edition/base";
        private const string WideGameCategory = "games/edition/base|bundles/games|editors";

        private const string GroupGenre = "genre";
        private const string GroupFeature = "feature";
        private const string GroupEpicFeature = "epicfeature";
        private const string GroupPlatform = "platform";

        private const string ImageOfferImageTall = "OfferImageTall";
        private const string ImageOfferImageWide = "OfferImageWide";
        private const string ImageThumbnail = "Thumbnail";
        private const string ImageFeaturedMedia = "featuredMedia";
        private const string ImageGalleryImage = "GalleryImage";
        private const string ImageHeroCarouselVideo = "heroCarouselVideo";

        private const string CatalogOfferQuery = @"
query getCatalogOffer($Categories: String!, $Count: Int!, $Country: String!, $Locale: String!, $Namespace: String!, $SortBy: String!, $SortDir: String!) {
  Catalog {
    catalogOffers(namespace: $Namespace, locale: $Locale, params: {
      category: $Categories
      count: $Count
      country: $Country
      sortBy: $SortBy
      sortDir: $SortDir
    }) {
      elements {
        title
        id
        namespace
        description
        longDescription
        developer
        developerDisplayName
        publisherDisplayName
        effectiveDate
        releaseDate
        productSlug
        urlSlug
        offerType
        keyImages {
          type
          url
        }
        tags {
          id
          name
          groupName
        }
        categories {
          path
        }
        seller {
          id
          name
        }
      }
    }
  }
}";

        /// <summary>Epic wraps each long-description block in an HTML comment marker.</summary>
        private static readonly Regex EpicBlockMarker = new Regex("<!--.*?-->", RegexOptions.Singleline);

        /// <summary>Markdown image syntax, including an optional title.</summary>
        private static readonly Regex MarkdownImage = new Regex(
            "!\\[[^\\]]*\\]\\(([^)\\s]+)(?:\\s+\"[^\"]*\")?\\)",
            RegexOptions.IgnoreCase);

        private static readonly Regex RepeatedNewlines = new Regex("\n{3,}");

        private static readonly Regex VideoCover = new Regex("[?&]cover=([^&]+)", RegexOptions.IgnoreCase);

        /// <summary>
        /// Fetches and resolves Epic metadata for a catalog namespace.
        /// </summary>
        /// <param name="namespaceId">Epic catalog sandbox namespace (32 hex characters).</param>
        /// <param name="playniteLanguage">Playnite language code used for the store locale.</param>
        /// <returns>Resolved metadata, or null when the offer cannot be retrieved.</returns>
        public static EpicGameMetadata GetGame(string namespaceId, string playniteLanguage)
        {
            if (namespaceId.IsNullOrEmpty())
            {
                return null;
            }

            try
            {
                string locale = CodeLang.GetEpicLang(playniteLanguage);
                string country = CodeLang.GetCountryFromLast(playniteLanguage);
                Common.LogDebug(true, $"EpicMetadataClient.GetGame('{namespaceId}'): playniteLang='{playniteLanguage}', locale='{locale}', country='{country}'");

                string payload = QueryCatalogOffers(namespaceId, locale, country, BaseGameCategory);
                EpicGameMetadata metadata = ParseCatalog(payload);

                if (metadata == null)
                {
                    Common.LogDebug(true,
                        $"EpicMetadataClient: no '{BaseGameCategory}' offer for '{namespaceId}', widening category filter");
                    payload = QueryCatalogOffers(namespaceId, locale, country, WideGameCategory);
                    metadata = ParseCatalog(payload);
                }

                if (metadata == null)
                {
                    Logger.Warn($"EpicMetadataClient: no catalog offer for namespace '{namespaceId}'");
                    return null;
                }

                Common.LogDebug(true,
                    $"EpicMetadataClient.GetGame('{namespaceId}'): title='{metadata.Name}', " +
                    $"descriptionLength={metadata.DescriptionHtml?.Length ?? 0}, genres={metadata.Genres.Count}, " +
                    $"features={metadata.Features.Count}, tags={metadata.Tags.Count}, " +
                    $"developers={metadata.Developers.Count}, publishers={metadata.Publishers.Count}, " +
                    $"released={metadata.ReleaseDate?.ToString("yyyy-MM-dd") ?? "n/a"}, " +
                    $"cover={!metadata.CoverImageUrl.IsNullOrEmpty()}, background={!metadata.BackgroundImageUrl.IsNullOrEmpty()}");

                return metadata;
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"EpicMetadataClient failed for namespace '{namespaceId}'");
                return null;
            }
        }

        /// <summary>
        /// Maps a raw <c>catalogOffers</c> GraphQL payload to metadata, preferring the base-game
        /// offer when several editions are returned.
        /// </summary>
        /// <param name="payload">Raw GraphQL response body, or null.</param>
        /// <returns>Resolved metadata, or null when the payload holds no usable offer.</returns>
        public static EpicGameMetadata ParseCatalog(string payload)
        {
            if (payload.IsNullOrEmpty())
            {
                return null;
            }

            try
            {
                EpicCatalogResponse response = Serialization.FromJson<EpicCatalogResponse>(payload);
                List<EpicCatalogOffer> elements = response?.Data?.Catalog?.CatalogOffers?.Elements;
                if (!elements.HasItems())
                {
                    return null;
                }

                EpicCatalogOffer offer = elements.FirstOrDefault(x => IsBaseGame(x)) ?? elements[0];
                return BuildMetadata(offer);
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, "EpicMetadataClient failed to parse the catalog payload");
                return null;
            }
        }

        /// <summary>
        /// Converts Epic's Diesel markdown into HTML for Playnite.
        /// </summary>
        /// <param name="markdown">Raw <c>longDescription</c> (or short <c>description</c>) text.</param>
        /// <returns>HTML, or an empty string when there is nothing to render.</returns>
        public static string ConvertDescriptionToHtml(string markdown)
        {
            if (markdown.IsNullOrEmpty())
            {
                return string.Empty;
            }

            string text = markdown.Replace("\r\n", "\n").Replace("\r", "\n");

            // Epic delimits blocks with HTML comments (<!--textBlock-->, <!--title-->, <!--image-->).
            // Removing them leaves plain Markdown for the SDK converter, which renders headings and
            // paragraphs correctly. (Pre-converting newlines to <br> would swallow "# heading" lines.)
            text = EpicBlockMarker.Replace(text, string.Empty);
            text = RepeatedNewlines.Replace(text, "\n\n").Trim();

            if (text.IsNullOrEmpty())
            {
                return string.Empty;
            }

            string html = Markup.MarkdownToHtml(text);
            if (html.IsNullOrEmpty())
            {
                return string.Empty;
            }

            // The SDK converter does not emit <img> for markdown images; Playnite renders them
            // when present as plain image tags.
            return MarkdownImage.Replace(html, "<img src=\"$1\"/>");
        }

        #region Catalog query

        private static bool IsBaseGame(EpicCatalogOffer offer)
        {
            return offer?.OfferType != null && offer.OfferType.Equals("BASE_GAME", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Posts the catalog query and returns the raw response body for <see cref="ParseCatalog"/>.
        /// </summary>
        /// <param name="namespaceId">Epic catalog sandbox namespace.</param>
        /// <param name="locale">Epic store locale (for example <c>en-US</c>).</param>
        /// <param name="country">Two-letter store country.</param>
        /// <param name="category">Epic category filter.</param>
        /// <returns>Raw GraphQL body, or null when the request fails.</returns>
        private static string QueryCatalogOffers(string namespaceId, string locale, string country, string category)
        {
            try
            {
                EpicGraphQlRequest request = new EpicGraphQlRequest
                {
                    Query = CatalogOfferQuery,
                    Variables = new EpicCatalogOfferVariables
                    {
                        Categories = category,
                        Count = 20,
                        Country = country,
                        Locale = locale,
                        Namespace = namespaceId,
                        SortBy = "effectiveDate",
                        SortDir = "DESC"
                    }
                };

                string body = PostJson(GraphQlEndpoint, Serialization.ToJson(request));

                Common.LogDebug(true,
                    $"EpicMetadataClient: category='{category}', namespace='{namespaceId}', responseLength={body?.Length ?? 0}");

                return body;
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"EpicMetadataClient catalog query failed for '{namespaceId}' (category '{category}')");
                return null;
            }
        }

        private static string PostJson(string url, string payload)
        {
            using (HttpClient client = new HttpClient())
            {
                client.DefaultRequestHeaders.Clear();
                client.DefaultRequestHeaders.Add("User-Agent", UserAgent);

                using (StringContent content = new StringContent(payload, Encoding.UTF8, "application/json"))
                {
                    HttpResponseMessage response = client.PostAsync(url, content).GetAwaiter().GetResult();
                    string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                    if (!response.IsSuccessStatusCode)
                    {
                        Logger.Warn($"EpicMetadataClient: HTTP {(int)response.StatusCode} from {url}");
                        return string.Empty;
                    }

                    return body;
                }
            }
        }

        #endregion

        #region Mapping

        private static EpicGameMetadata BuildMetadata(EpicCatalogOffer offer)
        {
            List<EpicTag> tags = offer.Tags ?? new List<EpicTag>();

            return new EpicGameMetadata
            {
                Name = offer.Title,
                DescriptionHtml = BuildDescriptionHtml(offer),
                Genres = ProjectTagNames(tags, GroupGenre),
                Features = ProjectTagNames(tags, GroupFeature, GroupEpicFeature),
                Tags = ProjectRemainingTagNames(tags),
                Developers = ProjectSingleValue(offer.DeveloperDisplayName, offer.Developer, offer.Seller?.Name),
                Publishers = ProjectSingleValue(offer.PublisherDisplayName, offer.Seller?.Name),
                ReleaseDate = offer.ReleaseDate ?? offer.EffectiveDate,
                CoverImageUrl = PickImage(offer, ImageOfferImageTall, ImageThumbnail, ImageOfferImageWide),
                BackgroundImageUrl = PickBackground(offer)
            };
        }

        private static string BuildDescriptionHtml(EpicCatalogOffer offer)
        {
            // Prefer Epic's full long description; fall back to the short store blurb.
            string html = ConvertDescriptionToHtml(offer.LongDescription as string);
            if (html.IsNullOrEmpty())
            {
                html = ConvertDescriptionToHtml(offer.Description);
            }

            return html;
        }

        private static List<string> ProjectTagNames(List<EpicTag> tags, params string[] groups)
        {
            return tags
                .Where(x => x != null && !x.Name.IsNullOrEmpty() && groups.Any(g => GroupMatches(x, g)))
                .Select(x => x.Name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Returns tag names that are not already mapped onto Genres, Features or platforms.
        /// </summary>
        private static List<string> ProjectRemainingTagNames(List<EpicTag> tags)
        {
            string[] consumed = { GroupGenre, GroupFeature, GroupEpicFeature, GroupPlatform };

            return tags
                .Where(x => x != null && !x.Name.IsNullOrEmpty() && !consumed.Any(g => GroupMatches(x, g)))
                .Select(x => x.Name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool GroupMatches(EpicTag tag, string group)
        {
            return tag?.GroupName != null && tag.GroupName.Equals(group, StringComparison.OrdinalIgnoreCase);
        }

        private static List<string> ProjectSingleValue(params string[] candidates)
        {
            foreach (string candidate in candidates)
            {
                if (!candidate.IsNullOrEmpty())
                {
                    return new List<string> { candidate.Trim() };
                }
            }

            return new List<string>();
        }

        private static string PickBackground(EpicCatalogOffer offer)
        {
            string image = PickImage(offer, ImageFeaturedMedia, ImageGalleryImage, ImageOfferImageWide);
            if (!image.IsNullOrEmpty())
            {
                return image;
            }

            // Some offers only publish a carousel video; its cover frame works as a background.
            EpicKeyImage video = offer.KeyImages?.FirstOrDefault(
                x => x != null && x.Url != null && x.Type != null && x.Type.Equals(ImageHeroCarouselVideo, StringComparison.OrdinalIgnoreCase));

            if (video == null)
            {
                return null;
            }

            Match match = VideoCover.Match(video.Url);
            if (!match.Success)
            {
                return null;
            }

            return NormalizeUrl(Uri.UnescapeDataString(match.Groups[1].Value));
        }

        private static string PickImage(EpicCatalogOffer offer, params string[] types)
        {
            if (offer.KeyImages == null)
            {
                return null;
            }

            foreach (string type in types)
            {
                EpicKeyImage image = offer.KeyImages.FirstOrDefault(
                    x => x != null && !x.Url.IsNullOrEmpty() && x.Type != null && x.Type.Equals(type, StringComparison.OrdinalIgnoreCase));

                if (image != null)
                {
                    return NormalizeUrl(image.Url);
                }
            }

            return null;
        }

        private static string NormalizeUrl(string url)
        {
            return url.IsNullOrEmpty() ? null : url.Replace("\\u002F", "/").Replace("\\/", "/");
        }

        #endregion
    }
}
