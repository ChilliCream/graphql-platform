import assert from "node:assert/strict";
import { test } from "node:test";
import {
  alternateLinkProblem,
  servedPath,
  switcherProblems,
} from "../../scripts/i18n/container-checks.mjs";
import { resolveSite } from "../../src/i18n/config.mjs";

const PREFIXED = { siteUrl: "https://chillicream.com", publishZhCn: "true" };
const STANDALONE = { ...PREFIXED, zhCnUrl: "https://chillicream.cn" };

const english = resolveSite({ ...PREFIXED, locale: "en" });
const englishRoutes = new Set(["/", "/docs/nitro/workspaces"]);

test("a page of a served site has a path in the container, another page has none", () => {
  const chinese = {
    site: resolveSite({ ...PREFIXED, locale: "zh-cn" }),
    prefix: "/zh-cn",
  };
  const standalone = {
    site: resolveSite({ ...STANDALONE, locale: "zh-cn" }),
    prefix: "",
  };

  assert.equal(servedPath("https://chillicream.com/zh-cn", chinese), "/zh-cn");
  assert.equal(
    servedPath("https://chillicream.com/zh-cn/docs/nitro", chinese),
    "/zh-cn/docs/nitro",
  );
  assert.equal(servedPath("https://chillicream.com/docs/nitro", chinese), null);
  assert.equal(servedPath("https://chillicream.com/zh-cnx", chinese), null);
  assert.equal(servedPath("https://chillicream.cn/docs/nitro", chinese), null);
  assert.equal(servedPath("https://chillicream.cn/", standalone), "/");
  assert.equal(
    servedPath("https://chillicream.cn/docs/nitro", standalone),
    "/docs/nitro",
  );
});

test("an alternate-language link to a served page that answers 200 passes", () => {
  assert.equal(
    alternateLinkProblem(
      "https://chillicream.com/zh-cn/docs/nitro/workspaces",
      {
        path: "/zh-cn/docs/nitro/workspaces",
        status: 200,
        english,
        englishRoutes,
      },
    ),
    null,
  );
});

test("an alternate-language link that redirects or is missing fails", () => {
  const href = "https://chillicream.com/zh-cn/docs/nitro/workspaces/";
  const problem = (status) =>
    alternateLinkProblem(href, {
      path: "/zh-cn/docs/nitro/workspaces/",
      status,
      english,
      englishRoutes,
    });

  assert.equal(
    problem(301),
    `the alternate-language link ${href} answers 301 at /zh-cn/docs/nitro/workspaces/.`,
  );
  assert.equal(
    problem(404),
    `the alternate-language link ${href} answers 404 at /zh-cn/docs/nitro/workspaces/.`,
  );
});

test("an alternate-language link to a page the container does not serve must be an English route", () => {
  const problem = (href) =>
    alternateLinkProblem(href, { path: null, english, englishRoutes });

  assert.equal(problem("https://chillicream.com/docs/nitro/workspaces"), null);
  assert.equal(
    problem("https://chillicream.com/docs/nitro/gone"),
    "the alternate-language link https://chillicream.com/docs/nitro/gone is not a page of out.",
  );
  assert.equal(
    problem("https://example.com/docs/nitro/workspaces"),
    "the alternate-language link https://example.com/docs/nitro/workspaces is not a page of out.",
  );
});

const HEADER_AND_FOOTER = [
  "https://chillicream.com/zh-cn/docs/fusion",
  "https://chillicream.com/zh-cn/docs/fusion",
];

test("a language switcher that hydrates to what was served passes", () => {
  assert.deepEqual(
    switcherProblems({
      expected: HEADER_AND_FOOTER,
      served: HEADER_AND_FOOTER,
      hydrated: HEADER_AND_FOOTER,
    }),
    [],
  );
  assert.deepEqual(
    switcherProblems({ expected: [], served: [], hydrated: [] }),
    [],
  );
});

test("a link that only React renders differently fails, although the DOM keeps the served href", () => {
  // A 404 document that is served at another URL, with a switcher that reads
  // the address: the served HTML is right and React renders another link.
  const fromAddress = "https://chillicream.com/zh-cn/docs/fusion/no-such-page";

  assert.deepEqual(
    switcherProblems({
      expected: HEADER_AND_FOOTER,
      served: HEADER_AND_FOOTER,
      hydrated: [fromAddress, fromAddress],
    }),
    [
      `React renders the language switcher with links to ${fromAddress} ${fromAddress} after hydration, the served HTML has ${HEADER_AND_FOOTER.join(" ")}.`,
    ],
  );
});

test("a switcher React did not hydrate, and one that leads elsewhere, fail", () => {
  assert.deepEqual(
    switcherProblems({
      expected: HEADER_AND_FOOTER,
      served: HEADER_AND_FOOTER,
      hydrated: [HEADER_AND_FOOTER[0], null],
    }),
    [
      `React renders the language switcher with links to ${HEADER_AND_FOOTER[0]} a link React did not hydrate after hydration, the served HTML has ${HEADER_AND_FOOTER.join(" ")}.`,
    ],
  );
  assert.deepEqual(
    switcherProblems({
      expected: HEADER_AND_FOOTER,
      served: ["https://chillicream.com/zh-cn"],
      hydrated: ["https://chillicream.com/zh-cn"],
    }),
    [
      `the served language switcher links to https://chillicream.com/zh-cn, expected ${HEADER_AND_FOOTER.join(" ")}.`,
    ],
  );
});
