#!/usr/bin/env node
// Runs `next build` or `next dev` for one locale of the site:
//
//   node scripts/i18n/locale.mjs build <locale>
//   node scripts/i18n/locale.mjs dev <locale>
//
// Every origin has its own output directory. A locale under a prefix of the
// English origin lands in `out/<prefix>/`, next to the English site, without
// a copy of the `public/` files and with its sitemap at the root of `out/`. A
// locale on an origin of its own lands in `out-<locale>/`.
// docs/website-i18n.md describes the whole pipeline.
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import process from "node:process";
import { fileURLToPath } from "node:url";
import {
  DEFAULT_LOCALE,
  isLocale,
  resolveSite,
  resolveSiteUrls,
} from "../../src/i18n/config.mjs";
import { missingChromeStringSets } from "../../src/i18n/translations.mjs";
import {
  devEnvironment,
  finishPrefixedSite,
  loadEnvironment,
  partialBuildProblem,
  removeObsoleteOutput,
} from "./outputs.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);
const NEXT_BIN = createRequire(import.meta.url).resolve("next/dist/bin/next");

function fail(message) {
  console.error(`[i18n] ${message}`);
  process.exit(1);
}

function next(args) {
  const result = spawnSync(process.execPath, [NEXT_BIN, ...args], {
    cwd: PROJECT_ROOT,
    stdio: "inherit",
  });
  if (result.status !== 0) {
    process.exit(result.status ?? 1);
  }
}

function build(locale) {
  // The `.env*` files are loaded here, before the site is resolved, and the
  // build inherits the result. The script and Next.js then agree on the
  // switch, the layout and the output directory.
  loadEnvironment(PROJECT_ROOT, false);

  const urls = resolveSiteUrls();
  const published = urls[locale] !== null;
  process.env.NEXT_PUBLIC_SITE_LOCALE = locale;
  const site = published ? resolveSite() : null;
  if (locale !== DEFAULT_LOCALE) {
    // Checked before anything is removed, so a build with other settings
    // than those of the English site leaves the output as it is.
    const problem = partialBuildProblem(PROJECT_ROOT, locale, urls);
    if (problem !== null) {
      fail(problem);
    }
    removeObsoleteOutput(PROJECT_ROOT, locale, site);
  }
  if (site === null) {
    console.log(
      `[i18n] The locale "${locale}" is not published, skipping its build.`,
    );
    return;
  }

  // A site under a prefix is exported into the output of the site at the
  // root of its origin, which recreates that directory when it is built.
  if (
    site.basePath &&
    !fs.existsSync(path.join(PROJECT_ROOT, "out", "index.html"))
  ) {
    fail(
      `The "${locale}" site is served under ${site.basePath} and is added to an existing out/. ` +
        `Build the "${DEFAULT_LOCALE}" site first.`,
    );
  }

  const missing = missingChromeStringSets(locale, PROJECT_ROOT);
  if (missing.length > 0) {
    fail(
      `The chrome of the "${locale}" site has no translation for:\n  ${missing.join("\n  ")}\n` +
        "Create each one with `npm run i18n:start -- <file>` and translate it.",
    );
  }

  const start = performance.now();
  next(["build"]);

  if (site.basePath) {
    finishPrefixedSite(PROJECT_ROOT, site);
  }
  const seconds = ((performance.now() - start) / 1000).toFixed(1);
  console.log(
    `[i18n] Built the "${locale}" site into ${site.outputDirectory}/ in ${seconds} s.`,
  );
}

function dev(locale) {
  // The ports of both dev servers come from the shell or the `.env` files.
  loadEnvironment(PROJECT_ROOT, true);
  const { port, variables } = devEnvironment(locale);
  Object.assign(process.env, variables);

  next(["dev", "-p", port]);
}

const [command, locale] = process.argv.slice(2);
if (!isLocale(locale) || (command !== "build" && command !== "dev")) {
  fail("Usage: node scripts/i18n/locale.mjs <build|dev> <en|zh-cn>");
}

if (command === "build") {
  build(locale);
} else {
  dev(locale);
}
