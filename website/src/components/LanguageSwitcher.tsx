"use client";

import { useSelectedLayoutSegments } from "next/navigation";
import { LOCALES, pageUrl } from "@/src/i18n/config.mjs";
import { OTHER_LOCALES, SITE } from "@/src/i18n/locale";
import { routePathFromSegments } from "@/src/i18n/routePath";

interface LanguageSwitcherProps {
  readonly className?: string;
}

/**
 * Links to the page that is shown on the site of each other published
 * locale, labeled with the name of that language. Renders nothing while no
 * other locale is published.
 */
export function LanguageSwitcher({ className }: LanguageSwitcherProps) {
  // The segments are those of the prerendered document, on the server and
  // during hydration. The pathname is not: nginx serves a 404 document at
  // URLs other than the one it was rendered for.
  const path = routePathFromSegments(useSelectedLayoutSegments());

  return OTHER_LOCALES.map((locale) => (
    // A plain anchor: the target is on another site, outside the router.
    <a
      key={locale}
      data-language-switcher
      href={pageUrl(path, SITE.urls[locale]!)}
      hrefLang={LOCALES[locale].languageTag}
      lang={LOCALES[locale].languageTag}
      className={className}
    >
      {LOCALES[locale].name}
    </a>
  ));
}
