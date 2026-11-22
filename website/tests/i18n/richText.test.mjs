import assert from "node:assert/strict";
import { test } from "node:test";
import {
  format,
  parseRichText,
  richTextProblem,
  richTextTokens,
} from "../../src/i18n/richText.ts";

test("format replaces every placeholder", () => {
  assert.equal(
    format("{count} of {total} pages", { count: 2, total: 10 }),
    "2 of 10 pages",
  );
});

test("format rejects a placeholder without a value", () => {
  assert.throws(() => format("Updated {date}", {}), {
    message: 'No value for {date} in "Updated {date}".',
  });
});

test("parseRichText splits text, placeholders and nested tags", () => {
  assert.deepEqual(
    parseRichText("Read the <link>docs for <em>{product}</em></link>.<br/>"),
    [
      { type: "text", value: "Read the " },
      {
        type: "tag",
        name: "link",
        children: [
          { type: "text", value: "docs for " },
          {
            type: "tag",
            name: "em",
            children: [{ type: "placeholder", name: "product" }],
          },
        ],
      },
      { type: "text", value: "." },
      { type: "tag", name: "br", children: [] },
    ],
  );
});

test("parseRichText rejects unbalanced tags", () => {
  assert.throws(() => parseRichText("a <link>b"), {
    message: 'Unclosed <link> in "a <link>b".',
  });
  assert.throws(() => parseRichText("a </link> b"), {
    message: 'Unexpected </link> in "a </link> b".',
  });
});

test("a translation carries the same tokens in any order", () => {
  assert.deepEqual(
    richTextTokens("阅读 {product} 的<link>文档</link>。"),
    richTextTokens("Read the <link>docs</link> for {product}."),
  );
});

test("tokens count repeats and tell a wrapper from a self-closing tag", () => {
  const source = richTextTokens("Read the <link>docs</link>.<br/>");

  assert.notDeepEqual(
    richTextTokens("<link>阅读</link><link>文档</link>。<br/>"),
    source,
  );
  assert.notDeepEqual(richTextTokens("阅读文档<link/>。<br/>"), source);
  assert.deepEqual(source, ["</link>", "<br/>", "<link>"]);
});

test("literal syntax of a plain string is a token and is never parsed", () => {
  assert.deepEqual(richTextTokens("Returns List<T> for {id}"), ["<T>", "{id}"]);
  assert.deepEqual(
    richTextTokens("为 {id} 返回 List<T>"),
    richTextTokens("Returns List<T> for {id}"),
  );
});

test("literal syntax reaches a rendered string through a placeholder value", () => {
  assert.equal(
    format("Use {type} here", { type: "List<T>" }),
    "Use List<T> here",
  );
});

test("a translation of rich text must be rich text with the same tokens", () => {
  const source = "Read <b>the <link>docs</link></b> for {product}.";

  assert.equal(
    richTextProblem(source, "阅读 {product} 的<b><link>文档</link></b>。"),
    null,
  );
  assert.match(
    richTextProblem(source, "阅读 {product} 的<b><link>文档</b></link>。"),
    /Unexpected <\/b>/,
  );
  assert.match(
    richTextProblem(source, "阅读<b><link>文档</link></b>。"),
    /differ from the source/,
  );
});

test("a translation keeps text inside a tag that wraps text in its source", () => {
  const source = "See <link>details</link>.<br/>";

  assert.equal(richTextProblem(source, "参见<link>详情</link>。<br/>"), null);
  assert.equal(
    richTextProblem(source, "参见<link></link>详情。<br/>"),
    "<link> wraps no text, and it wraps text in the source",
  );
  assert.equal(
    richTextProblem(source, "参见<link> </link>详情。<br/>"),
    "<link> wraps no text, and it wraps text in the source",
  );
  // A tag that is empty in the source stays empty without a problem.
  assert.equal(
    richTextProblem("<icon></icon> <b>Done</b>", "<icon></icon><b>完成</b>"),
    null,
  );
  assert.equal(
    richTextProblem("<b>Done</b> <b>now</b>", "<b>完成</b><b></b>"),
    "<b> wraps no text, and it wraps text in the source",
  );
});

test("a plain string with literal syntax is compared by its tokens only", () => {
  assert.equal(
    richTextProblem("Returns List<T> for {id}", "为 {id} 返回 List<T>"),
    null,
  );
  assert.match(
    richTextProblem("Returns List<T>", "返回 List"),
    /differ from the source/,
  );
});

test("a translation keeps the nesting of its source and may reorder siblings", () => {
  const source = "See <link>docs</link> and <link>blog</link>, <b>now</b>.";

  assert.equal(
    richTextProblem(
      source,
      "<b>现在</b>查看<link>博客</link>和<link>文档</link>。",
    ),
    null,
  );
  assert.match(
    richTextProblem(
      source,
      "查看<link>文档<link>博客</link></link><b>现在</b>",
    ),
    /nested differently/,
  );
  assert.match(
    richTextProblem(
      source,
      "查看<link>文档<b>现在</b></link>和<link>博客</link>",
    ),
    /nested differently/,
  );
});
