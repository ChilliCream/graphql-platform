#!/usr/bin/env node
// Compares the English pages of a build with a baseline build:
//
//   node scripts/i18n/compare-english-output.mjs <baseline out> [<out>] [--additions]
//
// Without `--additions` (a build that publishes no other locale) a page must
// be the same page: identical once the build id, the hashed names of
// `/_next/static` assets and the hash in the URL of a share-card image are
// masked, or, failing that, the same rendered
// markup and the same React payload rows in another order. Next.js streams
// both in the order they resolve, so two builds of one source can differ in
// that order and in the row ids that follow from it.
//
// Two rewrites of a page are the same page, in the markup and in the payload:
// adjacent pieces of text count as one text, because a sentence that moved
// from JSX into one string is no longer split where the JSX was, and an
// element with a root-relative `href` counts as a link whatever renders it,
// because a raw `<a>` to a page becomes a `next/link`, which is another
// element type in the payload and writes `href` after the other attributes.
//
// Shiki loads the grammars of embedded languages on demand, so the token
// spans of a code block can differ between two builds of one source. A page
// whose markup differs only inside highlighted code blocks with the same
// text is listed as a warning and does not fail the comparison.
//
// With `--additions` (a build that publishes another locale) the markup that
// advertises it (ALLOWED_ADDITIONS) is removed before the markup is compared,
// and the React payload, which carries that markup too, is not compared.
//
// The script lists every page that differs, was added or is missing, and
// exits with 1 when there is one.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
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
// Next.js appends a hash of the module of an image route to its URL. It
// changes with the source of the route, also when the image stays the same.
const IMAGE_ROUTE_HASH = /(\/(?:opengraph|twitter)-image[\w-]*)\?[0-9a-f]{16}/g;
const PAYLOAD_CHUNK = /self\.__next_f\.push\(\[1,("(?:[^"\\]|\\.)*")\]\)/g;
const PAYLOAD_REFERENCE = /"\$([A-Z@]?)[0-9a-f]+(?=[":])/g;
const HIGHLIGHTED_CODE = /^<pre class="shiki/;
const TAG = /<[^>]+>/g;
// React writes this comment between two adjacent pieces of text.
const TEXT_SEPARATOR = /<!-- -->/g;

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
    .replace(HASHED_ASSET, "/_next/static/$1/HASHED")
    .replace(IMAGE_ROUTE_HASH, "$1?HASHED");
}

/** Whether a link target is a root-relative path. */
const isPagePath = (href) =>
  typeof href === "string" && href.startsWith("/") && !href.startsWith("//");

/**
 * The rendered markup of a page: no asset references, no React payload, and
 * the children of `<head>` in a fixed order.
 */
export function renderedMarkup(maskedHtml, removeAdditions, plainCodeBlocks) {
  const document = parse(maskedHtml, { comment: true });
  if (plainCodeBlocks) {
    // The parser keeps the content of <pre> as raw text.
    for (const block of document.querySelectorAll("pre.shiki")) {
      block.textContent = block.textContent.replace(TAG, "");
    }
  }
  if (removeAdditions) {
    for (const node of document.querySelectorAll(ALLOWED_ADDITIONS.join(","))) {
      node.remove();
    }
  }
  // A link to a page has its attributes in the order of their names.
  for (const link of document.querySelectorAll("a[href]")) {
    if (isPagePath(link.getAttribute("href"))) {
      link.setAttributes(
        Object.fromEntries(
          Object.entries(link.attributes).sort(([a], [b]) =>
            a.localeCompare(b),
          ),
        ),
      );
    }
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
  const head = document.querySelector("head");
  if (head) {
    head.innerHTML = head.childNodes
      .map((node) => node.toString())
      .sort()
      .join("");
  }
  return document.toString().replace(TEXT_SEPARATOR, "");
}

/** Whether a value of the payload is a piece of text, not a reference. */
const isText = (value) => typeof value === "string" && !value.startsWith("$");

/**
 * A value of a payload row with adjacent pieces of text among the children
 * of an element joined, and with the type of every element that has a
 * root-relative `href` replaced by one name.
 *
 * @param {unknown} value
 * @param {boolean} children Whether the value is the children of an element.
 */
function normalizePayload(value, children) {
  if (Array.isArray(value)) {
    if (value[0] === "$" && value.length === 4) {
      const [, type, key, props] = value;
      return [
        "$",
        isPagePath(props?.href) ? "LINK" : type,
        key,
        normalizePayload(props, false),
      ];
    }
    const items = value.map((item) => normalizePayload(item, children));
    if (!children) {
      return items;
    }
    const joined = items.reduce(
      (texts, item) =>
        isText(item) && isText(texts.at(-1))
          ? [...texts.slice(0, -1), texts.at(-1) + item]
          : [...texts, item],
      [],
    );
    // Children that are one text are that text.
    return joined.length === 1 && isText(joined[0]) ? joined[0] : joined;
  }
  if (value !== null && typeof value === "object") {
    return Object.fromEntries(
      Object.entries(value).map(([key, item]) => [
        key,
        normalizePayload(item, key === "children"),
      ]),
    );
  }
  return value;
}

/** A payload row as it is compared. A row that is not JSON stays as it is. */
function normalizeRow(body) {
  if (!/^[[{]/.test(body)) {
    return body;
  }
  try {
    return JSON.stringify(normalizePayload(JSON.parse(body), true));
  } catch {
    return body;
  }
}

/**
 * The rows of a page's React payload with their ids and the references to
 * them masked, sorted. Equal for two renderings that differ only in the
 * order the rows were emitted. A row is `<id>:<body>` up to a line break, or
 * `<id>:T<length>,<text>` with a text of that many bytes and no line break
 * after it. Hint rows have an empty id.
 */
export function payloadRows(maskedHtml, plainCodeBlocks) {
  const payload = Buffer.from(
    [...maskedHtml.matchAll(PAYLOAD_CHUNK)]
      .map((match) => JSON.parse(match[1]))
      .join(""),
  );
  const rows = [];
  let offset = 0;
  while (offset < payload.length) {
    const colon = payload.indexOf(":", offset);
    if (
      colon === -1 ||
      !/^[0-9a-f]*$/.test(payload.toString("utf8", offset, colon))
    ) {
      rows.push(payload.toString("utf8", offset));
      break;
    }
    if (payload[colon + 1] === "T".charCodeAt(0)) {
      const comma = payload.indexOf(",", colon);
      const end =
        comma + 1 + parseInt(payload.toString("utf8", colon + 2, comma), 16);
      const text = payload.toString("utf8", comma + 1, end);
      rows.push(
        `ID:T,${plainCodeBlocks && HIGHLIGHTED_CODE.test(text) ? text.replace(TAG, "") : text}`,
      );
      offset = end;
    } else {
      const lineBreak = payload.indexOf("\n", colon);
      const end = lineBreak === -1 ? payload.length : lineBreak;
      rows.push(
        `ID:${normalizeRow(payload.toString("utf8", colon + 1, end).replace(PAYLOAD_REFERENCE, '"$$$1ID'))}`,
      );
      offset = end + 1;
    }
  }
  return rows.sort().join("\n");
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

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  const flags = process.argv.slice(2).filter((value) => value.startsWith("--"));
  const [baselineArgument, currentArgument] = process.argv
    .slice(2)
    .filter((value) => !value.startsWith("--"));
  const additions = flags.includes("--additions");
  if (!baselineArgument || flags.some((flag) => flag !== "--additions")) {
    console.error(
      "Usage: node scripts/i18n/compare-english-output.mjs <baseline out> [<out>] [--additions]",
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
  const highlighting = [];
  let identical = 0;
  let reordered = 0;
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
    const baselineMarkup = renderedMarkup(baseline, additions, false);
    const currentMarkup = renderedMarkup(current, additions, false);
    // Code blocks are reduced to their text only for a page whose markup
    // differs, and such a page is reported.
    const plainCodeBlocks = baselineMarkup !== currentMarkup;
    if (
      plainCodeBlocks &&
      renderedMarkup(baseline, additions, true) !==
        renderedMarkup(current, additions, true)
    ) {
      problems.push(
        `markup differs: ${file}\n${firstDifference(baselineMarkup, currentMarkup)}`,
      );
      continue;
    }
    if (!additions) {
      const baselineRows = payloadRows(baseline, plainCodeBlocks);
      const currentRows = payloadRows(current, plainCodeBlocks);
      if (baselineRows !== currentRows) {
        problems.push(
          `payload differs: ${file}\n${firstDifference(baselineRows, currentRows)}`,
        );
        continue;
      }
    }
    if (plainCodeBlocks) {
      highlighting.push(file);
    } else {
      reordered++;
    }
  }
  for (const file of currentFiles) {
    problems.push(`added: ${file}`);
  }

  console.log(
    `[i18n] ${baselineFiles.length} English pages in the baseline: ` +
      `${identical} identical, ${reordered} ` +
      (additions
        ? "with the same markup apart from the allowed additions."
        : "with the same markup and payload rows in another order."),
  );
  if (highlighting.length > 0) {
    console.warn(
      `[i18n] ${highlighting.length} pages differ only in the token spans of ` +
        `highlighted code with the same text:\n  ${highlighting.join("\n  ")}`,
    );
  }
  if (problems.length > 0) {
    console.error(problems.join("\n"));
    console.error(`[i18n] ${problems.length} pages differ from the baseline.`);
    process.exit(1);
  }
}
