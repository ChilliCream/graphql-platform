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
 */

/**
 * @typedef {object} Site
 * @property {Locale} locale The locale this build renders.
 * @property {Record<Locale, string | null>} urls Base URL of each locale's
 *   site without a trailing slash, or `null` for a locale that is not published.
 * @property {string} url Base URL of this build's site. It carries a path
 *   when the site is served under a prefix.
 * @property {string} origin Origin of this build's site. The files of
 *   `public/` are served from its root.
 * @property {string} basePath Path prefix of this build's site, or `""` when
 *   it is served from the root of its origin.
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
  },
  "zh-cn": {
    id: "zh-cn",
    languageTag: "zh-CN",
    openGraphLocale: "zh_CN",
    name: "简体中文",
  },
});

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
 * Module resolution order of a build for a locale other than the default: a
 * file named `<name>.<locale>.ts` replaces its sibling `<name>.ts`.
 *
 * @param {Locale} locale
 */
export function localeResolveExtensions(locale) {
  const base = [".tsx", ".ts", ".jsx", ".js", ".mjs", ".json", ".node"];
  return [`.${locale}.tsx`, `.${locale}.ts`, ...base];
}

/**
 * The environment variables that configure a build. Each one is read through
 * a literal `process.env` member, because Next.js inlines `NEXT_PUBLIC_`
 * values into client code only for that form.
 */
function readEnvironment() {
  return {
    locale: process.env.NEXT_PUBLIC_SITE_LOCALE,
    siteUrl: process.env.NEXT_PUBLIC_SITE_URL,
    zhCnUrl: process.env.NEXT_PUBLIC_SITE_URL_ZH_CN,
    publishZhCn: process.env.NEXT_PUBLIC_PUBLISH_ZH_CN,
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
  return {
    locale,
    urls,
    url,
    origin,
    basePath: pathname === "/" ? "" : pathname,
  };
}

/**
 * Base URL of each locale's site without a trailing slash, or `null` for a
 * locale that is not published.
 *
 * @returns {Record<Locale, string | null>}
 */
export function resolveSiteUrls(environment = readEnvironment()) {
  const englishUrl = resolveEnglishUrl(environment);
  return {
    en: englishUrl,
    "zh-cn":
      environment.publishZhCn === "true"
        ? resolveBaseUrl(
            "NEXT_PUBLIC_SITE_URL_ZH_CN",
            environment.zhCnUrl ?? `${englishUrl}/zh-cn`,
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
 * @param {string} name
 * @param {string} value
 */
function resolveBaseUrl(name, value) {
  const url = parseHttpUrl(name, value);

  if (url.username || url.password || url.search || url.hash) {
    throw new Error(
      `${name} must be a URL without credentials, a query, or a fragment. Received: ${JSON.stringify(value)}`,
    );
  }

  return `${url.origin}${url.pathname.replace(/\/+$/, "")}`;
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
