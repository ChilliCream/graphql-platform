import { TIERS } from "@/src/components/pricing/pricingData";
import { SITE_NAME } from "@/src/helpers/site";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import {
  FEDERATION_PLATFORM_GROUP,
  ORGANIZATION_ID,
  type JsonLdNode,
  schemaId,
  schemaRef,
} from "@/src/helpers/structuredData";
import { canonicalUrl } from "@/src/i18n/translated";

export const NITRO_PRODUCT_ID = schemaId("/products/nitro", "product");
export const NITRO_OFFER_CATALOG_ID = schemaId("/pricing", "offers");

export function createNitroOfferNodes(): readonly JsonLdNode[] {
  return TIERS.flatMap((tier) => {
    const price = tier.monthlyPrice ?? tier.minimumMonthlyPrice;

    // A custom quote is not a price. Keep that option visible on the pricing
    // page, but do not publish an incomplete Google Product offer for it.
    if (price === undefined) {
      return [];
    }

    return [
      {
        "@type": "Offer",
        "@id": schemaId("/pricing", `offer-${tier.id}`),
        name: `Nitro ${tier.name}`,
        description: tier.tagline,
        url: toAbsoluteUrl(tier.ctaHref),
        availability: "https://schema.org/InStock",
        seller: schemaRef(ORGANIZATION_ID),
        itemOffered: schemaRef(NITRO_PRODUCT_ID),
        price,
        priceCurrency: "USD",
        priceSpecification: {
          "@type": "UnitPriceSpecification",
          price,
          priceCurrency: "USD",
          unitText: "MONTH",
        },
      },
    ];
  });
}

export function createNitroProductNode(
  description: string,
  offers: readonly JsonLdNode[],
): JsonLdNode {
  return {
    "@type": "Product",
    "@id": NITRO_PRODUCT_ID,
    name: "Nitro",
    description,
    url: canonicalUrl("/products/nitro"),
    image: toAbsoluteUrl("/images/nitro/nitro-app.png"),
    category: [
      "GraphQL observability and API operations platform",
      schemaRef(FEDERATION_PLATFORM_GROUP.id),
    ],
    brand: {
      "@type": "Brand",
      name: SITE_NAME,
      url: toAbsoluteUrl("/"),
    },
    manufacturer: schemaRef(ORGANIZATION_ID),
    offers: offers.map((offer) => schemaRef(offer["@id"]!)),
  };
}

export function createNitroOfferCatalogNode(
  name: string,
  offers: readonly JsonLdNode[],
): JsonLdNode {
  return {
    "@type": "OfferCatalog",
    "@id": NITRO_OFFER_CATALOG_ID,
    name,
    url: canonicalUrl("/pricing"),
    itemListElement: offers.map((offer) => schemaRef(offer["@id"]!)),
  };
}
