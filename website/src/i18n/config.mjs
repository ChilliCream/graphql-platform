// Locale registry and site resolution, shared by next.config.ts, the app and
// the node scripts. Plain ESM without imports, so each of them can load it.
// The architecture is described in docs/website-i18n.md.

/** @typedef {"en" | "zh-cn"} Locale */

/**
 * @typedef {object} LocaleDefinition
 * @property {Locale} id Identifier of the locale and its URL segment.
 * @property {string} languageTag BCP 47 tag for `lang`, `hreflang` and `inLanguage`.
 * @property {string} openGraphLocale Value of `og:locale`.
 * @property {string} name The language's own name, as the language switcher shows it.
 * @property {RegExp} script Matches a character of the script the language is
 *   written in. Text without one is not in this language.
 * @property {boolean} restrictedNetwork Whether the readers of the locale's
 *   site are in mainland China, where hosts of other parties are blocked or
 *   unreliable. Such a site loads nothing from another host.
 */

/**
 * @typedef {Record<Locale, string | null> & { en: string }} SiteUrls Base URL
 *   of each locale's site without a trailing slash, or `null` for a locale
 *   that is not published. English is always published.
 */

/**
 * @typedef {object} Site
 * @property {Locale} locale The locale this build renders.
 * @property {SiteUrls} urls Base URL of each locale's site.
 * @property {string} url Base URL of this build's site. It carries a path
 *   when the site is served under a prefix.
 * @property {string} origin Origin of this build's site. The files of
 *   `public/` are served from its root.
 * @property {string} basePath Path prefix of this build's site, or `""` when
 *   it is served from the root of its origin.
 * @property {string} outputDirectory Directory the build is exported to,
 *   relative to the project root. Every origin has its own: `out` for the
 *   English origin, with a site under a prefix inside it, and `out-<locale>`
 *   for a locale on an origin of its own.
 */

/**
 * @typedef {object} Link
 * @property {"page" | "file" | "external"} kind A page of this site, a file
 *   of `public/`, or anything else.
 * @property {string} href Root-relative path for a page or a file, the
 *   unchanged target otherwise.
 */

/** @type {Locale} */
export const DEFAULT_LOCALE = "en";

/** @type {Readonly<Record<Locale, LocaleDefinition>>} */
export const LOCALES = Object.freeze({
  en: {
    id: "en",
    languageTag: "en",
    openGraphLocale: "en_US",
    name: "English",
    script: /\p{Script=Latin}/u,
    restrictedNetwork: false,
  },
  "zh-cn": {
    id: "zh-cn",
    languageTag: "zh-CN",
    openGraphLocale: "zh_CN",
    name: "简体中文",
    script: /\p{Script=Han}/u,
    restrictedNetwork: true,
  },
});

/**
 * Language tag of the texts an element renders in a build of `locale`, for
 * its `lang` attribute: the tag of the locale when one of the texts is
 * written in its script, the English tag otherwise. `undefined` in the
 * English build, where no element carries the attribute.
 *
 * @param {readonly string[]} texts The strings the element renders.
 * @param {Locale} locale
 * @returns {string | undefined}
 */
export function textLanguageTag(texts, locale) {
  if (locale === DEFAULT_LOCALE) {
    return undefined;
  }
  return texts.some((text) => LOCALES[locale].script.test(text))
    ? LOCALES[locale].languageTag
    : LOCALES[DEFAULT_LOCALE].languageTag;
}

/**
 * Top-level directories of `public/`. A site served under a prefix does not
 * carry its own copy: these paths always resolve at the root of the origin.
 */
export const SHARED_PUBLIC_DIRECTORIES = Object.freeze([
  ".well-known",
  "_optimized",
  "agent-logos",
  "images",
  "resources",
  "schemas",
]);

/**
 * @param {unknown} value
 * @returns {value is Locale}
 */
export function isLocale(value) {
  return typeof value === "string" && Object.hasOwn(LOCALES, value);
}

/**
 * Whether a root-relative path addresses a file of `public/`, which is served
 * from the root of the origin and not from under a locale prefix.
 *
 * @param {string} path
 */
export function isSharedPublicPath(path) {
  return SHARED_PUBLIC_DIRECTORIES.some((directory) =>
    path.startsWith(`/${directory}/`),
  );
}

/**
 * Absolute URL of a page of a site. The root page of a site served under a
 * prefix is the prefix itself, without a trailing slash.
 *
 * @param {string} path Root-relative path of the page without base path.
 * @param {string} siteUrl Base URL of the site.
 */
export function pageUrl(path, siteUrl) {
  return new URL(`${siteUrl}${path.replace(/^\/(?=$|[?#])/, "")}`).href;
}

/**
 * Public URL of a locale's sitemap, or `null` for a locale that is not
 * published. The sitemap of a site under a prefix is served from the root of
 * the origin as `sitemap-<locale>.xml`, because a sitemap covers the URLs
 * below its own directory and the root page of that site is not below it.
 *
 * @param {Locale} locale
 * @param {SiteUrls} urls
 */
export function sitemapUrl(locale, urls) {
  const url = urls[locale];
  if (url === null) {
    return null;
  }
  const { origin, pathname } = new URL(url);
  return pathname === "/"
    ? `${origin}/sitemap.xml`
    : `${origin}/sitemap-${locale}.xml`;
}

/**
 * Public URLs of the sitemaps an origin serves, which its `robots.txt`
 * lists: those of the published locales whose site is on that origin.
 *
 * @param {string} origin
 * @param {SiteUrls} urls
 * @returns {string[]}
 */
export function originSitemapUrls(origin, urls) {
  return Object.keys(LOCALES)
    .map((locale) => sitemapUrl(locale, urls))
    .filter((url) => url !== null && new URL(url).origin === origin);
}

/**
 * Origins that authored content uses for absolute links into the site.
 */
export const SOURCE_ORIGINS = Object.freeze([
  "https://chillicream.com",
  "https://www.chillicream.com",
]);

/**
 * Classifies a link target that was written for the English site, so a site
 * in another locale can address its own page or the shared file instead. An
 * absolute URL on the English origin or on one of {@link SOURCE_ORIGINS}
 * counts as a link into the site.
 *
 * @param {string} href
 * @param {Site} site
 * @returns {Link}
 */
export function resolveLink(href, site) {
  let path = href;
  if (/^https?:\/\//i.test(href)) {
    let url;
    try {
      url = new URL(href);
    } catch {
      return { kind: "external", href };
    }
    const origins = [...SOURCE_ORIGINS, new URL(site.urls.en).origin];
    if (!origins.includes(url.origin)) {
      return { kind: "external", href };
    }
    path = `${url.pathname}${url.search}${url.hash}`;
  } else if (!href.startsWith("/") || href.startsWith("//")) {
    return { kind: "external", href };
  }

  return { kind: isSharedPublicPath(path) ? "file" : "page", href: path };
}

/**
 * Path of a search hit inside a site, without the base path, or `null` for a
 * hit that is not a page of the site: a URL outside the base path, or a page
 * of the site another locale has under a prefix of the same origin. The
 * origin of the hit is not compared, because a preview or a dev server
 * searches the index that was crawled from the production site.
 *
 * @param {string} hitUrl URL of the hit as the index stores it.
 * @param {Pick<Site, "locale" | "origin" | "basePath">} site
 * @returns {string | null}
 */
export function searchHitPath(hitUrl, site) {
  let url;
  try {
    url = new URL(hitUrl, site.origin);
  } catch {
    return null;
  }
  if (!/^https?:$/.test(url.protocol)) {
    return null;
  }

  const isAtOrBelow = (prefix) =>
    url.pathname === prefix || url.pathname.startsWith(`${prefix}/`);
  const otherSites = Object.keys(LOCALES)
    .filter((locale) => locale !== site.locale && locale !== DEFAULT_LOCALE)
    .map((locale) => `/${locale}`);
  if (
    (site.basePath !== "" && !isAtOrBelow(site.basePath)) ||
    otherSites.some(isAtOrBelow)
  ) {
    return null;
  }

  const path = url.pathname.slice(site.basePath.length) || "/";
  return `${path}${url.search}${url.hash}`;
}

/**
 * The environment variables that configure a build. Each one is read through
 * a literal `process.env` member, because Next.js inlines `NEXT_PUBLIC_`
 * values into client code only for that form.
 */
export function readEnvironment() {
  return {
    locale: process.env.NEXT_PUBLIC_SITE_LOCALE,
    siteUrl: process.env.NEXT_PUBLIC_SITE_URL,
    zhCnUrl: process.env.NEXT_PUBLIC_SITE_URL_ZH_CN,
    publishZhCn: process.env.NEXT_PUBLIC_PUBLISH_ZH_CN,
    noindex: process.env.NEXT_PUBLIC_NOINDEX,
    development: process.env.NODE_ENV === "development",
    port: process.env.PORT,
  };
}

/**
 * Resolves the site a build produces from the environment:
 *
 * - `NEXT_PUBLIC_SITE_LOCALE`: the locale to render, `en` when unset.
 * - `NEXT_PUBLIC_SITE_URL`: origin of the English site.
 * - `NEXT_PUBLIC_SITE_URL_ZH_CN`: base URL of the Chinese site,
 *   `<NEXT_PUBLIC_SITE_URL>/zh-cn` when unset. An origin without a path makes
 *   the Chinese site a standalone site at the root of that origin.
 * - `NEXT_PUBLIC_PUBLISH_ZH_CN`: `true` publishes the Chinese locale. It is
 *   the only switch for that.
 *
 * @returns {Site}
 */
export function resolveSite(environment = readEnvironment()) {
  const locale = environment.locale ?? DEFAULT_LOCALE;
  if (!isLocale(locale)) {
    throw new Error(
      `NEXT_PUBLIC_SITE_LOCALE must be one of ${Object.keys(LOCALES).join(", ")}. Received: ${JSON.stringify(locale)}`,
    );
  }

  const urls = resolveSiteUrls(environment);
  const url = urls[locale];
  if (url === null) {
    throw new Error(
      `The locale "${locale}" is not published. Set NEXT_PUBLIC_PUBLISH_ZH_CN=true to build it.`,
    );
  }

  const { origin, pathname } = new URL(url);
  const basePath = pathname === "/" ? "" : pathname;
  return {
    locale,
    urls,
    url,
    origin,
    basePath,
    outputDirectory:
      origin === new URL(urls.en).origin ? `out${basePath}` : `out-${locale}`,
  };
}

/**
 * Base URL of each locale's site without a trailing slash, or `null` for a
 * locale that is not published.
 *
 * @returns {SiteUrls}
 */
export function resolveSiteUrls(environment = readEnvironment()) {
  const englishUrl = resolveEnglishUrl(environment);
  return {
    en: englishUrl,
    "zh-cn":
      environment.publishZhCn === "true"
        ? resolveLocaleUrl(
            "NEXT_PUBLIC_SITE_URL_ZH_CN",
            environment.zhCnUrl ?? `${englishUrl}/zh-cn`,
            "zh-cn",
            englishUrl,
          )
        : null,
  };
}

/**
 * Resolution order of the English site's origin:
 * 1. `NEXT_PUBLIC_SITE_URL` (preview/staging deployments).
 * 2. The local dev origin while running `next dev`, so links point at localhost
 *    instead of production (port matches the `dev` script's `-p 3002`).
 * 3. The production site.
 *
 * @param {ReturnType<typeof readEnvironment>} environment
 */
function resolveEnglishUrl(environment) {
  const value =
    environment.siteUrl ??
    (environment.development
      ? `http://localhost:${environment.port ?? 3002}`
      : "https://chillicream.com");
  const url = parseHttpUrl("NEXT_PUBLIC_SITE_URL", value);

  if (
    url.username ||
    url.password ||
    url.pathname !== "/" ||
    url.search ||
    url.hash
  ) {
    throw new Error(
      `NEXT_PUBLIC_SITE_URL must be an origin without credentials, a path, a query, or a fragment. Received: ${JSON.stringify(value)}`,
    );
  }

  return url.origin;
}

/**
 * A locale's site is either under `/<locale>` of the English origin or at the
 * root of an origin of its own. Nothing else is accepted.
 *
 * @param {string} name
 * @param {string} value
 * @param {Locale} locale
 * @param {string} englishUrl
 */
function resolveLocaleUrl(name, value, locale, englishUrl) {
  const url = parseHttpUrl(name, value);

  if (url.username || url.password || url.search || url.hash) {
    throw new Error(
      `${name} must be a URL without credentials, a query, or a fragment. Received: ${JSON.stringify(value)}`,
    );
  }

  const pathname = url.pathname.replace(/\/+$/, "");
  const expected = url.origin === englishUrl ? `/${locale}` : "";
  if (pathname !== expected) {
    throw new Error(
      `${name} must be ${englishUrl}/${locale} or an origin of its own without a path. Received: ${JSON.stringify(value)}`,
    );
  }

  return `${url.origin}${pathname}`;
}

/**
 * @param {string} name
 * @param {string} value
 */
function parseHttpUrl(name, value) {
  let url;
  try {
    url = new URL(value);
  } catch {
    throw new Error(
      `${name} must be a valid absolute URL. Received: ${JSON.stringify(value)}`,
    );
  }

  if (!/^https?:$/.test(url.protocol)) {
    throw new Error(
      `${name} must use http or https. Received: ${JSON.stringify(value)}`,
    );
  }

  return url;
}
