using Playnite.SDK.Data;
using System;
using System.Collections.Generic;

namespace MetadataLocal.Models
{
    /// <summary>
    /// Key image attached to an Epic catalog offer (<c>keyImages</c>).
    /// </summary>
    public class EpicKeyImage
    {
        [SerializationPropertyName("type")]
        public string Type { get; set; }

        [SerializationPropertyName("url")]
        public string Url { get; set; }
    }

    /// <summary>
    /// Store tag attached to an Epic catalog offer (<c>tags</c>).
    /// <see cref="GroupName"/> buckets the tag (observed values: <c>genre</c>, <c>feature</c>,
    /// <c>epicfeature</c>, <c>usersay</c>, <c>platform</c>, <c>event</c>, or null).
    /// </summary>
    public class EpicTag
    {
        [SerializationPropertyName("id")]
        public string Id { get; set; }

        [SerializationPropertyName("name")]
        public string Name { get; set; }

        [SerializationPropertyName("groupName")]
        public string GroupName { get; set; }
    }

    /// <summary>Category entry attached to an Epic catalog offer (<c>categories</c>).</summary>
    public class EpicCategory
    {
        [SerializationPropertyName("path")]
        public string Path { get; set; }
    }

    /// <summary>Seller entry attached to an Epic catalog offer (<c>seller</c>).</summary>
    public class EpicSeller
    {
        [SerializationPropertyName("id")]
        public string Id { get; set; }

        [SerializationPropertyName("name")]
        public string Name { get; set; }
    }

    /// <summary>
    /// Catalog offer returned by the <c>getCatalogOffer</c> query. Only the fields the metadata
    /// provider consumes are modelled.
    /// </summary>
    public class EpicCatalogOffer
    {
        [SerializationPropertyName("title")]
        public string Title { get; set; }

        [SerializationPropertyName("id")]
        public string Id { get; set; }

        [SerializationPropertyName("namespace")]
        public string Namespace { get; set; }

        /// <summary>Short marketing blurb (the only text the plugin used to retrieve).</summary>
        [SerializationPropertyName("description")]
        public string Description { get; set; }

        /// <summary>
        /// Epic's full "long description" in Diesel markdown.
        /// Kept as <see cref="object"/> because Epic has been observed to return a structured
        /// value for some offers; <see cref="EpicMetadataClient"/> reads it defensively and
        /// falls back to <see cref="Description"/> when it is not a plain string.
        /// </summary>
        [SerializationPropertyName("longDescription")]
        public object LongDescription { get; set; }

        /// <summary>Legacy developer field; observed null for most modern offers.</summary>
        [SerializationPropertyName("developer")]
        public string Developer { get; set; }

        /// <summary>Localised developer name; the reliable developer source.</summary>
        [SerializationPropertyName("developerDisplayName")]
        public string DeveloperDisplayName { get; set; }

        /// <summary>Localised publisher name; the reliable publisher source.</summary>
        [SerializationPropertyName("publisherDisplayName")]
        public string PublisherDisplayName { get; set; }

        [SerializationPropertyName("effectiveDate")]
        public DateTime? EffectiveDate { get; set; }

        [SerializationPropertyName("releaseDate")]
        public DateTime? ReleaseDate { get; set; }

        [SerializationPropertyName("productSlug")]
        public string ProductSlug { get; set; }

        [SerializationPropertyName("urlSlug")]
        public string UrlSlug { get; set; }

        [SerializationPropertyName("offerType")]
        public string OfferType { get; set; }

        [SerializationPropertyName("keyImages")]
        public List<EpicKeyImage> KeyImages { get; set; }

        [SerializationPropertyName("tags")]
        public List<EpicTag> Tags { get; set; }

        [SerializationPropertyName("categories")]
        public List<EpicCategory> Categories { get; set; }

        [SerializationPropertyName("seller")]
        public EpicSeller Seller { get; set; }
    }

    /// <summary>GraphQL envelope: <c>data.Catalog.catalogOffers.elements</c>.</summary>
    public class EpicCatalogResponse
    {
        [SerializationPropertyName("data")]
        public EpicCatalogData Data { get; set; }
    }

    public class EpicCatalogData
    {
        [SerializationPropertyName("Catalog")]
        public EpicCatalogNode Catalog { get; set; }
    }

    public class EpicCatalogNode
    {
        [SerializationPropertyName("catalogOffers")]
        public EpicCatalogOffers CatalogOffers { get; set; }
    }

    public class EpicCatalogOffers
    {
        [SerializationPropertyName("elements")]
        public List<EpicCatalogOffer> Elements { get; set; }
    }

    /// <summary>
    /// GraphQL variables for the catalog offer query. Names are capitalised to match the
    /// <c>$Categories</c>-style variables declared in the query text.
    /// </summary>
    public class EpicCatalogOfferVariables
    {
        [SerializationPropertyName("Categories")]
        public string Categories { get; set; }

        [SerializationPropertyName("Count")]
        public int Count { get; set; }

        [SerializationPropertyName("Country")]
        public string Country { get; set; }

        [SerializationPropertyName("Locale")]
        public string Locale { get; set; }

        [SerializationPropertyName("Namespace")]
        public string Namespace { get; set; }

        [SerializationPropertyName("SortBy")]
        public string SortBy { get; set; }

        [SerializationPropertyName("SortDir")]
        public string SortDir { get; set; }
    }

    /// <summary>GraphQL POST body (<c>{ "query": ..., "variables": ... }</c>).</summary>
    public class EpicGraphQlRequest
    {
        [SerializationPropertyName("query")]
        public string Query { get; set; }

        [SerializationPropertyName("variables")]
        public EpicCatalogOfferVariables Variables { get; set; }
    }
}
