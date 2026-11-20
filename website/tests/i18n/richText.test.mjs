import assert from "node:assert/strict";
import { test } from "node:test";
import {
  format,
  parseRichText,
  richTextNames,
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

test("a translation carries the same names in any order", () => {
  assert.deepEqual(
    richTextNames("阅读 {product} 的<link>文档</link>。"),
    richTextNames("Read the <link>docs</link> for {product}."),
  );
});
