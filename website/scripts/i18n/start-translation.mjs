#!/usr/bin/env node
// Starts or resumes the translation of an English source:
//
//   node scripts/i18n/start-translation.mjs <English source>...
//
// Handles string sets (`*.strings.ts`) and the files of `content/` (Markdown
// and `structure.yaml`). A translation that does not exist is created from
// the English source, ready to be translated in place. One that exists gets
// the hash of the current English source, as the first step of bringing it up
// to date. Either way the hash is recorded before the translator reads the
// source, so it names the text the translation was made from.
import fs from "node:fs";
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
 * A new translation of a string set: the English strings under the hash of
 * their source, typed against it.
 *
 * @param {string} sourceFile Absolute path of the English string set.
 * @param {string} hash
 */
async function newStringSet(sourceFile, hash) {
  const { default: strings } = await import(
    `${pathToFileURL(sourceFile).href}?${Date.now()}`
  );
  const name = path.basename(sourceFile, ".ts");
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

/**
 * A new translation of a Markdown file: the English body under the
 * frontmatter keys a translation supplies and the hash of the source.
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
  const body = frontmatter ? text.slice(frontmatter[0].length) : text;
  return `---\n${[...kept, `sourceHash: "${hash}"`].join("\n")}\n---\n${body}`;
}

/**
 * The translation with the hash of the current English source in place of
 * the one it records.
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
 * Creates the translation of an English source, or records the hash of the
 * current source in the one that exists.
 *
 * @param {string} source Path of the English source.
 * @param {string} projectRoot
 * @returns {Promise<{ translation: string, created: boolean }>} The
 *   translation, relative to the project root.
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

  const sourceFile = path.join(projectRoot, file);
  const text = fs.readFileSync(sourceFile, "utf8");
  const hash = sourceHash(text);
  const target = path.join(projectRoot, translation);
  const created = !fs.existsSync(target);

  let content;
  if (!created) {
    content = withHash(fs.readFileSync(target, "utf8"), hash, kind);
  } else if (kind === "stringSet") {
    content = await prettier.format(await newStringSet(sourceFile, hash), {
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
  return { translation, created };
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
      const { translation, created } = await startTranslation(source);
      console.log(
        created
          ? `[i18n] Created ${translation}. Translate it in place.`
          : `[i18n] ${translation} now records the current source. Bring it up to date with ${source}.`,
      );
    } catch (error) {
      console.error(`[i18n] ${error.message}`);
      process.exitCode = 1;
    }
  }
}
