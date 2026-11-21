// Environment and output directories of the locale builds. Every origin has
// one output directory: docs/website-i18n.md describes the layout.
import fs from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { SHARED_PUBLIC_DIRECTORIES } from "../../src/i18n/config.mjs";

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
    if (
      entry.isDirectory() &&
      !SHARED_PUBLIC_DIRECTORIES.includes(entry.name)
    ) {
      throw new Error(
        `public/${entry.name} is not listed in SHARED_PUBLIC_DIRECTORIES ` +
          `(src/i18n/config.mjs). Add it, so URLs into it resolve at the root of the origin.`,
      );
    }
    fs.rmSync(path.join(siteRoot, entry.name), {
      recursive: true,
      force: true,
    });
  }
  fs.rmSync(path.join(siteRoot, "robots.txt"), { force: true });
  fs.renameSync(
    path.join(siteRoot, "sitemap.xml"),
    path.join(projectRoot, "out", `sitemap-${site.locale}.xml`),
  );
}
