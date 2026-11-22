import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { checkTranslations } from "../../scripts/i18n/check-translations.mjs";
import { syncStrings } from "../../scripts/i18n/sync-strings.mjs";

const SOURCE = "src/components/Footer.strings.ts";
const TRANSLATION = "src/components/Footer.strings.zh-cn.ts";
const HASH = "0123456789abcdef";

/** The text of a string set with `body` as its properties. */
const english = (body) => `export default {\n${body}};\n`;

/** The text of a translation with `body` as its properties. */
const chinese = (body) =>
  `// sourceHash: ${HASH}\nimport type source from "./Footer.strings";\n\nexport default {\n${body}} satisfies typeof source;\n`;

/**
 * Syncs the translation `translated` of the source `source` in a project of
 * its own and returns the result with the text of the translation.
 */
async function sync(source, translated) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-sync-"));
  fs.mkdirSync(path.join(root, path.dirname(SOURCE)), { recursive: true });
  fs.writeFileSync(path.join(root, SOURCE), english(source));
  if (translated !== undefined) {
    fs.writeFileSync(path.join(root, TRANSLATION), chinese(translated));
  }
  const result = await syncStrings(path.join(root, SOURCE), root);
  const { errors } = await checkTranslations(root, "zh-cn");
  return {
    ...result,
    errors,
    text: result.exists
      ? fs.readFileSync(path.join(root, TRANSLATION), "utf8")
      : null,
  };
}

test("a translation with the keys of its source is left as it is", async () => {
  const synced = await sync(
    '  title: "Title",\n  home: "Home",\n',
    '  title: "标题",\n  home: "首页",\n',
  );

  assert.equal(synced.changed, false);
  assert.equal(synced.text, chinese('  title: "标题",\n  home: "首页",\n'));
});

test("a string set without a translation needs no sync", async () => {
  const synced = await sync('  title: "Title",\n');

  assert.equal(synced.exists, false);
  assert.equal(synced.changed, false);
});

test("a new key gets the English text and the marker, in the order of the source", async () => {
  const synced = await sync(
    '  title: "Title",\n  contact: "Contact Us",\n  home: "Home",\n',
    '  title: "标题",\n  home: "首页",\n',
  );

  assert.deepEqual(synced.added, ["contact"]);
  assert.equal(
    synced.text,
    chinese(
      '  title: "标题",\n  contact: "Contact Us", // untranslated\n  home: "首页",\n',
    ),
  );
  assert.deepEqual(synced.errors, []);
});

test("a key the source no longer has is removed", async () => {
  const synced = await sync(
    '  title: "Title",\n',
    '  title: "标题",\n  home: "首页",\n',
  );

  assert.deepEqual(synced.removed, ["home"]);
  assert.equal(synced.text, chinese('  title: "标题",\n'));
  assert.deepEqual(synced.errors, []);
});

test("a renamed key is a new key: its translation is not carried over", async () => {
  const synced = await sync(
    '  heading: "Title",\n  home: "Home",\n',
    '  title: "标题",\n  home: "首页",\n',
  );

  assert.deepEqual(synced.added, ["heading"]);
  assert.deepEqual(synced.removed, ["title"]);
  assert.equal(
    synced.text,
    chinese('  heading: "Title", // untranslated\n  home: "首页",\n'),
  );
});

test("the recorded hash is not touched", async () => {
  const synced = await sync('  title: "Title",\n  home: "Home",\n', "");

  assert.equal(synced.changed, true);
  assert.match(synced.text, new RegExp(`^// sourceHash: ${HASH}\n`));
});

/** The translation of one string after a sync against its source. */
async function resynced(source, translated) {
  const synced = await sync(
    `  text: ${JSON.stringify(source)},\n`,
    `  text: ${JSON.stringify(translated)},\n`,
  );
  assert.deepEqual(synced.errors, []);
  return { reset: synced.reset.map(({ key }) => key), text: synced.text };
}

test("a string whose placeholder changed in the source is reset to English", async () => {
  const { reset, text } = await resynced(
    "© {year} ChilliCream",
    "© {date} 版权",
  );

  assert.deepEqual(reset, ["text"]);
  assert.equal(
    text,
    chinese('  text: "© {year} ChilliCream", // untranslated\n'),
  );
});

test("a string with a doubled tag is reset to English", async () => {
  const { reset } = await resynced(
    "See the <link>terms</link>.",
    "参见<link><link>条款</link></link>。",
  );

  assert.deepEqual(reset, ["text"]);
});

test("a string with tags closed in the wrong order is reset to English", async () => {
  const { reset } = await resynced(
    "See the <link><b>terms</b></link>.",
    "参见<link><b>条款</link></b>。",
  );

  assert.deepEqual(reset, ["text"]);
});

test("two sibling links that became nested links are reset to English", async () => {
  const { reset } = await resynced(
    "Read the <terms>terms</terms> and the <privacy>policy</privacy>.",
    "阅读<terms>条款和<privacy>政策</privacy></terms>。",
  );

  assert.deepEqual(reset, ["text"]);
});

test("placeholders and tags that moved within the sentence are kept", async () => {
  const { reset, text } = await resynced(
    "Read the <terms>terms</terms> and the <privacy>policy</privacy> of {year}.",
    "阅读 {year} 年的<privacy>政策</privacy>和<terms>条款</terms>。",
  );

  assert.deepEqual(reset, []);
  assert.equal(
    text,
    chinese(
      '  text: "阅读 {year} 年的<privacy>政策</privacy>和<terms>条款</terms>。",\n',
    ),
  );
});

test("nested objects are synced key by key", async () => {
  const synced = await sync(
    '  links: {\n    "michael-staib": { bio: "Author", role: "Founder" },\n    home: "Home",\n  },\n  title: "Title",\n',
    '  links: {\n    "michael-staib": { bio: "作者" },\n    home: "首页",\n    old: { label: "旧" },\n  },\n  title: "标题",\n',
  );

  assert.deepEqual(synced.added, ["links.michael-staib.role"]);
  assert.deepEqual(synced.removed, ["links.old.label"]);
  assert.equal(
    synced.text,
    chinese(
      '  links: {\n    "michael-staib": {\n      bio: "作者",\n      role: "Founder", // untranslated\n    },\n    home: "首页",\n  },\n  title: "标题",\n',
    ),
  );
  assert.deepEqual(synced.errors, []);
});

test("a string that became an object, or an object a string, is English again", async () => {
  const synced = await sync(
    '  home: { label: "Home" },\n  title: "Title",\n',
    '  home: "首页",\n  title: { label: "标题" },\n',
  );

  assert.deepEqual(synced.added, ["home.label", "title"]);
  assert.equal(
    synced.text,
    chinese(
      '  home: {\n    label: "Home", // untranslated\n  },\n  title: "Title", // untranslated\n',
    ),
  );
});

test("an existing marker is kept, on a string and inside a nested object", async () => {
  const synced = await sync(
    '  title: "Title",\n  links: { home: "Home", docs: "Docs" },\n  contact: "Contact",\n',
    '  title: "Title", // untranslated\n  links: {\n    home: "Home", // untranslated\n    docs: "文档",\n  },\n',
  );

  assert.deepEqual(synced.added, ["contact"]);
  assert.equal(
    synced.text,
    chinese(
      '  title: "Title", // untranslated\n  links: {\n    home: "Home", // untranslated\n    docs: "文档",\n  },\n  contact: "Contact", // untranslated\n',
    ),
  );
});

test("a translation without the line of its hash is not synced", async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-sync-"));
  fs.mkdirSync(path.join(root, path.dirname(SOURCE)), { recursive: true });
  fs.writeFileSync(path.join(root, SOURCE), english('  title: "Title",\n'));
  fs.writeFileSync(
    path.join(root, TRANSLATION),
    'export default {\n  title: "标题",\n};\n',
  );

  await assert.rejects(
    syncStrings(path.join(root, SOURCE), root),
    /The first line of src\/components\/Footer\.strings\.zh-cn\.ts is not/,
  );
});

test("a source or a translation that is no tree of string literals is not synced", async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-sync-"));
  fs.mkdirSync(path.join(root, path.dirname(SOURCE)), { recursive: true });
  const translation = chinese('  title: "标题",\n');
  fs.writeFileSync(path.join(root, TRANSLATION), translation);

  fs.writeFileSync(
    path.join(root, SOURCE),
    english('  title: "Title",\n  items: ["One", "Two"],\n'),
  );
  await assert.rejects(syncStrings(path.join(root, SOURCE), root), {
    message:
      'src/components/Footer.strings.ts is no string set. "items" is an array. A value is a string or an object of strings. Use one key per item in place of an array.',
  });

  fs.writeFileSync(path.join(root, SOURCE), english('  title: "Title",\n'));
  fs.writeFileSync(path.join(root, TRANSLATION), chinese("  title: 5,\n"));
  await assert.rejects(syncStrings(path.join(root, SOURCE), root), {
    message:
      'src/components/Footer.strings.zh-cn.ts is no string set. "title" is not a string literal. A value is a string or an object of strings. Use one key per item in place of an array.',
  });
  assert.equal(
    fs.readFileSync(path.join(root, TRANSLATION), "utf8"),
    chinese("  title: 5,\n"),
  );
});

test("only an English string set can be synced", async () => {
  await assert.rejects(
    syncStrings("src/components/Footer.tsx", os.tmpdir()),
    /is not an English string set/,
  );
});
