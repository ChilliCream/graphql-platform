#!/usr/bin/env node
// Starts or resumes the translation of an English source:
//
//   node scripts/i18n/start-translation.mjs <English source>...
//
// Handles string sets (`*.strings.ts`) and the files of `content/` (Markdown
// and `structure.yaml`). The script reads the English source once, writes
// that text to a snapshot outside the repository and records its hash in the
// translation. A translation that does not exist is created from the
// snapshot, ready to be translated in place. For one that exists the script
// prints what changed between the source it recorded before and the snapshot.
// The translator works from the snapshot, so the recorded hash names the text
// the translation was made from, whatever happens to the English file later.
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
import { listHeadings, withHeadingIds } from "./headings.mjs";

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
 * @property {string} snapshot Path of the English text the recorded hash
 *   names. The translator reads this file, not the one in the checkout.
 * @property {string | null} changes For an existing translation, what
 *   changed from the source it recorded before to the snapshot: a diff, an
 *   empty string when nothing changed, `null` when the earlier source is not
 *   in the git history.
 * @property {string[]} headings For a Markdown file, the headings of the
 *   snapshot with their ids, e.g. `#arguments  Arguments`.
 */

/**
 * Writes a text below the temporary directory, in a directory named after
 * its hash, and returns the path.
 *
 * @param {string} text
 * @param {string} name File name of the source.
 */
function writeSnapshot(text, name) {
  const directory = path.join(os.tmpdir(), "website-i18n", sourceHash(text));
  fs.mkdirSync(directory, { recursive: true });
  const snapshot = path.join(directory, name);
  fs.writeFileSync(snapshot, text);
  return snapshot;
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
 * supplies, the hash of the source, and the English body with the id of
 * every heading written at its end.
 *
 * @param {string} text The English file.
 * @param {string} hash
 */
async function newDocument(text, hash) {
  const frontmatter = FRONTMATTER.exec(text);
  // A top-level key and the lines that continue its value form one entry.
  const entries = (frontmatter?.[1] ?? "").split(/\r?\n(?=[^\s#])/);
  const kept = entries.filter((entry) =>
    TRANSLATED_FRONTMATTER_KEYS.includes(entry.split(":", 1)[0]),
  );
  const body = await withHeadingIds(documentBody(text));
  return `---\n${[...kept, `sourceHash: "${hash}"`].join("\n")}\n---\n${body}`;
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

/**
 * The diff from the English source a translation recorded to the snapshot.
 * The earlier source is the revision of the file in the git history that has
 * the recorded hash. `null` when there is none.
 *
 * @param {string} file The English file, relative to the project root.
 * @param {string | undefined} recorded The hash the translation recorded.
 * @param {string} snapshot
 * @param {string} projectRoot
 */
function changesSince(file, recorded, snapshot, projectRoot) {
  const git = (...args) =>
    spawnSync("git", args, {
      cwd: projectRoot,
      encoding: "utf8",
      maxBuffer: 64 * 1024 * 1024,
    });
  if (recorded === undefined) {
    return null;
  }
  const revisions = git("log", "--format=%H", "-n", "200", "--", file);
  for (const revision of revisions.stdout?.split("\n").filter(Boolean) ?? []) {
    const earlier = git("show", `${revision}:./${file}`);
    if (earlier.status === 0 && sourceHash(earlier.stdout) === recorded) {
      return git(
        "diff",
        "--no-index",
        "--no-color",
        writeSnapshot(earlier.stdout, path.basename(file)),
        snapshot,
      ).stdout;
    }
  }
  return null;
}

/**
 * Creates the translation of an English source from a snapshot of it, or
 * records the hash of the snapshot in the translation that exists.
 *
 * @param {string} source Path of the English source.
 * @param {string} projectRoot
 * @returns {Promise<StartedTranslation>}
 */
export async function startTranslation(source, projectRoot = PROJECT_ROOT) {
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

  // The English file is read once. Everything below works on this text.
  const text = fs.readFileSync(path.join(projectRoot, file), "utf8");
  const hash = sourceHash(text);
  const snapshot = writeSnapshot(text, path.posix.basename(file));
  const target = path.join(projectRoot, translation);
  const created = !fs.existsSync(target);

  let content;
  let changes = null;
  if (!created) {
    const existing = fs.readFileSync(target, "utf8");
    const recorded = RECORDED_HASH.exec(existing)?.[1];
    changes =
      recorded === hash
        ? ""
        : changesSince(file, recorded, snapshot, projectRoot);
    content = withHash(existing, hash, kind);
  } else if (kind === "stringSet") {
    content = await prettier.format(await newStringSet(snapshot, hash), {
      ...(await prettier.resolveConfig(target)),
      filepath: target,
    });
  } else if (kind === "structure") {
    content = `sourceHash: "${hash}"\n${text}`;
  } else {
    content = await newDocument(text, hash);
  }

  fs.mkdirSync(path.dirname(target), { recursive: true });
  fs.writeFileSync(target, content);
  return {
    translation,
    created,
    snapshot,
    changes,
    headings:
      kind === "document"
        ? (await listHeadings(documentBody(text))).map(
            ({ id, text: heading }) => `#${id}  ${heading}`,
          )
        : [],
  };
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
      if (started.created) {
        console.log(
          `[i18n] Created ${started.translation} from ${started.snapshot}. Translate it in place.`,
        );
        continue;
      }
      console.log(
        `[i18n] ${started.translation} now records the source in ${started.snapshot}. Bring it in line with that file.`,
      );
      if (started.headings.length > 0) {
        console.log(
          `Heading ids of the source:\n  ${started.headings.join("\n  ")}`,
        );
      }
      console.log(
        started.changes === null
          ? "The source it recorded before is not in the git history. Compare the whole text."
          : started.changes === ""
            ? "The source did not change."
            : `Changes of the source:\n${started.changes}`,
      );
    } catch (error) {
      console.error(`[i18n] ${error.message}`);
      process.exitCode = 1;
    }
  }
}
