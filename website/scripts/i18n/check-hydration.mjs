#!/usr/bin/env node
// Checks that the pages a running container of the website image serves
// hydrate to what was prerendered:
//
//   node scripts/i18n/check-hydration.mjs <base URL> [--standalone]
//
// nginx serves a prerendered 404 document at URLs other than the one it was
// rendered for. Whatever the chrome renders from the address would then
// differ between the document and the hydrated page. The script loads, on
// each site the container serves, two unknown URLs (one below the docs of a
// product, one elsewhere), the home page and a docs page in Chromium. It
// fails when React reports an error, or when a link of the language switcher
// in the served HTML differs from the one React renders after hydration, or
// does not lead to the same page of the other site. The header and the
// footer are checked each on its own. The link React renders is read from
// the props of the element: React leaves an attribute that differs in the DOM
// as it was served and reports no error for it.
//
// The navigation drawer renders its switcher in the browser once it is
// opened. On each 404 document the script opens it at a mobile viewport and
// checks where its switcher leads.
//
// The sites and their URLs come from the environment, as for the build.
// Without `--standalone` the container serves the output of the English
// origin, with `--standalone` the Chinese site of an origin of its own.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath } from "node:url";
import { parse } from "node-html-parser";
import { chromium } from "playwright";
import {
  DEFAULT_LOCALE,
  LOCALES,
  pageUrl,
  readEnvironment,
  resolveSite,
  resolveSiteUrls,
} from "../../src/i18n/config.mjs";
import {
  drawerSwitcherProblem,
  switcherProblems,
} from "./container-checks.mjs";
import { loadEnvironment } from "./outputs.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const REACT_ERROR = "Minified React error";
const SWITCHER = "[data-language-switcher]";
const UNKNOWN = "no-such-page-for-the-hydration-check";
// The places of the switcher in the served HTML.
const PLACES = ["header", "footer"];
// The button that opens the navigation drawer, the one button of the header
// that states whether it is expanded and shows at a mobile viewport.
const DRAWER_BUTTON = "header button[aria-expanded]";
const DESKTOP = { width: 1440, height: 900 };
const MOBILE = { width: 390, height: 844 };

/**
 * @typedef {object} Served
 * @property {import("../../src/i18n/config.mjs").Site} site
 * @property {string} prefix Path the site is served under in the container.
 * @property {string} root Output directory of the site.
 */

/**
 * @typedef {object} LoadedPage
 * @property {string} path Path that is requested, without the prefix.
 * @property {number} status Status the container answers with.
 * @property {string} route The page the language switcher leads to on the
 *   other site: the page itself, or the section a 404 document stands for.
 */

const args = process.argv.slice(2);
const standalone = args.includes("--standalone");
const baseArgument = args.find((arg) => !arg.startsWith("--"));
if (!baseArgument) {
  console.error(
    "Usage: node scripts/i18n/check-hydration.mjs <base URL> [--standalone]",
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

/** @type {Served[]} */
const sites = [];
if (standalone) {
  sites.push({
    site: chinese,
    prefix: "",
    root: path.join(PROJECT_ROOT, chinese.outputDirectory),
  });
} else {
  sites.push({
    site: english,
    prefix: "",
    root: path.join(PROJECT_ROOT, english.outputDirectory),
  });
  if (chinese !== null && chinese.basePath !== "") {
    sites.push({
      site: chinese,
      prefix: chinese.basePath,
      root: path.join(PROJECT_ROOT, chinese.outputDirectory),
    });
  }
}

const problems = [];

/**
 * The pages of a site that are loaded. The product is one that has a 404
 * document of its own in the output.
 *
 * @param {Served} served
 * @returns {LoadedPage[]}
 */
function pagesOf(served) {
  const docs = path.join(served.root, "docs");
  const product = fs
    .readdirSync(docs, { withFileTypes: true })
    .filter(
      (entry) =>
        entry.isDirectory() &&
        fs.existsSync(path.join(docs, entry.name, "404.html")),
    )
    .map((entry) => entry.name)
    .sort()[0];
  if (product === undefined) {
    throw new Error(`${docs} has no product with a 404 document.`);
  }
  return [
    {
      path: `/docs/${product}/${UNKNOWN}`,
      status: 404,
      route: `/docs/${product}`,
    },
    { path: `/${UNKNOWN}`, status: 404, route: "/" },
    { path: "/", status: 200, route: "/" },
    { path: `/docs/${product}`, status: 200, route: `/docs/${product}` },
  ];
}

/** URL of a loaded page in the container. */
function urlOf(served, loaded) {
  return new URL(
    `${served.prefix}${loaded.path}`.replace(/(?<=.)\/$/, ""),
    baseUrl,
  ).href;
}

/**
 * The links every place of the switcher has on a loaded page: one per other
 * published locale, to the same page of its site.
 *
 * @param {Served} served
 * @param {LoadedPage} loaded
 */
function expectedLinks(served, loaded) {
  return Object.keys(LOCALES)
    .filter(
      (locale) =>
        locale !== served.site.locale && served.site.urls[locale] !== null,
    )
    .map((locale) => pageUrl(loaded.route, served.site.urls[locale]));
}

/**
 * Opens a page of the container that collects the errors React reports and
 * asks no other host, and waits until it is hydrated.
 *
 * @param {import("playwright").BrowserContext} context
 * @param {string} url
 */
async function openHydrated(context, url) {
  const page = await context.newPage();
  const errors = [];
  page.on("console", (message) => {
    if (message.type() === "error" && message.text().includes(REACT_ERROR)) {
      errors.push(message.text());
    }
  });
  page.on("pageerror", (error) => {
    if (String(error.message).includes(REACT_ERROR)) {
      errors.push(error.message);
    }
  });
  // The check covers what the container serves, so no other host is asked.
  await page.route(
    (requested) => requested.origin !== baseUrl.origin,
    (route) => route.abort(),
  );
  await page.goto(url, { waitUntil: "networkidle" });
  // React attaches its props to an element once the element is hydrated.
  await page.waitForFunction(() => {
    const header = document.querySelector("header");
    return (
      header !== null &&
      Object.keys(header).some((key) => key.startsWith("__reactProps"))
    );
  });
  return { page, errors };
}

/**
 * The `href` React rendered each link of the switcher with, by the place of
 * the link: `header`, `footer`, or `drawer` for a link outside of both. React
 * keeps the props it rendered an element with on the element. `null` for a
 * link React did not render.
 *
 * @param {import("playwright").Page} page
 * @returns {Promise<Record<string, (string | null)[]>>}
 */
function renderedLinks(page) {
  return page.evaluate(
    ([selector, places]) => {
      const links = Object.fromEntries(
        [...places, "drawer"].map((place) => [place, []]),
      );
      for (const link of document.querySelectorAll(selector)) {
        const props = Object.keys(link).find((key) =>
          key.startsWith("__reactProps"),
        );
        const place = places.find((name) => link.closest(name)) ?? "drawer";
        links[place].push(
          props === undefined ? null : (link[props].href ?? ""),
        );
      }
      return links;
    },
    [SWITCHER, PLACES],
  );
}

/**
 * Loads one page and compares the language switcher of the served HTML with
 * the one of the hydrated page, in the header and in the footer.
 *
 * @param {import("playwright").BrowserContext} context
 * @param {Served} served
 * @param {LoadedPage} loaded
 */
async function checkPage(context, served, loaded) {
  const url = urlOf(served, loaded);
  const fail = (message) => problems.push(`${url}: ${message}`);

  const response = await fetch(url, { redirect: "manual" });
  if (response.status !== loaded.status) {
    fail(`answered ${response.status}, expected ${loaded.status}.`);
    return;
  }
  const document = parse(await response.text());
  const expected = expectedLinks(served, loaded);

  const { page, errors } = await openHydrated(context, url);
  try {
    const hydrated = await renderedLinks(page);
    for (const place of PLACES) {
      switcherProblems({
        place,
        expected,
        served: document
          .querySelectorAll(`${place} ${SWITCHER}`)
          .map((link) => link.getAttribute("href") ?? ""),
        hydrated: hydrated[place],
      }).forEach(fail);
    }
    for (const error of errors) {
      fail(`React reported an error: ${error.split("\n")[0]}`);
    }
  } catch (error) {
    fail(error.message);
  } finally {
    await page.close();
  }
}

/**
 * Opens the navigation drawer of a page at a mobile viewport and checks
 * where its language switcher leads.
 *
 * @param {import("playwright").BrowserContext} context A mobile context.
 * @param {Served} served
 * @param {LoadedPage} loaded
 */
async function checkDrawer(context, served, loaded) {
  const url = urlOf(served, loaded);
  const fail = (message) => problems.push(`${url}: ${message}`);
  const expected = expectedLinks(served, loaded);

  const { page, errors } = await openHydrated(context, url);
  try {
    await page
      .locator(DRAWER_BUTTON)
      .and(page.locator(":visible"))
      .click({ timeout: 5_000 });
    // Without another published locale the drawer has no switcher to wait for.
    if (expected.length > 0) {
      await page
        .locator(`body > div ${SWITCHER}`)
        .first()
        .waitFor({ timeout: 5_000 })
        .catch(() => {});
    }
    const problem = drawerSwitcherProblem({
      expected,
      rendered: (await renderedLinks(page)).drawer,
    });
    if (problem !== null) {
      fail(problem);
    }
    for (const error of errors) {
      fail(`React reported an error: ${error.split("\n")[0]}`);
    }
  } catch (error) {
    fail(error.message);
  } finally {
    await page.close();
  }
}

let loadedPages = 0;
let openedDrawers = 0;
const browser = await chromium.launch();
try {
  const context = await browser.newContext({ viewport: DESKTOP });
  const mobile = await browser.newContext({ viewport: MOBILE });
  for (const served of sites) {
    for (const loaded of pagesOf(served)) {
      await checkPage(context, served, loaded);
      loadedPages++;
      if (loaded.status === 404) {
        await checkDrawer(mobile, served, loaded);
        openedDrawers++;
      }
    }
  }
} finally {
  await browser.close();
}

for (const problem of problems) {
  console.error(`[i18n] ${problem}`);
}
if (problems.length > 0) {
  console.error(
    `[i18n] ${baseUrl.origin} has ${problems.length} hydration problem(s).`,
  );
  process.exit(1);
}
console.log(
  `[i18n] ${loadedPages} pages of ${baseUrl.origin} hydrate to what was prerendered, and the navigation drawer of ${openedDrawers} 404 documents links to the other site (${sites.map((served) => `"${served.site.locale}"`).join(", ")}).`,
);
