import { isSharedPublicPath } from "@/src/i18n/config.mjs";
import { SITE } from "@/src/i18n/locale";

/**
 * Absolute base URL of the site this build produces (no trailing slash). Used
 * for `metadataBase`, so it drives every absolute `og:url` / `og:image` /
 * canonical link. It is an origin for a site served from the root, and carries
 * the locale prefix otherwise (`https://chillicream.com/zh-cn`).
 */
export const SITE_URL = SITE.url;

/** Origin of the site. The files of `public/` are served from its root. */
export const SITE_ORIGIN = SITE.origin;

/**
 * Turns a path into an absolute URL. Root-relative page paths (`/foo`) are
 * resolved against `siteUrl`, the base URL of this build's site unless the
 * caller names the site of another locale. Root-relative paths of `public/`
 * files (`/images/foo.png`) are resolved against {@link SITE_ORIGIN}. Absolute
 * and protocol-relative URLs are normalized to fully-qualified HTTP(S) URLs.
 */
export function toAbsoluteUrl(pathOrUrl: string, siteUrl = SITE_URL): string {
  if (/^\/\//.test(pathOrUrl)) {
    return new URL(`${new URL(siteUrl).protocol}${pathOrUrl}`).href;
  }
  if (!pathOrUrl.startsWith("/")) {
    return new URL(pathOrUrl, `${siteUrl}/`).href;
  }
  if (isSharedPublicPath(pathOrUrl)) {
    return new URL(`${SITE_ORIGIN}${pathOrUrl}`).href;
  }
  // The root page of a site served under a prefix is the prefix itself.
  const pagePath = pathOrUrl.replace(/^\/(?=$|[?#])/, "");
  return new URL(`${siteUrl}${pagePath}`).href;
}
