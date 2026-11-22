// Reading and writing string sets (`Name.strings.ts` and its translation),
// shared by the scripts that create, sync and check them.
import path from "node:path";
import { pathToFileURL } from "node:url";
import prettier from "prettier";
import ts from "typescript";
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
 * Whether a translation types its strings against its source: its default
 * export is an object literal with `satisfies typeof <name>`, and `<name>`
 * is the default type import of the source. The type check then fails for a
 * key that is missing, added or not a string. The syntax tree is inspected,
 * so formatting and comments do not matter.
 *
 * @param {string} text Text of the translation.
 * @param {string} target Path of the translation.
 */
export function isTypedAgainstSource(text, target) {
  // `Footer.strings.zh-cn.ts` is the translation of `./Footer.strings`.
  const source = `./${path.basename(target).replace(/\.[^.]+\.ts$/, "")}`;
  const { statements } = ts.createSourceFile(
    target,
    text,
    ts.ScriptTarget.Latest,
  );
  const exported = statements.find(
    (statement) =>
      ts.isExportAssignment(statement) && !statement.isExportEquals,
  )?.expression;
  if (
    !exported ||
    !ts.isSatisfiesExpression(exported) ||
    !ts.isObjectLiteralExpression(exported.expression) ||
    !ts.isTypeQueryNode(exported.type) ||
    !ts.isIdentifier(exported.type.exprName)
  ) {
    return false;
  }
  const name = exported.type.exprName.text;
  return statements.some(
    (statement) =>
      ts.isImportDeclaration(statement) &&
      statement.importClause?.isTypeOnly === true &&
      statement.importClause.name?.text === name &&
      ts.isStringLiteral(statement.moduleSpecifier) &&
      statement.moduleSpecifier.text === source,
  );
}

/**
 * What keeps a file from being a string set, or `null` for a string set: one
 * default export that is an object literal of string literals and of nested
 * object literals of them. An array or any other value has no translation
 * that the type check and the tools could compare with it. The syntax tree
 * is inspected, so a value that is computed is found as well.
 *
 * @param {string} text Text of the string set or of its translation.
 * @param {string} file Path of the file, for the parser.
 * @returns {string | null}
 */
export function stringSetProblem(text, file) {
  const { statements } = ts.createSourceFile(
    file,
    text,
    ts.ScriptTarget.Latest,
  );
  const exports = statements.filter(
    (statement) =>
      ts.isExportAssignment(statement) && !statement.isExportEquals,
  );
  const isTypeImport = (statement) =>
    ts.isImportDeclaration(statement) &&
    statement.importClause?.isTypeOnly === true;
  if (
    exports.length !== 1 ||
    statements.some(
      (statement) => !exports.includes(statement) && !isTypeImport(statement),
    )
  ) {
    return "A string set is one `export default { ... }` and nothing else: no other statement, and no import except the type of its source.";
  }
  let [{ expression }] = exports;
  while (
    ts.isSatisfiesExpression(expression) ||
    ts.isAsExpression(expression) ||
    ts.isParenthesizedExpression(expression)
  ) {
    expression = expression.expression;
  }
  return ts.isObjectLiteralExpression(expression)
    ? stringTreeProblem(expression, [])
    : "The default export is not an object literal.";
}

/**
 * @param {ts.ObjectLiteralExpression} object
 * @param {string[]} keys Path of the object.
 * @returns {string | null}
 */
function stringTreeProblem(object, keys) {
  for (const property of object.properties) {
    if (
      !ts.isPropertyAssignment(property) ||
      !(ts.isIdentifier(property.name) || ts.isStringLiteral(property.name))
    ) {
      return `${keys.length > 0 ? `"${keys.join(".")}"` : "The string set"} has a member that is not a \`key: value\` property with a literal key.`;
    }
    const keyPath = [...keys, property.name.text];
    const value = property.initializer;
    if (ts.isObjectLiteralExpression(value)) {
      const problem = stringTreeProblem(value, keyPath);
      if (problem !== null) {
        return problem;
      }
    } else if (
      !ts.isStringLiteral(value) &&
      !ts.isNoSubstitutionTemplateLiteral(value)
    ) {
      return `"${keyPath.join(".")}" is ${ts.isArrayLiteralExpression(value) ? "an array" : "not a string literal"}. A value is a string or an object of strings. Use one key per item in place of an array.`;
    }
  }
  return null;
}

/**
 * The default export of a string set. The hash of the text is part of the
 * URL, so a file that changed is loaded again. Rejects for a file that is no
 * string set, see {@link stringSetProblem}.
 *
 * @param {string} file Absolute path.
 * @param {string} text
 */
export async function loadStrings(file, text) {
  const problem = stringSetProblem(text, file);
  if (problem !== null) {
    throw new Error(`${file} is no string set. ${problem}`);
  }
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
