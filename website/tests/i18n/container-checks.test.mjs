import assert from "node:assert/strict";
import { test } from "node:test";
import {
  alternateLinkProblem,
  drawerSwitcherProblem,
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

const LINK = "https://chillicream.com/zh-cn/docs/fusion";

/** The problems of a page by the links of its header and of its footer. */
function placementProblems({ served, hydrated = served }) {
  return ["header", "footer"].flatMap((place) =>
    switcherProblems({
      place,
      expected: [LINK],
      served: served[place],
      hydrated: hydrated[place],
    }),
  );
}

test("a language switcher that hydrates to what was served passes", () => {
  assert.deepEqual(
    placementProblems({ served: { header: [LINK], footer: [LINK] } }),
    [],
  );
  assert.deepEqual(
    switcherProblems({
      place: "header",
      expected: [],
      served: [],
      hydrated: [],
    }),
    [],
  );
});

test("two links in the header do not stand for the one of the footer", () => {
  assert.deepEqual(
    placementProblems({ served: { header: [LINK, LINK], footer: [] } }),
    [
      `the served language switcher of the header links to ${LINK} ${LINK}, expected ${LINK}.`,
      `the served language switcher of the footer links to none, expected ${LINK}.`,
    ],
  );
});

test("a link that only React renders differently fails, although the DOM keeps the served href", () => {
  // A 404 document that is served at another URL, with a switcher that reads
  // the address: the served HTML is right and React renders another link.
  const fromAddress = "https://chillicream.com/zh-cn/docs/fusion/no-such-page";

  assert.deepEqual(
    placementProblems({
      served: { header: [LINK], footer: [LINK] },
      hydrated: { header: [fromAddress], footer: [LINK] },
    }),
    [
      `React renders the language switcher of the header with links to ${fromAddress} after hydration, the served HTML has ${LINK}.`,
    ],
  );
});

test("a switcher React did not hydrate, and one that leads elsewhere, fail", () => {
  assert.deepEqual(
    placementProblems({
      served: { header: [LINK], footer: [LINK] },
      hydrated: { header: [LINK], footer: [null] },
    }),
    [
      `React renders the language switcher of the footer with links to a link React did not hydrate after hydration, the served HTML has ${LINK}.`,
    ],
  );
  assert.deepEqual(
    placementProblems({
      served: { header: ["https://chillicream.com/zh-cn"], footer: [LINK] },
    }),
    [
      `the served language switcher of the header links to https://chillicream.com/zh-cn, expected ${LINK}.`,
    ],
  );
});

test("the switcher of the open navigation drawer leads to the page the document stands for", () => {
  const fromAddress = "https://chillicream.com/zh-cn/docs/fusion/no-such-page";

  assert.equal(
    drawerSwitcherProblem({ expected: [LINK], rendered: [LINK] }),
    null,
  );
  assert.equal(
    drawerSwitcherProblem({ expected: [LINK], rendered: [fromAddress] }),
    `the language switcher of the open navigation drawer links to ${fromAddress}, expected ${LINK}.`,
  );
  assert.equal(
    drawerSwitcherProblem({ expected: [LINK], rendered: [] }),
    `the language switcher of the open navigation drawer links to none, expected ${LINK}.`,
  );
});
