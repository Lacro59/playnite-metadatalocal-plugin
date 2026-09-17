using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using CommonPluginsShared;
using System.Text;
using System.Linq;
using Playnite.SDK;
using System.Text.RegularExpressions;
using MetadataLocal.Views;
using System.Windows;
using System.Net;
using AngleSharp.Parser.Html;
using MetadataLocal.Models;
using AngleSharp.Dom.Html;
using Playnite.SDK.Data;
using Playnite.SDK.Models;
using MetadataLocal.UbisoftLibrary;
using CommonPluginsStores.Steam;
using CommonPluginsStores.Steam.Models;
using CommonPluginsStores.Ea;
using CommonPluginsStores.Epic;
using CommonPluginsShared.Extensions;
using AngleSharp.Dom;
using CommonPluginsStores.Gog;
using CommonPluginsStores.Models;
using CommonPluginsStores.Epic.Models.Query;
using static CommonPluginsShared.PlayniteTools;

namespace MetadataLocal
{
    public class MetadataLocalProvider : OnDemandMetadataProvider
    {
        private static ILogger Logger => LogManager.GetLogger();

        private MetadataLocalSettings Settings { get; set; }

        private MetadataRequestOptions Options { get; }
        private MetadataLocal Plugin { get; }

        public string PlayniteConfigurationPath { get; set; }
        public static string PlayniteLanguage { get; set; }

        private string ForceStoreName { get; set; } = string.Empty;

        /// <summary>Guards the single metadata resolution performed per provider instance.</summary>
        private readonly object metadataLock = new object();
        private bool metadataLoaded;

        private string description = string.Empty;
        private EpicGameMetadata epicMetadata;

        /// <summary>Matches an Epic catalog sandbox namespace (32 hexadecimal characters).</summary>
        private static readonly Regex EpicNamespacePattern = new Regex("^[0-9a-fA-F]{32}$");

        private List<MetadataField> availableFields;

        /// <summary>
        /// Fields this request can actually provide. Resolving them up-front means the store is
        /// queried once, no matter how many fields Playnite asks for.
        /// </summary>
        public override List<MetadataField> AvailableFields
        {
            get
            {
                EnsureMetadataLoaded();
                return new List<MetadataField>(availableFields);
            }
        }

        private List<MetadataField> GetAvailableFields()
        {
            List<MetadataField> fields = new List<MetadataField> { MetadataField.Name };

            if (!description.IsNullOrEmpty())
            {
                fields.Add(MetadataField.Description);
            }

            if (epicMetadata != null)
            {
                if (epicMetadata.Genres.HasItems())
                {
                    fields.Add(MetadataField.Genres);
                }

                if (epicMetadata.Features.HasItems())
                {
                    fields.Add(MetadataField.Features);
                }

                if (epicMetadata.Tags.HasItems())
                {
                    fields.Add(MetadataField.Tags);
                }

                if (epicMetadata.Developers.HasItems())
                {
                    fields.Add(MetadataField.Developers);
                }

                if (epicMetadata.Publishers.HasItems())
                {
                    fields.Add(MetadataField.Publishers);
                }

                if (epicMetadata.ReleaseDate.HasValue)
                {
                    fields.Add(MetadataField.ReleaseDate);
                }

                if (!epicMetadata.CoverImageUrl.IsNullOrEmpty())
                {
                    fields.Add(MetadataField.CoverImage);
                }

                if (!epicMetadata.BackgroundImageUrl.IsNullOrEmpty())
                {
                    fields.Add(MetadataField.BackgroundImage);
                }
            }

            return fields;
        }

        public MetadataLocalProvider(MetadataRequestOptions options, MetadataLocal plugin, string playniteConfigurationPath, MetadataLocalSettings settings)
        {
            Options = options;
            Plugin = plugin;
            PlayniteConfigurationPath = playniteConfigurationPath;
            Settings = settings;
        }

        /// <summary>
        /// Resolves the request a single time per provider instance. Every override and
        /// <see cref="AvailableFields"/> reads this cached result, so the store-selection dialog
        /// and the store lookups run once per metadata request instead of once per field.
        /// </summary>
        private void EnsureMetadataLoaded()
        {
            if (metadataLoaded)
            {
                return;
            }

            lock (metadataLock)
            {
                if (metadataLoaded)
                {
                    return;
                }

                try
                {
                    LoadMetadata();
                }
                catch (Exception ex)
                {
                    Common.LogError(ex, false);
                }
                finally
                {
                    metadataLoaded = true;
                    availableFields = availableFields ?? GetAvailableFields();
                }
            }
        }

        /// <summary>
        /// Resolves the target store for this request and loads the metadata it can provide.
        /// </summary>
        private void LoadMetadata()
        {
            // Get Playnite language
            PlayniteLanguage = PlayniteLanguage.IsNullOrEmpty()
                ? Plugin.PlayniteApi.ApplicationSettings.Language
                : PlayniteLanguage;

            string gameId = Options.GameData.GameId;
            string gameName = Options.GameData.Name;
            string storeName = ForceStoreName;
            string storeUrl = string.Empty;

            if (storeName.IsNullOrEmpty())
            {
                // Normalize Playnite source (PluginId + special cases e.g. "Xbox Game Pass" → "Xbox")
                storeName = GetSourceName(Options.GameData);

                if (Options.GameData.SourceId == default
                    && (storeName.IsNullOrEmpty()
                        || storeName.Equals("Playnite", StringComparison.OrdinalIgnoreCase)))
                {
                    Logger.Warn("No source name");
                }
            }


            // Selectable Store metadata
            if (!Options.IsBackgroundDownload && Settings.EnableSelectStore)
            {
                MetadataLocalStoreSelection viewExtension = null;
                Application.Current.Dispatcher.Invoke(new Action(() =>
                {
                    WindowOptions windowOptions = MetadataLocalStoreSelection.CreateWindowOptions();
                    viewExtension = new MetadataLocalStoreSelection(storeName, gameName, Plugin.GetPluginUserDataPath());
                    Window windowExtension = PlayniteUiHelper.CreateExtensionWindow(ResourceProvider.GetString("LOCMetadataLocalStoreSelection"), viewExtension, windowOptions);
                    _ = windowExtension.ShowDialog();
                }));

                if (!viewExtension.StoreResult.StoreName.IsNullOrEmpty())
                {
                    gameId = viewExtension.StoreResult.StoreId;
                    gameName = viewExtension.StoreResult.Name;
                    storeName = viewExtension.StoreResult.StoreName;
                    storeUrl = viewExtension.StoreResult.StoreUrl;
                }
                else
                {
                    gameId = string.Empty;
                    gameName = string.Empty;
                    storeName = string.Empty;
                    storeUrl = string.Empty;
                }
            }


            MetadataLocalStoreKind storeKind = MetadataLocalStoreResolver.Resolve(storeName);
            Common.LogDebug(true, $"LoadMetadata store: '{storeName}' → {storeKind}");

            if (storeKind == MetadataLocalStoreKind.Epic)
            {
                // Epic is the only backend exposing tags, media and companies through one call.
                epicMetadata = GetEpicMetadata(gameName, gameId);
                description = epicMetadata?.DescriptionHtml ?? string.Empty;
            }
            else
            {
                description = GetDescriptionFromStore(storeKind, gameId, gameName, storeUrl, false);
            }


            // No usable source: try each store configured in the settings until one answers.
            if (description.IsNullOrEmpty()
                && storeKind == MetadataLocalStoreKind.Unknown
                && ForceStoreName.IsNullOrEmpty()
                && !(!Options.IsBackgroundDownload && Settings.EnableSelectStore))
            {
                Common.LogDebug(true, "Used many stores");
                foreach (Store store in Settings.Stores)
                {
                    MetadataLocalStoreKind candidateKind = MetadataLocalStoreResolver.Resolve(store.Name);
                    string candidate;

                    if (candidateKind == MetadataLocalStoreKind.Epic)
                    {
                        epicMetadata = GetEpicMetadata(gameName, gameId);
                        candidate = epicMetadata?.DescriptionHtml ?? string.Empty;
                    }
                    else
                    {
                        candidate = GetDescriptionFromStore(candidateKind, gameId, gameName, storeUrl, true);
                    }

                    if (!candidate.IsNullOrEmpty())
                    {
                        ForceStoreName = store.Name;
                        description = candidate;
                        Common.LogDebug(true, $"Find with {ForceStoreName} for {gameName}");
                        break;
                    }
                }
            }

            // Advertised fields depend on what was actually resolved.
            availableFields = GetAvailableFields();
        }

        /// <summary>
        /// Returns the localized description published by a single store.
        /// </summary>
        /// <param name="storeKind">Resolved store backend.</param>
        /// <param name="gameId">Store identifier carried by the Playnite game or the selection dialog.</param>
        /// <param name="gameName">Game name used by the name-based lookups.</param>
        /// <param name="storeUrl">Store URL (used by Xbox).</param>
        /// <param name="fromFallbackLoop">
        /// True when the store comes from the settings fallback list, where the Steam AppId has to
        /// be resolved from the game instead of the Playnite GameId.
        /// </param>
        private string GetDescriptionFromStore(MetadataLocalStoreKind storeKind, string gameId, string gameName, string storeUrl, bool fromFallbackLoop)
        {
            try
            {
                switch (storeKind)
                {
                    case MetadataLocalStoreKind.Steam:
                        uint appId = 0;
                        if (fromFallbackLoop)
                        {
                            SteamApi steamApi = new SteamApi("MetadataLocal", PlayniteTools.ExternalPlugin.MetadataLocal);
                            appId = steamApi.GetAppId(Options.GameData);
                        }
                        else
                        {
                            _ = uint.TryParse(gameId, out appId);
                        }

                        return appId != 0 ? GetSteamData(appId, PlayniteLanguage) : string.Empty;

                    case MetadataLocalStoreKind.Gog:
                        return GetGogData(gameId, PlayniteLanguage);

                    case MetadataLocalStoreKind.Ea:
                        return GetEaData(gameId, PlayniteLanguage);

                    case MetadataLocalStoreKind.Xbox:
                        return GetXboxData(storeUrl);

                    case MetadataLocalStoreKind.Ubisoft:
                        return GetUbisoftData(gameName, PlayniteLanguage, gameId);

                    case MetadataLocalStoreKind.Unknown:
                    default:
                        return string.Empty;
                }
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"Error with {gameName} - {gameId} - {storeKind}");
                return string.Empty;
            }
        }

        // Override additional methods based on supported metadata fields.
        public override string GetDescription(GetMetadataFieldArgs args)
        {
            EnsureMetadataLoaded();
            return description.IsNullOrEmpty() ? base.GetDescription(args) : description;
        }

        #region Metadata fields

        /// <summary>True when the resolved request can actually supply <paramref name="field"/>.</summary>
        private bool HasField(MetadataField field)
        {
            return availableFields != null && availableFields.Contains(field);
        }

        public override IEnumerable<MetadataProperty> GetGenres(GetMetadataFieldArgs args)
        {
            EnsureMetadataLoaded();
            return ToMetadataProperties(epicMetadata?.Genres, MetadataField.Genres, () => base.GetGenres(args));
        }

        public override IEnumerable<MetadataProperty> GetTags(GetMetadataFieldArgs args)
        {
            EnsureMetadataLoaded();
            return ToMetadataProperties(epicMetadata?.Tags, MetadataField.Tags, () => base.GetTags(args));
        }

        public override IEnumerable<MetadataProperty> GetFeatures(GetMetadataFieldArgs args)
        {
            EnsureMetadataLoaded();
            return ToMetadataProperties(epicMetadata?.Features, MetadataField.Features, () => base.GetFeatures(args));
        }

        public override IEnumerable<MetadataProperty> GetDevelopers(GetMetadataFieldArgs args)
        {
            EnsureMetadataLoaded();
            return ToMetadataProperties(epicMetadata?.Developers, MetadataField.Developers, () => base.GetDevelopers(args));
        }

        public override IEnumerable<MetadataProperty> GetPublishers(GetMetadataFieldArgs args)
        {
            EnsureMetadataLoaded();
            return ToMetadataProperties(epicMetadata?.Publishers, MetadataField.Publishers, () => base.GetPublishers(args));
        }

        public override ReleaseDate? GetReleaseDate(GetMetadataFieldArgs args)
        {
            EnsureMetadataLoaded();

            if (!HasField(MetadataField.ReleaseDate) || !(epicMetadata?.ReleaseDate).HasValue)
            {
                return base.GetReleaseDate(args);
            }

            return new ReleaseDate(epicMetadata.ReleaseDate.Value);
        }

        public override MetadataFile GetCoverImage(GetMetadataFieldArgs args)
        {
            EnsureMetadataLoaded();
            return CreateImageFile(MetadataField.CoverImage, epicMetadata?.CoverImageUrl, base.GetCoverImage(args));
        }

        public override MetadataFile GetBackgroundImage(GetMetadataFieldArgs args)
        {
            EnsureMetadataLoaded();
            return CreateImageFile(MetadataField.BackgroundImage, epicMetadata?.BackgroundImageUrl, base.GetBackgroundImage(args));
        }

        // GetIcon is intentionally not overridden: Epic publishes no square icon art, so the
        // portrait cover would be squashed to fit. The icon field is left to other providers.

        /// <summary>
        /// Maps store names to Playnite properties, reusing existing library entries by name.
        /// </summary>
        private IEnumerable<MetadataProperty> ToMetadataProperties(List<string> values, MetadataField field, Func<IEnumerable<MetadataProperty>> fallback)
        {
            if (!HasField(field) || !values.HasItems())
            {
                return fallback();
            }

            return values.Select(x => (MetadataProperty)new MetadataNameProperty(x)).ToList();
        }

        /// <summary>
        /// Wraps a store image URL as a Playnite metadata file; Playnite downloads it itself.
        /// </summary>
        private MetadataFile CreateImageFile(MetadataField field, string url, MetadataFile fallback)
        {
            return HasField(field) && !url.IsNullOrEmpty() ? new MetadataFile(url) : fallback;
        }

        #endregion


        #region Search one to one
        public static string GetSteamData(uint appId, string playniteLanguage)
        {
            try
            {
                string storeLang = CodeLang.GetSteamLang(playniteLanguage);
                Common.LogDebug(true,
                    $"GetSteamData({appId}): playniteLang='{playniteLanguage}', storeLang='{storeLang}'");

                SteamApi steamApi = new SteamApi("MetadataLocal", PlayniteTools.ExternalPlugin.MetadataLocal);
                steamApi.SetLanguage(playniteLanguage);
                GameInfos gameInfos = steamApi.GetGameInfos(appId.ToString(), null);
                string description = gameInfos?.Description;
                Common.LogDebug(true,
                    $"GetSteamData({appId}): hasDescription={!description.IsNullOrEmpty()}, descriptionLength={description?.Length ?? 0}, name='{gameInfos?.Name}'");
                return description;
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false);
                return string.Empty;
            }
        }

        /// <summary>
        /// Loads an EA / Origin store description for a Playnite GameId (Origin offer id) via public <see cref="EaApi"/> (no login).
        /// </summary>
        /// <param name="gameId">Origin offer id from the Playnite game.</param>
        /// <param name="playniteLanguage">Playnite language code for store locale.</param>
        /// <returns>Short description, or empty string when unresolved.</returns>
        public static string GetEaData(string gameId, string playniteLanguage)
        {
            try
            {
                string storeLang = CodeLang.GetCountryFromFirst(playniteLanguage);
                Common.LogDebug(true,
                    $"GetEaData({gameId}): playniteLang='{playniteLanguage}', storeLang='{storeLang}'");

                EaApi eaApi = new EaApi("MetadataLocal");
                eaApi.SetLanguage(playniteLanguage);
                GameInfos gameInfos = eaApi.GetGameInfos(gameId, null);
                string description = gameInfos?.Description;
                if (description.IsNullOrEmpty())
                {
                    Common.LogDebug(true,
                        $"GetEaData({gameId}): no description (slug unresolved or empty drop-api payload), playniteLang='{playniteLanguage}', storeLang='{storeLang}'");
                    return string.Empty;
                }

                Common.LogDebug(true,
                    $"GetEaData({gameId}): ok descriptionLength={description.Length}, slug='{gameInfos?.Id2}', playniteLang='{playniteLanguage}', storeLang='{storeLang}'");
                return description;
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false);
                return string.Empty;
            }
        }

        /// <summary>
        /// Resolves full Epic Games Store metadata (long description, tags, companies, release date
        /// and media) for a game.
        /// </summary>
        /// <param name="gameName">Game name used for the store lookup.</param>
        /// <param name="namespaceHint">
        /// Catalog namespace, when the request already carries one (for example a store-selection
        /// result). Epic library GameIds hold the AppName instead, so anything that is not a
        /// namespace falls back to a name search.
        /// </param>
        /// <returns>Resolved metadata, or null when the game cannot be matched on the store.</returns>
        public static EpicGameMetadata GetEpicMetadata(string gameName, string namespaceHint = null)
        {
            try
            {
                string playniteLanguage = PlayniteLanguage.IsNullOrEmpty()
                    ? API.Instance.ApplicationSettings.Language
                    : PlayniteLanguage;
                string storeLang = CodeLang.GetEpicLang(playniteLanguage);
                string storeCountry = CodeLang.GetCountryFromLast(playniteLanguage);
                Common.LogDebug(true,
                    $"GetEpicMetadata({gameName}): playniteLang='{playniteLanguage}', storeLang='{storeLang}', country='{storeCountry}', namespaceHint='{namespaceHint}'");

                string namespaceId = ResolveEpicNamespace(namespaceHint, gameName, playniteLanguage);
                if (namespaceId.IsNullOrEmpty())
                {
                    Common.LogDebug(true, $"GetEpicMetadata({gameName}): no namespace resolved");
                    return null;
                }

                return EpicMetadataClient.GetGame(namespaceId, playniteLanguage);
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"GetEpicMetadata failed for '{gameName}'");
                return null;
            }
        }

        /// <summary>
        /// Returns the Epic catalog namespace for a request: the hint when it already is a
        /// namespace, otherwise the best title match from a store search.
        /// </summary>
        private static string ResolveEpicNamespace(string namespaceHint, string gameName, string playniteLanguage)
        {
            if (!namespaceHint.IsNullOrEmpty() && EpicNamespacePattern.IsMatch(namespaceHint.Trim()))
            {
                Common.LogDebug(true, $"ResolveEpicNamespace: using namespace hint '{namespaceHint}'");
                return namespaceHint.Trim();
            }

            if (gameName.IsNullOrEmpty())
            {
                return null;
            }

            EpicApi epicApi = new EpicApi("MetadataLocal", ExternalPlugin.MetadataLocal);
            epicApi.SetLanguage(playniteLanguage);

            SearchStoreResponse response = epicApi.QuerySearchStore(gameName).GetAwaiter().GetResult();
            List<SearchStoreResponse.Element> elements = response?.Data?.Catalog?.SearchStore?.Elements;
            if (!elements.HasItems())
            {
                Common.LogDebug(true, $"ResolveEpicNamespace({gameName}): no SearchStore elements");
                return null;
            }

            SearchStoreResponse.Element catalog = elements.FirstOrDefault(a => a.Title.Equals(gameName, StringComparison.InvariantCultureIgnoreCase));
            bool exactTitleMatch = catalog != null;
            if (catalog == null)
            {
                catalog = elements[0];
            }

            Common.LogDebug(true,
                $"ResolveEpicNamespace({gameName}): elements={elements.Count}, selected='{catalog.Title}', " +
                $"exactTitleMatch={exactTitleMatch}, namespace='{catalog.Namespace}'");

            return catalog.Namespace;
        }

        // Override Xbox function GetTitleInfo in WebApiClient on XboxLibrary.
        public static string GetXboxData(string url)
        {
            string description = string.Empty;
            string playniteLanguage = PlayniteLanguage.IsNullOrEmpty()
                ? API.Instance.ApplicationSettings.Language
                : PlayniteLanguage;
            string storeLang = CodeLang.GetXboxLang(playniteLanguage);
            Common.LogDebug(true,
                $"GetXboxData: playniteLang='{playniteLanguage}', storeLang='{storeLang}', url='{url}'");

            if (!url.IsNullOrEmpty())
            {
                string webResponse = Web.DownloadStringData(url).GetAwaiter().GetResult();
                if (!webResponse.IsNullOrEmpty())
                {
                    HtmlParser parser = new HtmlParser();
                    IHtmlDocument htmlDocument = parser.Parse(webResponse);

                    string selector = "p#product-description";
                    description = htmlDocument.QuerySelector("p#product-description")?.InnerHtml;
                    if (description.IsNullOrEmpty())
                    {
                        selector = "p.Description-module__description";
                        description = htmlDocument.QuerySelectorAll("p")
                            .Where(x => x.ClassName?.Contains("Description-module__description", StringComparison.InvariantCultureIgnoreCase) ?? false)
                            ?.FirstOrDefault()
                            ?.InnerHtml;

                        if (description.IsNullOrEmpty())
                        {
                            description = string.Empty;
                            selector = "none";
                        }
                    }
                    else
                    {
                        description = description.Trim().Replace(Environment.NewLine, "<br>").Replace("\n", "<br>");
                    }

                    Common.LogDebug(true,
                        $"GetXboxData: playniteLang='{playniteLanguage}', storeLang='{storeLang}', selector='{selector}', " +
                        $"descriptionLength={description?.Length ?? 0}, responseLength={webResponse.Length}");
                }
                else
                {
                    Common.LogDebug(true,
                        $"GetXboxData: empty HTML response, playniteLang='{playniteLanguage}', storeLang='{storeLang}', url='{url}'");
                }
            }
            else
            {
                Common.LogDebug(true, $"GetXboxData: no url, playniteLang='{playniteLanguage}', storeLang='{storeLang}'");
            }

            return description;
        }

        public static string GetUbisoftData(string gameName, string playniteLanguage, string id = "")
        {
            string description = string.Empty;
            string url = @"https://xely3u4lod-dsn.algolia.net/1/indexes/*/queries?x-algolia-agent=Algolia%20for%20JavaScript%20(3.35.1)%3B%20Browser&x-algolia-application-id=XELY3U4LOD&x-algolia-api-key=5638539fd9edb8f2c6b024b49ec375bd";

            try
            {
                string indexName = playniteLanguage.Split('_')[1].ToLower() + "_release_date";
                Common.LogDebug(true,
                    $"GetUbisoftData({gameName}): playniteLang='{playniteLanguage}', indexName='{indexName}', id='{id}'");

                string payload = "{\"requests\":[{\"indexName\":\"" + indexName
                    + "\",\"params\":\"ruleContexts=%5B%22web%22%5D&hitsPerPage=30&clickAnalytics=true&enableRules=true&query="
                    + gameName.Replace("&", string.Empty).Replace("-", string.Empty).Replace(":", string.Empty) + "\"}]}";

                string response = Web.PostStringDataPayload(url, payload).GetAwaiter().GetResult();

                _ = Serialization.TryFromJson(response, out UbisoftSearchResponse parsedData);
                if (parsedData?.results?.First()?.hits == null)
                {
                    Logger.Warn($"No Ubisoft data find for {gameName}" + (id.IsNullOrEmpty() ? "" : " with {Id}"));
                    Common.LogDebug(true,
                        $"GetUbisoftData({gameName}): no hits, playniteLang='{playniteLanguage}', indexName='{indexName}'");
                    return string.Empty;
                }

                List<GameStoreSearchResponse> ListData = parsedData.results.First().hits;
                UbisoftLibrary.GameStoreSearchResponse Data;
                if (!id.IsNullOrEmpty() && id.Length > 5)
                {
                    Data = ListData.Find(x => x.id == id);
                }
                else
                {
                    Data = ListData.Find(x => PlayniteTools.NormalizeGameName(x.title.ToLower()) == PlayniteTools.NormalizeGameName(gameName.ToLower()));

                    Data = Data == null && ListData.Count == 1
                        ? ListData.First()
                        : ListData.Find(x => PlayniteTools.NormalizeGameName(x.title.ToLower()) == PlayniteTools.NormalizeGameName(gameName.Replace("&", "and").ToLower()));
                }

                bool hasHtmlKey = false;
                var htmlDict = Data?.html_description?.FirstOrDefault();
                if (htmlDict != null)
                {
                    hasHtmlKey = htmlDict.TryGetValue(playniteLanguage, out description);
                }

                if (!hasHtmlKey)
                {
                    description = string.Empty;
                }

                Common.LogDebug(true,
                    $"GetUbisoftData({gameName}): playniteLang='{playniteLanguage}', indexName='{indexName}', hits={ListData.Count}, " +
                    $"matched={!string.IsNullOrEmpty(Data?.id)}, htmlKey='{playniteLanguage}', hasDescription={!description.IsNullOrEmpty()}, " +
                    $"descriptionLength={description?.Length ?? 0}");
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false);
            }

            return description;
        }

        public static string GetGogData(string gameId, string playniteLanguage)
        {
            try
            {
                string storeLang = CodeLang.GetGogLang(playniteLanguage);
                Common.LogDebug(true,
                    $"GetGogData({gameId}): playniteLang='{playniteLanguage}', storeLang='{storeLang}'");

                GogApi gogApi = new GogApi("MetadataLocal", PlayniteTools.ExternalPlugin.MetadataLocal);
                gogApi.SetLanguage(playniteLanguage);
                GameInfos gameInfos = gogApi.GetGameInfos(gameId, null);
                string description = gameInfos?.Description;
                Common.LogDebug(true,
                    $"GetGogData({gameId}): playniteLang='{playniteLanguage}', storeLang='{storeLang}', " +
                    $"hasDescription={!description.IsNullOrEmpty()}, descriptionLength={description?.Length ?? 0}, name='{gameInfos?.Name}'");
                return description;
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false);
                return string.Empty;
            }
        }
        #endregion


        #region Search one to many
        /// <summary>
        /// Steam multi-search for store selection via <see cref="SteamApi.SearchStoreItems"/> (<c>api/storesearch</c>).
        /// Numeric terms resolve a single AppId through <see cref="SteamApi.GetGameInfos"/>.
        /// </summary>
        /// <param name="searchTerm">User search term or Steam AppId.</param>
        /// <returns>Matching Steam store candidates (StoreId = AppId).</returns>
        public static List<SearchResult> GetMultiSteamData(string searchTerm)
        {
            string playniteLanguage = PlayniteLanguage.IsNullOrEmpty()
                ? API.Instance.ApplicationSettings.Language
                : PlayniteLanguage;
            string storeLang = CodeLang.GetSteamLang(playniteLanguage);
            Common.LogDebug(true,
                $"GetMultiSteamData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{storeLang}'");

            List<SearchResult> results = new List<SearchResult>();
            string mode = "none";
            int apiItems = 0;

            try
            {
                SteamApi steamApi = new SteamApi("MetadataLocal", PlayniteTools.ExternalPlugin.MetadataLocal);
                steamApi.SetLanguage(playniteLanguage);

                if (uint.TryParse(searchTerm, out uint appId))
                {
                    mode = "appId";
                    GameInfos gameInfos = steamApi.GetGameInfos(appId.ToString(), null);
                    if (gameInfos != null)
                    {
                        results.Add(new SearchResult
                        {
                            Name = gameInfos.Name,
                            ImageUrl = gameInfos.ImagePath,
                            StoreName = "Steam",
                            StoreId = appId.ToString()
                        });
                    }
                }
                else
                {
                    mode = "storesearch";
                    List<ItemSearch> items = steamApi.SearchStoreItems(searchTerm);
                    apiItems = items?.Count ?? 0;
                    if (items.HasItems())
                    {
                        foreach (ItemSearch item in items)
                        {
                            if (item == null || item.Id <= 0 || item.Name.IsNullOrEmpty())
                            {
                                continue;
                            }

                            results.Add(new SearchResult
                            {
                                Name = item.Name,
                                ImageUrl = item.TinyImage,
                                StoreName = "Steam",
                                StoreId = item.Id.ToString()
                            });
                        }
                    }
                }

                Common.LogDebug(true,
                    $"GetMultiSteamData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{storeLang}', " +
                    $"mode={mode}, apiItems={apiItems}, results={results.Count}, " +
                    $"sample=[{string.Join(", ", results.Take(3).Select(x => $"{x.Name}|{x.StoreId}"))}]");
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"GetMultiSteamData failed for '{searchTerm}'");
            }

            return results;
        }

        /// <summary>
        /// EA multi-search for store selection via public catalog index in <see cref="EaApi.SearchGames"/> (Phase B).
        /// </summary>
        /// <param name="searchTerm">User search term.</param>
        /// <returns>Matching EA store candidates (StoreId = Origin offer id).</returns>
        public static List<SearchResult> GetMultiEaData(string searchTerm)
        {
            string playniteLanguage = PlayniteLanguage.IsNullOrEmpty()
                ? API.Instance.ApplicationSettings.Language
                : PlayniteLanguage;
            string storeLang = CodeLang.GetCountryFromFirst(playniteLanguage);
            Common.LogDebug(true,
                $"GetMultiEaData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{storeLang}'");

            List<SearchResult> results = new List<SearchResult>();
            try
            {
                EaApi eaApi = new EaApi("MetadataLocal");
                eaApi.SetLanguage(playniteLanguage);
                List<GameInfos> games = eaApi.SearchGames(searchTerm);
                if (games.HasItems())
                {
                    foreach (GameInfos game in games)
                    {
                        results.Add(new SearchResult
                        {
                            Name = game.Name,
                            ImageUrl = game.Image,
                            StoreName = "Origin",
                            StoreId = game.Id,
                            StoreUrl = game.Link
                        });
                    }
                }

                Common.LogDebug(true,
                    $"GetMultiEaData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{storeLang}', " +
                    $"gamesFromApi={games?.Count ?? 0}, results={results.Count}, " +
                    $"sample=[{string.Join(", ", results.Take(3).Select(x => $"{x.Name}|{x.StoreId}"))}]");
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"GetMultiEaData failed for '{searchTerm}'");
            }

            return results;
        }

        public static List<SearchResult> GetMultiEpicData(string searchTerm)
        {
            string playniteLanguage = PlayniteLanguage.IsNullOrEmpty()
                ? API.Instance.ApplicationSettings.Language
                : PlayniteLanguage;
            string storeLang = CodeLang.GetEpicLang(playniteLanguage);
            Common.LogDebug(true,
                $"GetMultiEpicData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{storeLang}'");

            List<SearchResult> results = new List<SearchResult>();

            try
            {
                EpicApi epicApi = new EpicApi("MetadataLocal", ExternalPlugin.MetadataLocal);
                epicApi.SetLanguage(playniteLanguage);
                SearchStoreResponse response = epicApi.QuerySearchStore(searchTerm).GetAwaiter().GetResult();
                List<SearchStoreResponse.Element> elements = response?.Data?.Catalog?.SearchStore?.Elements;
                if (elements.HasItems())
                {
                    foreach (SearchStoreResponse.Element gameInfo in elements)
                    {
                        string imageUrl = gameInfo.KeyImages?.Find(x => x.Type.IsEqual("OfferImageWide"))?.Url;
                        results.Add(new SearchResult
                        {
                            Name = gameInfo.Title,
                            ImageUrl = imageUrl,
                            StoreName = "Epic",
                            StoreId = gameInfo.Namespace.IsNullOrEmpty() ? gameInfo.Id : gameInfo.Namespace
                        });
                    }
                }

                Common.LogDebug(true,
                    $"GetMultiEpicData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{storeLang}', " +
                    $"elementCount={elements?.Count ?? 0}, results={results.Count}, responseNull={response == null}");
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"Failed to download data for {searchTerm}");
            }

            return results;
        }

        public static List<SearchResult> GetMultiXboxData(string searchTerm)
        {
            string playniteLanguage = PlayniteLanguage.IsNullOrEmpty()
                ? API.Instance.ApplicationSettings.Language
                : PlayniteLanguage;
            string storeLang = CodeLang.GetXboxLang(playniteLanguage);
            // Store URLs still use GetEpicLang (same fr-FR shape); log both for analysis consistency.
            string marketLang = CodeLang.GetEpicLang(playniteLanguage);
            Common.LogDebug(true,
                $"GetMultiXboxData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{storeLang}', marketLang='{marketLang}'");

            string searchUrl = "https://www.microsoft.com/" + marketLang + "/search/shop/games?q={0}";
            string suggestUrl = "https://www.microsoft.com/services/api/v3/suggest?market=" + marketLang
                + "&clientId=7F27B536-CF6B-4C65-8638-A0F8CBDFCA65&sources=Iris-Products%2CDCatAll-Products%2CMicrosoft-Terms&filter=%2BClientType%3AStoreWeb&counts=1%2C5%2C5&query={0}";
            List<SearchResult> results = new List<SearchResult>();


            try
            {
                string str = Web.DownloadStringDataJson(string.Format(suggestUrl, WebUtility.UrlEncode(searchTerm))).GetAwaiter().GetResult();
                MicrosoftSuggestResult microsoftSuggestResult = Serialization.FromJson<MicrosoftSuggestResult>(str);

                ResultSet data = microsoftSuggestResult?.ResultSets?.Where(x => x.Source.IsEqual("dcatall-products"))?.FirstOrDefault();
                if (data != null)
                {
                    foreach (Suggest suggest in microsoftSuggestResult?.ResultSets?.Where(x => x.Source.IsEqual("dcatall-products"))?.FirstOrDefault()?.Suggests)
                    {
                        string gameName = suggest.Title;
                        string gameImg = (suggest.ImageUrl.Contains("https:") ? string.Empty : "https:") + suggest.ImageUrl;
                        string gamePfns = string.Empty;
                        string storeUrl = (suggest.Url.Contains("https:") ? string.Empty : "https:") + suggest.Url;

                        results.Add(new SearchResult
                        {
                            Name = gameName,
                            ImageUrl = gameImg,
                            StoreName = "Xbox",
                            StoreId = gamePfns,
                            StoreUrl = storeUrl
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"Failed to download data for {searchTerm}");
            }


            try
            {
                using (IWebView webView = API.Instance.WebViews.CreateOffscreenView())
                {
                    webView.NavigateAndWait(string.Format(searchUrl, WebUtility.UrlEncode(searchTerm)));
                    string str = webView.GetPageSource();

                    HtmlParser parser = new HtmlParser();
                    IHtmlDocument htmlDocument = parser.Parse(str);

                    int i = 0;
                    foreach (IElement gameElem in htmlDocument.QuerySelectorAll("#shopDetailsWrapper div.card"))
                    {
                        if (i == 10)
                        {
                            break;
                        }

                        string gameName = gameElem.QuerySelector("h3 a")?.InnerHtml?.Trim();
                        string gameImg = gameElem.QuerySelector("picture img")?.GetAttribute("src");
                        string gamePfns = gameElem.GetAttribute("data-bi-pid");
                        string storeUrl = gameElem.QuerySelector("h3 a")?.GetAttribute("href");


                        SearchResult el = results.FirstOrDefault(x => x.Name == WebUtility.HtmlDecode(gameName));
                        if (el == null)
                        {
                            results.Add(new SearchResult
                            {
                                Name = WebUtility.HtmlDecode(gameName),
                                ImageUrl = gameImg,
                                StoreName = "Xbox",
                                StoreId = gamePfns,
                                StoreUrl = storeUrl
                            });

                            i++;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"Failed to download data for {searchTerm}");
            }

            Common.LogDebug(true,
                $"GetMultiXboxData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{storeLang}', marketLang='{marketLang}', results={results.Count}");
            return results;
        }

        public static List<SearchResult> GetMultiUbisoftData(string searchTerm)
        {
            string playniteLanguage = PlayniteLanguage.IsNullOrEmpty()
                ? API.Instance.ApplicationSettings.Language
                : PlayniteLanguage;
            string indexName = playniteLanguage.Split('_')[1].ToLower() + "_release_date";
            Common.LogDebug(true,
                $"GetMultiUbisoftData({searchTerm}): playniteLang='{playniteLanguage}', indexName='{indexName}'");

            List<SearchResult> results = new List<SearchResult>();
            string url = @"https://xely3u4lod-dsn.algolia.net/1/indexes/*/queries?x-algolia-agent=Algolia%20for%20JavaScript%20(3.35.1)%3B%20Browser&x-algolia-application-id=XELY3U4LOD&x-algolia-api-key=5638539fd9edb8f2c6b024b49ec375bd";

            try
            {
                string payload = "{\"requests\":[{\"indexName\":\"" + indexName
                    + "\",\"params\":\"ruleContexts=%5B%22web%22%5D&hitsPerPage=30&clickAnalytics=true&enableRules=true&query="
                    + searchTerm + "\"}]}";

                string response = Web.PostStringDataPayload(url, payload).GetAwaiter().GetResult();
                UbisoftSearchResponse responseObject = Serialization.FromJson<UbisoftSearchResponse>(response);

                List<GameStoreSearchResponse> ListData = responseObject.results.First().hits;
                foreach (GameStoreSearchResponse game in ListData)
                {
                    string gameName = game.title;
                    string gameImg = game.additional_image_link;
                    string gameId = game.id;

                    results.Add(new SearchResult
                    {
                        Name = gameName,
                        ImageUrl = gameImg,
                        StoreName = "Ubisoft",
                        StoreId = gameId
                    });
                }

                Common.LogDebug(true,
                    $"GetMultiUbisoftData({searchTerm}): playniteLang='{playniteLanguage}', indexName='{indexName}', hits={ListData?.Count ?? 0}, results={results.Count}");
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false);
            }

            return results;
        }

        public static List<SearchResult> GetMultiSGogData(string searchTerm)
        {
            Common.LogDebug(true, $"GetMultiSGogData({searchTerm})");

            List<SearchResult> results = new List<SearchResult>();

            string playniteLanguage = PlayniteLanguage.IsNullOrEmpty()
                ? API.Instance.ApplicationSettings.Language
                : PlayniteLanguage;
            string locale = CodeLang.GetGogLang(playniteLanguage);
            string siteLang = CodeLang.GetGogSiteLang(playniteLanguage);
            Common.LogDebug(true,
                $"GetMultiSGogData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{locale}', siteLang='{siteLang}'");
            string searchUrl = string.Format(
                "https://catalog.gog.com/v1/catalog?limit=20&locale={0}&order=desc:score&page=1&productType=in:game,pack&query=like:{1}",
                locale,
                WebUtility.UrlEncode(searchTerm));

            try
            {
                string searchData = Web.DownloadStringData(searchUrl).GetAwaiter().GetResult();
                GogSearchResult gogSearchResult = Serialization.FromJson<GogSearchResult>(searchData);
                int apiProducts = gogSearchResult?.Products?.Count ?? 0;

                foreach (GogCatalogProduct el in gogSearchResult?.Products ?? new List<GogCatalogProduct>())
                {
                    if (el.Id.IsNullOrEmpty() || el.Slug.IsNullOrEmpty())
                    {
                        continue;
                    }

                    results.Add(new SearchResult
                    {
                        Name = el.Title,
                        ImageUrl = !el.CoverVertical.IsNullOrEmpty() ? el.CoverVertical : el.CoverHorizontal,
                        StoreId = el.Id,
                        StoreName = "GOG",
                        StoreUrl = string.Format("https://www.gog.com/{0}/game/{1}", siteLang, el.Slug)
                    });
                }

                Common.LogDebug(true,
                    $"GetMultiSGogData({searchTerm}): playniteLang='{playniteLanguage}', storeLang='{locale}', siteLang='{siteLang}', " +
                    $"productCount={gogSearchResult?.ProductCount ?? 0}, apiProducts={apiProducts}, results={results.Count}");
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"Failed to download {searchUrl}");
            }

            return results;
        }
        #endregion
    }
}
