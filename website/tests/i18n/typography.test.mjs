import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const read = (file) =>
  fs
    .readFileSync(path.join(PROJECT_ROOT, file), "utf8")
    .replace(/\/\*[\s\S]*?\*\//g, "");

const STYLES = read("app/globals.css");
const CHINESE_STYLES = read("app/typography-zh-cn.css");
const LAYOUT = fs.readFileSync(
  path.join(PROJECT_ROOT, "app/layout.tsx"),
  "utf8",
);
const TAILWIND_THEME = read("node_modules/tailwindcss/theme.css");

/**
 * The custom properties a rule declares, by name. The rule is the first one
 * with this selector. Declarations of rules nested in it are left out.
 */
function customProperties(css, selector) {
  const start = css.indexOf(`${selector} {`);
  assert.notEqual(start, -1, `${selector} has no rule.`);
  let body = "";
  let depth = 0;
  for (const character of css.slice(start + selector.length + 1)) {
    if (character === "{") {
      // The selector of a nested rule ends here, like a declaration.
      body += ";";
      depth++;
    } else if (character === "}") {
      if (--depth === 0) {
        break;
      }
    } else if (depth === 1) {
      body += character;
    }
  }
  return Object.fromEntries(
    body
      .split(";")
      .map((declaration) => declaration.trim())
      .filter((declaration) => declaration.startsWith("--"))
      .map((declaration) => {
        const colon = declaration.indexOf(":");
        return [
          declaration.slice(0, colon),
          declaration
            .slice(colon + 1)
            .replace(/'/g, '"')
            .replace(/\s+/g, " ")
            .trim(),
        ];
      }),
  );
}

// Tailwind compiles `--theme(--name, initial)` to `var(--name)`.
const english = Object.fromEntries(
  Object.entries({
    ...customProperties(TAILWIND_THEME, "@theme default"),
    ...customProperties(STYLES, "@theme"),
  }).map(([name, value]) => [
    name,
    value.replace(/^--theme\((--[\w-]+), initial\)$/, "var($1)"),
  ]),
);
const chinese = customProperties(CHINESE_STYLES, ":lang(zh-CN)");
const restored = customProperties(CHINESE_STYLES, ":lang(zh-CN) :lang(en)");

test("English text inside Chinese text gets every English value back", () => {
  // The stack of Chinese fonts is a name of its own that English never reads.
  const changed = Object.keys(chinese).filter((name) => name !== "--font-cjk");
  assert.deepEqual(Object.keys(restored).sort(), changed.sort());
  for (const name of changed) {
    assert.equal(restored[name], english[name], name);
  }
});

test("a name that reads a changed name is stated again in both languages", () => {
  // A custom property is resolved where it is declared. A name the theme
  // declares at the root as `var(--other)` would keep the value of the
  // root's language in every element below.
  const derived = Object.entries(english).filter(([, value]) => {
    const reference = /^var\((--[\w-]+)\)$/.exec(value);
    return reference !== null && reference[1] in chinese;
  });
  assert.deepEqual(derived.map(([name]) => name).sort(), [
    "--default-font-family",
    "--default-mono-font-family",
    "--font-sans",
  ]);
  for (const [name, value] of derived) {
    assert.equal(chinese[name], value, name);
    assert.equal(restored[name], value, name);
  }
});

test("Chinese text never has a line height below 1.25", () => {
  const lineHeights = Object.entries(chinese).filter(([name]) =>
    name.endsWith("--line-height"),
  );
  assert.ok(lineHeights.length > 0);
  for (const [name, value] of lineHeights) {
    assert.ok(Number(value) >= 1.25, `${name} is ${value}.`);
  }
});

test("Chinese text is set in system fonts for Simplified Chinese", () => {
  assert.equal(
    chinese["--font-cjk"],
    '"PingFang SC", "Hiragino Sans GB", "Microsoft YaHei", "Noto Sans CJK SC", "Source Han Sans SC"',
  );
  assert.equal(chinese["--font-body"], "var(--font-cjk), sans-serif");
  assert.equal(
    chinese["--font-heading"],
    "var(--font-josefin-sans), var(--font-cjk), sans-serif",
  );
});

test("the styles request no font or file from another host", () => {
  for (const styles of [STYLES, CHINESE_STYLES]) {
    assert.deepEqual(
      styles.match(/@font-face|@import\s+url|https?:\/\//g),
      null,
    );
  }
});

test("the English styles have no rule for Chinese, and only the Chinese build imports its stylesheet", () => {
  assert.equal(STYLES.includes(":lang("), false);
  // Every selector of the Chinese stylesheet is scoped to the language.
  const selectors = CHINESE_STYLES.replace(/\{[^{}]*\}/g, "{}")
    .split("{}")
    .map((selector) => selector.replace(/@layer base \{|\}/g, "").trim())
    .filter((selector) => selector !== "");
  assert.ok(selectors.length > 0);
  for (const selector of selectors) {
    assert.ok(selector.includes(":lang(zh-CN)"), selector);
  }
  // The bundler drops the branch from the English build only when the
  // condition reads the environment variable itself.
  assert.match(
    LAYOUT,
    /if \(process\.env\.NEXT_PUBLIC_SITE_LOCALE === "zh-cn"\) \{\n(?:\s*\/\/.*\n)*\s*require\("\.\/typography-zh-cn"\);\n\}/,
  );
  assert.equal(LAYOUT.includes("typography-zh-cn.css"), false);
  assert.equal(
    read("app/typography-zh-cn.ts")
      .replace(/^\/\/.*\n/gm, "")
      .trim(),
    'import "./typography-zh-cn.css";',
  );
});
