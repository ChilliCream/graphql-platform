#!/usr/bin/env node
// Runs `next build` or `next dev` for one locale of the site:
//
//   node scripts/i18n/locale.mjs build <locale>
//   node scripts/i18n/locale.mjs dev <locale>
//
// Every origin has its own output directory. A locale under a prefix of the
// English origin lands in `out/<prefix>/`, next to the English site, and drops
// its copy of the `public/` files. A locale on an origin of its own lands in
// `out-<locale>/`. docs/website-i18n.md describes the whole pipeline.
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import process from "node:process";
import { fileURLToPath } from "node:url";
import {
  DEFAULT_LOCALE,
  SHARED_PUBLIC_DIRECTORIES,
  isLocale,
  resolveSite,
  resolveSiteUrls,
} from "../../src/i18n/config.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);
const PUBLIC_ROOT = path.join(PROJECT_ROOT, "public");
const NEXT_BIN = createRequire(import.meta.url).resolve("next/dist/bin/next");

// Each locale's dev server has its own port, so both can be linked to each
// other by the language switcher.
const DEV_PORTS = { en: 3002, "zh-cn": 3003 };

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

/**
 * Removes the files Next.js copied from `public/` into a prefixed site. They
 * are served from the root of the origin, where the English build put them.
 */
function removeSharedFiles(siteRoot) {
  for (const entry of fs.readdirSync(PUBLIC_ROOT, { withFileTypes: true })) {
    if (
      entry.isDirectory() &&
      !SHARED_PUBLIC_DIRECTORIES.includes(entry.name)
    ) {
      fail(
        `public/${entry.name} is not listed in SHARED_PUBLIC_DIRECTORIES ` +
          `(src/i18n/config.mjs). Add it, so URLs into it resolve at the root of the origin.`,
      );
    }
    fs.rmSync(path.join(siteRoot, entry.name), {
      recursive: true,
      force: true,
    });
  }
  // Crawlers read robots.txt only at the root of an origin.
  fs.rmSync(path.join(siteRoot, "robots.txt"), { force: true });
}

function build(locale) {
  if (resolveSiteUrls()[locale] === null) {
    console.log(
      `[i18n] The locale "${locale}" is not published, skipping its build.`,
    );
    return;
  }

  process.env.NEXT_PUBLIC_SITE_LOCALE = locale;
  const site = resolveSite();
  const siteRoot = path.join(PROJECT_ROOT, site.outputDirectory);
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

  next(["build"]);

  if (site.basePath) {
    removeSharedFiles(siteRoot);
  }
}

function dev(locale) {
  process.env.NEXT_PUBLIC_SITE_LOCALE = locale;
  process.env.NEXT_PUBLIC_PUBLISH_ZH_CN = "true";
  // Each dev server serves its locale from the root of its own origin.
  process.env.NEXT_PUBLIC_SITE_URL ??= `http://localhost:${DEV_PORTS.en}`;
  process.env.NEXT_PUBLIC_SITE_URL_ZH_CN ??= `http://localhost:${DEV_PORTS["zh-cn"]}`;

  next(["dev", "-p", String(DEV_PORTS[locale])]);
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
