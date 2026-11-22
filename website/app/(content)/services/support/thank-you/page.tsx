import type { Metadata } from "next";

import { PageHero } from "@/src/components/PageHero";
import { PageStructuredData } from "@/src/components/PageStructuredData";
import { OutlineButton, SolidButton } from "@/src/design-system/Button";
import { pageMetadata } from "@/src/helpers/pageMetadata";
import { textLanguage } from "@/src/i18n/locale";
import { RouteBody } from "@/src/i18n/RouteBody";
import strings from "./page.strings";

const PAGE = {
  title: strings.title,
  description: strings.description,
  path: "/services/support/thank-you",
} as const;

export const metadata: Metadata = {
  ...pageMetadata(PAGE),
  robots: { index: false, follow: true },
};

export default function ThankYouPage() {
  return (
    <RouteBody path={PAGE.path}>
      <PageStructuredData
        title={PAGE.title}
        description={PAGE.description}
        path={PAGE.path}
        breadcrumbs={[
          { name: strings.breadcrumbs.home, path: "/" },
          { name: strings.breadcrumbs.services, path: "/services" },
          { name: strings.breadcrumbs.support, path: "/services/support" },
          { name: strings.breadcrumbs.thankYou },
        ]}
      />
      <PageHero
        eyebrow={strings.eyebrow}
        title={strings.heading}
        teaser={strings.teaser}
      />
      <div className="flex flex-wrap justify-center gap-4 pb-16">
        <SolidButton href="/docs/hotchocolate" {...textLanguage(strings.docs)}>
          {strings.docs}
        </SolidButton>
        <OutlineButton
          href="https://slack.chillicream.com/"
          {...textLanguage(strings.slack)}
        >
          {strings.slack}
        </OutlineButton>
      </div>
    </RouteBody>
  );
}
