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
// Both pages of a route of the locale's sitemap carry the same
// alternate-language links, and no other page carries one. `og:locale` and
// the language of the page node follow the status, the feed of the locale
// lists translated posts only, and the site has no Markdown export. A page of
// a site on a restricted network loads nothing from another host. The
// `robots.txt` of each origin lists the sitemaps of its sites. A preview
// deployment (NEXT_PUBLIC_NOINDEX=true) has no alternate-language link and
// lists no sitemap.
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
  originSitemapUrls,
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
  translatedStringSet,
} from "../../src/i18n/translations.mjs";
import { isNotFoundRoute, listSiteRoutes } from "../built-pages.mjs";
import { parseSitemapUrls } from "../parse-sitemap.mjs";
import { listRoutes } from "../../src/i18n/routes.mjs";
import { loadEnvironment, obsoleteOutputs } from "./outputs.mjs";
import { flatten, loadStrings } from "./string-set.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

/** Markup that exists only while another locale is published. */
const LOCALE_ADVERTISEMENT = [
  'link[rel="alternate"][hreflang]',
  'meta[property="og:locale"]',
  'meta[property="og:locale:alternate"]',
  "[data-language-switcher]",
].join(",");

const ENGLISH_TAG = LOCALES[DEFAULT_LOCALE].languageTag;
const ENGLISH_OPEN_GRAPH_LOCALE = LOCALES[DEFAULT_LOCALE].openGraphLocale;

/**
 * The attributes whose URL a browser requests while it loads the page, by
 * the selector of the elements that carry them. A link to click and a URL in
 * text, in code or in a script are not among them.
 */
const LOADED_URLS = [
  ["[src]", "src"],
  ["[srcset]", "srcset"],
  ["link[imagesrcset]", "imagesrcset"],
  ["video[poster]", "poster"],
  ["object[data]", "data"],
  ["image[href], use[href]", "href"],
];

/** The `rel` values of a `<link>` that loads its `href` or connects to it. */
const LOADING_RELATIONS = new Set([
  "apple-touch-icon",
  "dns-prefetch",
  "icon",
  "manifest",
  "modulepreload",
  "preconnect",
  "prefetch",
  "preload",
  "stylesheet",
]);

/** The routes of the 404 document Next.js exports for the root of a site. */
const ROOT_NOT_FOUND_ROUTES = ["/404", "/_not-found"];

/** End of the `@id` of the node that describes the page itself. */
const PAGE_NODE = "#webpage";

/**
 * A string set of a client component that every page ships, the navigation
 * drawer. Its strings tell the client JavaScript of the locales apart.
 */
const CLIENT_STRING_SET = "src/components/MobileDrawer.strings.ts";
const SHARE_CARD = /(?:^|\/)opengraph-image(?:-[^/]+)?$/;

const FEED_PATH = "/blog/rss.xml";
const FEED_LINK = 'link[rel="alternate"][type="application/rss+xml"]';
const INDEXNOW_MANIFEST = "out/indexnow-manifest.json";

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
  const noindex = environment.noindex === "true";
  const origins = [english];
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
        : await checkPublished(projectRoot, english, site, noindex)),
    );
    if (site !== null && site.origin !== english.origin) {
      origins.push(site);
    }
  }

  for (const site of origins) {
    problems.push(...checkRobots(projectRoot, site, noindex));
  }
  problems.push(...(await checkInventory(projectRoot, english)));

  return problems;
}

/**
 * The English site has exactly the routes of the inventory, and the 404
 * document of its root. The link resolver and the translation status answer
 * from the inventory, so a route that only one of the two has would be a
 * link that passes and leads nowhere, or a page without a status.
 *
 * @param {string} projectRoot
 * @param {Site} english
 */
async function checkInventory(projectRoot, english) {
  const root = path.join(projectRoot, english.outputDirectory);
  if (!fs.existsSync(root)) {
    return [`${english.outputDirectory} does not exist.`];
  }
  const built = (await listSiteRoutes(projectRoot, english)).filter(
    (route) => !ROOT_NOT_FOUND_ROUTES.includes(route),
  );
  const inventory = listRoutes(projectRoot);
  return [
    ...built
      .filter((route) => !inventory.includes(route))
      .map(
        (route) =>
          `${route}: the build exported this route, and the inventory of routes (src/i18n/routes.mjs) does not have it.`,
      ),
    ...inventory
      .filter((route) => !built.includes(route))
      .map(
        (route) =>
          `${route}: the inventory of routes (src/i18n/routes.mjs) has this route, and the build did not export it.`,
      ),
  ];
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
 * `robots.txt` of an origin lists exactly the sitemaps of the published
 * sites on that origin, and none in a preview deployment.
 *
 * @param {string} projectRoot
 * @param {Site} site A site at the root of the origin.
 * @param {boolean} noindex
 */
function checkRobots(projectRoot, site, noindex) {
  const file = path.join(projectRoot, site.outputDirectory, "robots.txt");
  if (!fs.existsSync(file)) {
    return [`${relative(projectRoot, file)} does not exist.`];
  }
  const expected = noindex ? [] : originSitemapUrls(site.origin, site.urls);
  const listed = [
    ...fs.readFileSync(file, "utf8").matchAll(/^Sitemap:\s*(\S+)/gim),
  ].map((match) => match[1]);
  return [
    ...listed
      .filter((url) => !expected.includes(url))
      .map(
        (url) =>
          `${relative(projectRoot, file)} names the sitemap ${url}, ` +
          (noindex
            ? "but a preview deployment lists none."
            : "which no published site of its origin has."),
      ),
    ...expected
      .filter((url) => !listed.includes(url))
      .map(
        (url) =>
          `${relative(projectRoot, file)} does not name the sitemap ${url}.`,
      ),
  ];
}

/**
 * A published locale mirrors the English site, and each of its pages follows
 * from its translation status.
 *
 * @param {string} projectRoot
 * @param {Site} english
 * @param {Site} site
 * @param {boolean} noindex Whether the output is a preview deployment.
 */
async function checkPublished(projectRoot, english, site, noindex) {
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

  // The URL of a page under a prefix is on the English origin and reads as
  // an English route, so only the routes of the site tell it apart.
  const englishSitemap = readSitemap(projectRoot, english, problems);
  for (const route of englishSitemap) {
    if (!englishRoutes.has(route)) {
      problems.push(
        `${route}: the English sitemap lists a route the English site does not have.`,
      );
    }
  }
  const sitemap = readSitemap(projectRoot, site, problems);
  for (const route of sitemap) {
    if (!routes.includes(route)) {
      problems.push(
        `${route}: the "${locale}" sitemap lists a route the site does not have.`,
      );
    }
  }

  // Both pages of a translated route of the locale's sitemap carry these
  // links, and no other page carries one. A preview deployment has none.
  // A route that nothing renders is reported with its page below.
  const isTranslated = (route) => {
    try {
      return isTranslatedRoute(route, locale, projectRoot);
    } catch {
      return false;
    }
  };
  const eligible = new Set(
    noindex
      ? []
      : [...sitemap].filter(
          (route) => routes.includes(route) && isTranslated(route),
        ),
  );
  const alternatesOf = (route) =>
    eligible.has(route)
      ? {
          [ENGLISH_TAG]: pageUrl(route, english.url),
          [languageTag]: pageUrl(route, site.url),
          "x-default": pageUrl(route, english.url),
        }
      : {};
  const feedUrl = pageUrl(FEED_PATH, site.url);
  const feedItems = checkFeed(projectRoot, site, problems);
  problems.push(...checkExports(projectRoot, site));
  problems.push(...checkManifest(projectRoot, site));
  problems.push(...(await checkClientStrings(projectRoot, english, site)));
  problems.push(...checkShareCards(projectRoot, english, site));

  for (const route of englishRoutes) {
    if (REDIRECT_ROUTES.includes(route)) {
      continue;
    }
    const page = parse(readPage(projectRoot, english, route));
    const fail = (message) =>
      problems.push(`${route}: the English page ${message}`);
    checkAlternates(page, alternatesOf(route), fail);
    checkLanguage(
      page,
      { locale: ENGLISH_OPEN_GRAPH_LOCALE, alternateLocales: [] },
      ENGLISH_TAG,
      fail,
    );
  }

  for (const route of routes.filter((route) => englishRoutes.has(route))) {
    const html = readPage(projectRoot, site, route);
    const page = parse(html);
    const fail = (message) => problems.push(`${route}: ${message}`);

    if (LOCALES[locale].restrictedNetwork) {
      const hosts = loadedHosts(page, site);
      if (hosts.length > 0) {
        fail(
          `the page loads from ${hosts.join(", ")}. ` +
            `The "${locale}" site loads nothing from another host, because its readers cannot rely on one.`,
        );
      }
    }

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

    checkAlternates(page, alternatesOf(route), (message) =>
      fail(`the page ${message}`),
    );
    const feedLinks = page
      .querySelectorAll(FEED_LINK)
      .map((link) => link.getAttribute("href"));
    const expectedFeedLinks =
      route === "/blog" && feedItems > 0 ? [feedUrl] : [];
    if (feedLinks.join(" ") !== expectedFeedLinks.join(" ")) {
      fail(
        `the page links to the feeds [${feedLinks.join(", ")}], expected [${expectedFeedLinks.join(", ")}]. ` +
          `Only the blog index links to the feed of the "${locale}" site, while the feed has an item.`,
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

    checkLanguage(
      page,
      translated
        ? {
            locale: LOCALES[locale].openGraphLocale,
            alternateLocales: [ENGLISH_OPEN_GRAPH_LOCALE],
          }
        : { locale: ENGLISH_OPEN_GRAPH_LOCALE, alternateLocales: [] },
      translated ? languageTag : ENGLISH_TAG,
      (message) => fail(`the page ${message}`),
    );
    checkNodeUrls(page, [site, english], (message) =>
      fail(`the page ${message}`),
    );

    if (!translated) {
      if (notices !== 1) {
        fail(
          `the page is not translated and shows ${notices} notices, expected 1.`,
        );
      }
      // The element `RouteBody` puts around the English body. Any other
      // element in English, such as a link of the language switcher, does
      // not stand for it.
      const bodies = page.querySelectorAll("[data-untranslated-body]");
      if (
        bodies.length !== 1 ||
        bodies[0].getAttribute("lang") !== ENGLISH_TAG
      ) {
        fail(
          `the page is not translated and its body is not in one element with data-untranslated-body and lang="${ENGLISH_TAG}".`,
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
    if (normalizeUrl(canonical) !== normalizeUrl(expected)) {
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
 * The alternate-language links of a page are exactly the expected ones.
 *
 * @param {ReturnType<typeof parse>} page
 * @param {Record<string, string>} expected Absolute URL by `hreflang` value.
 * @param {(message: string) => void} fail
 */
function checkAlternates(page, expected, fail) {
  const describe = (links) =>
    links
      .map(([language, url]) => `${language}: ${normalizeUrl(url)}`)
      .sort()
      .join(", ") || "none";
  const actual = describe(
    page
      .querySelectorAll('link[rel="alternate"][hreflang]')
      .map((link) => [
        link.getAttribute("hreflang"),
        link.getAttribute("href") ?? "",
      ]),
  );
  if (actual !== describe(Object.entries(expected))) {
    fail(
      `has the alternate-language links ${actual}, expected ${describe(Object.entries(expected))}.`,
    );
  }
}

/**
 * `og:locale` of a page and the language of its page node in the structured
 * data are those of the language the page is rendered in, and the page node
 * has the URL of the canonical link. A page without structured data of its
 * own has only the first. Structured data without a page node, or with a
 * page node without a language, is a problem.
 *
 * @param {ReturnType<typeof parse>} page
 * @param {{ locale: string, alternateLocales: string[] }} openGraph
 * @param {string} languageTag
 * @param {(message: string) => void} fail
 */
function checkLanguage(page, openGraph, languageTag, fail) {
  const content = (property) =>
    page
      .querySelectorAll(`meta[property="${property}"]`)
      .map((meta) => meta.getAttribute("content"))
      .join(", ");
  const locale = content("og:locale");
  if (locale !== openGraph.locale) {
    fail(`has the og:locale "${locale}", expected "${openGraph.locale}".`);
  }
  const alternateLocales = content("og:locale:alternate");
  if (alternateLocales !== openGraph.alternateLocales.join(", ")) {
    fail(
      `has the og:locale:alternate "${alternateLocales}", expected "${openGraph.alternateLocales.join(", ")}".`,
    );
  }
  const node = readPageNode(page);
  if (node === undefined) {
    return;
  }
  if (node === null) {
    fail("has structured data without a page node (#webpage).");
    return;
  }
  if (node.inLanguage !== languageTag) {
    fail(
      node.inLanguage === undefined
        ? `has no inLanguage on its page node, expected "${languageTag}".`
        : `has the inLanguage "${node.inLanguage}" on its page node, expected "${languageTag}".`,
    );
  }
  // The page node describes the page the canonical link names.
  const canonical = readCanonical(page);
  if (canonical !== null) {
    for (const [name, value] of [
      ["url", node.url],
      ["@id", node["@id"].slice(0, -PAGE_NODE.length)],
    ]) {
      if (normalizeUrl(value ?? "") !== normalizeUrl(canonical)) {
        fail(
          `has the ${name} ${JSON.stringify(node[name])} on its page node, expected the canonical URL ${canonical}.`,
        );
      }
    }
  }
}

/**
 * A node of the structured data whose `url` is the page of its `@id` names
 * that page on the same site. The `@id` of a node is built on the canonical
 * URL of its route, so a `url` on the other site would describe one entity
 * with two addresses.
 *
 * @param {ReturnType<typeof parse>} page
 * @param {Site[]} sites The sites a URL can be on, a site under a prefix
 *   before the site at the root of its origin.
 * @param {(message: string) => void} fail
 */
function checkNodeUrls(page, sites, fail) {
  const script = page.querySelector("script#page-structured-data");
  if (script === null) {
    return;
  }
  const locate = (url) => {
    for (const site of sites) {
      const route = URL.canParse(url) ? routeOfUrl(url, site) : null;
      if (route !== null) {
        return { site, route };
      }
    }
    return null;
  };
  const visit = (value) => {
    if (Array.isArray(value)) {
      value.forEach(visit);
      return;
    }
    if (value === null || typeof value !== "object") {
      return;
    }
    const id = value["@id"];
    if (
      typeof id === "string" &&
      id.includes("#") &&
      typeof value.url === "string"
    ) {
      const node = locate(id.slice(0, id.indexOf("#")));
      const target = locate(value.url);
      if (
        node !== null &&
        target !== null &&
        node.route === target.route &&
        node.site !== target.site
      ) {
        fail(
          `has the url "${value.url}" on the node ${id} of its structured data, which is the page of that @id on the other site. Build the url of a route with canonicalUrl(), as schemaId() does.`,
        );
      }
    }
    Object.values(value).forEach(visit);
  };
  visit(JSON.parse(script.textContent));
}

/**
 * The page node in the structured data of a page: `undefined` for a page
 * without structured data of its own, `null` when that data has no page
 * node.
 *
 * @param {ReturnType<typeof parse>} page
 */
function readPageNode(page) {
  const script = page.querySelector("script#page-structured-data");
  if (script === null) {
    return undefined;
  }
  const graph = JSON.parse(script.textContent)["@graph"] ?? [];
  return graph.find((node) => node["@id"]?.endsWith(PAGE_NODE)) ?? null;
}

/**
 * The feed of a site in another locale lists translated posts only. Returns
 * the number of its items.
 *
 * @param {string} projectRoot
 * @param {Site} site
 * @param {string[]} problems
 */
function checkFeed(projectRoot, site, problems) {
  const file = path.join(projectRoot, site.outputDirectory, FEED_PATH);
  if (!fs.existsSync(file)) {
    problems.push(`${relative(projectRoot, file)} does not exist.`);
    return 0;
  }
  const links = [
    ...fs
      .readFileSync(file, "utf8")
      .matchAll(/<item>[\s\S]*?<link>([^<]*)<\/link>/g),
  ].map((match) => match[1].replaceAll("&amp;", "&"));
  for (const url of links) {
    const route = routeOfUrl(url, site);
    if (route === null) {
      problems.push(
        `${relative(projectRoot, file)} lists ${url}, which is not a page of ${site.url}.`,
      );
    } else if (!isTranslatedRoute(route, site.locale, projectRoot)) {
      problems.push(
        `${relative(projectRoot, file)} lists ${url}, which is not translated.`,
      );
    }
  }
  return links.length;
}

/**
 * A site in another locale has no `llms*.txt` and no Markdown sidecar, and
 * the IndexNow manifest names none of its pages.
 *
 * @param {string} projectRoot
 * @param {Site} site
 */
function checkExports(projectRoot, site) {
  const root = path.join(projectRoot, site.outputDirectory);
  const problems = fs
    .readdirSync(root, { recursive: true })
    .map((file) => `/${file.split(path.sep).join("/")}`)
    .filter(
      (file) =>
        /\/llms[^/]*\.txt$/.test(file) ||
        (file.endsWith(".md") && !isSharedPublicPath(file)),
    )
    .sort()
    .map(
      (file) =>
        `${site.outputDirectory}${file} exists, but the "${site.locale}" site has no llms file and no Markdown sidecar.`,
    );

  const manifest = path.join(projectRoot, INDEXNOW_MANIFEST);
  if (fs.existsSync(manifest)) {
    for (const url of Object.keys(
      JSON.parse(fs.readFileSync(manifest, "utf8")),
    )) {
      if (routeOfUrl(url, site) !== null) {
        problems.push(
          `${INDEXNOW_MANIFEST} names ${url}, a page of the "${site.locale}" site.`,
        );
      }
    }
  }
  return problems;
}

/**
 * The web manifest of a site starts at the root page of the site. Under a
 * prefix it names the prefix as its scope, because the default scope is the
 * directory of the start URL, which is the whole origin there.
 *
 * @param {string} projectRoot
 * @param {Site} site
 */
function checkManifest(projectRoot, site) {
  const file = path.join(
    projectRoot,
    site.outputDirectory,
    "manifest.webmanifest",
  );
  if (!fs.existsSync(file)) {
    return [`${relative(projectRoot, file)} does not exist.`];
  }
  const manifest = JSON.parse(fs.readFileSync(file, "utf8"));
  const expected = {
    start_url: site.basePath || "/",
    scope: site.basePath || undefined,
  };
  return Object.entries(expected)
    .filter(([key, value]) => manifest[key] !== value)
    .map(
      ([key, value]) =>
        `${relative(projectRoot, file)}: "${key}" is ${JSON.stringify(manifest[key])}, expected ${JSON.stringify(value)}.`,
    );
}

/**
 * The client JavaScript of each site carries the strings of its own locale
 * and not those of the other one. A build that resolved a string set to the
 * wrong file, or bundled both, renders the right text from the server and
 * would pass every check of the HTML.
 *
 * @param {string} projectRoot
 * @param {Site} english
 * @param {Site} site
 */
async function checkClientStrings(projectRoot, english, site) {
  const translation = translatedStringSet(CLIENT_STRING_SET, site.locale);
  const load = async (file) => {
    const absolute = path.join(projectRoot, file);
    return fs.existsSync(absolute)
      ? Object.fromEntries(
          flatten(
            await loadStrings(absolute, fs.readFileSync(absolute, "utf8")),
          ),
        )
      : null;
  };
  const source = await load(CLIENT_STRING_SET);
  const translated = await load(translation);
  const keys = Object.keys(source ?? {}).filter(
    (key) => translated?.[key] !== undefined && translated[key] !== source[key],
  );
  if (keys.length === 0) {
    return [
      `${CLIENT_STRING_SET} and ${translation} have no string that differs, so the client JavaScript of the two sites cannot be told apart. Name another string set of a client component in CLIENT_STRING_SET.`,
    ];
  }

  const problems = [];
  for (const [owner, own, other] of [
    [english, source, translated],
    [site, translated, source],
  ]) {
    const directory = path.join(
      projectRoot,
      owner.outputDirectory,
      "_next/static",
    );
    const scripts = fs.existsSync(directory)
      ? fs
          .readdirSync(directory, { recursive: true, withFileTypes: true })
          .filter((entry) => entry.isFile() && entry.name.endsWith(".js"))
          .map((entry) =>
            fs.readFileSync(path.join(entry.parentPath, entry.name), "utf8"),
          )
      : [];
    const ships = (text) => scripts.some((script) => script.includes(text));
    for (const key of keys) {
      if (!ships(own[key])) {
        problems.push(
          `${relative(projectRoot, directory)}: no script has ${JSON.stringify(own[key])}, the string "${key}" of ${CLIENT_STRING_SET} in the "${owner.locale}" site.`,
        );
      }
      if (ships(other[key])) {
        problems.push(
          `${relative(projectRoot, directory)}: a script has ${JSON.stringify(other[key])}, the string "${key}" of ${CLIENT_STRING_SET} in another locale. A page ships the strings of its own locale only.`,
        );
      }
    }
  }
  return problems;
}

/**
 * A share card carries English text in every locale, because its fonts have
 * no glyphs for another script. A site in another locale therefore has the
 * share cards of the English site, each one the same file at the same path.
 *
 * @param {string} projectRoot
 * @param {Site} english
 * @param {Site} site
 */
function checkShareCards(projectRoot, english, site) {
  const root = path.join(projectRoot, site.outputDirectory);
  const englishRoot = path.join(projectRoot, english.outputDirectory);
  const cards = (directory) =>
    fs
      .readdirSync(directory, { recursive: true, withFileTypes: true })
      .filter((entry) => entry.isFile() && SHARE_CARD.test(entry.name))
      .map((entry) =>
        path
          .relative(directory, path.join(entry.parentPath, entry.name))
          .split(path.sep)
          .join("/"),
      )
      // The site of another locale under a prefix is not part of this one.
      .filter((file) => !(file.split("/")[0] in LOCALES))
      .sort();
  const own = cards(root);
  return [
    ...own
      .filter((file) => {
        const card = path.join(englishRoot, file);
        return (
          !fs.existsSync(card) ||
          !fs.readFileSync(card).equals(fs.readFileSync(path.join(root, file)))
        );
      })
      .map(
        (file) =>
          `${relative(projectRoot, path.join(root, file))} is not the share card of the English site. A share card reads its text from the English source: readSourceFrontmatter() for a document, an import of "./page.strings.ts" with the extension for a page.`,
      ),
    ...cards(englishRoot)
      .filter((file) => !own.includes(file))
      .map(
        (file) =>
          `${relative(projectRoot, path.join(root, file))} does not exist, and the English site has this share card.`,
      ),
  ];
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
 * The hosts other than the one of its site that a page requests while it
 * loads: the URLs of {@link LOADED_URLS} and the `href` of a `<link>` with
 * one of {@link LOADING_RELATIONS}. What a script requests is not visible in
 * the markup and is covered by `check-reachability.mjs` in a browser.
 *
 * @param {ReturnType<typeof parse>} page
 * @param {Site} site
 * @returns {string[]}
 */
function loadedHosts(page, site) {
  const values = LOADED_URLS.flatMap(([selector, attribute]) =>
    page.querySelectorAll(selector).flatMap((element) => {
      const value = element.getAttribute(attribute) ?? "";
      // Each candidate of a source set starts with its URL.
      return attribute.endsWith("srcset")
        ? value.split(",").map((candidate) => candidate.trim().split(/\s+/)[0])
        : [value];
    }),
  );
  for (const link of page.querySelectorAll("link[rel][href]")) {
    const relations = (link.getAttribute("rel") ?? "")
      .toLowerCase()
      .split(/\s+/);
    if (relations.some((relation) => LOADING_RELATIONS.has(relation))) {
      values.push(link.getAttribute("href") ?? "");
    }
  }

  const hosts = new Set();
  for (const value of values) {
    let url;
    try {
      url = new URL(value, site.url);
    } catch {
      continue;
    }
    if (/^https?:$/.test(url.protocol) && url.origin !== site.origin) {
      hosts.add(url.host);
    }
  }
  return [...hosts].sort();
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

/** A URL as Next.js writes it into a link: without a trailing slash. */
function normalizeUrl(url) {
  return url.replace(/\/$/, "");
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
