import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import {
  collectTerms,
  listSources,
  resolveSources,
} from "../../scripts/i18n/collect-terms.mjs";
import {
  FUNCTION_WORDS,
  ORDINARY_WORDS,
} from "../../scripts/i18n/common-words.mjs";
import {
  coveredTerms,
  parseGlossary,
  readGlossary,
  termKey,
  wordKey,
} from "../../scripts/i18n/glossary.mjs";
import {
  markdownFile,
  stringSetBlocks,
  structureBlocks,
  translatableText,
} from "../../scripts/i18n/translatable-text.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const GLOSSARY = parseGlossary(
  [
    "## Names that stay in English",
    "",
    "- Products: Hot Chocolate, Nitro.",
    "",
    "## Terms",
    "",
    "| English | Chinese | Not | Note |",
    "| --- | --- | --- | --- |",
    "| caching | 缓存 | | |",
    "| dead letter | 死信 | | |",
    "| schema | schema | 模式 | |",
    "| source schema | 源 schema | | Gloss |",
    "| token | 令牌 | | Access token: 访问令牌 |",
    "",
  ].join("\n"),
);

/** The terms of `texts` that are used at least once, as `term count`. */
const collect = (...texts) => {
  const { words, phrases } = collectTerms(texts, GLOSSARY, { minimum: 1 });
  const listed = (terms) => terms.map(({ term, count }) => `${term} ${count}`);
  return { words: listed(words), phrases: listed(phrases) };
};

test("a word that no entry covers is listed with its uses, most frequent first", () => {
  const { words } = collect(
    "The handler reads the envelope.",
    "Handlers run in a pipeline. A handler fails.",
  );

  assert.deepEqual(words, ["handler 3", "envelope 1", "pipeline 1"]);
});

test("a term of a table, a derived term and a name are covered, in every inflection", () => {
  const { words, phrases } = collect(
    "Hot Chocolate caches the schemas. Nitro cached an access token and two tokens.",
  );

  assert.deepEqual(words, []);
  assert.deepEqual(phrases, []);
});

test("a word counts for the longest term it is part of", () => {
  const { words } = collect("A dead letter. The letter of the dead.");

  // `dead letter` is covered, the other use of each of its words is not.
  assert.deepEqual(words, ["dead 1", "letter 1"]);
});

test("a function word is not counted and ends a phrase", () => {
  const { words, phrases } = collect(
    "The lookup of the envelope. A routing slip and a routing-slip queue.",
  );

  assert.deepEqual(words, [
    "routing 2",
    "slip 2",
    "envelope 1",
    "lookup 1",
    "queue 1",
  ]);
  assert.deepEqual(phrases, ["routing slip 2", "slip queue 1"]);
});

test("a phrase does not cross a covered term, a punctuation mark or code", () => {
  const { phrases } = collect("Routing schema slip. Routing, slip. Routing");
  const code = translatableText(
    stringSetBlocks('export default { a: "Routing {count} slip" };', "a.ts"),
  );

  assert.deepEqual(phrases, []);
  assert.deepEqual(collect(code).phrases, []);
});

test("an ordinary word is not listed, and a phrase of two is not either", () => {
  const { words, phrases } = collect(
    "Use the following example. A status code and a use case.",
  );

  for (const word of ["use", "following", "status", "code", "case"]) {
    assert.ok(ORDINARY_WORDS.includes(word), word);
  }
  assert.deepEqual(words, ["example 1"]);
  assert.deepEqual(phrases, ["following example 1"]);
});

test("the minimum leaves out what is used less often", () => {
  const { words } = collectTerms(
    ["handler handler handler. envelope envelope. queue."],
    GLOSSARY,
    { minimum: 2 },
  );

  assert.deepEqual(words, [
    { term: "handler", count: 3 },
    { term: "envelope", count: 2 },
  ]);
});

test("code, link targets, MDX attributes and frontmatter keys are not read", async () => {
  const { blocks } = await markdownFile(
    [
      "---",
      'title: "Envelope"',
      "path: handler",
      "---",
      "",
      "# Lookup {/* #dispatcher */}",
      "",
      "Run `nitro handler` and read the [queue](./dispatcher.md).",
      "",
      "```csharp",
      "var handler = new Handler();",
      "```",
      "",
      '<PackageInstallation packageName="Handler.Dispatcher" />',
      "",
      "Read https://example.com/handler for the topology.",
    ].join("\n"),
    ["title", "description"],
  );

  assert.deepEqual(collect(translatableText(blocks)).words, [
    "envelope 1",
    "lookup 1",
    "queue 1",
    "topology 1",
  ]);
});

test("the strings of a string set and the titles of a sidebar are read without their syntax", () => {
  const strings = translatableText(
    stringSetBlocks(
      'export default { a: "The <link>handler</link> of {name}", b: { c: "Envelope" } };',
      "a.strings.ts",
    ),
  );
  const titles = translatableText(
    structureBlocks(
      'title: Nitro\nitems:\n  - path: handler\n    title: "Queue"\n',
    ),
  );

  assert.deepEqual(collect(strings, titles).words, [
    "envelope 1",
    "handler 1",
    "queue 1",
  ]);
});

test("the English sources are the documents, the sidebars and the string sets", () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-terms-"));
  for (const file of [
    "content/docs/nitro/page.md",
    "content/docs/nitro/structure.yaml",
    "content/blog/post.md",
    "content/docs/nitro/image.png",
    "content-zh-cn/docs/nitro/page.md",
    "src/components/Footer.strings.ts",
    "src/components/Footer.strings.zh-cn.ts",
  ]) {
    fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
    fs.writeFileSync(path.join(root, file), "");
  }
  const all = [
    "content/blog/post.md",
    "content/docs/nitro/page.md",
    "content/docs/nitro/structure.yaml",
    "src/components/Footer.strings.ts",
  ];

  assert.deepEqual(listSources(root), all);
  assert.deepEqual(resolveSources([], root), all);
  assert.deepEqual(
    resolveSources([path.join(root, "content/docs")], root),
    all.slice(1, 3),
  );
  assert.throws(
    () => resolveSources([path.join(root, "content-zh-cn/docs")], root),
    /names no English source/,
  );
});

test("no word is in both lists, and no ordinary word is a term of the glossary", () => {
  const glossary = readGlossary(PROJECT_ROOT);
  const covered = new Set(coveredTerms(glossary).map(termKey));
  const functionWords = new Set(FUNCTION_WORDS.map(wordKey));

  assert.deepEqual(
    ORDINARY_WORDS.filter((word) => functionWords.has(wordKey(word))),
    [],
  );
  assert.deepEqual(
    ORDINARY_WORDS.filter((word) => covered.has(wordKey(word))),
    [],
  );
});
