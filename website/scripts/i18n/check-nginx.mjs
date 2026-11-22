#!/usr/bin/env node
// Checks a running container of the website image against
// docs/website-i18n.md:
//
//   node scripts/i18n/check-nginx.mjs <base URL> [--standalone]
//
// Without `--standalone` the container serves the output of the English
// origin: the English site at the root and, when the Chinese site is
// published under a prefix, that site below it. With `--standalone` the
// container serves the Chinese site of an origin of its own, built with
// MARKDOWN_SIDECARS=off.
//
// The sites, their output directories and their URLs come from the
// environment, as for the build. The script requests pages, payloads, assets,
// 404 documents and redirects, compares what is served with the output on
// disk, and runs a client navigation in a browser. No redirect is followed:
// each one is asserted by its status and its Location. It lists every problem
// and exits with 1 when there is one.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath } from "node:url";
import { parse } from "node-html-parser";
import { chromium } from "playwright";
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
  isTranslatedRoute,
  REDIRECT_ROUTES,
} from "../../src/i18n/translations.mjs";
import { isNotFoundRoute, listSiteRoutes } from "../built-pages.mjs";
import { parseSitemapUrls } from "../parse-sitemap.mjs";
import { alternateLinkProblem, servedPath } from "./container-checks.mjs";
import { loadEnvironment } from "./outputs.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const REVALIDATE = "public, max-age=0, must-revalidate";
const IMMUTABLE = "public, max-age=31536000, immutable";
const HTML = "text/html; charset=utf-8";
const TEXT = "text/plain; charset=utf-8";
const IMAGE_TYPES = {
  ".avif": "image/avif",
  ".gif": "image/gif",
  ".jpeg": "image/jpeg",
  ".jpg": "image/jpeg",
  ".png": "image/png",
  ".svg": "image/svg+xml",
  ".webp": "image/webp",
};

/**
 * Redirects of `nginx/conf.d/redirects.conf` as the English site answers
 * them: the three the design names and one rule of each section of the file.
 */
const REDIRECTS = [
  // Next.js exports a page that redirects for this route as well.
  ["/platform/continuous-integration", "/platform/release-safety"],
  ["/products", "/"],
  ["/docs/skillz/x", "/docs/skills/x"],
  ["/banana-cake-pop", "/products/nitro"],
  ["/products/bananacakepop", "/products/nitro"],
  [
    "/platform/graphql-federation/vs-bff",
    "/comparison/graphql-federation-vs-bff",
  ],
  [
    "/blog/2019/01/24/schema-stitching",
    "/docs/fusion/migration/migrating-from-schema-stitching",
  ],
  ["/blog/2020/01/02/some-post", "/blog/2020-01-02-some-post"],
  [
    "/docs/greendonut/v1",
    "/docs/hotchocolate/fetching-data/batching/dataloader",
  ],
  [
    "/docs/hotchocolate/v13/get-started",
    "/docs/hotchocolate/get-started-with-graphql-in-net-core",
  ],
  ["/docs/graphql-fusion/x", "/docs/fusion"],
  ["/docs/nitro/cli-commands/x", "/docs/nitro/cli/x"],
  ["/docs/bananacakepop/v2/x", "/docs/nitro/x"],
  ["/docs/fusion/v15/x", "/docs/fusion/x"],
  ["/img/projects/greendonut-signet.svg", "/resources/greendonut-icon.png"],
  ["/pricing/", "/pricing"],
];

/** Number of pages that are not translated whose canonical URL is checked. */
const UNTRANSLATED_SAMPLE = 20;

/**
 * @typedef {import("../../src/i18n/config.mjs").Site} Site
 *
 * @typedef {object} Served A site as the container serves it.
 * @property {Site} site
 * @property {string} prefix Path of the site in the container, `""` at the
 *   root.
 * @property {string} root Output directory of the site.
 * @property {string} originRoot Output directory the container serves.
 * @property {boolean} sidecars Whether the site has Markdown sidecars.
 *
 * @typedef {object} Expectation What a response must be. A key that is
 *   absent is not checked, except `link`: a response has no Link header
 *   unless the expectation names one.
 * @property {number} status
 * @property {string} [cacheControl]
 * @property {string} [contentType]
 * @property {string} [location]
 * @property {string} [robots] Value of `X-Robots-Tag`.
 * @property {string} [link] Value of `Link`, several headers joined by ", ".
 * @property {boolean} [variesByAccept] Whether `Vary` names `Accept`.
 * @property {string} [lang] Value of `<html lang>` of the body.
 * @property {string} [document] File of the output the body must be.
 */

const args = process.argv.slice(2);
const standalone = args.includes("--standalone");
const baseArgument = args.find((arg) => !arg.startsWith("--"));
if (!baseArgument) {
  console.error(
    "Usage: node scripts/i18n/check-nginx.mjs <base URL> [--standalone]",
  );
  process.exit(1);
}
const baseUrl = new URL(baseArgument);

loadEnvironment(PROJECT_ROOT, false);
const environment = readEnvironment();
const urls = resolveSiteUrls(environment);
const english = resolveSite({ ...environment, locale: DEFAULT_LOCALE });
const chinese =
  urls["zh-cn"] === null
    ? null
    : resolveSite({ ...environment, locale: "zh-cn" });

if (standalone && (chinese === null || chinese.basePath !== "")) {
  console.error(
    "[i18n] --standalone checks the Chinese site of an origin of its own. " +
      "Set NEXT_PUBLIC_PUBLISH_ZH_CN=true and NEXT_PUBLIC_SITE_URL_ZH_CN to that origin.",
  );
  process.exit(1);
}

const problems = [];
let requests = 0;

/**
 * @param {string} pathname
 * @param {Record<string, string>} [headers]
 */
async function request(pathname, headers = {}) {
  requests += 1;
  const response = await fetch(new URL(pathname, baseUrl), {
    redirect: "manual",
    headers,
  });
  return {
    status: response.status,
    headers: response.headers,
    body: await response.text(),
  };
}

/**
 * Requests a path and reports every way the response differs from what is
 * expected.
 *
 * @param {string} pathname
 * @param {Expectation} expected
 * @param {Record<string, string>} [headers] Request headers.
 * @returns {Promise<string>} The body of the response.
 */
async function expect(pathname, expected, headers) {
  const response = await request(pathname, headers);
  const label = headers?.Accept
    ? `${pathname} (Accept: ${headers.Accept})`
    : pathname;
  const fail = (message) => problems.push(`${label}: ${message}`);
  const header = (name, value) => {
    const actual = response.headers.get(name);
    if (actual !== value) {
      fail(
        `${name} is ${JSON.stringify(actual)}, expected ${JSON.stringify(value)}.`,
      );
    }
  };

  if (response.status !== expected.status) {
    fail(`the status is ${response.status}, expected ${expected.status}.`);
  }
  if (expected.cacheControl !== undefined) {
    header("Cache-Control", expected.cacheControl);
  }
  if (expected.contentType !== undefined) {
    header("Content-Type", expected.contentType);
  }
  if (expected.location !== undefined) {
    header("Location", expected.location);
  }
  if (expected.robots !== undefined) {
    header("X-Robots-Tag", expected.robots);
  }
  header("Link", expected.link ?? null);
  if (expected.variesByAccept !== undefined) {
    const varies = (response.headers.get("Vary") ?? "")
      .split(",")
      .some((value) => value.trim().toLowerCase() === "accept");
    if (varies !== expected.variesByAccept) {
      fail(
        expected.variesByAccept
          ? "Vary does not name Accept."
          : "Vary names Accept, but the response is not negotiated.",
      );
    }
  }
  if (expected.lang !== undefined) {
    const lang = parse(response.body)
      .querySelector("html")
      ?.getAttribute("lang");
    if (lang !== expected.lang) {
      fail(
        `<html lang> is ${JSON.stringify(lang)}, expected "${expected.lang}".`,
      );
    }
  }
  if (
    expected.document !== undefined &&
    response.body !== fs.readFileSync(expected.document, "utf8")
  ) {
    fail(`the body is not ${path.relative(PROJECT_ROOT, expected.document)}.`);
  }
  return response.body;
}

/**
 * Path of a route of a site in the container. The root page of a site under
 * a prefix is the prefix itself.
 *
 * @param {Served} served
 * @param {string} route
 */
function pagePath(served, route) {
  return route === "/" ? served.prefix || "/" : `${served.prefix}${route}`;
}

/**
 * Where a site answers a redirect whose target the English site names. A
 * file of `public/` is served from the root of the origin.
 *
 * @param {Served} served
 * @param {string} target
 */
function redirectTarget(served, target) {
  return isSharedPublicPath(target) ? target : pagePath(served, target);
}

/**
 * The first file below a directory that a predicate accepts, in the order of
 * the names, as a path relative to the directory. `null` when there is none.
 *
 * @param {string} directory
 * @param {(name: string) => boolean} accepts
 */
function findFile(directory, accepts) {
  if (!fs.existsSync(directory)) {
    return null;
  }
  const entries = fs
    .readdirSync(directory, { withFileTypes: true })
    .sort((a, b) => (a.name < b.name ? -1 : 1));
  for (const entry of entries) {
    if (entry.isFile() && accepts(entry.name)) {
      return entry.name;
    }
  }
  for (const entry of entries) {
    if (entry.isDirectory()) {
      const found = findFile(path.join(directory, entry.name), accepts);
      if (found !== null) {
        return `${entry.name}/${found}`;
      }
    }
  }
  return null;
}

/**
 * A file the check needs from the output, reported when it does not exist.
 *
 * @param {string} directory
 * @param {(name: string) => boolean} accepts
 * @param {string} description
 */
function existingFile(directory, accepts, description) {
  const file = findFile(directory, accepts);
  if (file === null) {
    problems.push(
      `${path.relative(PROJECT_ROOT, directory)} has no ${description} to request.`,
    );
  }
  return file;
}

/**
 * The docs page the direct requests use: one that is translated when there
 * is one, so the Chinese site serves a Chinese document.
 *
 * @param {string[]} routes
 */
function docsRoute(routes) {
  const pages = routes.filter(
    (route) => /^\/docs\/[^/]+\/./.test(route) && !isNotFoundRoute(route),
  );
  return (
    pages.find((route) => isTranslatedRoute(route, "zh-cn", PROJECT_ROOT)) ??
    pages[0]
  );
}

/**
 * Direct requests to one site: pages, payloads, assets, 404 documents,
 * redirects and Markdown negotiation.
 *
 * @param {Served} served
 */
async function checkRequests(served) {
  const { site, prefix, root, originRoot, sidecars } = served;
  const lang = LOCALES[site.locale].languageTag;
  const page = { status: 200, cacheControl: REVALIDATE, contentType: HTML };
  const at = (route) => pagePath(served, route);
  const docs = docsRoute(await listSiteRoutes(PROJECT_ROOT, site));

  await expect(at("/"), {
    ...page,
    lang,
    variesByAccept: sidecars,
    ...(sidecars && {
      link:
        `<${site.origin}/llms.txt>; rel="describedby"; type="text/plain", ` +
        `<${site.origin}/index.md>; rel="alternate"; type="text/markdown"`,
    }),
  });
  if (prefix) {
    await expect(`${prefix}/`, { status: 301, location: prefix });
  }
  await expect(at("/pricing"), { ...page, lang, variesByAccept: sidecars });
  await expect(at(docs), { ...page, lang, variesByAccept: sidecars });
  await expect(at("/manifest.webmanifest"), {
    status: 200,
    cacheControl: REVALIDATE,
    contentType: "application/manifest+json",
  });

  // The payload of a page and one of its segment files, which client
  // navigation fetches.
  const payload = {
    status: 200,
    cacheControl: REVALIDATE,
    contentType: TEXT,
    robots: "noindex, nofollow",
  };
  await expect(at("/pricing.txt"), payload);
  // The payload of the root page of a site under a prefix is requested next
  // to the prefix, not below it.
  await expect(prefix ? `${prefix}.txt` : "/index.txt", payload);
  const segment = existingFile(
    path.join(root, "pricing"),
    (name) => name.startsWith("__next.") && name.endsWith(".txt"),
    "__next segment file",
  );
  if (segment !== null) {
    await expect(at(`/pricing/${encodeURIComponent(segment)}`), payload);
  }

  // A miss is answered with the closest prerendered 404 document of the same
  // site, also for an asset and a payload.
  for (const [route, document] of [
    ["/docs/fusion/nope", "docs/fusion/404.html"],
    ["/docs/nope", "docs/404.html"],
    ["/blog/nope", "blog/404.html"],
    ["/comparison/nope", "comparison/404.html"],
    ["/nope", "404.html"],
    ["/_next/static/nope.js", "404.html"],
    ["/nope.txt", "404.html"],
  ]) {
    await expect(at(route), {
      status: 404,
      cacheControl: REVALIDATE,
      contentType: HTML,
      lang,
      document: path.join(root, document),
    });
  }

  for (const [from, to] of REDIRECTS) {
    await expect(at(from), {
      status: 301,
      location: redirectTarget(served, to),
    });
  }

  const script = existingFile(
    path.join(root, "_next/static"),
    (name) => name.endsWith(".js"),
    "script",
  );
  if (script !== null) {
    await expect(at(`/_next/static/${script}`), {
      status: 200,
      cacheControl: IMMUTABLE,
      contentType: "application/javascript; charset=utf-8",
    });
  }
  // Files of public/ are served from the root of the origin.
  const image = existingFile(
    path.join(originRoot, "images"),
    (name) => path.extname(name) in IMAGE_TYPES,
    "image",
  );
  if (image !== null) {
    await expect(`/images/${image}`, {
      status: 200,
      cacheControl: IMMUTABLE,
      contentType: IMAGE_TYPES[path.extname(image)],
    });
  }

  const markdown = { Accept: "text/markdown" };
  await expect(
    at(docs),
    sidecars
      ? {
          status: 200,
          cacheControl: REVALIDATE,
          contentType: "text/markdown",
          link: `<${pageUrl(docs, site.url)}>; rel="canonical"`,
          variesByAccept: true,
        }
      : { ...page, lang, variesByAccept: false },
    markdown,
  );
}

/**
 * The canonical URL a served page names, or `null` when it has none or
 * several.
 *
 * @param {string} html
 */
function readCanonical(html) {
  const links = parse(html).querySelectorAll('link[rel="canonical"]');
  return links.length === 1 ? (links[0].getAttribute("href") ?? null) : null;
}

/**
 * Path in the container of a URL of a site, or `null` for a URL the site
 * does not have.
 *
 * @param {string} url
 * @param {Served} served
 */
/**
 * Canonical URLs and alternate-language links of the Chinese site as they
 * are served: a page of the sitemap names itself and every page its
 * alternate-language links name answers 200 without a redirect, a page that
 * is not translated names the English page, and that page exists.
 *
 * @param {Served} served The Chinese site.
 * @param {Served | null} servedEnglish The English site when the container
 *   serves it. Otherwise the English page is looked up in the output.
 */
async function checkChineseCoverage(served, servedEnglish) {
  const { site } = served;
  const page = { status: 200, cacheControl: REVALIDATE, contentType: HTML };

  const englishRoutes = new Set(await listSiteRoutes(PROJECT_ROOT, english));
  const alternateStatus = new Map();
  const sitemapPath = new URL(sitemapUrl(site.locale, site.urls)).pathname;
  const sitemap = await expect(sitemapPath, { status: 200 });
  for (const url of parseSitemapUrls(sitemap)) {
    const pathname = servedPath(url, served);
    if (pathname === null) {
      problems.push(`${sitemapPath}: ${url} is not a page of ${site.url}.`);
      continue;
    }
    const body = await expect(pathname, page);
    const canonical = readCanonical(body);
    if (canonical !== url) {
      problems.push(
        `${pathname}: the canonical URL is ${canonical}, expected ${url}, as the sitemap lists it.`,
      );
    }
    for (const link of parse(body).querySelectorAll(
      'link[rel="alternate"][hreflang]',
    )) {
      const href = link.getAttribute("href") ?? "";
      // A container of a Chinese origin does not serve the English page.
      const target =
        servedPath(href, served) ??
        (servedEnglish === null ? null : servedPath(href, servedEnglish));
      if (target !== null && !alternateStatus.has(target)) {
        alternateStatus.set(target, (await request(target)).status);
      }
      const problem = alternateLinkProblem(href, {
        path: target,
        status: alternateStatus.get(target),
        english,
        englishRoutes,
      });
      if (problem !== null) {
        problems.push(`${pathname}: ${problem}`);
      }
    }
  }

  const untranslated = (await listSiteRoutes(PROJECT_ROOT, site)).filter(
    (route) =>
      !isNotFoundRoute(route) &&
      !REDIRECT_ROUTES.includes(route) &&
      !isTranslatedRoute(route, site.locale, PROJECT_ROOT),
  );
  const step = Math.max(
    1,
    Math.floor(untranslated.length / UNTRANSLATED_SAMPLE),
  );
  for (const route of untranslated.filter((_, index) => index % step === 0)) {
    const pathname = pagePath(served, route);
    const canonical = readCanonical(await expect(pathname, page));
    const { origin, pathname: canonicalRoute } = new URL(
      canonical ?? english.url,
    );
    if (
      canonical === null ||
      origin !== english.origin ||
      servedPath(canonical, served) !== null
    ) {
      problems.push(
        `${pathname}: the page is not translated and its canonical URL is ${canonical}, expected a page of ${english.url}.`,
      );
      continue;
    }
    if (servedEnglish !== null) {
      const target = pagePath(servedEnglish, canonicalRoute);
      const { status } = await request(target);
      if (status !== 200) {
        problems.push(
          `${pathname}: the canonical URL ${canonical} answers ${status} at ${target}.`,
        );
      }
    } else if (!englishRoutes.has(canonicalRoute)) {
      problems.push(
        `${pathname}: the canonical URL ${canonical} is not a page of ${english.outputDirectory}.`,
      );
    }
  }
}

/**
 * A client navigation from a page of a site: a click on a `next/link` in the
 * header, then back, and from that other page a click on the link to the
 * root page. Every payload it fetches must be served, and the document must
 * stay the same.
 *
 * @param {import("playwright").Browser} browser
 * @param {Served} served
 */
async function checkNavigation(browser, served) {
  const start = new URL(pagePath(served, "/"), baseUrl).href;
  const fail = (message) =>
    problems.push(`client navigation from ${start}: ${message}`);
  const context = await browser.newContext({
    viewport: { width: 1440, height: 900 },
  });
  try {
    const page = await context.newPage();
    // The check covers what the container serves, so no other host is asked.
    await page.route(
      (url) => url.origin !== baseUrl.origin,
      (route) => route.abort(),
    );
    const payloads = [];
    page.on("response", (response) => {
      const { pathname } = new URL(response.url());
      if (pathname.endsWith(".txt") || pathname.includes("__next.")) {
        payloads.push({ pathname, status: response.status() });
      }
    });

    await page.goto(start, { waitUntil: "networkidle" });
    await page.evaluate(() => {
      window.__checkNginx = true;
    });
    const hasMarker = () => page.evaluate(() => window.__checkNginx === true);

    const href = await page.evaluate(
      ({ prefix, otherPrefixes }) => {
        const below = (pathname, directory) =>
          pathname === directory || pathname.startsWith(`${directory}/`);
        const inSite = (pathname) =>
          below(pathname, prefix) &&
          !otherPrefixes.some((other) => below(pathname, other));
        for (const anchor of document.querySelectorAll(
          "header a[href]:not([data-language-switcher]):not([target])",
        )) {
          const url = new URL(anchor.href);
          if (
            url.origin === location.origin &&
            url.pathname !== location.pathname &&
            inSite(url.pathname) &&
            anchor.checkVisibility()
          ) {
            return anchor.getAttribute("href");
          }
        }
        return null;
      },
      {
        prefix: served.prefix,
        // A site at the root does not include the site under a prefix.
        otherPrefixes: sites
          .filter((other) => other !== served && other.prefix !== "")
          .map((other) => other.prefix),
      },
    );
    if (href === null) {
      fail("the header has no visible link to another page of the site.");
      return;
    }

    await page
      .locator(`header a[href="${href}"]`)
      .filter({ visible: true })
      .first()
      .click();
    await page.waitForURL(new URL(href, baseUrl).href);
    await page.waitForLoadState("networkidle");
    if (!(await hasMarker())) {
      fail(`the click on ${href} replaced the document.`);
    }

    await page.goBack();
    await page.waitForURL(start);
    await page.waitForLoadState("networkidle");
    if (!(await hasMarker())) {
      fail("going back replaced the document.");
    }
    if (page.url() !== start) {
      fail(`the address after going back is ${page.url()}.`);
    }

    if (payloads.length === 0) {
      fail(`the click on ${href} fetched no payload.`);
    }

    // The root page is fetched only when the router does not hold it yet,
    // so the click on its link starts from a fresh load of the other page.
    await page.goto(new URL(href, baseUrl).href, { waitUntil: "networkidle" });
    await page.evaluate(() => {
      window.__checkNginx = true;
    });
    const fetched = payloads.length;
    const home = new URL(start).pathname;
    const homeLink = page
      .locator(`header a[href="${home}"]`)
      .filter({ visible: true })
      .first();
    if ((await homeLink.count()) === 0) {
      fail(`the header of ${href} has no visible link to ${home}.`);
      return;
    }
    await homeLink.click();
    await page.waitForURL(start);
    await page.waitForLoadState("networkidle");
    if (!(await hasMarker())) {
      fail(
        `the click on the link to ${home} on ${href} replaced the document.`,
      );
    }
    if (payloads.length === fetched) {
      fail(`the click on the link to ${home} on ${href} fetched no payload.`);
    }

    for (const { pathname, status } of payloads) {
      if (status !== 200) {
        fail(`${pathname} answered ${status}.`);
      }
    }
  } catch (error) {
    fail(error.message);
  } finally {
    await context.close();
  }
}

/** @type {Served[]} */
const sites = [];
if (standalone) {
  const root = path.join(PROJECT_ROOT, chinese.outputDirectory);
  sites.push({
    site: chinese,
    prefix: "",
    root,
    originRoot: root,
    sidecars: false,
  });
} else {
  const root = path.join(PROJECT_ROOT, english.outputDirectory);
  if (chinese !== null && chinese.basePath !== "") {
    sites.push({
      site: chinese,
      prefix: chinese.basePath,
      root: path.join(PROJECT_ROOT, chinese.outputDirectory),
      originRoot: root,
      sidecars: false,
    });
  }
  sites.push({
    site: english,
    prefix: "",
    root,
    originRoot: root,
    sidecars: true,
  });
}

const servedEnglish = sites.find((served) => served.site === english) ?? null;
for (const served of sites) {
  await checkRequests(served);
  if (served.site === chinese) {
    await checkChineseCoverage(served, servedEnglish);
  }
}

const browser = await chromium.launch();
try {
  for (const served of sites) {
    await checkNavigation(browser, served);
  }
} finally {
  await browser.close();
}

const checked = sites
  .map((served) => `"${served.site.locale}" at ${pagePath(served, "/")}`)
  .join(", ");
for (const problem of problems) {
  console.error(`[i18n] ${problem}`);
}
if (problems.length > 0) {
  console.error(
    `[i18n] ${baseUrl.origin} has ${problems.length} problem(s) (${checked}).`,
  );
  process.exit(1);
}
console.log(
  `[i18n] ${baseUrl.origin} serves ${checked} as configured (${requests} requests, ${sites.length} client navigation(s)).`,
);
