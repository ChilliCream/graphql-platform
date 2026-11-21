import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import {
  listAnchors,
  listHeadings,
  resolveLinks,
} from "../../scripts/i18n/headings.mjs";
import {
  finishTranslation,
  pinHeadingIds,
  startTranslation,
} from "../../scripts/i18n/start-translation.mjs";
import {
  CHROME_STRING_SETS,
  REDIRECT_ROUTES,
  canonicalTarget,
  isTranslatedRoute,
  languageAlternates,
  listStringSets,
  missingChromeStringSets,
  routeSource,
  sourceHash,
  translatedContentFile,
  translatedStringSet,
} from "../../src/i18n/translations.mjs";

const WEBSITE_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const ENGLISH = 'export default {\n  title: "Title",\n};\n';
const DOCUMENT =
  '---\ntitle: Title\ndescription: "Text"\ntags:\n  - one\n---\n\nBody\n';

function project(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-"));
  for (const [file, content] of Object.entries(files)) {
    const absolute = path.join(root, file);
    fs.mkdirSync(path.dirname(absolute), { recursive: true });
    fs.writeFileSync(absolute, content);
  }
  return root;
}

const read = (root, file) => fs.readFileSync(path.join(root, file), "utf8");

test("the hash of a source ignores the kind of line ending", () => {
  assert.equal(sourceHash("a\r\nb\n"), sourceHash("a\nb\n"));
  assert.match(sourceHash("a"), /^[0-9a-f]{16}$/);
});

test("a translation has the path of its source: suffix for strings, tree for content", () => {
  assert.equal(
    translatedStringSet("src/components/Footer.strings.ts", "zh-cn"),
    "src/components/Footer.strings.zh-cn.ts",
  );
  assert.equal(
    translatedContentFile("content/docs/fusion/index.md", "zh-cn"),
    "content-zh-cn/docs/fusion/index.md",
  );
  assert.equal(translatedContentFile("app/page.tsx", "zh-cn"), null);
});

test("string sets are found under app and src, without their translations", () => {
  const root = project({
    "app/pricing/page.strings.ts": ENGLISH,
    "app/pricing/page.strings.zh-cn.ts": ENGLISH,
    "src/components/Footer.strings.ts": ENGLISH,
    "scripts/ignored.strings.ts": ENGLISH,
  });

  assert.deepEqual(listStringSets(root), [
    "app/pricing/page.strings.ts",
    "src/components/Footer.strings.ts",
  ]);
});

test("every chrome string set exists and reports a missing translation", () => {
  for (const stringSet of CHROME_STRING_SETS) {
    assert.ok(fs.existsSync(path.join(WEBSITE_ROOT, stringSet)), stringSet);
  }
  assert.deepEqual(missingChromeStringSets("zh-cn", WEBSITE_ROOT), []);
  assert.deepEqual(missingChromeStringSets("zh-cn", project({})), [
    ...CHROME_STRING_SETS,
  ]);
  assert.deepEqual(missingChromeStringSets("en", project({})), []);
});

test("the translated chrome marks no route as translated", () => {
  // The chrome holds the copy of the 404 branches of the list templates. A
  // `page.strings.ts` among the chrome sets would state that the routes of
  // its page are translated.
  assert.deepEqual(
    CHROME_STRING_SETS.filter((stringSet) =>
      /\/page\.strings\.ts$/.test(stringSet),
    ),
    [],
  );
  assert.deepEqual(missingChromeStringSets("zh-cn", WEBSITE_ROOT), []);
  assert.equal(isTranslatedRoute("/blog/2", "zh-cn", WEBSITE_ROOT), false);
  assert.equal(
    isTranslatedRoute("/comparison/2", "zh-cn", WEBSITE_ROOT),
    false,
  );
});

test("a route is a document when the content tree has a file for its path", () => {
  const root = project({
    "app/docs/[...slug]/page.tsx": "",
    "app/blog/page.tsx": "",
    "app/blog/[...slug]/page.tsx": "",
    "app/(content)/legal/privacy/page.tsx": "",
    "content/docs/fusion/index.md": DOCUMENT,
    "content/docs/fusion/guide.md": DOCUMENT,
    "content/blog/2024-01-01-post/2024-01-01-post.md": DOCUMENT,
    "content/legal/privacy.md": DOCUMENT,
  });
  const source = (route) => routeSource(route, root)?.file;

  assert.equal(source("/docs/fusion"), "content/docs/fusion/index.md");
  assert.equal(source("/docs/fusion/guide"), "content/docs/fusion/guide.md");
  assert.equal(
    source("/blog/2024-01-01-post"),
    "content/blog/2024-01-01-post/2024-01-01-post.md",
  );
  assert.equal(source("/legal/privacy"), "content/legal/privacy.md");
  assert.equal(source("/blog"), "app/blog/page.strings.ts");
  assert.equal(source("/blog/2"), "app/blog/[...slug]/page.strings.ts");
});

test("a page route is found through route groups, dynamic and catch-all segments", () => {
  const root = project({
    "app/page.tsx": "",
    "app/(content)/pricing/page.tsx": "",
    "app/authors/[slug]/page.tsx": "",
    "app/blog/tags/[tag]/[page]/page.tsx": "",
    "app/blog/[...slug]/page.tsx": "",
  });
  const source = (route) => routeSource(route, root)?.file;

  assert.equal(source("/"), "app/page.strings.ts");
  assert.equal(source("/pricing"), "app/(content)/pricing/page.strings.ts");
  assert.equal(source("/authors/glen"), "app/authors/[slug]/page.strings.ts");
  assert.equal(
    source("/blog/tags/fusion/2"),
    "app/blog/tags/[tag]/[page]/page.strings.ts",
  );
  assert.equal(source("/blog/tags"), "app/blog/[...slug]/page.strings.ts");
  assert.equal(source("/missing"), undefined);
});

test("a route is translated when the translation of its source exists", () => {
  const root = project({
    "app/(content)/pricing/page.tsx": "",
    "app/(content)/pricing/page.strings.ts": ENGLISH,
    "app/(content)/pricing/page.strings.zh-cn.ts": ENGLISH,
    "app/(content)/help/page.tsx": "",
    "app/(content)/help/page.strings.ts": ENGLISH,
    "app/docs/[...slug]/page.tsx": "",
    "content/docs/fusion/index.md": DOCUMENT,
    "content/docs/fusion/guide.md": DOCUMENT,
    "content-zh-cn/docs/fusion/guide.md": DOCUMENT,
  });
  const translated = (route) => isTranslatedRoute(route, "zh-cn", root);

  assert.equal(translated("/pricing"), true);
  assert.equal(translated("/help"), false);
  assert.equal(translated("/docs/fusion/guide"), true);
  assert.equal(translated("/docs/fusion"), false);
  assert.equal(isTranslatedRoute("/help", "en", root), true);
  assert.throws(() => translated("/missing"), /No document or page/);
});

test("a route that is not translated consolidates to the English page of its target", () => {
  const root = project({
    "app/(content)/pricing/page.tsx": "",
    "app/(content)/pricing/page.strings.ts": ENGLISH,
  });

  assert.deepEqual(canonicalTarget("/pricing", "/pricing", "zh-cn", root), {
    locale: "en",
    path: "/pricing",
  });
});

test("a translated route with a translated target consolidates to the target in its locale", () => {
  const root = project({
    "app/(content)/pricing/page.tsx": "",
    "app/(content)/pricing/page.strings.ts": ENGLISH,
    "app/(content)/pricing/page.strings.zh-cn.ts": ENGLISH,
    "app/(content)/pricing/plans/page.tsx": "",
    "app/(content)/pricing/plans/page.strings.ts": ENGLISH,
    "app/(content)/pricing/plans/page.strings.zh-cn.ts": ENGLISH,
  });

  assert.deepEqual(canonicalTarget("/pricing", "/pricing", "zh-cn", root), {
    locale: "zh-cn",
    path: "/pricing",
  });
  assert.deepEqual(
    canonicalTarget("/pricing/plans", "/pricing", "zh-cn", root),
    { locale: "zh-cn", path: "/pricing" },
  );
});

test("a child that is not translated consolidates to the English parent, also when the parent is translated", () => {
  const root = project({
    "app/(content)/pricing/page.tsx": "",
    "app/(content)/pricing/page.strings.ts": ENGLISH,
    "app/(content)/pricing/page.strings.zh-cn.ts": ENGLISH,
    "app/(content)/pricing/plans/page.tsx": "",
    "app/(content)/pricing/plans/page.strings.ts": ENGLISH,
  });

  assert.deepEqual(
    canonicalTarget("/pricing/plans", "/pricing", "zh-cn", root),
    { locale: "en", path: "/pricing" },
  );
});

test("a translated child of a parent that is not translated consolidates to itself", () => {
  const root = project({
    "app/(content)/pricing/page.tsx": "",
    "app/(content)/pricing/page.strings.ts": ENGLISH,
    "app/(content)/pricing/plans/page.tsx": "",
    "app/(content)/pricing/plans/page.strings.ts": ENGLISH,
    "app/(content)/pricing/plans/page.strings.zh-cn.ts": ENGLISH,
  });

  assert.deepEqual(
    canonicalTarget("/pricing/plans", "/pricing", "zh-cn", root),
    { locale: "zh-cn", path: "/pricing/plans" },
  );
});

test("every route of the English build consolidates to its target", () => {
  const root = project({ "app/(content)/pricing/page.tsx": "" });

  assert.deepEqual(canonicalTarget("/pricing/plans", "/pricing", "en", root), {
    locale: "en",
    path: "/pricing",
  });
});

/**
 * A project whose blog index, thank-you page, tag archive and benchmark
 * variant are translated, and whose pricing page is not. The inventory of
 * indexable routes has the blog index and the pricing page.
 */
function alternatesProject() {
  const translated = (directory) => ({
    [`${directory}/page.tsx`]: "",
    [`${directory}/page.strings.ts`]: ENGLISH,
    [`${directory}/page.strings.zh-cn.ts`]: ENGLISH,
  });
  return project({
    ...translated("app/blog"),
    ...translated("app/blog/tags/[tag]"),
    ...translated("app/(content)/services/support/thank-you"),
    ...translated("app/(content)/benchmarks/graphql-federation/synthetic"),
    "app/(content)/pricing/page.tsx": "",
  });
}

const INDEXABLE = ["/blog", "/pricing"];
const PUBLISHED_URLS = {
  en: "https://chillicream.com",
  "zh-cn": "https://chillicream.com/zh-cn",
};

function alternates(routePath, options = {}) {
  return languageAlternates(routePath, {
    urls: PUBLISHED_URLS,
    noindex: false,
    isIndexable: (route) => INDEXABLE.includes(route),
    projectRoot: alternatesProject(),
    ...options,
  });
}

test("a translated route of the inventory has an alternate link per locale and a default", () => {
  assert.deepEqual(alternates("/blog"), {
    en: "https://chillicream.com/blog",
    "zh-CN": "https://chillicream.com/zh-cn/blog",
    "x-default": "https://chillicream.com/blog",
  });
});

test("the alternate links name the origin of a Chinese site of its own", () => {
  const urls = {
    en: "https://chillicream.com",
    "zh-cn": "https://chillicream.cn",
  };

  assert.deepEqual(alternates("/blog", { urls }), {
    en: "https://chillicream.com/blog",
    "zh-CN": "https://chillicream.cn/blog",
    "x-default": "https://chillicream.com/blog",
  });
});

test("a translated route outside the inventory has no alternate links", () => {
  assert.equal(alternates("/services/support/thank-you"), null);
  assert.equal(alternates("/blog/tags/fusion"), null);
  assert.equal(alternates("/benchmarks/graphql-federation/synthetic"), null);
});

test("a route that is not translated has no alternate links", () => {
  assert.equal(alternates("/pricing"), null);
});

test("a preview deployment has no alternate links", () => {
  assert.equal(alternates("/blog", { noindex: true }), null);
});

test("no route has alternate links while Chinese is not published", () => {
  const urls = { en: "https://chillicream.com", "zh-cn": null };

  assert.equal(alternates("/blog", { urls }), null);
});

test("a stale translation still counts: the recorded hash decides nothing", () => {
  const root = project({
    "app/(content)/pricing/page.tsx": "",
    "app/(content)/pricing/page.strings.ts": ENGLISH,
    "app/(content)/pricing/page.strings.zh-cn.ts": `// sourceHash: 0000000000000000\n${ENGLISH}`,
    "content/legal/privacy.md": DOCUMENT,
    "content-zh-cn/legal/privacy.md":
      '---\ntitle: 标题\nsourceHash: "0000000000000000"\n---\n\n正文\n',
  });

  assert.equal(isTranslatedRoute("/pricing", "zh-cn", root), true);
  assert.equal(isTranslatedRoute("/legal/privacy", "zh-cn", root), true);
});

test("starting a translation creates it from the source and records the hash", async () => {
  const structure = "title: Docs\nitems:\n  - path: index\n    title: Intro\n";
  const root = project({
    "src/components/Footer.strings.ts":
      'export default {\n  company: "Company",\n  "terms-of-use": { label: "Terms" },\n};\n',
    "content/docs/fusion/index.md": DOCUMENT,
    "content/docs/fusion/structure.yaml": structure,
  });

  const strings = await startTranslation(
    path.join(root, "src/components/Footer.strings.ts"),
    root,
  );
  await startTranslation(path.join(root, "content/docs/fusion/index.md"), root);
  await startTranslation(
    path.join(root, "content/docs/fusion/structure.yaml"),
    root,
  );

  assert.equal(strings.created, true);
  assert.equal(
    fs.readFileSync(strings.snapshot, "utf8"),
    read(root, "src/components/Footer.strings.ts"),
  );

  assert.equal(
    read(root, "src/components/Footer.strings.zh-cn.ts"),
    `// sourceHash: ${sourceHash(read(root, "src/components/Footer.strings.ts"))}\n` +
      'import type source from "./Footer.strings";\n\n' +
      "export default {\n" +
      '  company: "Company", // untranslated\n' +
      '  "terms-of-use": {\n' +
      '    label: "Terms", // untranslated\n' +
      "  },\n" +
      "} satisfies typeof source;\n",
  );
  assert.equal(
    read(root, "content-zh-cn/docs/fusion/index.md"),
    `---\ntitle: Title\ndescription: "Text"\nsourceHash: "${sourceHash(DOCUMENT)}"\n---\n\nBody\n`,
  );
  assert.equal(
    read(root, "content-zh-cn/docs/fusion/structure.yaml"),
    `sourceHash: "${sourceHash(structure)}"\n${structure}`,
  );
});

test("starting a Markdown translation pins the ids in the English file first", async () => {
  const document =
    "---\ntitle: Title\n---\n\n# Setup\n\n<!-- a comment -->\n\n## Use `#!csharp List<T>` here\n\nText\n\n## Setup\n";
  const pinned =
    "---\ntitle: Title\n---\n\n# Setup {/* #setup */}\n\n<!-- a comment -->\n\n" +
    "## Use `#!csharp List<T>` here {/* #use-list-t-here */}\n\nText\n\n" +
    "## Setup {/* #setup-2 */}\n";
  const root = project({ "content/docs/fusion/guide.md": document });

  const started = await startTranslation(
    path.join(root, "content/docs/fusion/guide.md"),
    root,
  );

  assert.equal(started.pinned, true);
  assert.equal(read(root, "content/docs/fusion/guide.md"), pinned);
  assert.equal(fs.readFileSync(started.snapshot, "utf8"), pinned);
  assert.equal(
    read(root, "content-zh-cn/docs/fusion/guide.md"),
    `---\ntitle: Title\nsourceHash: "${sourceHash(pinned)}"\n---\n` +
      pinned.slice("---\ntitle: Title\n---\n".length),
  );
  assert.deepEqual(started.headings, [
    "#setup  Setup",
    "#use-list-t-here  Use List<T> here",
    "#setup-2  Setup",
  ]);
});

test("a pinned id stays with its section when a heading with the same title is added", async () => {
  const root = project({
    "content/docs/fusion/cli.md": "## Syntax\n\nfirst\n\n## Syntax\n\nsecond\n",
  });
  const file = path.join(root, "content/docs/fusion/cli.md");

  await pinHeadingIds(file);
  fs.writeFileSync(
    file,
    read(root, "content/docs/fusion/cli.md").replace(
      "first\n",
      "first\n\n## Syntax\n\nadded\n",
    ),
  );
  assert.equal(await pinHeadingIds(file), true);

  assert.equal(
    read(root, "content/docs/fusion/cli.md"),
    "## Syntax {/* #syntax */}\n\nfirst\n\n## Syntax {/* #syntax-3 */}\n\nadded\n\n## Syntax {/* #syntax-2 */}\n\nsecond\n",
  );
  assert.equal(await pinHeadingIds(file), false);
});

test("a derived id never takes an id that a marker reserves", async () => {
  const headings = await listHeadings(
    "# Foo\n\n# Bar {/* #foo-2 */}\n\n# Foo\n\n# Foo\n",
  );

  assert.deepEqual(
    headings.map(({ id }) => id),
    ["foo", "foo-2", "foo-3", "foo-4"],
  );
});

test("an English heading that carries its id keeps it in a new translation", async () => {
  const document = "# Installation {/* #setup */}\n\n## Usage\n";
  const root = project({ "content/docs/fusion/guide.md": document });

  await startTranslation(path.join(root, "content/docs/fusion/guide.md"), root);

  const pinned = "# Installation {/* #setup */}\n\n## Usage {/* #usage */}\n";
  assert.equal(read(root, "content/docs/fusion/guide.md"), pinned);
  assert.equal(
    read(root, "content-zh-cn/docs/fusion/guide.md"),
    `---\nsourceHash: "${sourceHash(pinned)}"\n---\n${pinned}`,
  );
});

test("a translated heading keeps the id it carries, whatever its text and place", async () => {
  const headings = await listHeadings(
    "## 用法 {/* #usage */}\n\n# 安装 {/* #setup */}\n",
    { translation: true },
  );

  assert.deepEqual(
    headings.map(({ id, text }) => [id, text]),
    [
      ["usage", "用法"],
      ["setup", "安装"],
    ],
  );
});

test("ids follow their sections when headings are reordered or share a title", async () => {
  const headings = await listHeadings(
    "## 概述 {/* #overview-2 */}\n\n## 概述 {/* #overview */}\n",
    { translation: true },
  );

  assert.deepEqual(
    headings.map(({ id }) => id),
    ["overview-2", "overview"],
  );
});

test("a heading keeps earlier ids as aliases, also without text of its own", async () => {
  const body =
    "# 安装 {/* #installation #setup */}\n\n## <Icon /> {/* #icon */}\n\n## ![x](./a.png)\n";

  assert.deepEqual(
    (await listHeadings(body, { translation: true })).map(
      ({ id, aliases, text }) => [id, aliases, text],
    ),
    [
      ["installation", ["setup"], "安装"],
      ["icon", [], ""],
    ],
  );
  assert.deepEqual(await listAnchors(body, { translation: true }), [
    "installation",
    "setup",
    "icon",
  ]);
  await assert.rejects(
    listHeadings("# 安装 {/* #a #b */}\n\n## 用法 {/* #c #b */}\n", {
      translation: true,
    }),
    /"b" is used twice/,
  );
});

test("a translation with a heading without an id or with a repeated id is rejected", async () => {
  await assert.rejects(
    listHeadings("# 安装\n", { translation: true }),
    /has no id/,
  );
  await assert.rejects(
    listHeadings("# 安装 {/* #setup */}\n\n# 用法 {/* #setup */}\n", {
      translation: true,
    }),
    /used twice/,
  );
});

test("starting an update leaves the translation as it is until it is finished", async () => {
  const stale =
    '// sourceHash: 0000000000000000\nexport default {\n  title: "标题",\n};\n';
  const root = project({
    "src/components/Footer.strings.ts": ENGLISH,
    "src/components/Footer.strings.zh-cn.ts": stale,
    "content/legal/privacy.md": DOCUMENT,
    "content-zh-cn/legal/privacy.md":
      '---\ntitle: 标题\nsourceHash: "0000000000000000"\n---\n\n正文\n',
  });
  const strings = path.join(root, "src/components/Footer.strings.ts");
  const document = path.join(root, "content/legal/privacy.md");

  const started = await startTranslation(strings, root);

  assert.equal(started.created, false);
  assert.equal(started.hash, sourceHash(ENGLISH));
  assert.equal(fs.readFileSync(started.snapshot, "utf8"), ENGLISH);
  assert.equal(started.changes, null);
  assert.equal(read(root, "src/components/Footer.strings.zh-cn.ts"), stale);

  // The English file changes while the translator works from the snapshot.
  fs.writeFileSync(strings, 'export default {\n  title: "Other",\n};\n');
  finishTranslation(strings, started.hash, root);
  finishTranslation(
    document,
    (await startTranslation(document, root)).hash,
    root,
  );

  assert.equal(
    read(root, "src/components/Footer.strings.zh-cn.ts"),
    `// sourceHash: ${sourceHash(ENGLISH)}\nexport default {\n  title: "标题",\n};\n`,
  );
  assert.equal(
    read(root, "content-zh-cn/legal/privacy.md"),
    `---\ntitle: 标题\nsourceHash: "${sourceHash(DOCUMENT)}"\n---\n\n正文\n`,
  );
});

test("a translation is finished only against a snapshot that exists", async () => {
  const root = project({
    "src/components/Footer.strings.ts": ENGLISH,
    "src/components/Footer.strings.zh-cn.ts": ENGLISH,
  });

  assert.throws(
    () =>
      finishTranslation(
        path.join(root, "src/components/Footer.strings.ts"),
        "0123456789abcdef",
        root,
      ),
    /no snapshot/,
  );
});

test("only string sets and content files can be translated", async () => {
  const root = project({ "src/components/Footer.tsx": "" });

  await assert.rejects(
    startTranslation(path.join(root, "src/components/Footer.tsx"), root),
    /neither a string set/,
  );
});

test("the translations in the repository answer for both kinds of route", () => {
  const translated = (route) => isTranslatedRoute(route, "zh-cn", WEBSITE_ROOT);

  assert.equal(translated("/services/support/thank-you"), true);
  assert.equal(translated("/pricing"), false);
  assert.equal(translated("/docs/nitro/workspaces"), true);
  assert.equal(translated("/docs/nitro/cli/login"), true);
  assert.equal(translated("/docs/nitro"), false);
  assert.equal(translated("/blog"), true);
  assert.equal(translated("/blog/2"), false);
});

test("every listed redirect route is a page that only redirects", () => {
  for (const route of REDIRECT_ROUTES) {
    const source = routeSource(route, WEBSITE_ROOT);
    const page = path.join(WEBSITE_ROOT, path.dirname(source.file), "page.tsx");

    assert.equal(source.kind, "page", route);
    assert.match(fs.readFileSync(page, "utf8"), /permanentRedirect\(/, route);
  }
});

test("a link of a translation to a moved file follows the redirects to a page", async () => {
  const root = project({
    "app/docs/[...slug]/page.tsx": "",
    "content/docs/fusion/index.md": DOCUMENT,
    "content/docs/fusion/new.md": DOCUMENT,
    "content/docs/skills/intro.md": DOCUMENT,
    "nginx/conf.d/redirects.conf":
      "rewrite ^/docs/fusion/old/?$ /docs/fusion/moved permanent;\n" +
      "rewrite ^/docs/fusion/moved/?$ /docs/fusion/new permanent;\n" +
      'rewrite "^/docs/skillz/(.+?)/?$" /docs/skills/$1 permanent;\n' +
      "rewrite ^/docs/fusion/a/?$ /docs/fusion/b permanent;\n" +
      "rewrite ^/docs/fusion/b/?$ /docs/fusion/a permanent;\n",
  });
  const resolve = (body, translation) =>
    resolveLinks(body, {
      sourcePath: path.join(root, "content/docs/fusion/index.md"),
      projectRoot: root,
      translation,
    });

  assert.deepEqual(
    await resolve(
      "[a](./old.md#part?tab=1) [b](../skillz/intro.md) [c](./new.md) [d][ref]\n\n[ref]: ./new.md#top\n",
      true,
    ),
    [
      "/docs/fusion/new#part?tab=1",
      "/docs/skills/intro",
      "/docs/fusion/new",
      "/docs/fusion/new#top",
    ],
  );
  // A rule matches, but the page it leads to does not exist.
  await assert.rejects(
    resolve("[a](../skillz/no-such-page.md)", true),
    /do not lead to a page/,
  );
  await assert.rejects(resolve("[a](./a.md)", true), /do not lead to a page/);
  await assert.rejects(
    resolve("[a](./gone.md)", true),
    /do not lead to a page/,
  );
  await assert.rejects(resolve("[a](./old.md)", false), /file not found/);
});

test("every nginx redirect has the shape the link resolver reads", () => {
  const rules = fs
    .readFileSync(
      path.join(WEBSITE_ROOT, "nginx/conf.d/redirects.conf"),
      "utf8",
    )
    .split("\n")
    .filter((line) => line.startsWith("rewrite"));

  assert.ok(rules.length > 0);
  for (const rule of rules) {
    const match =
      /^rewrite\s+"?(\^\/[^"\s]*)"?\s+(\/\S*)\s+(?:permanent|redirect);/.exec(
        rule,
      );
    assert.ok(match, rule);
    assert.doesNotThrow(() => new RegExp(match[1]), rule);
  }
});
