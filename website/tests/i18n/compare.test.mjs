import assert from "node:assert/strict";
import { test } from "node:test";
import {
  payloadRows,
  renderedMarkup,
} from "../../scripts/i18n/compare-english-output.mjs";

/** A page whose React payload is the rows. */
function page(body, ...rows) {
  const payload = JSON.stringify(rows.map((row) => `${row}\n`).join(""));
  return `<!DOCTYPE html><html lang="en"><head></head><body>${body}<script>self.__next_f.push([1,${payload}])</script></body></html>`;
}

const rows = (...payload) => payloadRows(page("", ...payload), false);
const markup = (body) => renderedMarkup(page(body), false, false);

test("a sentence in one string is the page it was as split text", () => {
  assert.equal(
    rows(
      '7d:["$","span",null,{"children":["Last updated on"," ",["$","time",null,{"children":"June 30"}]," ","by ",["$","strong",null,{"children":"Ada"}]]}]',
    ),
    rows(
      '2a:["$","span",null,{"children":["Last updated on ",["$","time",null,{"children":"June 30"}]," by ",["$","strong",null,{"children":"Ada"}]]}]',
    ),
  );
  assert.equal(
    rows('1:["$","p",null,{"children":["Hello"," ","world"]}]'),
    rows('1:["$","p",null,{"children":"Hello world"}]'),
  );
  assert.equal(
    markup(
      "<span>Last updated on<!-- --> <time>June 30</time> <!-- -->by <strong>Ada</strong></span>",
    ),
    markup(
      "<span>Last updated on <time>June 30</time> by <strong>Ada</strong></span>",
    ),
  );
});

test("other text is another page", () => {
  assert.notEqual(
    rows('1:["$","p",null,{"children":["Hello"," ","world"]}]'),
    rows('1:["$","p",null,{"children":"Hello  world"}]'),
  );
  assert.notEqual(
    rows('1:["$","p",null,{"children":["© ",2026," ChilliCream"]}]'),
    rows('1:["$","p",null,{"children":"© 2026 ChilliCream"}]'),
  );
  assert.notEqual(markup("<p>Hello world</p>"), markup("<p>Hello  world</p>"));
});

test("text is joined among children only, and never with a reference", () => {
  assert.notEqual(
    rows('1:["$","$L2",null,{"items":["a","b"]}]'),
    rows('1:["$","$L2",null,{"items":["ab"]}]'),
  );
  assert.notEqual(
    rows('1:["$","p",null,{"children":["a","$L2"]}]'),
    rows('1:["$","p",null,{"children":"a$L2"}]'),
  );
});

test("an anchor to a page is the same link as a next/link", () => {
  assert.equal(
    rows('1:["$","a","k",{"href":"/products/nitro","children":"Nitro"}]'),
    rows('1:["$","$L1f","k",{"href":"/products/nitro","children":"Nitro"}]'),
  );
  assert.equal(
    markup('<a href="/products/nitro" aria-label="Nitro" class="block">x</a>'),
    markup('<a aria-label="Nitro" class="block" href="/products/nitro">x</a>'),
  );
});

test("another target, or another element around an external target, is another page", () => {
  assert.notEqual(
    rows('1:["$","a","k",{"href":"/products/nitro","children":"Nitro"}]'),
    rows('1:["$","$L1f","k",{"href":"/products/fusion","children":"Nitro"}]'),
  );
  assert.notEqual(
    rows('1:["$","a","k",{"href":"https://x.com/a","children":"X"}]'),
    rows('1:["$","$L1f","k",{"href":"https://x.com/a","children":"X"}]'),
  );
  assert.notEqual(
    markup('<a href="/products/nitro" class="block">x</a>'),
    markup('<a class="block" href="/products/fusion">x</a>'),
  );
  assert.notEqual(
    markup('<a href="/products/nitro" class="block">x</a>'),
    markup('<a class="inline" href="/products/nitro">x</a>'),
  );
  assert.notEqual(
    markup('<a href="https://x.com/a" class="block">x</a>'),
    markup('<a class="block" href="https://x.com/a">x</a>'),
  );
  assert.notEqual(
    rows('1:["$","a","k",{"href":"//x.com/a","children":"X"}]'),
    rows('1:["$","$L1f","k",{"href":"//x.com/a","children":"X"}]'),
  );
});
