#!/usr/bin/env node
// Compares the English pages of a build with a baseline build:
//
//   node scripts/i18n/compare-english-output.mjs <baseline out> [<out>]
//
// A page counts as identical when its HTML matches the baseline once the
// build id and the hashed names of `/_next/static` assets are masked. A page
// that does not is compared again without its asset references, its React
// payload scripts and the markup that advertises another locale
// (ALLOWED_ADDITIONS), and with the children of `<head>` in a fixed order.
// The script lists every page that still differs, was added or is missing,
// and exits with 1 when there is one.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath } from "node:url";
import { parse } from "node-html-parser";
import { DEFAULT_LOCALE, LOCALES } from "../../src/i18n/config.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

// Directories of the sites that are served under a prefix.
const PREFIXED_SITES = new Set(
  Object.keys(LOCALES).filter((locale) => locale !== DEFAULT_LOCALE),
);

/** Markup the English site gains once another locale is published. */
const ALLOWED_ADDITIONS = [
  'link[rel="alternate"][hreflang]',
  'meta[property="og:locale"]',
  'meta[property="og:locale:alternate"]',
  "[data-language-switcher]",
];

const HASHED_ASSET = /\/_next\/static\/(chunks|media)\/[^"'\\\s)]+/g;

function readBuildId(outputRoot) {
  const staticRoot = path.join(outputRoot, "_next", "static");
  const buildId = fs
    .readdirSync(staticRoot)
    .find((name) =>
      fs.existsSync(path.join(staticRoot, name, "_buildManifest.js")),
    );
  if (!buildId) {
    throw new Error(`No build id found under ${staticRoot}.`);
  }
  return buildId;
}

function listHtml(outputRoot) {
  const files = [];
  const pending = [""];
  while (pending.length > 0) {
    const directory = pending.pop();
    for (const entry of fs.readdirSync(path.join(outputRoot, directory), {
      withFileTypes: true,
    })) {
      const relative = path.posix.join(directory, entry.name);
      if (entry.isDirectory()) {
        if (!(directory === "" && PREFIXED_SITES.has(entry.name))) {
          pending.push(relative);
        }
      } else if (entry.name.endsWith(".html")) {
        files.push(relative);
      }
    }
  }
  return files.sort();
}

function maskBuild(html, buildId) {
  return html
    .replaceAll(buildId, "BUILD_ID")
    .replace(HASHED_ASSET, "/_next/static/$1/HASHED");
}

function renderedMarkup(maskedHtml) {
  const document = parse(maskedHtml, { comment: true });
  for (const node of document.querySelectorAll(ALLOWED_ADDITIONS.join(","))) {
    node.remove();
  }
  for (const script of document.querySelectorAll("script")) {
    const source = script.getAttribute("src") ?? "";
    if (
      source.startsWith("/_next/static/") ||
      script.textContent.includes("self.__next_f")
    ) {
      script.remove();
    }
  }
  for (const link of document.querySelectorAll("link")) {
    if ((link.getAttribute("href") ?? "").startsWith("/_next/static/")) {
      link.remove();
    }
  }
  // Next.js streams the metadata tags into <head> when they resolve, so two
  // builds of the same source can order the children of <head> differently.
  const head = document.querySelector("head");
  if (head) {
    head.innerHTML = head.childNodes
      .map((node) => node.toString())
      .sort()
      .join("");
  }
  return document.toString();
}

function firstDifference(baseline, current) {
  let index = 0;
  while (index < baseline.length && baseline[index] === current[index]) {
    index++;
  }
  const from = Math.max(0, index - 80);
  return (
    `  baseline: ${JSON.stringify(baseline.slice(from, index + 120))}\n` +
    `  current:  ${JSON.stringify(current.slice(from, index + 120))}`
  );
}

const [baselineArgument, currentArgument] = process.argv.slice(2);
if (!baselineArgument) {
  console.error(
    "Usage: node scripts/i18n/compare-english-output.mjs <baseline out> [<out>]",
  );
  process.exit(1);
}

const baselineRoot = path.resolve(baselineArgument);
const currentRoot = path.resolve(
  currentArgument ?? path.join(PROJECT_ROOT, "out"),
);
const baselineBuildId = readBuildId(baselineRoot);
const currentBuildId = readBuildId(currentRoot);
const baselineFiles = listHtml(baselineRoot);
const currentFiles = new Set(listHtml(currentRoot));

const problems = [];
let identical = 0;
let sameMarkup = 0;
for (const file of baselineFiles) {
  if (!currentFiles.delete(file)) {
    problems.push(`missing: ${file}`);
    continue;
  }
  const baseline = maskBuild(
    fs.readFileSync(path.join(baselineRoot, file), "utf8"),
    baselineBuildId,
  );
  const current = maskBuild(
    fs.readFileSync(path.join(currentRoot, file), "utf8"),
    currentBuildId,
  );
  if (baseline === current) {
    identical++;
    continue;
  }
  const baselineMarkup = renderedMarkup(baseline);
  const currentMarkup = renderedMarkup(current);
  if (baselineMarkup === currentMarkup) {
    sameMarkup++;
  } else {
    problems.push(
      `differs: ${file}\n${firstDifference(baselineMarkup, currentMarkup)}`,
    );
  }
}
for (const file of currentFiles) {
  problems.push(`added: ${file}`);
}

console.log(
  `[i18n] ${baselineFiles.length} English pages in the baseline: ` +
    `${identical} identical, ${sameMarkup} with the same rendered markup.`,
);
if (problems.length > 0) {
  console.error(problems.join("\n"));
  console.error(`[i18n] ${problems.length} pages differ from the baseline.`);
  process.exit(1);
}
