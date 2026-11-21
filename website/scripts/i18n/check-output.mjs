#!/usr/bin/env node
// Checks the built output against docs/website-i18n.md:
//
//   node scripts/i18n/check-output.mjs
//
// While a locale is not published, nothing of it may exist in the output and
// the English site may not refer to it. While it is published, its site has
// the routes of the English site, and every page carries the language, the
// notice, the canonical URL and the sitemap membership of its translation
// status. A page of a site under a prefix links to no page outside of it.
//
// Directories, sitemap files and URLs come from the site each locale
// resolves to, so the script checks a site under a prefix and a site on an
// origin of its own alike. It lists every problem and exits with 1 when
// there is one.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
import { parse } from "node-html-parser";
import {
  DEFAULT_LOCALE,
  isSharedPublicPath,
  LOCALES,
  pageUrl,
  readEnvironment,
  resolveSite,
  resolveSiteUrls,
  sitemapUrl,
} from "../../src/i18n/config.mjs";
import {
  canonicalTarget,
  isTranslatedRoute,
  REDIRECT_ROUTES,
} from "../../src/i18n/translations.mjs";
import { isNotFoundRoute, listSiteRoutes } from "../built-pages.mjs";
import { parseSitemapUrls } from "../parse-sitemap.mjs";
import { loadEnvironment, obsoleteOutputs } from "./outputs.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

/** Markup that advertises another locale. */
const LOCALE_ADVERTISEMENT = [
  'link[rel="alternate"][hreflang]',
  'meta[property="og:locale:alternate"]',
  "[data-language-switcher]",
].join(",");

const ENGLISH_TAG = LOCALES[DEFAULT_LOCALE].languageTag;

/**
 * @typedef {ReturnType<typeof readEnvironment>} Environment
 * @typedef {import("../../src/i18n/config.mjs").Site} Site
 * @typedef {import("../../src/i18n/config.mjs").Locale} Locale
 */

/**
 * The problems of the built output of a project, as messages. Empty when the
 * output is what the configuration of the environment calls for.
 *
 * @param {string} projectRoot
 * @param {Environment} environment
 * @returns {Promise<string[]>}
 */
export async function checkOutput(projectRoot, environment) {
  const urls = resolveSiteUrls(environment);
  const english = resolveSite({ ...environment, locale: DEFAULT_LOCALE });
  const problems = [];

  for (const locale of Object.keys(LOCALES)) {
    if (locale === DEFAULT_LOCALE) {
      continue;
    }
    const site =
      urls[locale] === null ? null : resolveSite({ ...environment, locale });
    for (const output of obsoleteOutputs(projectRoot, locale, site)) {
      if (fs.existsSync(output)) {
        problems.push(
          site === null
            ? `${relative(projectRoot, output)} exists, but the locale "${locale}" is not published.`
            : `${relative(projectRoot, output)} exists, but the "${locale}" site is built to ${site.outputDirectory}.`,
        );
      }
    }
    problems.push(
      ...(site === null
        ? await checkUnpublished(projectRoot, english, locale)
        : await checkPublished(projectRoot, english, site)),
    );
  }

  problems.push(...checkRobots(projectRoot, english, urls));

  return problems;
}

/**
 * The English site may not refer to a locale that is not published.
 *
 * @param {string} projectRoot
 * @param {Site} english
 * @param {Locale} locale
 */
async function checkUnpublished(projectRoot, english, locale) {
  const problems = [];
  // A path under the locale's prefix, written root-relative or on the
  // English origin. A path of that name on another host is not a reference.
  const reference = new RegExp(
    `(?:^|["'=(\\s>]|${escapeRegExp(english.origin)})/${escapeRegExp(locale)}(?=[/"'?#\\s)<]|$)`,
    "m",
  );
  const root = path.join(projectRoot, english.outputDirectory);

  const sitemap = path.resolve(root, sitemapFile(projectRoot, english));
  if (
    fs.existsSync(sitemap) &&
    reference.test(fs.readFileSync(sitemap, "utf8"))
  ) {
    problems.push(
      `${relative(projectRoot, sitemap)} refers to the "${locale}" site, which is not published.`,
    );
  }

  for (const route of await listSiteRoutes(projectRoot, english)) {
    const html = readPage(projectRoot, english, route);
    if (
      reference.test(html) ||
      parse(html).querySelector(LOCALE_ADVERTISEMENT) !== null
    ) {
      problems.push(
        `${route}: the English page refers to the "${locale}" site, which is not published.`,
      );
    }
  }

  return problems;
}

/**
 * `robots.txt` of the English origin names no sitemap other than those of
 * the published locales.
 *
 * @param {string} projectRoot
 * @param {Site} english
 * @param {import("../../src/i18n/config.mjs").SiteUrls} urls
 */
function checkRobots(projectRoot, english, urls) {
  const file = path.join(projectRoot, english.outputDirectory, "robots.txt");
  if (!fs.existsSync(file)) {
    return [`${relative(projectRoot, file)} does not exist.`];
  }
  const published = Object.keys(LOCALES).map((locale) =>
    sitemapUrl(locale, urls),
  );
  return [...fs.readFileSync(file, "utf8").matchAll(/^Sitemap:\s*(\S+)/gim)]
    .map((match) => match[1])
    .filter((url) => !published.includes(url))
    .map(
      (url) =>
        `${relative(projectRoot, file)} names the sitemap ${url}, which no published locale has.`,
    );
}

/**
 * A published locale mirrors the English site, and each of its pages follows
 * from its translation status.
 *
 * @param {string} projectRoot
 * @param {Site} english
 * @param {Site} site
 */
async function checkPublished(projectRoot, english, site) {
  const problems = [];
  const { locale } = site;
  const languageTag = LOCALES[locale].languageTag;

  if (!fs.existsSync(path.join(projectRoot, site.outputDirectory))) {
    return [
      `${site.outputDirectory} does not exist, but the locale "${locale}" is published.`,
    ];
  }

  const englishRoutes = new Set(await listSiteRoutes(projectRoot, english));
  const routes = await listSiteRoutes(projectRoot, site);
  for (const route of routes) {
    if (!englishRoutes.has(route)) {
      problems.push(
        `${route}: the "${locale}" site has a route the English site does not have.`,
      );
    }
  }
  for (const route of englishRoutes) {
    if (!routes.includes(route)) {
      problems.push(
        `${route}: the "${locale}" site misses this route of the English site.`,
      );
    }
  }

  const englishSitemap = readSitemap(projectRoot, english, problems);
  const sitemap = readSitemap(projectRoot, site, problems);
  for (const route of sitemap) {
    if (!routes.includes(route)) {
      problems.push(
        `${route}: the "${locale}" sitemap lists a route the site does not have.`,
      );
    }
  }

  for (const route of routes.filter((route) => englishRoutes.has(route))) {
    const html = readPage(projectRoot, site, route);
    const page = parse(html);
    const fail = (message) => problems.push(`${route}: ${message}`);

    if (REDIRECT_ROUTES.includes(route)) {
      if (!isRedirectPage(page, html)) {
        fail(
          "the route is listed in REDIRECT_ROUTES, but its page does not redirect.",
        );
      }
      continue;
    }

    const language = page.querySelector("html")?.getAttribute("lang");
    if (language !== languageTag) {
      fail(
        `<html lang> is ${JSON.stringify(language)}, expected "${languageTag}".`,
      );
    }

    const leaving = linksOutsideSite(page, site.basePath);
    if (leaving.length > 0) {
      fail(
        `these links leave the site under ${site.basePath}: ${leaving.join(", ")}. Link to a page with next/link or the design-system Link.`,
      );
    }

    const notices = page.querySelectorAll("[data-translation-notice]").length;
    if (isNotFoundRoute(route)) {
      if (notices > 0) {
        fail(
          "a 404 document shows the notice of a page that is not translated.",
        );
      }
      continue;
    }

    const canonical = readCanonical(page);
    const englishCanonical = readCanonical(
      parse(readPage(projectRoot, english, route)),
    );
    if (canonical === null || englishCanonical === null) {
      fail(
        canonical === null
          ? "the page has no canonical link, or more than one."
          : "the English page has no canonical link, or more than one.",
      );
      continue;
    }

    let translated;
    try {
      translated = isTranslatedRoute(route, locale, projectRoot);
    } catch (error) {
      fail(error.message);
      continue;
    }

    if (!translated) {
      if (notices !== 1) {
        fail(
          `the page is not translated and shows ${notices} notices, expected 1.`,
        );
      }
      if (page.querySelector(`body [lang="${ENGLISH_TAG}"]`) === null) {
        fail(
          `the page is not translated and its body has no element with lang="${ENGLISH_TAG}".`,
        );
      }
      if (canonical !== englishCanonical) {
        fail(
          `the page is not translated and its canonical URL is ${canonical}, expected ${englishCanonical}.`,
        );
      }
      if (sitemap.has(route)) {
        fail(
          `the page is not translated and is listed in the "${locale}" sitemap.`,
        );
      }
      continue;
    }

    if (notices > 0) {
      fail("the page is translated and shows the notice.");
    }
    const canonicalPath = routeOfUrl(englishCanonical, english);
    if (canonicalPath === null) {
      fail(
        `the canonical URL of the English page, ${englishCanonical}, is not a page of the English site.`,
      );
      continue;
    }
    const target = canonicalTarget(route, canonicalPath, locale, projectRoot);
    const expected = pageUrl(target.path, site.url);
    if (canonical !== expected) {
      fail(
        `the page is translated and its canonical URL is ${canonical}, expected ${expected}.`,
      );
    }
    if (sitemap.has(route) !== englishSitemap.has(route)) {
      fail(
        englishSitemap.has(route)
          ? `the page is translated and is missing from the "${locale}" sitemap.`
          : `the page is listed in the "${locale}" sitemap, but not in the English one.`,
      );
    }
  }

  return problems;
}

/**
 * The root-relative link targets of a page that are outside its site: not
 * below the prefix the site is served under, not a file of `public/`, which
 * every site of the origin shares, and not an asset of a build. A site at the
 * root of its origin has none.
 *
 * @param {ReturnType<typeof parse>} page
 * @param {string} basePath
 * @returns {string[]}
 */
function linksOutsideSite(page, basePath) {
  if (basePath === "") {
    return [];
  }
  const inside = (href) =>
    href === basePath ||
    ["/", "?", "#"].some((end) => href.startsWith(`${basePath}${end}`));
  const targets = page
    .querySelectorAll("[href]")
    .map((element) => element.getAttribute("href") ?? "")
    .filter(
      (href) =>
        href.startsWith("/") &&
        !href.startsWith("//") &&
        !inside(href) &&
        !isSharedPublicPath(href) &&
        !href.startsWith("/_next/"),
    );
  return [...new Set(targets)].sort();
}

/**
 * Path of a site's sitemap, relative to the output directory of the site.
 * The sitemap of a site under a prefix lies at the root of its origin.
 *
 * @param {string} projectRoot
 * @param {Site} site
 */
function sitemapFile(projectRoot, site) {
  const originRoot = path.join(
    projectRoot,
    site.outputDirectory.slice(
      0,
      site.outputDirectory.length - site.basePath.length,
    ),
  );
  return path.relative(
    path.join(projectRoot, site.outputDirectory),
    path.join(originRoot, new URL(sitemapUrl(site.locale, site.urls)).pathname),
  );
}

/**
 * The routes a site's sitemap lists. A missing sitemap and a URL outside the
 * site are reported as problems.
 *
 * @param {string} projectRoot
 * @param {Site} site
 * @param {string[]} problems
 * @returns {Set<string>}
 */
function readSitemap(projectRoot, site, problems) {
  const file = path.resolve(
    projectRoot,
    site.outputDirectory,
    sitemapFile(projectRoot, site),
  );
  if (!fs.existsSync(file)) {
    problems.push(`${relative(projectRoot, file)} does not exist.`);
    return new Set();
  }
  const routes = new Set();
  for (const url of parseSitemapUrls(fs.readFileSync(file, "utf8"))) {
    const route = routeOfUrl(url, site);
    if (route === null) {
      problems.push(
        `${relative(projectRoot, file)} lists ${url}, which is not a page of ${site.url}.`,
      );
    } else {
      routes.add(route);
    }
  }
  return routes;
}

/**
 * The route of a page of a site from its absolute URL, or `null` for a URL
 * outside the site.
 *
 * @param {string} url
 * @param {Site} site
 */
function routeOfUrl(url, site) {
  const { origin, pathname } = new URL(url);
  if (origin !== site.origin) {
    return null;
  }
  const route = pathname.replace(/\/$/, "");
  if (route !== site.basePath && !route.startsWith(`${site.basePath}/`)) {
    return null;
  }
  return route.slice(site.basePath.length) || "/";
}

/**
 * @param {string} projectRoot
 * @param {Site} site
 * @param {string} route
 */
function readPage(projectRoot, site, route) {
  const root = path.join(projectRoot, site.outputDirectory);
  const file = [`${route}.html`, `${route}/index.html`]
    .map((candidate) => path.join(root, candidate))
    .find((candidate) => fs.existsSync(candidate));
  return fs.readFileSync(file, "utf8");
}

/** The canonical URL of a page, or `null` when it has none or several. */
function readCanonical(page) {
  const links = page.querySelectorAll('link[rel="canonical"]');
  return links.length === 1 ? (links[0].getAttribute("href") ?? null) : null;
}

/** Whether a page is what Next.js exports for a route that only redirects. */
function isRedirectPage(page, html) {
  return (
    page.querySelector("html")?.getAttribute("id") === "__next_error__" &&
    html.includes("NEXT_REDIRECT;")
  );
}

function relative(projectRoot, file) {
  return path.relative(projectRoot, file).split(path.sep).join("/");
}

function escapeRegExp(text) {
  return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  loadEnvironment(PROJECT_ROOT, false);
  const problems = await checkOutput(PROJECT_ROOT, readEnvironment());
  for (const problem of problems) {
    console.error(`[i18n] ${problem}`);
  }
  if (problems.length > 0) {
    console.error(`[i18n] The output has ${problems.length} problem(s).`);
    process.exit(1);
  }
  console.log("[i18n] The output matches the configuration.");
}
