#!/usr/bin/env node
// Lists the user-visible copy that is still written in TSX files: the work
// list of the extraction into string sets, and the done criterion of one
// extraction task.
//
//   node scripts/i18n/list-hardcoded-copy.mjs [--json] [<file or directory>...]
//
// It runs the rule `i18n/no-hardcoded-copy` over the `.tsx` files of `app/`
// and `src/`, or of the arguments, with the rule on for every file, whether
// it has a string set or not. Without arguments it prints one line per file
// that has copy. With arguments it also prints each finding. It is a report
// and exits 0 whatever it finds. docs/website-i18n.md, "UI strings".
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
import { ESLint } from "eslint";
import nextTypeScript from "eslint-config-next/typescript";
import {
  RULE_ID,
  hardcodedCopyConfig,
  hasStringSet,
} from "./eslint-no-hardcoded-copy.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const DEFAULT_TARGETS = ["app", "src"];

/**
 * The parser `eslint.config.mjs` reads TypeScript with. The package is a
 * dependency of `eslint-config-next` and cannot be imported from here.
 */
const PARSER = nextTypeScript.find((config) => config.languageOptions?.parser)
  .languageOptions.parser;

/**
 * @typedef {object} Finding
 * @property {number} line
 * @property {number} column
 * @property {string} text The copy as it is written, on one line.
 * @property {number} words
 */

/**
 * @typedef {object} Disabled
 * @property {number} line
 * @property {number} column
 * @property {string} reason The reason the directive gives, or "".
 */

/**
 * @typedef {object} CopyFile
 * @property {string} file Path relative to the project root.
 * @property {"route" | "component"} kind A `page.tsx` is a route.
 * @property {boolean} stringSet Whether the file has its string set.
 * @property {boolean} outside Whether the rule does not read the file: it is
 *   no `.tsx` file, or a story, a test or a share card.
 * @property {string | null} error Why the file could not be read, if so.
 * @property {number} words Words of all findings.
 * @property {Finding[]} findings
 * @property {Disabled[]} disabled Findings an ESLint directive turns off.
 */

/**
 * @typedef {object} CopyReport
 * @property {CopyFile[]} files The files with a finding or a disabled
 *   finding and the files that were named, sorted by path.
 * @property {Record<string, number>} summary
 */

/** @param {string} text */
function countWords(text) {
  return text
    .replace(/\$\{[^}]*\}/g, " x ")
    .split(/\s+/)
    .filter((word) => /[\p{L}\p{N}]/u.test(word)).length;
}

/**
 * A function from a position of `source`, as ESLint reports it, to its
 * offset.
 *
 * @param {string} source
 * @returns {(line: number, column: number) => number}
 */
function offsets(source) {
  const lineStarts = [0];
  for (const match of source.matchAll(/\r\n|\r|\n/g)) {
    lineStarts.push(match.index + match[0].length);
  }
  return (line, column) => lineStarts[line - 1] + column - 1;
}

/**
 * Reads the hard-coded copy of the `.tsx` files in `targets`.
 *
 * @param {string[]} targets Files and directories, relative to `root` or
 *   absolute. They have to exist.
 * @param {string} [root]
 * @returns {Promise<CopyReport>}
 */
export async function findHardcodedCopy(targets, root = PROJECT_ROOT) {
  const eslint = new ESLint({
    cwd: root,
    overrideConfigFile: true,
    overrideConfig: [
      {
        ...hardcodedCopyConfig("all"),
        languageOptions: {
          parser: PARSER,
          parserOptions: { ecmaFeatures: { jsx: true } },
        },
        // The directives of the rules this run does not load are not unused.
        linterOptions: { reportUnusedDisableDirectives: "off" },
      },
    ],
  });
  const named = targets
    .map((target) => path.resolve(root, target))
    .filter((target) => fs.statSync(target).isFile());
  const results = await eslint.lintFiles(
    targets.map((target) => path.resolve(root, target)),
  );

  /** @type {CopyFile[]} */
  const files = [];
  for (const result of results) {
    const isNamed = named.includes(result.filePath);
    if (!result.filePath.endsWith(".tsx") && !isNamed) {
      continue;
    }
    const fatal = result.messages.find((message) => message.fatal);
    const messages = result.messages.filter(
      (message) => message.ruleId === RULE_ID,
    );
    const disabled = result.suppressedMessages
      .filter((message) => message.ruleId === RULE_ID)
      .map((message) => ({
        line: message.line,
        column: message.column,
        reason:
          message.suppressions
            .map((suppression) => suppression.justification)
            .find(Boolean) ?? "",
      }));
    if (!isNamed && !fatal && messages.length + disabled.length === 0) {
      continue;
    }
    const source = fs.readFileSync(result.filePath, "utf8");
    const offset = offsets(source);
    const findings = messages.map((message) => {
      const text = source
        .slice(
          offset(message.line, message.column),
          offset(message.endLine, message.endColumn),
        )
        .trim()
        .replace(/\s+/g, " ");
      return {
        line: message.line,
        column: message.column,
        text,
        words: countWords(text),
      };
    });
    files.push({
      file: path.relative(root, result.filePath).split(path.sep).join("/"),
      kind:
        path.basename(result.filePath) === "page.tsx" ? "route" : "component",
      stringSet: hasStringSet(result.filePath),
      // ESLint answers a named file that no configuration matches with a
      // warning of its own.
      outside:
        !fatal && result.messages.some((message) => message.ruleId === null),
      error: fatal ? fatal.message : null,
      words: findings.reduce((sum, finding) => sum + finding.words, 0),
      findings,
      disabled,
    });
  }
  files.sort((a, b) => (a.file < b.file ? -1 : a.file > b.file ? 1 : 0));

  const withCopy = files.filter((file) => file.findings.length > 0);
  const withDisabled = files.filter((file) => file.disabled.length > 0);
  const scanned = results.filter(
    (result) =>
      result.filePath.endsWith(".tsx") &&
      !result.messages.some((message) => message.ruleId === null),
  );
  return {
    files,
    summary: {
      files: scanned.length,
      filesWithCopy: withCopy.length,
      routesWithCopy: withCopy.filter((file) => file.kind === "route").length,
      componentsWithCopy: withCopy.filter((file) => file.kind === "component")
        .length,
      findings: withCopy.reduce((sum, file) => sum + file.findings.length, 0),
      words: withCopy.reduce((sum, file) => sum + file.words, 0),
      converted: scanned.filter((result) => hasStringSet(result.filePath))
        .length,
      convertedWithCopy: withCopy.filter((file) => file.stringSet).length,
      disabledFindings: withDisabled.reduce(
        (sum, file) => sum + file.disabled.length,
        0,
      ),
      disabledFiles: withDisabled.length,
      disabledWithoutReason: withDisabled.reduce(
        (sum, file) =>
          sum + file.disabled.filter((entry) => entry.reason === "").length,
        0,
      ),
    },
  };
}

/** @param {number} count @param {string} noun */
function plural(count, noun) {
  return `${count.toLocaleString("en-US")} ${noun}${count === 1 ? "" : "s"}`;
}

/**
 * The report as text.
 *
 * @param {CopyReport} report
 * @param {boolean} details Whether to print each finding.
 */
export function formatReport(report, details) {
  const { files, summary } = report;
  const lines = [];
  if (details) {
    for (const file of files) {
      const state = file.error
        ? `cannot be read: ${file.error}`
        : file.outside
          ? "outside the rule (no .tsx file, or a story, a test or a share card)"
          : file.findings.length === 0
            ? "no finding"
            : `${plural(file.findings.length, "finding")}, ${plural(file.words, "word")}`;
      lines.push(
        file.error || file.outside
          ? `${file.file}: ${state}`
          : `${file.file} (${file.kind}, ${file.stringSet ? "has a string set" : "no string set"}): ${state}`,
      );
      for (const finding of file.findings) {
        lines.push(
          `  ${finding.line}:${finding.column}  ${finding.text}  (${plural(finding.words, "word")})`,
        );
      }
      for (const entry of file.disabled) {
        lines.push(
          `  ${entry.line}:${entry.column}  disabled${entry.reason ? `: ${entry.reason}` : " WITHOUT A REASON"}`,
        );
      }
    }
  } else {
    lines.push("findings   words  kind       string set  file");
    for (const file of files.filter((entry) => entry.findings.length > 0)) {
      lines.push(
        [
          String(file.findings.length).padStart(8),
          String(file.words).padStart(7),
          "",
          file.kind.padEnd(10),
          (file.stringSet ? "yes" : "no").padEnd(11),
          file.file,
        ].join(" "),
      );
    }
  }
  if (lines.length > 0) {
    lines.push("");
  }
  lines.push(
    `${plural(summary.filesWithCopy, "file")} with hard-coded copy (${plural(summary.routesWithCopy, "route")}, ${plural(summary.componentsWithCopy, "component")}) of ${plural(summary.files, "file")}: ${plural(summary.findings, "finding")}, ${plural(summary.words, "word")}.`,
    `${plural(summary.converted, "converted file")} (with a string set), ${summary.convertedWithCopy} of them with findings.`,
    `${plural(summary.disabledFindings, "finding")} in ${plural(summary.disabledFiles, "file")} disabled as illustration or code sample, ${summary.disabledWithoutReason} of them without a reason.`,
  );
  if (details) {
    lines.push(
      summary.findings === 0
        ? "Done: no finding."
        : `Not done: ${plural(summary.findings, "finding")}.`,
    );
  }
  return lines.join("\n");
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  const args = process.argv.slice(2);
  const flags = args.filter((value) => value.startsWith("--"));
  const targets = args.filter((value) => !value.startsWith("--"));
  const missing = targets.filter((target) => !fs.existsSync(target));
  // A path that does not exist would read as "no finding", so it is the one
  // thing this report fails for.
  if (flags.some((flag) => flag !== "--json") || missing.length > 0) {
    for (const target of missing) {
      console.error(`No such file or directory: ${target}`);
    }
    console.error(
      "Usage: npm run i18n:copy -- [--json] [<file or directory>...]",
    );
    process.exit(1);
  }
  const report = await findHardcodedCopy(
    targets.length > 0
      ? targets.map((target) => path.resolve(target))
      : DEFAULT_TARGETS,
  );
  console.log(
    flags.includes("--json")
      ? JSON.stringify(report, null, 2)
      : formatReport(report, targets.length > 0),
  );
}
