#!/usr/bin/env node
// Starts the translation of an English source, or the update of one:
//
//   node scripts/i18n/start-translation.mjs <English source>...
//
// Handles string sets (`*.strings.ts`) and the files of `content/` (Markdown
// and `structure.yaml`). The script reads the English source once and writes
// that text to a snapshot outside the repository. The translator works from
// the snapshot, never from the English file in the checkout.
//
// Before the snapshot of a Markdown file is taken, every heading of the
// English file gets its id written as a marker, so the ids no longer follow
// the text or the order of the headings. A new heading never gets an id that
// the translation or the source it records still carries.
//
// A translation that does not exist is created from the snapshot with its
// hash, ready to be translated in place. One that exists is not touched: the
// script prints what changed between the source it records and the snapshot,
// and `finish-translation.mjs` records the hash of the snapshot once the
// translation is in line with it. An update that is abandoned therefore
// stays stale.
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
import matter from "gray-matter";
import {
  CONTENT_DIRECTORY,
  TRANSLATED_FRONTMATTER_KEYS,
  sourceHash,
  translatedContentFile,
  translatedStringSet,
} from "../../src/i18n/translations.mjs";
import { npmCommand } from "./commands.mjs";
import {
  listAnchors,
  listHeadings,
  splitFrontmatter,
  withPinnedHeadings,
} from "./headings.mjs";
import {
  loadStrings,
  printStringSet,
  stringSetProblem,
} from "./string-set.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

/** The locale translations are written for. English is the source. */
const LOCALE = "zh-cn";

const STRING_SET = /\.strings\.ts$/;
const FRONTMATTER = /^---\r?\n([\s\S]*?)\r?\n---\r?\n/;
const UNTRANSLATED = /\/\/ untranslated[ \t]*$/gm;
const HASH_COMMENT = /^\/\/ sourceHash: .*\r?\n/;
const HASH_KEY = /^sourceHash: .*$/m;
const RECORDED_HASH = /^(?:\/\/ )?sourceHash: "?([0-9a-f]{16})"?$/m;

/**
 * @typedef {object} StartedTranslation
 * @property {string} translation The translation, relative to the project root.
 * @property {boolean} created Whether the translation was created.
 * @property {boolean} pinned Whether heading ids were written into the
 *   English file. That change is committed with the translation.
 * @property {string} hash Hash of the snapshot.
 * @property {string} snapshot Path of the English text the hash names. The
 *   translator reads this file, not the one in the checkout.
 * @property {string | null} changes For an existing translation, what
 *   changed from the source it records to the snapshot: a diff, an empty
 *   string when nothing changed, `null` when the recorded source is neither
 *   a snapshot nor in the git history.
 * @property {string | null} unfinished For an existing translation, what
 *   shows that it is not translated yet, whatever hash it records: strings
 *   marked `// untranslated`, a body or titles that are still the English
 *   ones. `null` when nothing does.
 * @property {string[]} headings For a Markdown file, the headings of the
 *   snapshot with their ids, e.g. `#arguments  Arguments`.
 * @property {{ removed: string[], added: string[] } | null} anchors For an
 *   existing Markdown translation whose recorded source is known, the
 *   heading ids the source lost and gained since.
 */

/**
 * Path of the snapshot of a source: below the temporary directory, in a
 * directory named after the project and the hash of the text, at the path
 * of the source. A hash therefore names the snapshot of one source of one
 * checkout, also when another source has the same file name or text.
 *
 * @param {string} projectRoot
 * @param {string} hash
 * @param {string} file The source, relative to the project root.
 */
function snapshotPath(projectRoot, hash, file) {
  return path.join(
    os.tmpdir(),
    "website-i18n",
    sourceHash(path.resolve(projectRoot)),
    hash,
    ...file.split("/"),
  );
}

/**
 * Writes a text as a snapshot of a source and returns the path.
 *
 * @param {string} projectRoot
 * @param {string} text
 * @param {string} file The source, relative to the project root.
 */
function writeSnapshot(projectRoot, text, file) {
  const snapshot = snapshotPath(projectRoot, sourceHash(text), file);
  fs.mkdirSync(path.dirname(snapshot), { recursive: true });
  fs.writeFileSync(snapshot, text);
  return snapshot;
}

/**
 * The kind of a source and the path of its translation.
 *
 * @param {string} source Path of the English source.
 * @param {string} projectRoot
 */
function describeSource(source, projectRoot) {
  const file = path
    .relative(projectRoot, path.resolve(source))
    .split(path.sep)
    .join("/");
  const kind = STRING_SET.test(file)
    ? "stringSet"
    : path.posix.basename(file) === "structure.yaml"
      ? "structure"
      : /\.mdx?$/.test(file)
        ? "document"
        : null;
  const translation =
    kind === "stringSet"
      ? translatedStringSet(file, LOCALE)
      : kind === null
        ? null
        : translatedContentFile(file, LOCALE);
  if (translation === null) {
    throw new Error(
      `${source} is neither a string set (*.strings.ts) nor a Markdown file or structure.yaml under ${CONTENT_DIRECTORY}/.`,
    );
  }
  return { file, kind, translation };
}

/** The body of a Markdown file, without its frontmatter. */
function documentBody(text) {
  return splitFrontmatter(text).body;
}

/**
 * What shows that a translation is not translated yet, or `null`. A
 * translation records the hash of its source from the moment it is created,
 * so the hash does not tell.
 *
 * @param {string} text The translation.
 * @param {string} source The English text it is compared with.
 * @param {"stringSet" | "document" | "structure"} kind
 */
function unfinishedWork(text, source, kind) {
  if (kind === "stringSet") {
    const marked = text.match(UNTRANSLATED)?.length ?? 0;
    return marked > 0 ? `${marked} string(s) marked // untranslated` : null;
  }
  if (kind === "structure") {
    return text.replace(HASH_KEY, "").trim() === source.trim()
      ? "the titles are the English ones"
      : null;
  }
  const body = (file) => documentBody(file).replace(/\r\n/g, "\n").trim();
  return body(text) !== "" && body(text) === body(source)
    ? "the body is the English body"
    : null;
}

/**
 * A new translation of a Markdown file: the frontmatter keys a translation
 * supplies, the hash of the source, and the English body, whose headings
 * carry their ids.
 *
 * @param {string} text The English file.
 * @param {string} hash
 */
function newDocument(text, hash) {
  const { data } = matter(text);
  // A JSON string is a YAML string in double quotes, which is the form
  // `i18n:lint` asks of a translated value, however the source writes it.
  const kept = Object.keys(data)
    .filter((key) => TRANSLATED_FRONTMATTER_KEYS.includes(key))
    .map((key) => `${key}: ${JSON.stringify(data[key])}`);
  return `---\n${[...kept, `sourceHash: "${hash}"`].join("\n")}\n---\n${documentBody(text)}`;
}

/**
 * Writes the id of every heading of an English Markdown file into the file
 * as a marker, where the heading has none. From then on the ids are fixed:
 * they follow neither the text nor the order of the headings. The rendered
 * page does not change.
 *
 * A new heading does not take an id that the translation of the file or the
 * source that translation records carries: such an id names a section the
 * source lost, and the translation, which stays live, still answers it.
 *
 * @param {string} source Path of the English Markdown file.
 * @param {string} projectRoot
 * @returns {Promise<{ text: string, changed: boolean }>} The text of the
 *   file with the ids, and whether the file was written.
 */
export async function pinHeadingIds(source, projectRoot = PROJECT_ROOT) {
  const file = path.resolve(source);
  const text = fs.readFileSync(file, "utf8");
  const pinned = await withPinnedHeadings(
    text,
    await retiredHeadingIds(file, projectRoot),
  );
  if (pinned === text) {
    return { text, changed: false };
  }
  // The file was read before the passes above. An edit that was saved while
  // they ran is not in `text` and must not be overwritten.
  if (fs.readFileSync(file, "utf8") !== text) {
    throw new Error(
      `${source} changed while its heading ids were computed. Nothing was written. Run the command again.`,
    );
  }
  fs.writeFileSync(file, pinned);
  return { text: pinned, changed: true };
}

/**
 * The heading ids the translation of an English Markdown file carries, and
 * those of the source that translation records. Empty for a file without a
 * translation.
 *
 * @param {string} source Absolute path of the English Markdown file.
 * @param {string} projectRoot
 * @returns {Promise<string[]>}
 */
async function retiredHeadingIds(source, projectRoot) {
  const file = path.relative(projectRoot, source).split(path.sep).join("/");
  const translation = translatedContentFile(file, LOCALE);
  const target = translation && path.join(projectRoot, translation);
  if (!target || !fs.existsSync(target)) {
    return [];
  }
  const translated = fs.readFileSync(target, "utf8");
  const recorded = recordedSource(
    file,
    RECORDED_HASH.exec(translated)?.[1],
    projectRoot,
  );
  try {
    return [
      ...(await listAnchors(documentBody(translated))),
      ...(recorded === null ? [] : await listAnchors(documentBody(recorded))),
    ];
  } catch (error) {
    throw new Error(
      `The heading ids of ${translation} and of the source it records cannot be read: ${error.message}`,
      { cause: error },
    );
  }
}

/**
 * The translation with the hash of the snapshot in place of the one it
 * records.
 *
 * @param {string} text The translation.
 * @param {string} hash
 * @param {"stringSet" | "document" | "structure"} kind
 */
function withHash(text, hash, kind) {
  if (kind === "stringSet") {
    return `// sourceHash: ${hash}\n${text.replace(HASH_COMMENT, "")}`;
  }
  const line = `sourceHash: "${hash}"`;
  if (kind === "structure") {
    return HASH_KEY.test(text)
      ? text.replace(HASH_KEY, line)
      : `${line}\n${text}`;
  }
  const frontmatter = FRONTMATTER.exec(text);
  if (!frontmatter) {
    return `---\n${line}\n---\n${text}`;
  }
  const block = HASH_KEY.test(frontmatter[1])
    ? frontmatter[1].replace(HASH_KEY, line)
    : `${frontmatter[1]}\n${line}`;
  return `---\n${block}\n---\n${text.slice(frontmatter[0].length)}`;
}

function git(projectRoot, ...args) {
  return spawnSync("git", args, {
    cwd: projectRoot,
    encoding: "utf8",
    maxBuffer: 64 * 1024 * 1024,
  });
}

/**
 * The English source a translation records: the snapshot of the file with
 * the recorded hash when this checkout still has it, or else the revision of
 * the file in the git history with that hash. The history is followed
 * through renames, a staged one included, and each revision is read at the
 * path it had. `null` when there is none.
 *
 * @param {string} file The English file, relative to the project root.
 * @param {string | undefined} recorded The hash the translation records.
 * @param {string} projectRoot
 */
function recordedSource(file, recorded, projectRoot) {
  if (recorded === undefined) {
    return null;
  }
  // The snapshot is the exact text the translator read, also when that text
  // was never committed.
  const snapshot = snapshotPath(projectRoot, recorded, file);
  if (fs.existsSync(snapshot)) {
    const text = fs.readFileSync(snapshot, "utf8");
    if (sourceHash(text) === recorded) {
      return text;
    }
  }
  // Paths of the history are relative to the root of the repository.
  const prefix = git(projectRoot, "rev-parse", "--show-prefix").stdout?.trim();
  let current = `${prefix ?? ""}${file}`;
  const staged = git(
    projectRoot,
    "diff",
    "--cached",
    "--name-status",
    "--find-renames",
    "--diff-filter=R",
  );
  for (const line of staged.stdout?.split("\n") ?? []) {
    const [, from, to] = line.split("\t");
    if (to === current) {
      current = from;
    }
  }

  const history = git(
    projectRoot,
    "log",
    "--follow",
    "--format=%H",
    "--name-only",
    "-n",
    "200",
    "--",
    `:/${current}`,
  );
  let revision = null;
  for (const line of history.stdout?.split("\n").filter(Boolean) ?? []) {
    if (/^[0-9a-f]{40,}$/.test(line)) {
      revision = line;
      continue;
    }
    const earlier = git(projectRoot, "show", `${revision}:${line}`);
    if (earlier.status === 0 && sourceHash(earlier.stdout) === recorded) {
      return earlier.stdout;
    }
  }
  return null;
}

/**
 * Creates the translation of an English source from a snapshot of it. For a
 * translation that exists, reports what changed since the source it records
 * and leaves it as it is.
 *
 * @param {string} source Path of the English source.
 * @param {string} projectRoot
 * @returns {Promise<StartedTranslation>}
 */
export async function startTranslation(source, projectRoot = PROJECT_ROOT) {
  const { file, kind, translation } = describeSource(source, projectRoot);
  // The English file is read once. Everything below works on this text,
  // which for a Markdown file is the one with the heading ids.
  const { text, changed: pinned } =
    kind === "document"
      ? await pinHeadingIds(path.join(projectRoot, file), projectRoot)
      : {
          text: fs.readFileSync(path.join(projectRoot, file), "utf8"),
          changed: false,
        };
  if (kind === "stringSet") {
    const problem = stringSetProblem(text, file);
    if (problem !== null) {
      throw new Error(`${file} is no string set. ${problem}`);
    }
  }
  const hash = sourceHash(text);
  const snapshot = writeSnapshot(projectRoot, text, file);
  const target = path.join(projectRoot, translation);
  const created = !fs.existsSync(target);
  const headings =
    kind === "document" ? await listHeadings(documentBody(text)) : [];

  let changes = null;
  let anchors = null;
  let unfinished = null;
  if (!created) {
    const translated = fs.readFileSync(target, "utf8");
    unfinished = unfinishedWork(translated, text, kind);
    const recorded = RECORDED_HASH.exec(translated)?.[1];
    const earlier =
      recorded === hash ? text : recordedSource(file, recorded, projectRoot);
    if (earlier !== null) {
      changes =
        earlier === text
          ? ""
          : git(
              projectRoot,
              "diff",
              "--no-index",
              "--no-color",
              writeSnapshot(projectRoot, earlier, file),
              snapshot,
            ).stdout;
      if (kind === "document") {
        const before = await listAnchors(documentBody(earlier));
        const after = headings.flatMap(({ id, aliases }) => [id, ...aliases]);
        anchors = {
          removed: before.filter((id) => !after.includes(id)),
          added: after.filter((id) => !before.includes(id)),
        };
      }
    }
  } else {
    let content;
    if (kind === "stringSet") {
      // Every string is the English one of the snapshot and is marked as
      // not translated yet.
      content = await printStringSet({
        target,
        hash,
        strings: await loadStrings(snapshot, text),
        untranslated: () => true,
      });
    } else if (kind === "structure") {
      content = `sourceHash: "${hash}"\n${text}`;
    } else {
      content = newDocument(text, hash);
    }
    fs.mkdirSync(path.dirname(target), { recursive: true });
    fs.writeFileSync(target, content);
  }

  return {
    translation,
    created,
    pinned,
    hash,
    snapshot,
    changes,
    unfinished,
    headings: headings.map(
      ({ id, aliases, text: heading }) =>
        `${[id, ...aliases].map((anchor) => `#${anchor}`).join(" ")}  ${heading}`,
    ),
    anchors,
  };
}

/**
 * Records the hash of a snapshot in the translation that was brought in
 * line with it. The English file in the checkout is not read: the hash names
 * the snapshot `startTranslation` wrote for this source, which must still
 * exist.
 *
 * @param {string} source Path of the English source.
 * @param {string} hash Hash of the snapshot the translation was made from.
 * @param {string} projectRoot
 * @returns {string} The translation, relative to the project root.
 */
export function finishTranslation(source, hash, projectRoot = PROJECT_ROOT) {
  const { file, kind, translation } = describeSource(source, projectRoot);
  const snapshot = snapshotPath(projectRoot, hash, file);
  if (
    !fs.existsSync(snapshot) ||
    sourceHash(fs.readFileSync(snapshot, "utf8")) !== hash
  ) {
    throw new Error(
      `There is no snapshot of ${source} with the hash ${hash}. Run i18n:start for this source again and work from the snapshot it names.`,
    );
  }
  const target = path.join(projectRoot, translation);
  if (!fs.existsSync(target)) {
    throw new Error(`${translation} does not exist. Run i18n:start first.`);
  }
  fs.writeFileSync(
    target,
    withHash(fs.readFileSync(target, "utf8"), hash, kind),
  );
  return translation;
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  const sources = process.argv.slice(2);
  if (sources.length === 0) {
    console.error(
      "Usage: node scripts/i18n/start-translation.mjs <English source>...",
    );
    process.exit(1);
  }
  for (const source of sources) {
    try {
      const started = await startTranslation(source);
      if (started.pinned) {
        console.log(
          `[i18n] Wrote heading ids into ${source}. Commit that change with the translation.`,
        );
      }
      if (started.created) {
        console.log(
          `[i18n] Created ${started.translation} from ${started.snapshot}. Translate it in place.`,
        );
        continue;
      }
      if (started.changes === "") {
        console.log(
          `[i18n] ${started.translation} records the current source, whose snapshot is ${started.snapshot}. ` +
            (started.unfinished === null
              ? "The source did not change since."
              : `It is not translated yet (${started.unfinished}). Translate it in place.`),
        );
        continue;
      }
      console.log(
        `[i18n] Bring ${started.translation} in line with ${started.snapshot}, then run:\n  ${npmCommand("i18n:finish", source, started.hash)}`,
      );
      if (started.headings.length > 0) {
        console.log(
          `Heading ids of the source:\n  ${started.headings.join("\n  ")}`,
        );
      }
      if (started.anchors?.removed.length) {
        console.log(
          `Ids the source lost. Keep each one as an alias after the new id where its section still exists:\n  ${started.anchors.removed.join(" ")}`,
        );
      }
      console.log(
        started.changes === null
          ? "The source it records is neither a snapshot of this checkout nor in the git history. Compare the whole text."
          : `Changes of the source:\n${started.changes}`,
      );
    } catch (error) {
      console.error(`[i18n] ${error.message}`);
      process.exitCode = 1;
    }
  }
}
