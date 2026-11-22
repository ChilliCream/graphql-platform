/**
 * The Nitro pricing tiers, shared by the landing "Brew it your Way" selector
 * (NitroPricing) and the pricing page (PlanSelector, CompareTable). The rest of
 * the pricing content (comparison matrix, FAQ, unlocks) lives inline in its own
 * component.
 *
 * Tiers, in order: Free (shared) -> Pay as you go (shared) -> Dedicated
 * (single-tenant, volume based) -> Self-Hosted (your infrastructure).
 *
 * The tiers, their order, prices and links are data. Their copy comes from
 * the string set, one key per tier id.
 */

import strings from "./pricingData.strings";

export type TierId = "free" | "payg" | "dedicated" | "self";

export interface Tier {
  readonly id: TierId;
  readonly name: string;
  readonly tagline: string;
  /** Display price, e.g. "$0", "$20", "From $400", "Custom". */
  readonly price: string;
  /** Small note under the price, e.g. "forever", "per month", "talk to us". */
  readonly priceNote?: string;
  /** Exact recurring monthly price when the plan has one. */
  readonly monthlyPrice?: number;
  /** Public minimum monthly price when the plan is advertised as "from". */
  readonly minimumMonthlyPrice?: number;
  /** Headline bullets for the plan card. */
  readonly features: readonly string[];
  readonly cta: string;
  readonly ctaHref: string;
  /** The highlighted / recommended tier. */
  readonly popular?: boolean;
  /** Label shown on the highlighted tier. */
  readonly popularLabel?: string;
}

export const TIERS: readonly Tier[] = [
  {
    id: "free",
    name: strings.free.name,
    tagline: strings.free.tagline,
    price: "$0",
    monthlyPrice: 0,
    features: [
      strings.free.features.cloud,
      strings.free.features.schemas,
      strings.free.features.operations,
      strings.free.features.ingest,
      strings.free.features.retention,
      strings.free.features.support,
    ],
    cta: strings.free.cta,
    ctaHref: "https://nitro.chillicream.com",
  },
  {
    id: "payg",
    name: strings.payg.name,
    tagline: strings.payg.tagline,
    price: "$20",
    priceNote: strings.payg.priceNote,
    monthlyPrice: 20,
    features: [
      strings.payg.features.cloud,
      strings.payg.features.operations,
      strings.payg.features.ingest,
      strings.payg.features.retention,
      strings.payg.features.support,
    ],
    cta: strings.payg.cta,
    ctaHref: "https://nitro.chillicream.com",
  },
  {
    id: "dedicated",
    name: strings.dedicated.name,
    tagline: strings.dedicated.tagline,
    price: strings.dedicated.price,
    priceNote: strings.dedicated.priceNote,
    minimumMonthlyPrice: 400,
    features: [
      strings.dedicated.features.cloud,
      strings.dedicated.features.pricing,
      strings.dedicated.features.retention,
      strings.dedicated.features.networking,
      strings.dedicated.features.access,
    ],
    cta: strings.dedicated.cta,
    ctaHref:
      "/services/support/contact?subject=Sales&context=Dedicated%20Nitro%20Deployment",
    popular: true,
    popularLabel: strings.dedicated.popularLabel,
  },
  {
    id: "self",
    name: strings.self.name,
    tagline: strings.self.tagline,
    price: strings.self.price,
    features: [
      strings.self.features.infrastructure,
      strings.self.features.airGapped,
      strings.self.features.retention,
      strings.self.features.support,
      strings.self.features.releases,
    ],
    cta: strings.self.cta,
    ctaHref:
      "/services/support/contact?subject=Sales&context=Self-Hosted%20Nitro",
  },
];
