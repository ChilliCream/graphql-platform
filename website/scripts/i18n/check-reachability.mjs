#!/usr/bin/env node
// Checks that the Chinese site a running container of the website image
// serves works for a reader who reaches no other host:
//
//   npm run i18n:check-reachability -- <base URL> [--standalone]
//
// In mainland China the hosts of other parties are blocked or unreliable:
// *.youtube.com, *.ytimg.com, *.google.com, *.googletagmanager.com,
// *.cookiebot.com, *.github.com, *.githubusercontent.com, x.com,
// *.algolia.net and *.algolianet.com. A blocked host does not refuse a
// request, it never answers. The script therefore holds every request to
// another host than the container open and never answers it.
//
// It loads the home page, a video, a docs page, the ecosystem page, an author
// page and a blog post of the Chinese site in Chromium. A page fails when it
// does not reach `load` within 5 seconds, when it logs an error, when its
// layout shifts after `load`, or when it asks another host for anything.
//
// Search asks Algolia, so it is checked on its own. With a Chinese index
// (NEXT_PUBLIC_ALGOLIA_APP_ID, NEXT_PUBLIC_ALGOLIA_API_KEY and
// NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN, as for the build) the modal opens, takes a
// query, says in Chinese that search did not answer once the deadline of the
// query has passed while the request is still open, and closes on Escape.
// Without one the site has no search button and the shortcuts open nothing.
//
// The site and its URLs come from the environment, as for the build. Without
// `--standalone` the container serves the output of the English origin with
// the Chinese site under its prefix, with `--standalone` the Chinese site of
// an origin of its own.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright";
import {
  RESTRICTED_SEARCH_DEADLINE,
  readEnvironment,
  resolveSite,
  resolveSiteUrls,
} from "../../src/i18n/config.mjs";
import { isNotFoundRoute, listSiteRoutes } from "../built-pages.mjs";
import { loadEnvironment } from "./outputs.mjs";
import { loadStrings } from "./string-set.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const LOCALE = "zh-cn";
const LOAD_TIMEOUT = 5_000;
// Time a page gets after `load` to hydrate, run its effects and shift.
const SETTLE_TIME = 2_000;
const SEARCH_HOSTS = /(^|\.)(algolia\.net|algolianet\.com)$/;
const SEARCH_MODAL = ".DocSearch-Container";
// The modal has no screen of its own for a query that failed. The one for a
// query without hits states the failure.
const SEARCH_FAILURE = ".DocSearch-NoResults .DocSearch-Title";
const SEARCH_STRINGS = "src/components/Search.strings.zh-cn.ts";
// The string sets of the components that render a search button.
const SEARCH_LABELS = [
  "src/components/Header.strings.zh-cn.ts",
  "src/components/MobileNav.strings.zh-cn.ts",
];

const args = process.argv.slice(2);
const standalone = args.includes("--standalone");
const baseArgument = args.find((arg) => !arg.startsWith("--"));
if (!baseArgument) {
  console.error(
    "Usage: npm run i18n:check-reachability -- <base URL> [--standalone]",
  );
  process.exit(1);
}
const baseUrl = new URL(baseArgument);

loadEnvironment(PROJECT_ROOT, false);
const environment = readEnvironment();
if (resolveSiteUrls(environment)[LOCALE] === null) {
  console.error(
    "[i18n] The Chinese site is not published. Set NEXT_PUBLIC_PUBLISH_ZH_CN=true, as for the build that is checked.",
  );
  process.exit(1);
}
const site = resolveSite({ ...environment, locale: LOCALE });
if (standalone !== (site.basePath === "")) {
  console.error(
    standalone
      ? "[i18n] --standalone checks the Chinese site of an origin of its own. Set NEXT_PUBLIC_SITE_URL_ZH_CN to that origin."
      : "[i18n] The Chinese site has an origin of its own. Check its container with --standalone.",
  );
  process.exit(1);
}
const searchConfigured = Boolean(
  process.env.NEXT_PUBLIC_ALGOLIA_APP_ID &&
  process.env.NEXT_PUBLIC_ALGOLIA_API_KEY &&
  process.env.NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN,
);

const problems = [];

/** URL of a page of the site in the container. */
function urlOf(route) {
  return new URL(`${site.basePath}${route}`.replace(/(?<=.)\/$/, ""), baseUrl)
    .href;
}

/**
 * The pages that are loaded: one of each kind that shows what another host
 * serves on the English site (the star count, a player, avatars).
 */
async function pagesOf() {
  const routes = (await listSiteRoutes(PROJECT_ROOT, site)).filter(
    (route) => !isNotFoundRoute(route),
  );
  const html = (route) =>
    fs.readFileSync(
      path.join(PROJECT_ROOT, site.outputDirectory, `${route}.html`),
      "utf8",
    );
  const posts = routes.filter((route) => /^\/blog\/\d{4}-/.test(route));
  const kinds = {
    "the home page": "/",
    "a video": routes.find((route) => /^\/videos\/[^/]+$/.test(route)),
    "a docs page": routes.find((route) => /^\/docs\/[^/]+\/.+/.test(route)),
    "the ecosystem page": routes.find(
      (route) => route === "/platform/ecosystem",
    ),
    "an author page": routes.find((route) => /^\/authors\/[^/]+$/.test(route)),
    // A post that embeds a video, when there is one.
    "a blog post":
      posts.find((route) => html(route).includes("youtube.com/watch")) ??
      posts[0],
  };
  for (const [kind, route] of Object.entries(kinds)) {
    if (route === undefined) {
      throw new Error(`${site.outputDirectory} has no route for ${kind}.`);
    }
  }
  return Object.values(kinds);
}

/**
 * Opens a page of the context that records what the checks read: the
 * requests to other hosts, which are never answered, the errors of the
 * console and the layout shifts.
 *
 * @param {import("playwright").BrowserContext} context
 */
async function openPage(context) {
  const page = await context.newPage();
  const requested = [];
  const errors = [];
  await page.route(
    (url) => url.origin !== baseUrl.origin,
    (route) => {
      // The request stays open: the handler neither answers nor aborts it.
      requested.push(new URL(route.request().url()).hostname);
    },
  );
  page.on("console", (message) => {
    if (message.type() === "error") {
      errors.push(message.text());
    }
  });
  page.on("pageerror", (error) => errors.push(String(error.message)));
  await page.addInitScript(() => {
    window.__layoutShifts = [];
    new PerformanceObserver((list) => {
      for (const entry of list.getEntries()) {
        if (!entry.hadRecentInput) {
          window.__layoutShifts.push({
            value: entry.value,
            startTime: entry.startTime,
          });
        }
      }
    }).observe({ type: "layout-shift", buffered: true });
  });
  return { page, requested, errors };
}

/**
 * Loads a page and waits until it is hydrated and settled. Returns whether
 * it loaded.
 *
 * @param {import("playwright").Page} page
 * @param {string} url
 * @param {(message: string) => void} fail
 */
async function load(page, url, fail) {
  try {
    const response = await page.goto(url, {
      waitUntil: "load",
      timeout: LOAD_TIMEOUT,
    });
    if (response?.status() !== 200) {
      fail(`answered ${response?.status()}, expected 200.`);
      return false;
    }
  } catch (error) {
    fail(
      error.name === "TimeoutError"
        ? `did not reach load within ${LOAD_TIMEOUT / 1000} seconds.`
        : error.message,
    );
    return false;
  }
  // React attaches its props to an element once the element is hydrated.
  await page.waitForFunction(() => {
    const header = document.querySelector("header");
    return (
      header !== null &&
      Object.keys(header).some((key) => key.startsWith("__reactProps"))
    );
  });
  await page.waitForTimeout(SETTLE_TIME);
  return true;
}

/** Hosts as a list for a message, each one once. */
function hosts(names) {
  return [...new Set(names)].sort().join(", ");
}

/**
 * A page reaches `load` in time, logs no error, does not shift after `load`
 * and asks no other host for anything.
 *
 * @param {import("playwright").BrowserContext} context
 * @param {string} route
 */
async function checkPage(context, route) {
  const url = urlOf(route);
  const fail = (message) => problems.push(`${url}: ${message}`);
  const { page, requested, errors } = await openPage(context);
  try {
    if (!(await load(page, url, fail))) {
      return;
    }
    const shift = await page.evaluate(() => {
      const [navigation] = performance.getEntriesByType("navigation");
      return window.__layoutShifts
        .filter((entry) => entry.startTime >= navigation.loadEventStart)
        .reduce((sum, entry) => sum + entry.value, 0);
    });
    if (shift > 0) {
      fail(`the layout shifts by ${shift.toFixed(4)} after load.`);
    }
    for (const error of errors) {
      fail(`the console reports an error: ${error.split("\n")[0]}`);
    }
    if (requested.length > 0) {
      fail(
        `the page asks ${hosts(requested)}, which its readers cannot reach.`,
      );
    }
  } catch (error) {
    fail(error.message);
  } finally {
    await page.close();
  }
}

/**
 * With an index, search opens, takes a query, says that it failed once the
 * deadline has passed while the request of the query is open, and closes.
 * Without one the site offers no search.
 *
 * @param {import("playwright").BrowserContext} context
 */
async function checkSearch(context) {
  const url = urlOf("/");
  const fail = (message) => problems.push(`${url}: ${message}`);
  const labels = new Set();
  for (const file of SEARCH_LABELS) {
    const absolute = path.join(PROJECT_ROOT, file);
    const strings = await loadStrings(
      absolute,
      fs.readFileSync(absolute, "utf8"),
    );
    labels.add(strings.search);
  }
  const buttons = [...labels]
    .map((label) => `button[aria-label=${JSON.stringify(label)}]`)
    .join(", ");

  const { page, requested, errors } = await openPage(context);
  try {
    if (!(await load(page, url, fail))) {
      return;
    }
    const button = page.locator(buttons).and(page.locator(":visible"));

    if (!searchConfigured) {
      if ((await page.locator(buttons).count()) > 0) {
        fail("the page has a search button, but the site has no index.");
      }
      for (const shortcut of ["Control+k", "Meta+k", "/"]) {
        await page.keyboard.press(shortcut);
      }
      await page.waitForTimeout(1_000);
      if ((await page.locator(SEARCH_MODAL).count()) > 0) {
        fail("a shortcut opens search, but the site has no index.");
      }
      return;
    }

    if ((await button.count()) !== 1) {
      fail(
        `the page shows ${await button.count()} search buttons, expected 1.`,
      );
      return;
    }
    await button.click();
    await page.locator(SEARCH_MODAL).waitFor({ timeout: LOAD_TIMEOUT });
    await page.keyboard.type("graphql");
    const searchStrings = path.join(PROJECT_ROOT, SEARCH_STRINGS);
    const { unanswered } = await loadStrings(
      searchStrings,
      fs.readFileSync(searchStrings, "utf8"),
    );
    const expected = `${unanswered} "graphql"`;
    // While the query is open the screen says that nothing was found. The
    // query gives up at its deadline although no host has answered, and the
    // screen then says so.
    const title = page.locator(SEARCH_FAILURE);
    await title
      .getByText(expected, { exact: true })
      .waitFor({ timeout: SETTLE_TIME + RESTRICTED_SEARCH_DEADLINE })
      .catch(async () => {
        const shown = await title.textContent().catch(() => null);
        fail(
          `an unanswered query shows ${shown === null ? "no message" : JSON.stringify(shown)} after ${RESTRICTED_SEARCH_DEADLINE / 1000} seconds, expected ${JSON.stringify(expected)}.`,
        );
      });
    if (!requested.some((host) => SEARCH_HOSTS.test(host))) {
      fail("typing a query asks no Algolia host, so nothing was held open.");
    }
    await page.keyboard.press("Escape");
    await page
      .locator(SEARCH_MODAL)
      .waitFor({ state: "detached", timeout: LOAD_TIMEOUT })
      .catch(() =>
        fail(
          "Escape does not close search while the request of the query is open.",
        ),
      );
    const others = requested.filter((host) => !SEARCH_HOSTS.test(host));
    if (others.length > 0) {
      fail(`search asks ${hosts(others)}, which its readers cannot reach.`);
    }
  } catch (error) {
    fail(error.message);
  } finally {
    for (const error of errors) {
      fail(`the console reports an error: ${error.split("\n")[0]}`);
    }
    await page.close();
  }
}

const routes = await pagesOf();
const browser = await chromium.launch();
try {
  const context = await browser.newContext({
    viewport: { width: 1440, height: 900 },
  });
  for (const route of routes) {
    await checkPage(context, route);
  }
  await checkSearch(context);
} finally {
  await browser.close();
}

for (const problem of problems) {
  console.error(`[i18n] ${problem}`);
}
if (problems.length > 0) {
  console.error(
    `[i18n] The "${LOCALE}" site at ${urlOf("/")} has ${problems.length} problem(s) for a reader who reaches no other host.`,
  );
  process.exit(1);
}
console.log(
  `[i18n] ${routes.length} pages of the "${LOCALE}" site at ${urlOf("/")} load within ${LOAD_TIMEOUT / 1000} seconds, without an error, a layout shift or a request to another host. ` +
    (searchConfigured
      ? `Search says within ${RESTRICTED_SEARCH_DEADLINE / 1000} seconds that Algolia does not answer, and closes.`
      : "The site has no index and offers no search."),
);
