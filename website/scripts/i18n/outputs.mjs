// Environment and output directories of the locale builds. Every origin has
// one output directory: docs/website-i18n.md describes the layout.
import fs from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { parse } from "node-html-parser";
import {
  DEFAULT_LOCALE,
  LOCALES,
  SHARED_PUBLIC_DIRECTORIES,
  SHARED_PUBLIC_FILES,
} from "../../src/i18n/config.mjs";

const require = createRequire(import.meta.url);
// `@next/env` is the loader Next.js itself uses, so it is taken from the
// installed Next.js and not from a version of its own.
const { loadEnvConfig } = createRequire(require.resolve("next/package.json"))(
  "@next/env",
);

/**
 * Loads the `.env*` files of the project into `process.env` as Next.js does.
 * A script calls this before it resolves the site, so it sees the settings
 * of the build it starts. Variables that are already set keep their value.
 *
 * @param {string} projectRoot
 * @param {boolean} development Whether to load the files of `next dev`.
 */
export function loadEnvironment(projectRoot, development) {
  loadEnvConfig(projectRoot, development, { info() {}, error: console.error });
}

/** Default port of each locale's dev server. */
const DEV_PORTS = { en: "3002", "zh-cn": "3003" };

/**
 * Port of each locale's dev server: `DEV_PORT_EN` and `DEV_PORT_ZH_CN`, or
 * the defaults. Both dev servers read the same two variables, so the
 * language switcher of one links to the other on whatever ports they run.
 *
 * @returns {Record<import("../../src/i18n/config.mjs").Locale, string>}
 */
export function devPorts(environment = process.env) {
  return {
    en: environment.DEV_PORT_EN || DEV_PORTS.en,
    "zh-cn": environment.DEV_PORT_ZH_CN || DEV_PORTS["zh-cn"],
  };
}

/**
 * What the dev server of a locale runs with: its port and the variables that
 * replace those of the `.env` files. Each server serves its locale from the
 * root of its own local origin, and both resolve the same two origins. The
 * Chinese server publishes Chinese for its own process. The English server
 * advertises Chinese only when the switch is on.
 *
 * @param {import("../../src/i18n/config.mjs").Locale} locale
 * @param {Record<import("../../src/i18n/config.mjs").Locale, string>} [ports]
 *   Port of each locale's dev server, see {@link devPorts}.
 * @returns {{ port: string, variables: Record<string, string> }}
 */
export function devEnvironment(locale, ports = devPorts()) {
  return {
    port: ports[locale],
    variables: {
      NEXT_PUBLIC_SITE_LOCALE: locale,
      NEXT_PUBLIC_SITE_URL: `http://localhost:${ports.en}`,
      NEXT_PUBLIC_SITE_URL_ZH_CN: `http://localhost:${ports["zh-cn"]}`,
      ...(locale === DEFAULT_LOCALE
        ? {}
        : { NEXT_PUBLIC_PUBLISH_ZH_CN: "true" }),
    },
  };
}

/**
 * Base URL of each locale's site as the English site in `out/` was built
 * with them, read from its root page: its own from the canonical link, and
 * that of another locale from the link of the language switcher, `null`
 * when the page has none. `null` when `out/` holds no English site.
 *
 * @param {string} projectRoot
 * @returns {import("../../src/i18n/config.mjs").SiteUrls | null}
 */
export function builtSiteUrls(projectRoot) {
  const file = path.join(projectRoot, "out", "index.html");
  if (!fs.existsSync(file)) {
    return null;
  }
  const page = parse(fs.readFileSync(file, "utf8"));
  const url = (selector) =>
    page.querySelector(selector)?.getAttribute("href")?.replace(/\/$/, "") ??
    null;
  return Object.fromEntries(
    Object.entries(LOCALES).map(([locale, { languageTag }]) => [
      locale,
      locale === DEFAULT_LOCALE
        ? url('link[rel="canonical"]')
        : url(`a[data-language-switcher][hreflang="${languageTag}"]`),
    ]),
  );
}

/**
 * What keeps a locale from being built on its own next to the English site
 * in `out/`, or `null` when nothing does. The English pages advertise the
 * site of the locale (language switcher, `hreflang`, `robots.txt`), so that
 * site is built, moved or removed only with the settings the English site
 * was built with. Everything else takes the full build.
 *
 * @param {string} projectRoot
 * @param {import("../../src/i18n/config.mjs").Locale} locale
 * @param {import("../../src/i18n/config.mjs").SiteUrls} urls The sites this
 *   build is configured with.
 * @returns {string | null}
 */
export function partialBuildProblem(projectRoot, locale, urls) {
  const built = builtSiteUrls(projectRoot);
  if (
    built === null ||
    (built[DEFAULT_LOCALE] === urls[DEFAULT_LOCALE] &&
      built[locale] === urls[locale])
  ) {
    return null;
  }
  const describe = (sites) =>
    `the English site at ${sites[DEFAULT_LOCALE]} and ` +
    (sites[locale] === null
      ? `no "${locale}" site`
      : `the "${locale}" site at ${sites[locale]}`);
  return (
    `The English site in out/ was built for ${describe(built)}. ` +
    `This build is configured for ${describe(urls)}. ` +
    "Its pages would advertise a site that does not exist, or none where one does. " +
    "Run the full build to change what is published or where: npm run build"
  );
}

/**
 * Output a locale can have: its directory under the English site with its
 * sitemap next to it, and the directory of an origin of its own.
 *
 * @param {string} projectRoot
 * @param {import("../../src/i18n/config.mjs").Locale} locale
 */
function localeOutputs(projectRoot, locale) {
  return {
    prefixed: [
      path.join(projectRoot, "out", locale),
      path.join(projectRoot, "out", `sitemap-${locale}.xml`),
    ],
    standalone: [path.join(projectRoot, `out-${locale}`)],
  };
}

/**
 * Removes what an earlier build of a locale left in a place the current
 * configuration does not use, so no output of an old layout is published.
 *
 * @param {string} projectRoot
 * @param {import("../../src/i18n/config.mjs").Locale} locale
 * @param {import("../../src/i18n/config.mjs").Site | null} site The locale's
 *   site, or `null` when the locale is not published.
 */
export function removeObsoleteOutput(projectRoot, locale, site) {
  for (const target of obsoleteOutputs(projectRoot, locale, site)) {
    fs.rmSync(target, { recursive: true, force: true });
  }
}

/**
 * The outputs of a locale that the current configuration does not use.
 *
 * @param {string} projectRoot
 * @param {import("../../src/i18n/config.mjs").Locale} locale
 * @param {import("../../src/i18n/config.mjs").Site | null} site The locale's
 *   site, or `null` when the locale is not published.
 */
export function obsoleteOutputs(projectRoot, locale, site) {
  const outputs = localeOutputs(projectRoot, locale);
  return [
    ...(site?.basePath ? [] : outputs.prefixed),
    ...(site && !site.basePath ? [] : outputs.standalone),
  ];
}

/**
 * Removes the copy of a file or a directory of `public/` from the export of
 * a site: the files `public/` holds, and the directories that are empty
 * without them. Whatever else lies in such a directory stays. `/resources`
 * is a route as well, and its share card and payloads are exported into the
 * directory of that name.
 *
 * @param {string} source Path in `public/`.
 * @param {string} copy The same path in the export.
 */
function removeCopy(source, copy) {
  if (!fs.statSync(source).isDirectory()) {
    fs.rmSync(copy, { force: true });
    return;
  }
  if (!fs.existsSync(copy)) {
    return;
  }
  for (const name of fs.readdirSync(source)) {
    removeCopy(path.join(source, name), path.join(copy, name));
  }
  if (fs.readdirSync(copy).length === 0) {
    fs.rmdirSync(copy);
  }
}

/**
 * Finishes the export of a site under a prefix. The files Next.js copied
 * from `public/` are removed, because the origin serves them from its root.
 * `robots.txt` is removed, because crawlers read it only there. The sitemap
 * moves to the root of the origin, because a sitemap covers the URLs below
 * its own directory and the root page of the site is not below it.
 *
 * @param {string} projectRoot
 * @param {import("../../src/i18n/config.mjs").Site} site
 */
export function finishPrefixedSite(projectRoot, site) {
  const siteRoot = path.join(projectRoot, site.outputDirectory);
  const publicRoot = path.join(projectRoot, "public");
  for (const entry of fs.readdirSync(publicRoot, { withFileTypes: true })) {
    const [inventory, name] = entry.isDirectory()
      ? [SHARED_PUBLIC_DIRECTORIES, "SHARED_PUBLIC_DIRECTORIES"]
      : [SHARED_PUBLIC_FILES, "SHARED_PUBLIC_FILES"];
    // A hidden file (`.DS_Store`) is no file of the site and is only removed.
    const hidden = entry.isFile() && entry.name.startsWith(".");
    if (!hidden && !inventory.includes(entry.name)) {
      throw new Error(
        `public/${entry.name} is not listed in ${name} ` +
          `(src/i18n/config.mjs). Add it, so URLs into it resolve at the root of the origin.`,
      );
    }
    removeCopy(
      path.join(publicRoot, entry.name),
      path.join(siteRoot, entry.name),
    );
  }
  fs.rmSync(path.join(siteRoot, "robots.txt"), { force: true });
  fs.renameSync(
    path.join(siteRoot, "sitemap.xml"),
    path.join(projectRoot, "out", `sitemap-${site.locale}.xml`),
  );
}
