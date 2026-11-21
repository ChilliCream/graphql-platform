import type { Metadata } from "next";
import { listIndexableRoutes } from "@/src/helpers/indexableRoutes";
import { SITE_NAME, TWITTER_HANDLE } from "@/src/helpers/site";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import { DEFAULT_LOCALE, LOCALES } from "@/src/i18n/config.mjs";
import { LOCALE, OTHER_LOCALES, SITE } from "@/src/i18n/locale";
import { isTranslated } from "@/src/i18n/translated";
import {
  canonicalTarget,
  languageAlternates,
} from "@/src/i18n/translations.mjs";

interface PageMetadataInput {
  /**
   * Page title. Unless {@link PageMetadataInput.absoluteTitle} is set, the
   * `<title>` tag uses the root `"%s - ChilliCream"` template while the social
   * (`og:title` / `twitter:title`) variants are expanded to the same value.
   */
  readonly title: string;
  readonly description: string;
  /** Path of the route the page is rendered at, e.g. `"/blog"` or `"/"`. */
  readonly path: string;
  /**
   * Path of the route the page consolidates to, when that is another route.
   * Defaults to {@link PageMetadataInput.path}.
   */
  readonly canonicalPath?: string;
  /**
   * Internal intent map for editors and reviewers. Google ignores the legacy
   * meta-keywords tag, so these terms are deliberately not emitted.
   */
  readonly keywords?: readonly string[];
  /** Use the title verbatim instead of applying the `"%s - ChilliCream"` template. */
  readonly absoluteTitle?: boolean;
}

/**
 * Builds the page-level metadata for a route.
 *
 * Next merges nested metadata fields (`openGraph`, `twitter`, `alternates`)
 * shallowly: a page that sets any of them replaces the root value entirely. To
 * avoid dropping the shared social fields and to keep `og:title` / `twitter:title`
 * in sync with the `<title>` tag (which the template does not do on its own),
 * every static page builds its metadata through this helper.
 */
export function pageMetadata({
  title,
  description,
  path,
  canonicalPath = path,
  absoluteTitle = false,
}: PageMetadataInput): Metadata {
  const socialTitle = absoluteTitle ? title : `${title} - ${SITE_NAME}`;
  // Absolute, so the root page of a site under a prefix gets the same URL
  // here as in its sitemap and its links. A page that is not translated
  // consolidates to the English page.
  const alternates = routeAlternates(path, { canonicalPath });

  return {
    title: absoluteTitle ? { absolute: title } : title,
    description,
    alternates,
    openGraph: {
      type: "website",
      siteName: SITE_NAME,
      ...routeOpenGraphLocale(path),
      url: alternates.canonical,
      title: socialTitle,
      description,
    },
    twitter: {
      card: "summary_large_image",
      site: TWITTER_HANDLE,
      title: socialTitle,
      description,
    },
  };
}

interface RouteAlternatesOptions {
  /**
   * Path of the route the page consolidates to in the English site. Defaults
   * to the rendered route.
   */
  readonly canonicalPath?: string;
}

/**
 * The `alternates` metadata of a page. `routePath` is the rendered route and
 * decides the status. A route that is not translated consolidates to the
 * English page, a translated one to the page of this build's site.
 * `languages` holds the `hreflang` links, the same on every site, and is
 * absent for a route that has none.
 */
export function routeAlternates(
  routePath: string,
  { canonicalPath = routePath }: RouteAlternatesOptions = {},
): { canonical: string; languages?: Record<string, string> } {
  const target = canonicalTarget(
    routePath,
    canonicalPath,
    LOCALE,
    process.cwd(),
  );
  const languages = languageAlternates(routePath, {
    urls: SITE.urls,
    noindex: process.env.NEXT_PUBLIC_NOINDEX === "true",
    isIndexable,
    projectRoot: process.cwd(),
  });
  return {
    canonical: toAbsoluteUrl(
      target.path,
      target.locale === LOCALE ? SITE.url : SITE.urls.en,
    ),
    ...(languages ? { languages } : {}),
  };
}

/**
 * The `og:locale` of a page, to spread into its `openGraph` metadata: the
 * language the route is rendered in, with English as the alternate of a
 * translated page. Empty while no other locale is published.
 */
export function routeOpenGraphLocale(routePath: string): {
  locale?: string;
  alternateLocale?: string[];
} {
  const english = LOCALES[DEFAULT_LOCALE].openGraphLocale;
  if (OTHER_LOCALES.length === 0) {
    return {};
  }
  if (LOCALE === DEFAULT_LOCALE || !isTranslated(routePath)) {
    return { locale: english };
  }
  return {
    locale: LOCALES[LOCALE].openGraphLocale,
    alternateLocale: [english],
  };
}

let indexablePaths: Set<string> | undefined;

function isIndexable(routePath: string): boolean {
  // A dev server reads the inventory on every request, so a route that is
  // added while it runs is found.
  if (indexablePaths === undefined || process.env.NODE_ENV === "development") {
    indexablePaths = new Set(listIndexableRoutes().map((route) => route.path));
  }
  return indexablePaths.has(routePath);
}
