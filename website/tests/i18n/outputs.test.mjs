import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import process from "node:process";
import { test } from "node:test";
import { fileURLToPath, pathToFileURL } from "node:url";
import {
  SHARED_PUBLIC_FILES,
  originSitemapUrls,
  resolveSite,
  sitemapUrl,
} from "../../src/i18n/config.mjs";
import {
  devEnvironment,
  devPorts,
  finishPrefixedSite,
  partialBuildProblem,
  removeObsoleteOutput,
} from "../../scripts/i18n/outputs.mjs";

const WEBSITE_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const PREFIXED = resolveSite({
  locale: "zh-cn",
  siteUrl: "https://chillicream.com",
  publishZhCn: "true",
});
const STANDALONE = resolveSite({
  locale: "zh-cn",
  siteUrl: "https://chillicream.com",
  zhCnUrl: "https://chillicream.cn",
  publishZhCn: "true",
});

const [KEY_FILE] = SHARED_PUBLIC_FILES;

function project(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-"));
  for (const [file, content] of Object.entries(files)) {
    const absolute = path.join(root, file);
    fs.mkdirSync(path.dirname(absolute), { recursive: true });
    fs.writeFileSync(absolute, content);
  }
  return root;
}

function list(root) {
  return fs
    .readdirSync(root, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) =>
      path
        .relative(root, path.join(entry.parentPath, entry.name))
        .split(path.sep)
        .join("/"),
    )
    .sort();
}

/**
 * Resolves the Chinese site in a fresh process, the way the build script
 * does: `.env*` files of the project first, then the site.
 */
function resolveWithEnvironment(projectRoot, shell) {
  const script = `
    import { loadEnvironment } from ${JSON.stringify(pathToFileURL(path.join(WEBSITE_ROOT, "scripts/i18n/outputs.mjs")).href)};
    import { resolveSiteUrls } from ${JSON.stringify(pathToFileURL(path.join(WEBSITE_ROOT, "src/i18n/config.mjs")).href)};
    loadEnvironment(${JSON.stringify(projectRoot)}, false);
    console.log(JSON.stringify(resolveSiteUrls()));
  `;
  const environment = Object.fromEntries(
    Object.entries(process.env).filter(
      ([name]) => !name.startsWith("NEXT_PUBLIC_") && name !== "NODE_ENV",
    ),
  );
  const result = spawnSync(
    process.execPath,
    ["--input-type=module", "--eval", script],
    { env: { ...environment, ...shell }, encoding: "utf8" },
  );
  assert.equal(result.status, 0, result.stderr);
  return JSON.parse(result.stdout);
}

test("both dev servers resolve the same two origins, and only the Chinese one publishes Chinese", () => {
  const origins = {
    NEXT_PUBLIC_SITE_URL: "http://localhost:3002",
    NEXT_PUBLIC_SITE_URL_ZH_CN: "http://localhost:3003",
  };

  const ports = devPorts({});

  assert.deepEqual(devEnvironment("en", ports), {
    port: "3002",
    variables: { NEXT_PUBLIC_SITE_LOCALE: "en", ...origins },
  });
  assert.deepEqual(devEnvironment("zh-cn", ports), {
    port: "3003",
    variables: {
      NEXT_PUBLIC_SITE_LOCALE: "zh-cn",
      ...origins,
      NEXT_PUBLIC_PUBLISH_ZH_CN: "true",
    },
  });
});

test("the language switcher of the English dev server leads to the Chinese dev server", () => {
  const { variables } = devEnvironment("en", devPorts({}));
  const environment = {
    development: true,
    locale: variables.NEXT_PUBLIC_SITE_LOCALE,
    siteUrl: variables.NEXT_PUBLIC_SITE_URL,
    zhCnUrl: variables.NEXT_PUBLIC_SITE_URL_ZH_CN,
  };

  // Chinese is advertised only when the switch is on for the English server.
  assert.equal(resolveSite(environment).urls["zh-cn"], null);
  assert.deepEqual(resolveSite({ ...environment, publishZhCn: "true" }).urls, {
    en: "http://localhost:3002",
    "zh-cn": "http://localhost:3003",
  });
});

test("both dev servers read the same pair of ports and link to each other", () => {
  const ports = devPorts({ DEV_PORT_EN: "3110", DEV_PORT_ZH_CN: "3111" });
  const origins = {
    NEXT_PUBLIC_SITE_URL: "http://localhost:3110",
    NEXT_PUBLIC_SITE_URL_ZH_CN: "http://localhost:3111",
  };

  assert.deepEqual(devEnvironment("en", ports), {
    port: "3110",
    variables: { NEXT_PUBLIC_SITE_LOCALE: "en", ...origins },
  });
  assert.deepEqual(devEnvironment("zh-cn", ports), {
    port: "3111",
    variables: {
      NEXT_PUBLIC_SITE_LOCALE: "zh-cn",
      ...origins,
      NEXT_PUBLIC_PUBLISH_ZH_CN: "true",
    },
  });
  // One variable moves one server, and the other server still learns of it.
  assert.deepEqual(devPorts({ DEV_PORT_ZH_CN: "3111" }), {
    en: "3002",
    "zh-cn": "3111",
  });
});

test("the switch and the layout are read from .env files as Next.js reads them", () => {
  const root = project({
    ".env.production":
      "NEXT_PUBLIC_PUBLISH_ZH_CN=true\nNEXT_PUBLIC_SITE_URL_ZH_CN=https://chillicream.cn\n",
    ".env.development": "NEXT_PUBLIC_SITE_URL_ZH_CN=http://localhost:3003\n",
  });

  assert.deepEqual(resolveWithEnvironment(root, {}), {
    en: "https://chillicream.com",
    "zh-cn": "https://chillicream.cn",
  });
});

test("a variable of the shell wins over the .env files", () => {
  const root = project({
    ".env": "NEXT_PUBLIC_PUBLISH_ZH_CN=true\n",
  });

  assert.deepEqual(resolveWithEnvironment(root, {}), {
    en: "https://chillicream.com",
    "zh-cn": "https://chillicream.com/zh-cn",
  });
  assert.deepEqual(
    resolveWithEnvironment(root, { NEXT_PUBLIC_PUBLISH_ZH_CN: "false" }),
    { en: "https://chillicream.com", "zh-cn": null },
  );
});

test("the sitemap of a site under a prefix is served from the root of the origin", () => {
  assert.equal(
    sitemapUrl("zh-cn", PREFIXED.urls),
    "https://chillicream.com/sitemap-zh-cn.xml",
  );
  assert.equal(
    sitemapUrl("zh-cn", STANDALONE.urls),
    "https://chillicream.cn/sitemap.xml",
  );
  assert.equal(
    sitemapUrl("en", PREFIXED.urls),
    "https://chillicream.com/sitemap.xml",
  );
  assert.equal(sitemapUrl("zh-cn", resolveSite({}).urls), null);
});

test("an origin lists the sitemaps of the published sites it serves", () => {
  assert.deepEqual(
    originSitemapUrls("https://chillicream.com", PREFIXED.urls),
    [
      "https://chillicream.com/sitemap.xml",
      "https://chillicream.com/sitemap-zh-cn.xml",
    ],
  );
  assert.deepEqual(
    originSitemapUrls("https://chillicream.com", STANDALONE.urls),
    ["https://chillicream.com/sitemap.xml"],
  );
  assert.deepEqual(
    originSitemapUrls("https://chillicream.cn", STANDALONE.urls),
    ["https://chillicream.cn/sitemap.xml"],
  );
  assert.deepEqual(
    originSitemapUrls("https://chillicream.com", resolveSite({}).urls),
    ["https://chillicream.com/sitemap.xml"],
  );
});

test("a site under a prefix keeps its pages and loses what the origin serves", () => {
  const root = project({
    "public/images/a.png": "",
    "public/images/nested/b.png": "",
    "public/resources/icon.png": "",
    [`public/${KEY_FILE}`]: "",
    "public/.DS_Store": "",
    "out/index.html": "",
    "out/images/a.png": "",
    "out/zh-cn/index.html": "",
    "out/zh-cn/_next/static/a.js": "",
    "out/zh-cn/images/a.png": "",
    "out/zh-cn/images/nested/b.png": "",
    // `/resources` is a route as well as a directory of public/.
    "out/zh-cn/resources.html": "",
    "out/zh-cn/resources/icon.png": "",
    "out/zh-cn/resources/opengraph-image-1a2b3c": "",
    "out/zh-cn/resources/__next._tree.txt": "",
    [`out/zh-cn/${KEY_FILE}`]: "",
    "out/zh-cn/.DS_Store": "",
    "out/zh-cn/robots.txt": "",
    "out/zh-cn/sitemap.xml": "",
  });

  finishPrefixedSite(root, PREFIXED);

  assert.deepEqual(list(path.join(root, "out")), [
    "images/a.png",
    "index.html",
    "sitemap-zh-cn.xml",
    "zh-cn/_next/static/a.js",
    "zh-cn/index.html",
    "zh-cn/resources.html",
    "zh-cn/resources/__next._tree.txt",
    "zh-cn/resources/opengraph-image-1a2b3c",
  ]);
});

test("a directory of public/ that is not listed as shared stops the build", () => {
  const root = project({
    "public/downloads/a.zip": "",
    "out/zh-cn/sitemap.xml": "",
  });

  assert.throws(() => finishPrefixedSite(root, PREFIXED), {
    message:
      "public/downloads is not listed in SHARED_PUBLIC_DIRECTORIES (src/i18n/config.mjs). Add it, so URLs into it resolve at the root of the origin.",
  });
});

test("a file at the top of public/ that is not listed as shared stops the build", () => {
  const root = project({
    "public/key.txt": "",
    "out/zh-cn/sitemap.xml": "",
  });

  assert.throws(() => finishPrefixedSite(root, PREFIXED), {
    message:
      "public/key.txt is not listed in SHARED_PUBLIC_FILES (src/i18n/config.mjs). Add it, so URLs into it resolve at the root of the origin.",
  });
});

test("a locale is built on its own only with the settings of the English site in out/", () => {
  const english = (switcher) =>
    project({
      "out/index.html":
        '<html lang="en"><head><link rel="canonical" href="https://chillicream.com"/></head><body>' +
        (switcher
          ? `<a data-language-switcher="true" href="${switcher}" hrefLang="zh-CN" lang="zh-CN">简体中文</a>`
          : "") +
        "</body></html>",
    });
  const off = resolveSite({ siteUrl: "https://chillicream.com" }).urls;
  const problem = (switcher, urls) =>
    partialBuildProblem(english(switcher), "zh-cn", urls);

  assert.equal(problem("https://chillicream.com/zh-cn", PREFIXED.urls), null);
  assert.equal(problem("https://chillicream.cn/", STANDALONE.urls), null);
  assert.equal(problem(null, off), null);
  // Without an English site there is nothing to be out of step with.
  assert.equal(partialBuildProblem(project({}), "zh-cn", PREFIXED.urls), null);

  // Chinese turned on after an English build without it, turned off after
  // one with it, and moved to another origin.
  assert.equal(
    problem(null, PREFIXED.urls),
    'The English site in out/ was built for the English site at https://chillicream.com and no "zh-cn" site. ' +
      'This build is configured for the English site at https://chillicream.com and the "zh-cn" site at https://chillicream.com/zh-cn. ' +
      "Its pages would advertise a site that does not exist, or none where one does. " +
      "Run the full build to change what is published or where: npm run build",
  );
  assert.match(
    problem("https://chillicream.com/zh-cn", off),
    /was built for the English site at https:\/\/chillicream\.com and the "zh-cn" site at https:\/\/chillicream\.com\/zh-cn\. This build is configured for the English site at https:\/\/chillicream\.com and no "zh-cn" site\./,
  );
  assert.match(
    problem("https://chillicream.com/zh-cn", STANDALONE.urls),
    /configured for the English site at https:\/\/chillicream\.com and the "zh-cn" site at https:\/\/chillicream\.cn\./,
  );
  assert.match(
    problem("https://chillicream.com/zh-cn", {
      ...PREFIXED.urls,
      en: "https://preview.example",
    }),
    /configured for the English site at https:\/\/preview\.example/,
  );
});

test("output of a layout that is no longer configured is removed", () => {
  const files = {
    "out/index.html": "",
    "out/zh-cn/index.html": "",
    "out/sitemap-zh-cn.xml": "",
    "out-zh-cn/index.html": "",
  };

  const prefixed = project(files);
  removeObsoleteOutput(prefixed, "zh-cn", PREFIXED);
  const standalone = project(files);
  removeObsoleteOutput(standalone, "zh-cn", STANDALONE);
  const unpublished = project(files);
  removeObsoleteOutput(unpublished, "zh-cn", null);

  assert.deepEqual(list(prefixed), [
    "out/index.html",
    "out/sitemap-zh-cn.xml",
    "out/zh-cn/index.html",
  ]);
  assert.deepEqual(list(standalone), [
    "out-zh-cn/index.html",
    "out/index.html",
  ]);
  assert.deepEqual(list(unpublished), ["out/index.html"]);
});
