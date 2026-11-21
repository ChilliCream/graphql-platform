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
// the text or the order of the headings.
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
import prettier from "prettier";
import {
  CONTENT_DIRECTORY,
  TRANSLATED_FRONTMATTER_KEYS,
  sourceHash,
  translatedContentFile,
  translatedStringSet,
} from "../../src/i18n/translations.mjs";
import { listAnchors, listHeadings, withHeadingIds } from "./headings.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

/** The locale translations are written for. English is the source. */
const LOCALE = "zh-cn";

const STRING_SET = /\.strings\.ts$/;
const FRONTMATTER = /^---\r?\n([\s\S]*?)\r?\n---\r?\n/;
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
 *   string when nothing changed, `null` when the recorded source is not in
 *   the git history.
 * @property {string[]} headings For a Markdown file, the headings of the
 *   snapshot with their ids, e.g. `#arguments  Arguments`.
 * @property {{ removed: string[], added: string[] } | null} anchors For an
 *   existing Markdown translation whose recorded source is known, the
 *   heading ids the source lost and gained since.
 */

/**
 * Path of the snapshot of a source: below the temporary directory, in a
 * directory named after the hash of its text.
 *
 * @param {string} hash
 * @param {string} name File name of the source.
 */
function snapshotPath(hash, name) {
  return path.join(os.tmpdir(), "website-i18n", hash, name);
}

/**
 * Writes a text as a snapshot and returns the path.
 *
 * @param {string} text
 * @param {string} name File name of the source.
 */
function writeSnapshot(text, name) {
  const snapshot = snapshotPath(sourceHash(text), name);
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

/**
 * The properties of a string set as lines of source, every string marked as
 * not translated yet.
 *
 * @param {Record<string, unknown>} strings
 * @param {string} indent
 * @returns {string[]}
 */
function printStrings(strings, indent) {
  return Object.entries(strings).flatMap(([key, value]) => {
    const name = /^[A-Za-z_$][\w$]*$/.test(key) ? key : JSON.stringify(key);
    return typeof value === "string"
      ? [`${indent}${name}: ${JSON.stringify(value)}, // untranslated`]
      : [
          `${indent}${name}: {`,
          ...printStrings(value, `${indent}  `),
          `${indent}},`,
        ];
  });
}

/**
 * A new translation of a string set: the English strings of the snapshot
 * under its hash, typed against the source.
 *
 * @param {string} snapshot Path of the snapshot of the English string set.
 * @param {string} hash
 */
async function newStringSet(snapshot, hash) {
  const { default: strings } = await import(pathToFileURL(snapshot).href);
  const name = path.basename(snapshot, ".ts");
  return [
    `// sourceHash: ${hash}`,
    `import type source from "./${name}";`,
    "",
    "export default {",
    ...printStrings(strings, "  "),
    "} satisfies typeof source;",
    "",
  ].join("\n");
}

/** The body of a Markdown file, without its frontmatter. */
function documentBody(text) {
  const frontmatter = FRONTMATTER.exec(text);
  return frontmatter ? text.slice(frontmatter[0].length) : text;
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
  const frontmatter = FRONTMATTER.exec(text);
  // A top-level key and the lines that continue its value form one entry.
  const entries = (frontmatter?.[1] ?? "").split(/\r?\n(?=[^\s#])/);
  const kept = entries.filter((entry) =>
    TRANSLATED_FRONTMATTER_KEYS.includes(entry.split(":", 1)[0]),
  );
  return `---\n${[...kept, `sourceHash: "${hash}"`].join("\n")}\n---\n${documentBody(text)}`;
}

/**
 * Writes the id of every heading of an English Markdown file into the file
 * as a marker, where the heading has none. From then on the ids are fixed:
 * they follow neither the text nor the order of the headings. The rendered
 * page does not change.
 *
 * @param {string} source Path of the English Markdown file.
 * @returns {Promise<boolean>} Whether the file changed.
 */
export async function pinHeadingIds(source) {
  const file = path.resolve(source);
  const text = fs.readFileSync(file, "utf8");
  const head = FRONTMATTER.exec(text)?.[0] ?? "";
  const body = await withHeadingIds(text.slice(head.length));
  // Rejects ids that are used twice before anything is written.
  await listHeadings(body);
  if (head + body === text) {
    return false;
  }
  fs.writeFileSync(file, head + body);
  return true;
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
 * The English source a translation records: the revision of the file in the
 * git history that has the recorded hash. `null` when there is none.
 *
 * @param {string} file The English file, relative to the project root.
 * @param {string | undefined} recorded The hash the translation records.
 * @param {string} projectRoot
 */
function recordedSource(file, recorded, projectRoot) {
  if (recorded === undefined) {
    return null;
  }
  const revisions = git(
    projectRoot,
    "log",
    "--format=%H",
    "-n",
    "200",
    "--",
    file,
  );
  for (const revision of revisions.stdout?.split("\n").filter(Boolean) ?? []) {
    const earlier = git(projectRoot, "show", `${revision}:./${file}`);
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
  const pinned =
    kind === "document"
      ? await pinHeadingIds(path.join(projectRoot, file))
      : false;

  // The English file is read once. Everything below works on this text.
  const text = fs.readFileSync(path.join(projectRoot, file), "utf8");
  const hash = sourceHash(text);
  const name = path.posix.basename(file);
  const snapshot = writeSnapshot(text, name);
  const target = path.join(projectRoot, translation);
  const created = !fs.existsSync(target);
  const headings =
    kind === "document" ? await listHeadings(documentBody(text)) : [];

  let changes = null;
  let anchors = null;
  if (!created) {
    const recorded = RECORDED_HASH.exec(fs.readFileSync(target, "utf8"))?.[1];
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
              writeSnapshot(earlier, name),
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
      content = await prettier.format(await newStringSet(snapshot, hash), {
        ...(await prettier.resolveConfig(target)),
        filepath: target,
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
 * the snapshot `startTranslation` wrote, which must still exist.
 *
 * @param {string} source Path of the English source.
 * @param {string} hash Hash of the snapshot the translation was made from.
 * @param {string} projectRoot
 * @returns {string} The translation, relative to the project root.
 */
export function finishTranslation(source, hash, projectRoot = PROJECT_ROOT) {
  const { file, kind, translation } = describeSource(source, projectRoot);
  const snapshot = snapshotPath(hash, path.posix.basename(file));
  if (
    !fs.existsSync(snapshot) ||
    sourceHash(fs.readFileSync(snapshot, "utf8")) !== hash
  ) {
    throw new Error(
      `There is no snapshot of ${source} with the hash ${hash}. Run i18n:start again and work from the snapshot it names.`,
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
          `[i18n] ${started.translation} records the current source. Nothing to update.`,
        );
        continue;
      }
      console.log(
        `[i18n] Bring ${started.translation} in line with ${started.snapshot}, then run:\n  npm run i18n:finish -- ${source} ${started.hash}`,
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
          ? "The source it records is not in the git history. Compare the whole text."
          : `Changes of the source:\n${started.changes}`,
      );
    } catch (error) {
      console.error(`[i18n] ${error.message}`);
      process.exitCode = 1;
    }
  }
}
