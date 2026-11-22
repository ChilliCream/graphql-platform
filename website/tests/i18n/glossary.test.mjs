import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import {
  GLOSSARY_FILE,
  countUses,
  parseGlossary,
  phrases,
  readGlossary,
  termKey,
  wordKey,
} from "../../scripts/i18n/glossary.mjs";
import { stringSetBlocks } from "../../scripts/i18n/translatable-text.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

/** A glossary with the names section and `tables` as its term tables. */
const glossary = (...tables) =>
  [
    "# Glossary",
    "",
    "## Names that stay in English",
    "",
    "- Products: Hot Chocolate, Nitro CLI.",
    "- Formats: API, JSON.",
    "",
    "## Terms",
    "",
    ...tables,
    "",
  ].join("\n");

const TABLE = [
  "GraphQL:",
  "",
  "| English | Chinese | Not | Note |",
  "| --- | --- | --- | --- |",
  "| feature | 功能 | 特性 | |",
  "| first-party, third-party | 第一方、第三方 | | |",
  "| release (verb), ship | 发布 | | |",
  "| schema registry | schema 注册表 | 注册中心、登记处 | Gloss. Registry: 注册表. Type names stay: `Registry` |",
].join("\n");

test("the glossary of the repository parses", () => {
  const { names, entries } = readGlossary(PROJECT_ROOT);

  assert.ok(names.includes("Hot Chocolate"));
  assert.ok(names.includes("CI/CD"));
  assert.ok(entries.length > 300);
  const schema = entries.find(({ term }) => term === "schema");
  assert.deepEqual(schema.not, ["模式", "架构"]);
});

test("every table of the glossary is sorted by its English term", () => {
  const bySection = Map.groupBy(
    readGlossary(PROJECT_ROOT).entries,
    ({ section }) => section,
  );

  for (const [section, entries] of bySection) {
    const terms = entries.map(({ term }) => term.toLowerCase());
    assert.deepEqual(terms, terms.toSorted(), section);
    assert.equal(new Set(terms).size, terms.length, section);
  }
});

test("no row of the glossary bans its own rendering", () => {
  for (const { term, renderings, not } of readGlossary(PROJECT_ROOT).entries) {
    assert.deepEqual(
      not.filter((banned) => renderings.includes(banned)),
      [],
      term,
    );
  }
});

test("the admonition labels of the glossary are the ones the site renders", () => {
  const file = "src/design-system/Admonition.strings.zh-cn.ts";
  const rendered = stringSetBlocks(
    fs.readFileSync(path.join(PROJECT_ROOT, file), "utf8"),
    file,
  ).map(({ text }) => text);
  const labels = readGlossary(PROJECT_ROOT)
    .entries.filter(({ section }) => section.startsWith("Admonition labels"))
    .map(({ chinese }) => chinese);

  assert.deepEqual(labels.toSorted(), rendered.toSorted());
});

test("a row is read as terms, renderings, banned renderings and derived terms", () => {
  const { names, entries } = parseGlossary(glossary(TABLE));

  assert.deepEqual(names, ["Hot Chocolate", "Nitro CLI", "API", "JSON"]);
  assert.deepEqual(
    entries.map(({ english }) => english),
    [
      ["feature"],
      ["first-party", "third-party"],
      ["release", "ship"],
      ["schema registry"],
    ],
  );
  assert.deepEqual(entries[1].renderings, ["第一方", "第三方"]);
  assert.deepEqual(entries[3].not, ["注册中心", "登记处"]);
  assert.deepEqual(entries[3].derived, [
    { english: "Registry", chinese: "注册表" },
  ]);
  assert.equal(entries[3].section, "GraphQL");
});

test("a table with other columns does not parse", () => {
  const table = TABLE.replace(
    "| English | Chinese | Not | Note |",
    "| English | Chinese | Note |",
  );

  assert.throws(
    () => parseGlossary(glossary(table)),
    /GLOSSARY\.md:12: The columns of a term table are/,
  );
});

test("a row with a missing cell does not parse", () => {
  const table = TABLE.replace(
    "| feature | 功能 | 特性 | |",
    "| feature | 功能 | 特性 |",
  );

  assert.throws(
    () => parseGlossary(glossary(table)),
    /GLOSSARY\.md:14: The row has 3 cells, not 4\./,
  );
});

test("a row without a rendering does not parse", () => {
  const table = TABLE.replace("| feature | 功能 |", "| feature | |");

  assert.throws(
    () => parseGlossary(glossary(table)),
    /GLOSSARY\.md:14: A row names the English term and its rendering\./,
  );
});

test("a glossary without the names section or without a table does not parse", () => {
  assert.throws(
    () => parseGlossary(`# Glossary\n\n${TABLE}\n`),
    /no section "## Names that stay in English"/,
  );
  assert.throws(() => parseGlossary(glossary()), /has no term table/);
});

test("the glossary file is where the scripts read it", () => {
  assert.ok(fs.existsSync(path.join(PROJECT_ROOT, GLOSSARY_FILE)));
});

test("an inflection has the key of its word", () => {
  for (const [word, forms] of [
    ["cache", ["caches", "cached", "caching", "Cache"]],
    ["query", ["queries"]],
    ["map", ["mapped", "mapping", "maps"]],
    ["call", ["calling", "called"]],
    ["cookie", ["cookies"]],
    ["API", ["APIs"]],
    ["ID", ["IDs"]],
    ["class", ["classes"]],
    ["handler", ["handlers", "handler's"]],
  ]) {
    for (const form of forms) {
      assert.equal(wordKey(form), wordKey(word), form);
    }
  }
  assert.notEqual(wordKey("string"), wordKey("str"));
  assert.notEqual(wordKey("status"), wordKey("statu"));
});

test("a phrase does not cross a punctuation mark, and a hyphen joins its words", () => {
  assert.deepEqual(
    phrases("Use real-time data. The request/response cycle, then stop"),
    [
      ["Use", "real", "time", "data"],
      ["The", "request", "response", "cycle"],
      ["then", "stop"],
    ],
  );
  assert.equal(termKey("Real-time"), termKey("real time"));
});

test("a use of a term counts, also inside a longer term", () => {
  const terms = new Set(["schema", "source schema", "cache"].map(termKey));

  const counts = countUses(
    "A source schema and two schemas. Caching the Source Schemas.",
    terms,
  );

  assert.deepEqual(Object.fromEntries(counts), {
    [termKey("source schema")]: 2,
    [termKey("schema")]: 3,
    [termKey("cache")]: 1,
  });
});
