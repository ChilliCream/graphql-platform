import type { Metadata } from "next";
import { SITE_NAME, TWITTER_HANDLE } from "@/src/helpers/site";
import { canonicalUrl } from "@/src/i18n/translated";

interface PageMetadataInput {
  /**
   * Page title. Unless {@link PageMetadataInput.absoluteTitle} is set, the
   * `<title>` tag uses the root `"%s - ChilliCream"` template while the social
   * (`og:title` / `twitter:title`) variants are expanded to the same value.
   */
  readonly title: string;
  readonly description: string;
  /** Canonical path for the page, e.g. `"/blog"` or `"/"`. */
  readonly path: string;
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
  absoluteTitle = false,
}: PageMetadataInput): Metadata {
  const socialTitle = absoluteTitle ? title : `${title} - ${SITE_NAME}`;
  // Absolute, so the root page of a site under a prefix gets the same URL
  // here as in its sitemap and its links. A page that is not translated
  // consolidates to the English page.
  const url = canonicalUrl(path);

  return {
    title: absoluteTitle ? { absolute: title } : title,
    description,
    alternates: { canonical: url },
    openGraph: {
      type: "website",
      siteName: SITE_NAME,
      url,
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
