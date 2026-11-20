import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import stringsLoader from "../../src/i18n/stringsLoader.mjs";
import {
  analyzeStringSets,
  listStringSets,
  liveStringSets,
  sourceHash,
  translatedStringSet,
} from "../../src/i18n/translations.mjs";

const ENGLISH = "export default { title: 'Title' };\n";

/**
 * Writes a project. A value of `"fresh"` or `"stale"` writes a translation of
 * the English string set of the same name.
 */
function project(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-"));
  for (const [file, content] of Object.entries(files)) {
    const absolute = path.join(root, file);
    fs.mkdirSync(path.dirname(absolute), { recursive: true });
    const hash = content === "fresh" ? sourceHash(ENGLISH) : "0000000000000000";
    fs.writeFileSync(
      absolute,
      content === "fresh" || content === "stale"
        ? `// sourceHash: ${hash}\nexport default { title: '标题' };\n`
        : content,
    );
  }
  return root;
}

const page = (...imports) =>
  imports.map((specifier) => `import "${specifier}";\n`).join("") +
  'import strings from "./page.strings";\nexport default strings;\n';

function load(root, file, options) {
  return stringsLoader.call(
    {
      rootContext: root,
      resourcePath: path.join(root, file),
      getOptions: () => options,
    },
    ENGLISH,
  );
}

test("the hash of a source ignores the kind of line ending", () => {
  assert.equal(sourceHash("a\r\nb\n"), sourceHash("a\nb\n"));
  assert.match(sourceHash("a"), /^[0-9a-f]{16}$/);
});

test("string sets are found under app and src, without their translations", () => {
  const root = project({
    "app/pricing/page.strings.ts": ENGLISH,
    "app/pricing/page.strings.zh-cn.ts": "fresh",
    "src/components/Footer.strings.ts": ENGLISH,
    "src/components/Footer.tsx": "",
    "scripts/ignored.strings.ts": ENGLISH,
  });

  assert.deepEqual(listStringSets(root), [
    "app/pricing/page.strings.ts",
    "src/components/Footer.strings.ts",
  ]);
  assert.equal(
    translatedStringSet("src/components/Footer.strings.ts", "zh-cn"),
    "src/components/Footer.strings.zh-cn.ts",
  );
});

test("a chrome string set is live when its translation is fresh", () => {
  const root = project({
    "app/layout.tsx":
      'import "@/src/components/Footer";\nimport "@/src/components/Header";\n',
    "src/components/Footer.tsx": 'import strings from "./Footer.strings";\n',
    "src/components/Footer.strings.ts": ENGLISH,
    "src/components/Footer.strings.zh-cn.ts": "fresh",
    "src/components/Header.tsx": 'import strings from "./Header.strings";\n',
    "src/components/Header.strings.ts": ENGLISH,
    "src/components/Header.strings.zh-cn.ts": "stale",
  });

  assert.deepEqual(liveStringSets("zh-cn", root), [
    "src/components/Footer.strings.ts",
  ]);
});

test("a page route is translated when all of its own string sets are fresh", () => {
  const root = project({
    "app/pricing/page.tsx": page("./Hero"),
    "app/pricing/page.strings.ts": ENGLISH,
    "app/pricing/page.strings.zh-cn.ts": "fresh",
    "app/pricing/Hero.tsx": 'import strings from "./Hero.strings";\n',
    "app/pricing/Hero.strings.ts": ENGLISH,
    "app/pricing/Hero.strings.zh-cn.ts": "fresh",
    "app/help/page.tsx": page("./Faq"),
    "app/help/page.strings.ts": ENGLISH,
    "app/help/page.strings.zh-cn.ts": "fresh",
    "app/help/Faq.tsx": 'import strings from "./Faq.strings";\n',
    "app/help/Faq.strings.ts": ENGLISH,
    "app/help/Faq.strings.zh-cn.ts": "stale",
  });

  const analysis = analyzeStringSets("zh-cn", root);

  assert.deepEqual(analysis.live, [
    "app/pricing/Hero.strings.ts",
    "app/pricing/page.strings.ts",
  ]);
  assert.deepEqual(
    analysis.routes.map((route) => [route.file, route.blockers]),
    [
      [
        "app/help/page.tsx",
        ["app/help/Faq.strings.ts has no fresh translation"],
      ],
      ["app/pricing/page.tsx", []],
    ],
  );
});

test("a page route without page.strings.ts is not translated", () => {
  const root = project({
    "app/pricing/page.tsx": 'import "./Hero";\n',
    "app/pricing/Hero.tsx": 'import strings from "./Hero.strings";\n',
    "app/pricing/Hero.strings.ts": ENGLISH,
    "app/pricing/Hero.strings.zh-cn.ts": "fresh",
  });

  const analysis = analyzeStringSets("zh-cn", root);

  assert.deepEqual(analysis.live, []);
  assert.deepEqual(analysis.routes[0].blockers, [
    "app/pricing/page.strings.ts does not exist",
  ]);
});

test("a string set used by two owners is live for no page route", () => {
  const root = project({
    "app/layout.tsx": 'import "@/src/components/Teasers";\n',
    "app/pricing/page.tsx": page(
      "@/src/components/Teasers",
      "@/src/components/Cta",
    ),
    "app/pricing/page.strings.ts": ENGLISH,
    "app/pricing/page.strings.zh-cn.ts": "fresh",
    "app/help/page.tsx": page("@/src/components/Cta"),
    "app/help/page.strings.ts": ENGLISH,
    "app/help/page.strings.zh-cn.ts": "fresh",
    "src/components/Teasers.tsx": 'import strings from "./Teasers.strings";\n',
    "src/components/Teasers.strings.ts": ENGLISH,
    "src/components/Teasers.strings.zh-cn.ts": "fresh",
    "src/components/Cta.tsx": 'import strings from "./Cta.strings";\n',
    "src/components/Cta.strings.ts": ENGLISH,
    "src/components/Cta.strings.zh-cn.ts": "fresh",
  });

  const analysis = analyzeStringSets("zh-cn", root);

  assert.deepEqual(analysis.live, ["src/components/Teasers.strings.ts"]);
  assert.deepEqual(
    analysis.stringSets
      .filter((stringSet) => stringSet.owners.length > 1)
      .map((stringSet) => [stringSet.file, stringSet.owners]),
    [
      [
        "src/components/Cta.strings.ts",
        ["app/help/page.tsx", "app/pricing/page.tsx"],
      ],
      ["src/components/Teasers.strings.ts", ["app/pricing/page.tsx", "chrome"]],
    ],
  );
  assert.deepEqual(
    analysis.routes.map((route) => route.translated),
    [false, false],
  );
});

test("templates are chrome and a route that renders another route's body shares it", () => {
  const root = project({
    "app/blog/page.tsx": 'import strings from "./page.strings";\n',
    "app/blog/page.strings.ts": ENGLISH,
    "app/blog/page.strings.zh-cn.ts": "fresh",
    "app/(content)/benchmarks/graphql-federation/page.tsx": page(
      "@/src/components/Benchmarks",
    ),
    "app/(content)/benchmarks/graphql-federation/page.strings.ts": ENGLISH,
    "app/(content)/benchmarks/graphql-federation/page.strings.zh-cn.ts":
      "fresh",
    "app/(content)/benchmarks/graphql-federation/synthetic/page.tsx":
      'import "@/src/components/Benchmarks";\n',
    "src/components/Benchmarks.tsx":
      'import strings from "./Benchmarks.strings";\n',
    "src/components/Benchmarks.strings.ts": ENGLISH,
    "src/components/Benchmarks.strings.zh-cn.ts": "fresh",
  });

  const analysis = analyzeStringSets("zh-cn", root);

  assert.deepEqual(analysis.live, [
    "app/(content)/benchmarks/graphql-federation/page.strings.ts",
    "app/blog/page.strings.ts",
    "src/components/Benchmarks.strings.ts",
  ]);
  assert.deepEqual(
    analysis.routes.map((route) => route.file),
    ["app/(content)/benchmarks/graphql-federation/page.tsx"],
  );
});

test("the loader swaps in a live translation and passes other sets through", () => {
  const root = project({});
  const options = {
    locale: "zh-cn",
    live: ["src/components/Footer.strings.ts"],
  };

  assert.equal(
    load(root, "src/components/Footer.strings.ts", options),
    'export { default } from "./Footer.strings.zh-cn";\n',
  );
  assert.equal(
    load(root, "src/components/Header.strings.ts", options),
    ENGLISH,
  );
});
