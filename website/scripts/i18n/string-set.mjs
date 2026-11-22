// Reading and writing string sets (`Name.strings.ts` and its translation),
// shared by the scripts that create, sync and check them.
import path from "node:path";
import { pathToFileURL } from "node:url";
import prettier from "prettier";
import { sourceHash } from "../../src/i18n/translations.mjs";

/** Whether a value of a string set is a nested object of strings. */
export function isNested(value) {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

/**
 * The strings of a string set by the path of their keys, e.g. `links.terms`.
 *
 * @param {unknown} strings
 * @param {string} prefix
 * @returns {[string, unknown][]}
 */
export function flatten(strings, prefix = "") {
  return Object.entries(strings).flatMap(([key, value]) =>
    isNested(value)
      ? flatten(value, `${prefix}${key}.`)
      : [[`${prefix}${key}`, value]],
  );
}

/**
 * Whether the text of a translation types its strings against its source,
 * the way `printStringSet` writes it: the type import of the source and
 * `satisfies` on the exported object. The type check then fails for a key
 * that is missing, added or not a string.
 *
 * @param {string} text Text of the translation.
 * @param {string} target Path of the translation.
 */
export function isTypedAgainstSource(text, target) {
  const source = path
    .basename(target)
    .replace(/\.[^.]+\.ts$/, "")
    .replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  return new RegExp(
    `^import type (\\w+) from "\\./${source}";$[\\s\\S]*^export default \\{[\\s\\S]*^\\} satisfies typeof \\1;$`,
    "m",
  ).test(text);
}

/**
 * The default export of a string set. The hash of the text is part of the
 * URL, so a file that changed is loaded again.
 *
 * @param {string} file Absolute path.
 * @param {string} text
 */
export async function loadStrings(file, text) {
  const { default: strings } = await import(
    `${pathToFileURL(file).href}?${sourceHash(text)}`
  );
  return strings;
}

/**
 * The properties of a string set as lines of source. A string that
 * `untranslated` names by the path of its keys carries the marker.
 *
 * @param {Record<string, unknown>} strings
 * @param {(keys: string[]) => boolean} untranslated
 * @param {string[]} keys Path of the object that is printed.
 * @returns {string[]}
 */
function printStrings(strings, untranslated, keys = []) {
  const indent = "  ".repeat(keys.length + 1);
  return Object.entries(strings).flatMap(([key, value]) => {
    const name = /^[A-Za-z_$][\w$]*$/.test(key) ? key : JSON.stringify(key);
    return typeof value === "string"
      ? [
          `${indent}${name}: ${JSON.stringify(value)},${untranslated([...keys, key]) ? " // untranslated" : ""}`,
        ]
      : [
          `${indent}${name}: {`,
          ...printStrings(value, untranslated, [...keys, key]),
          `${indent}},`,
        ];
  });
}

/**
 * The translation of a string set as the text of its file: the hash of the
 * source it records, the strings typed against the source, and the marker
 * `// untranslated` on each string that `untranslated` names.
 *
 * @param {object} set
 * @param {string} set.target Path of the translation. It decides the
 *   formatting and the name of the source.
 * @param {string} set.hash The hash the translation records.
 * @param {Record<string, unknown>} set.strings
 * @param {(keys: string[]) => boolean} set.untranslated
 */
export async function printStringSet({ target, hash, strings, untranslated }) {
  // `Footer.strings.zh-cn.ts` is the translation of `./Footer.strings`.
  const source = path.basename(target).replace(/\.[^.]+\.ts$/, "");
  const text = [
    `// sourceHash: ${hash}`,
    `import type source from "./${source}";`,
    "",
    "export default {",
    ...printStrings(strings, untranslated),
    "} satisfies typeof source;",
    "",
  ].join("\n");
  return prettier.format(text, {
    ...(await prettier.resolveConfig(target)),
    filepath: target,
  });
}
