#!/usr/bin/env node
// Standalone git metadata step, run as part of the release workflow (and the
// local `ci-local.sh` script). Walks the git history of the tracked content
// directories and writes `git-metadata.generated.json` mapping each
// doc/blog/video file to its last commit date and author. The app reads this
// file at build time; when it is absent it falls back to static placeholder
// metadata.
//
// A commit that only writes the ids its headings already have as markers
// (`## Setup {/* #setup */}`) does not change the rendered page or its
// anchors and is not the last change of a Markdown file. The translated
// content trees are tracked as well, so a translation has the date of its
// own last change.
//
// A shallow checkout cannot produce accurate attribution, so this fails hard
// instead of silently degrading. Use `actions/checkout` with `fetch-depth: 0`.
import { execFileSync, spawnSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { DEFAULT_LOCALE, LOCALES } from "../src/i18n/config.mjs";
import { CONTENT_DIRECTORY } from "../src/i18n/translations.mjs";
import { withPinnedHeadings } from "./i18n/headings.mjs";

const WEBSITE_ROOT = process.cwd();
const OUTPUT_PATH = path.join(WEBSITE_ROOT, "git-metadata.generated.json");
const HEADER = "@@COMMIT@@";

const TRACKED_DIRS = [
  path.join(WEBSITE_ROOT, "content", "docs"),
  path.join(WEBSITE_ROOT, "content", "blog"),
  path.join(WEBSITE_ROOT, "content", "videos"),
  path.join(WEBSITE_ROOT, "app", "(content)"),
  ...Object.keys(LOCALES)
    .filter((locale) => locale !== DEFAULT_LOCALE)
    .map((locale) => path.join(WEBSITE_ROOT, `${CONTENT_DIRECTORY}-${locale}`)),
];

function gitRoot() {
  const res = spawnSync("git", ["rev-parse", "--show-toplevel"], {
    cwd: WEBSITE_ROOT,
    encoding: "utf-8",
  });
  if (res.status !== 0) {
    throw new Error("not a git repository, cannot generate git metadata");
  }
  return res.stdout.trim();
}

function assertNotShallow(repoRoot) {
  const res = spawnSync("git", ["rev-parse", "--is-shallow-repository"], {
    cwd: repoRoot,
    encoding: "utf-8",
  });
  if (res.status === 0 && res.stdout.trim() === "true") {
    throw new Error(
      "shallow clone detected, doc attribution requires full history. " +
        "Use `actions/checkout` with `fetch-depth: 0` in CI.",
    );
  }
}

function isTrackedFile(repoRelativeFile) {
  if (/\.mdx?$/.test(repoRelativeFile)) {
    return true;
  }
  return path.basename(repoRelativeFile) === "page.tsx";
}

/**
 * Whether a commit changed nothing in a Markdown file but wrote ids of its
 * headings as markers: both revisions are the same text once every heading
 * carries the id the site gives it. A changed id, a new alias or a change of
 * any other text, marker-shaped text in a code block included, is a change
 * of the page. So is a revision the site cannot compile.
 */
async function writesOnlyHeadingIds(repoRoot, commit, repoRelativeFile) {
  const [before, after] = [`${commit}^`, commit].map((revision) =>
    spawnSync("git", ["show", `${revision}:${repoRelativeFile}`], {
      cwd: repoRoot,
      encoding: "utf-8",
      maxBuffer: 64 * 1024 * 1024,
    }),
  );
  if (before.status !== 0 || after.status !== 0) {
    return false;
  }
  try {
    return (
      (await withPinnedHeadings(before.stdout)) ===
      (await withPinnedHeadings(after.stdout))
    );
  } catch {
    return false;
  }
}

async function buildManifest(repoRoot) {
  const trackedPaths = TRACKED_DIRS.map((p) => path.relative(repoRoot, p));

  const stdout = execFileSync(
    "git",
    [
      "-c",
      "core.quotePath=false",
      "log",
      // A rename is listed as the addition of the new path, with the
      // numbers of added and removed lines like every other change.
      "--numstat",
      "--no-renames",
      "--no-merges",
      "--diff-filter=AM",
      `--format=${HEADER}%H%x09%aI%x09%an`,
      "--",
      ...trackedPaths,
    ],
    {
      cwd: repoRoot,
      encoding: "utf-8",
      maxBuffer: 256 * 1024 * 1024,
      stdio: ["ignore", "pipe", "ignore"],
    },
  );

  const out = {};
  let currentCommit = null;
  let currentDate = null;
  let currentAuthor = null;

  for (const line of stdout.split("\n")) {
    if (line === "") {
      continue;
    }
    if (line.startsWith(HEADER)) {
      [currentCommit, currentDate, currentAuthor = ""] = line
        .slice(HEADER.length)
        .split("\t");
      continue;
    }
    const [added, removed, file] = line.split("\t");
    if (currentDate === null || file === undefined || !isTrackedFile(file)) {
      continue;
    }
    const abs = path.join(repoRoot, file);
    const key = path.relative(WEBSITE_ROOT, abs);
    if (key.startsWith("..") || out[key]) {
      continue;
    }
    // A marker is written into the line of its heading, so such a commit
    // removes as many lines as it adds. Only then are the texts compared.
    if (
      /\.mdx?$/.test(file) &&
      added === removed &&
      (await writesOnlyHeadingIds(repoRoot, currentCommit, file))
    ) {
      continue;
    }
    out[key] = { date: currentDate, author: currentAuthor ?? "" };
  }

  return out;
}

try {
  const repoRoot = gitRoot();
  assertNotShallow(repoRoot);
  const manifest = await buildManifest(repoRoot);
  fs.writeFileSync(OUTPUT_PATH, JSON.stringify(manifest, null, 2));
  console.log(
    `[git-metadata] wrote ${Object.keys(manifest).length} entries to ` +
      path.relative(WEBSITE_ROOT, OUTPUT_PATH),
  );
} catch (err) {
  console.error(`[git-metadata] ${err?.message ?? err}`);
  process.exit(1);
}
