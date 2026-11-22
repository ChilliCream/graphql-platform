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
// does not lead to the same page of the other site. The link React renders is
// read from the props of the element: React leaves an attribute that differs
// in the DOM as it was served and reports no error for it.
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
import { switcherProblems } from "./container-checks.mjs";
import { loadEnvironment } from "./outputs.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const REACT_ERROR = "Minified React error";
const SWITCHER = "[data-language-switcher]";
const UNKNOWN = "no-such-page-for-the-hydration-check";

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

/**
 * Loads one page and compares the language switcher of the served HTML with
 * the one of the hydrated page.
 *
 * @param {import("playwright").BrowserContext} context
 * @param {Served} served
 * @param {LoadedPage} loaded
 */
async function checkPage(context, served, loaded) {
  const url = new URL(
    `${served.prefix}${loaded.path}`.replace(/(?<=.)\/$/, ""),
    baseUrl,
  ).href;
  const fail = (message) => problems.push(`${url}: ${message}`);

  const response = await fetch(url, { redirect: "manual" });
  if (response.status !== loaded.status) {
    fail(`answered ${response.status}, expected ${loaded.status}.`);
    return;
  }
  const servedLinks = parse(await response.text())
    .querySelectorAll(SWITCHER)
    .map((link) => link.getAttribute("href") ?? "");

  // Every other published locale has one link in the header and one in the
  // footer, to the same page of its site.
  const expected = Object.keys(LOCALES)
    .filter(
      (locale) =>
        locale !== served.site.locale && served.site.urls[locale] !== null,
    )
    .map((locale) => pageUrl(loaded.route, served.site.urls[locale]))
    .flatMap((href) => [href, href]);

  const page = await context.newPage();
  try {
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
    // React keeps the props it rendered an element with on the element.
    const hydratedLinks = await page.evaluate(
      (selector) =>
        [...document.querySelectorAll(selector)].map((link) => {
          const props = Object.keys(link).find((key) =>
            key.startsWith("__reactProps"),
          );
          return props === undefined ? null : (link[props].href ?? "");
        }),
      SWITCHER,
    );
    switcherProblems({
      expected,
      served: servedLinks,
      hydrated: hydratedLinks,
    }).forEach(fail);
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
const browser = await chromium.launch();
try {
  const context = await browser.newContext({
    viewport: { width: 1440, height: 900 },
  });
  for (const served of sites) {
    for (const loaded of pagesOf(served)) {
      await checkPage(context, served, loaded);
      loadedPages++;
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
  `[i18n] ${loadedPages} pages of ${baseUrl.origin} hydrate to what was prerendered (${sites.map((served) => `"${served.site.locale}"`).join(", ")}).`,
);
