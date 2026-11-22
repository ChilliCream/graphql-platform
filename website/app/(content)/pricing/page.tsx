import { ButtonRow } from "@/src/components/ButtonRow";
import { MarketingHero } from "@/src/components/MarketingHero";
import { PageStructuredData } from "@/src/components/PageStructuredData";
import { ClosingCta } from "@/src/components/pricing/ClosingCta";
import { CompareTable } from "@/src/components/pricing/CompareTable";
import { PlanSelector } from "@/src/components/pricing/PlanSelector";
import {
  PricingFaq,
  PRICING_FAQ_ITEMS,
} from "@/src/components/pricing/PricingFaq";
import { RegulatedBand } from "@/src/components/pricing/RegulatedBand";
import { OutlineButton, SolidButton } from "@/src/design-system/Button";
import {
  createNitroOfferCatalogNode,
  createNitroOfferNodes,
  createNitroProductNode,
  NITRO_OFFER_CATALOG_ID,
  NITRO_PRODUCT_ID,
} from "@/src/helpers/nitroStructuredData";
import { pageMetadata } from "@/src/helpers/pageMetadata";
import { createFaqNode, schemaRef } from "@/src/helpers/structuredData";
import { textLanguage } from "@/src/i18n/locale";
import { RouteBody } from "@/src/i18n/RouteBody";
import strings from "./page.strings";

const PAGE = {
  title: strings.title,
  description: strings.description,
  path: "/pricing",
  keywords: [
    "Nitro pricing",
    "GraphQL platform pricing",
    "Nitro plans",
    "dedicated GraphQL platform",
    "self-hosted GraphQL platform",
    "BYOC GraphQL",
    "schema registry pricing",
  ],
} as const;

export const metadata = pageMetadata(PAGE);

const OFFERS = createNitroOfferNodes();
const PRODUCT = createNitroProductNode(PAGE.description, OFFERS);
const OFFER_CATALOG = createNitroOfferCatalogNode(strings.offerCatalog, OFFERS);
const FAQ = createFaqNode(PAGE.path, PRICING_FAQ_ITEMS);

export default function PricingPage() {
  return (
    <RouteBody path={PAGE.path}>
      <PageStructuredData
        title={PAGE.title}
        description={PAGE.description}
        path={PAGE.path}
        breadcrumbs={[
          { name: strings.breadcrumbs.home, path: "/" },
          { name: strings.breadcrumbs.pricing },
        ]}
        mainEntity={schemaRef(NITRO_OFFER_CATALOG_ID)}
        about={schemaRef(NITRO_PRODUCT_ID)}
        additionalNodes={[PRODUCT, OFFER_CATALOG, ...OFFERS, FAQ]}
      />
      <Hero />
      <PlanSelector />
      <CompareTable />
      <PricingFaq />
      <RegulatedBand />
      <ClosingCta />
    </RouteBody>
  );
}

function Hero() {
  return (
    <MarketingHero
      eyebrow={strings.hero.eyebrow}
      title={strings.hero.title}
      lead={strings.hero.lead}
      actions={
        <ButtonRow align="center">
          <SolidButton
            href="https://nitro.chillicream.com"
            {...textLanguage(strings.hero.start)}
          >
            {strings.hero.start}
          </SolidButton>
          <OutlineButton
            href="/services/support/contact?subject=Sales&context=Private%20Nitro%20Deployment"
            {...textLanguage(strings.hero.discuss)}
          >
            {strings.hero.discuss}
          </OutlineButton>
        </ButtonRow>
      }
    />
  );
}
