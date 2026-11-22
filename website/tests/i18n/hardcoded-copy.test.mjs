import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { ESLint, Linter } from "eslint";
import nextTypeScript from "eslint-config-next/typescript";
import {
  ENGLISH_NAMES,
  RULE_ID,
  hardcodedCopyConfig,
} from "../../scripts/i18n/eslint-no-hardcoded-copy.mjs";
import {
  findHardcodedCopy,
  formatReport,
} from "../../scripts/i18n/list-hardcoded-copy.mjs";

const WEBSITE_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const PARSER = nextTypeScript.find((config) => config.languageOptions?.parser)
  .languageOptions.parser;

/** A project of its own with `files`, a map from path to text. */
function project(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-copy-"));
  for (const [file, text] of Object.entries(files)) {
    fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
    fs.writeFileSync(path.join(root, file), text);
  }
  return root;
}

/**
 * The messages of the rule for `code`, the text of a `.tsx` module.
 *
 * @param {string} code
 * @param {object} [options]
 * @param {string} [options.file] Path of the module, absolute or relative.
 * @param {"converted" | "all"} [options.scope]
 * @param {string[]} [options.names] Names that stay in English.
 */
function lint(
  code,
  { file = "src/components/Example.tsx", scope = "all", names } = {},
) {
  const config = {
    ...hardcodedCopyConfig(scope),
    languageOptions: {
      parser: PARSER,
      parserOptions: { ecmaFeatures: { jsx: true } },
    },
  };
  if (names) {
    config.rules = { [RULE_ID]: ["error", { scope, names }] };
  }
  const root = path.isAbsolute(file) ? path.dirname(file) : os.tmpdir();
  const messages = new Linter({ cwd: root, configType: "flat" }).verify(
    code,
    [config],
    { filename: path.resolve(root, file) },
  );
  assert.deepEqual(
    messages.filter((message) => message.ruleId !== RULE_ID),
    [],
  );
  return messages;
}

/** The excerpts of the copy the rule finds in `code`, in source order. */
function findings(code, options) {
  return lint(code, options).map((message) =>
    JSON.parse(message.message.match(/^Hard-coded copy (".*?"): move it/)[1]),
  );
}

/** `jsx` as the body of a component. */
const component = (jsx) =>
  `export function Example() {\n  return (\n    ${jsx}\n  );\n}\n`;

test("JSX text with a letter is copy, in any script", () => {
  assert.deepEqual(
    findings(component("<p>\n  Start for free\n  <b>今天</b>\n</p>")),
    ["Start for free", "今天"],
  );
  assert.deepEqual(findings(component("<p>{strings.start}</p>")), []);
});

test("a string in an expression that is a child is copy, also in a condition", () => {
  assert.deepEqual(
    findings(
      component(
        '<p>{"Plain"}{`Template`}{open ? "Close" : "Open"}{count > 0 && "Results"}{label ?? "None"}{"Total: " + total}</p>',
      ),
    ),
    ["Plain", "Template", "Close", "Open", "Results", "None", "Total:"],
  );
  assert.deepEqual(
    findings(component('<p>{mode === "dark" ? strings.dark : null}</p>')),
    [],
  );
});

test("the text around the expressions of a template is copy", () => {
  assert.deepEqual(findings(component("<p>{`Page ${page} of ${pages}`}</p>")), [
    "Page {…} of {…}",
  ]);
  assert.deepEqual(
    findings(component("<p>{`#${tag}`}{`${first}${second}`}</p>")),
    [],
  );
});

test("the attributes a reader sees or hears are copy", () => {
  assert.deepEqual(
    findings(
      component(
        '<form aria-label="Contact form" aria-description="Sends a message" aria-roledescription="Wizard"><img alt="Team photo" title="The team" /><input placeholder="Your name" aria-placeholder="Name" aria-valuetext="Half" /><track label="English" /></form>',
      ),
    ),
    [
      "Contact form",
      "Sends a message",
      "Wizard",
      "Team photo",
      "The team",
      "Your name",
      "Name",
      "Half",
      "English",
    ],
  );
  assert.deepEqual(
    findings(component("<img alt={`Avatar of ${author.name}`} />")),
    ["Avatar of {…}"],
  );
});

test("attributes that carry no copy are not read", () => {
  assert.deepEqual(
    findings(
      component(
        '<form className="flex gap-2" id="contact" role="search" data-state="open" key="form"><a href="/pricing"><img src="/images/team.png" alt="" /></a><input type="text" name="email" value="none" /><Card variant="tile" as="article" /></form>',
      ),
    ),
    [],
  );
});

test("the props of the shared components are copy", () => {
  assert.deepEqual(
    findings(
      component(
        '<><MarketingHero eyebrow="Nitro pricing" title="Pricing that scales" lead="Start on the shared cloud." /><PageHero teaser="Browse the authors." subtitle="Authors" /><SectionHeading heading="Compare plans" description="Pick one." /><FeatureRow body="Open the trace." /><NextStepsSection text="Send the team size." primaryLinkText="Email a trainer" /><Stage ariaLabel="Query builder" /></>',
      ),
    ),
    [
      "Nitro pricing",
      "Pricing that scales",
      "Start on the shared cloud.",
      "Browse the authors.",
      "Authors",
      "Compare plans",
      "Pick one.",
      "Open the trace.",
      "Send the team size.",
      "Email a trainer",
      "Query builder",
    ],
  );
  assert.deepEqual(
    findings(
      component(
        "<MarketingHero eyebrow={strings.eyebrow} title={strings.title} lead={format(strings.lead, { count })} />",
      ),
    ),
    [],
  );
});

test("the records a component is rendered from are copy under the same names", () => {
  assert.deepEqual(
    findings(
      'const ITEMS = [\n  {\n    id: "batching",\n    href: "/docs/batching",\n    icon: "layers",\n    title: "DataLoader Batching",\n    description: "Batch related fetches.",\n    perks: ["Shared vocabulary", "Private channel"],\n    badgeLabel: active ? "Most popular" : "New",\n  },\n];\nconst FAQ = [{ question: "How long does it take?", answer: "A few days." }];\n',
    ),
    [
      "DataLoader Batching",
      "Batch related fetches.",
      "Shared vocabulary",
      "Private channel",
      "Most popular",
      "New",
      "How long does it take?",
      "A few days.",
    ],
  );
  assert.deepEqual(
    findings(
      'const ITEMS = [{ id: "batching", title: strings.batching.title, style: { display: "flex" } }];\n',
    ),
    [],
  );
});

test("the title and the description of page metadata are copy, the keywords are not", () => {
  assert.deepEqual(
    findings(
      'const PAGE = {\n  title: "Nitro Pricing and Plans",\n  description: "Start Nitro free.",\n  path: "/pricing",\n  keywords: ["Nitro pricing", "schema registry pricing"],\n} as const;\nexport const metadata = pageMetadata(PAGE);\n',
      { file: "app/pricing/page.tsx" },
    ),
    ["Nitro Pricing and Plans", "Start Nitro free."],
  );
  assert.deepEqual(
    findings(
      'const PAGE = { title: strings.title, description: strings.description, path: "/pricing", keywords: ["Nitro pricing"] } as const;\n',
      { file: "app/pricing/page.tsx" },
    ),
    [],
  );
});

test("the name of a breadcrumb and of a structured data node is copy", () => {
  assert.deepEqual(
    findings(
      'const SERVICE = { "@type": "Service", name: "Team training", serviceType: "Workshops" };\nconst LIST = createItemListNode(PAGE.path, "Lifecycle tools", []);\nexport default function Page() {\n  return <PageStructuredData path={PAGE.path} breadcrumbs={[{ name: "Home", path: "/" }, { name: `Page ${page}` }]} />;\n}\n',
      { file: "app/pricing/page.tsx" },
    ),
    ["Team training", "Workshops", "Lifecycle tools", "Home", "Page {…}"],
  );
});

test("a name outside a breadcrumb and a structured data node is not read", () => {
  assert.deepEqual(
    findings(
      'const CLIENTS = [{ name: "web-storefront", total: 184000 }];\nconst LIST = createItemListNode(PAGE.path, strings.list, []);\nexport default function Page() {\n  return <PageStructuredData breadcrumbs={[{ name: strings.home, path: "/" }]} />;\n}\n',
    ),
    [],
  );
});

test("a constant and a default of the file are followed to their text", () => {
  assert.deepEqual(
    findings(
      'const HEADING = "Before you book";\nexport function Example({ label = "Close", size = "lg" }) {\n  const title = `Posts tagged ${tag}`;\n  return <section aria-label={label}><h2>{HEADING}</h2><Card title={title} size={size} />{HEADING}</section>;\n}\n',
    ),
    ["Before you book", "Close", "Posts tagged {…}"],
  );
});

test("an import, a parameter and a variable that changes are not followed", () => {
  assert.deepEqual(
    findings(
      'import { HEADING } from "./data";\nlet status = "Loading";\nexport function Example({ label }) {\n  return <section aria-label={label}><h2>{HEADING}</h2>{status}</section>;\n}\n',
    ),
    [],
  );
});

test("text without a letter is not copy", () => {
  assert.deepEqual(
    findings(
      component(
        '<p title="2026">\n  → · 100% {"1,204"} &amp; {`${count}`}\n  <span aria-label="…" />\n</p>',
      ),
    ),
    [],
  );
});

test("a text of names that stay in English is not copy", () => {
  assert.deepEqual(
    findings(
      component(
        '<ul><li>ChilliCream</li><li>Hot Chocolate 16</li><li>GraphQL · .NET</li><li title="Nitro CLI">C# / ASP.NET Core</li></ul>',
      ),
    ),
    [],
  );
  assert.deepEqual(
    findings(
      component(
        "<ul><li>Nitro pricing</li><li>Nitrogen</li><li>Rest</li></ul>",
      ),
    ),
    ["Nitro pricing", "Nitrogen", "Rest"],
  );
});

test("the names that stay in English come from the options", () => {
  const code = component("<p>Acme Cloud</p>");

  assert.deepEqual(findings(code), ["Acme Cloud"]);
  assert.deepEqual(findings(code, { names: ["Acme Cloud"] }), []);
  assert.deepEqual(
    findings(component("<p>GraphQL</p>"), { names: ["Acme Cloud"] }),
    ["GraphQL"],
  );
});

test("the names that stay in English are the ones of the glossary", () => {
  const glossary = fs.readFileSync(
    path.join(WEBSITE_ROOT, "content-zh-cn/GLOSSARY.md"),
    "utf8",
  );
  const section = glossary
    .split(/^## /m)
    .find((part) => part.startsWith("Names that stay in English"));
  const names = section
    .split("\n")
    .filter((line) => line.startsWith("- "))
    .flatMap((line) =>
      line
        .slice(line.indexOf(": ") + 2)
        .replace(/\.$/, "")
        .split(", "),
    );

  assert.deepEqual([...ENGLISH_NAMES].sort(), names.sort());
});

test("a code sample is not copy", () => {
  assert.deepEqual(
    findings(
      component(
        '<div><CodeBlock lang="graphql">{`query { viewer { name } }`}</CodeBlock><InlineCode>dotnet new</InlineCode><code>npm run build</code><pre>{"line one"}</pre><kbd>Ctrl</kbd><style>{`.demo { color: red }`}</style></div>',
      ),
    ),
    [],
  );
  assert.deepEqual(
    findings(
      component(
        '<CodeBlock ariaLabel="JSON response">{`{ "data": null }`}</CodeBlock>',
      ),
    ),
    ["JSON response"],
  );
});

test("a drawing is not copy, except for its title, its description and its ARIA attributes", () => {
  assert.deepEqual(
    findings(
      component(
        '<svg viewBox="0 0 24 24"><g title="Layer"><text x="4">Gateway</text><path d="M0 0h24v24H0z" /></g></svg>',
      ),
    ),
    [],
  );
  assert.deepEqual(findings(component("<text>Gateway</text>")), []);
  assert.deepEqual(
    findings(
      component(
        '<svg role="img" aria-label="Request flow"><title>Request flow</title><desc>{"A request passes the gateway."}</desc><g aria-label="Subgraphs" /></svg>',
      ),
    ),
    [
      "Request flow",
      "Request flow",
      "A request passes the gateway.",
      "Subgraphs",
    ],
  );
});

test("an ESLint directive with a reason is the escape for an illustration", () => {
  assert.deepEqual(
    findings(
      `/* eslint-disable i18n/no-hardcoded-copy -- illustration of the Nitro UI, stays English */\n${component("<p>Latency by operation</p>")}`,
    ),
    [],
  );
  assert.deepEqual(
    findings(
      component(
        "<div>\n  {/* eslint-disable-next-line i18n/no-hardcoded-copy -- terminal output */}\n  <p>Build succeeded</p>\n  <p>Read the docs</p>\n</div>",
      ),
    ),
    ["Read the docs"],
  );
});

test("the message names the string set and the escape", () => {
  const [message] = lint(component("<p>Start for free</p>"), {
    file: "src/components/pricing/ClosingCta.tsx",
  });

  assert.equal(
    message.message,
    'Hard-coded copy "Start for free": move it into the string set next to this file (ClosingCta.strings.ts), or disable the rule with a reason when it is an illustration or a code sample (docs/website-i18n.md, UI strings).',
  );
  assert.equal(message.severity, 2);
  assert.equal(`${message.line}:${message.column}`, "3:8");
});

test("a long text is shortened in the message", () => {
  assert.deepEqual(
    findings(
      component(
        "<p>Start on the shared cloud, pay for more usage as your API grows, or run it yourself.</p>",
      ),
    ),
    ["Start on the shared cloud, pay for more usage as your API g…"],
  );
});

test("the guard reports only in a file that has its string set next to it", () => {
  const root = project({
    "src/components/Converted.tsx": "",
    "src/components/Converted.strings.ts": "export default {};\n",
    "src/components/Open.tsx": "",
    "src/components/Other.strings.ts": "export default {};\n",
    "app/pricing/page.tsx": "",
    "app/pricing/page.strings.ts": "export default {};\n",
    "app/pricing/Hero.tsx": "",
    "app/layout.tsx": "",
    "app/layout.strings.ts": "export default {};\n",
  });
  const code = component("<p>Start for free</p>");
  const guarded = (file) =>
    findings(code, { file: path.join(root, file), scope: "converted" });

  assert.deepEqual(guarded("src/components/Converted.tsx"), ["Start for free"]);
  assert.deepEqual(guarded("src/components/Open.tsx"), []);
  assert.deepEqual(guarded("app/pricing/page.tsx"), ["Start for free"]);
  assert.deepEqual(guarded("app/pricing/Hero.tsx"), []);
  assert.deepEqual(guarded("app/layout.tsx"), ["Start for free"]);
});

test("the guard reports in a file as soon as its string set is added", () => {
  const root = project({ "src/components/Open.tsx": "" });
  const file = path.join(root, "src/components/Open.tsx");
  const code = component("<p>Start for free</p>");

  assert.deepEqual(findings(code, { file, scope: "converted" }), []);
  assert.deepEqual(findings(code, { file, scope: "all" }), ["Start for free"]);

  fs.writeFileSync(
    path.join(root, "src/components/Open.strings.ts"),
    "export default {};\n",
  );

  assert.deepEqual(findings(code, { file, scope: "converted" }), [
    "Start for free",
  ]);
});

test("the lint run guards converted files and leaves stories, tests and share cards alone", async () => {
  const eslint = new ESLint({ cwd: WEBSITE_ROOT });
  const rule = async (file) =>
    (await eslint.calculateConfigForFile(path.join(WEBSITE_ROOT, file)))
      .rules?.[RULE_ID];

  assert.deepEqual(await rule("src/components/Footer.tsx"), [
    2,
    { scope: "converted", names: ENGLISH_NAMES },
  ]);
  assert.equal(await rule("src/components/Footer.stories.tsx"), undefined);
  assert.equal(await rule("src/og/ShareCard.tsx"), undefined);
  assert.equal(await rule("app/blog/opengraph-image.tsx"), undefined);
  assert.equal(await rule("tests/prototypes/Example.tsx"), undefined);
});

const INVENTORY = {
  "app/pricing/page.tsx":
    'const PAGE = { title: "Nitro Pricing", description: "Start Nitro free on shared cloud.", path: "/pricing" };\nexport default function Page() {\n  return <h1>{`Plans for ${PAGE.title}`}</h1>;\n}\n',
  "app/pricing/page.strings.ts": "export default {};\n",
  "app/pricing/opengraph-image.tsx": component("<p>Share card</p>"),
  "src/components/Clean.tsx": component("<p>{strings.text}</p>"),
  "src/components/Hero.tsx": component("<p>\n  Start for free\n</p>"),
  "src/components/Hero.stories.tsx": component("<p>Story text</p>"),
  "src/components/Mock.tsx": `/* eslint-disable i18n/no-hardcoded-copy -- illustration of the Nitro UI, stays English */\n${component("<p>Latency by operation</p>")}`,
  "src/components/Unexplained.tsx": component(
    "<div>\n  {/* eslint-disable-next-line i18n/no-hardcoded-copy */}\n  <p>Build succeeded</p>\n</div>",
  ),
  "src/data/authors.ts": 'export const bio = "Writes about GraphQL.";\n',
};

test("the inventory lists the files with copy, with findings and words", async () => {
  const root = project(INVENTORY);

  const { files, summary } = await findHardcodedCopy(["app", "src"], root);

  assert.deepEqual(
    files.map((file) => [
      file.file,
      file.kind,
      file.stringSet,
      file.findings.length,
      file.words,
      file.disabled.map((entry) => entry.reason),
    ]),
    [
      ["app/pricing/page.tsx", "route", true, 3, 11, []],
      ["src/components/Hero.tsx", "component", false, 1, 3, []],
      [
        "src/components/Mock.tsx",
        "component",
        false,
        0,
        0,
        ["illustration of the Nitro UI, stays English"],
      ],
      ["src/components/Unexplained.tsx", "component", false, 0, 0, [""]],
    ],
  );
  assert.deepEqual(summary, {
    files: 5,
    filesWithCopy: 2,
    routesWithCopy: 1,
    componentsWithCopy: 1,
    findings: 4,
    words: 14,
    converted: 1,
    convertedWithCopy: 1,
    disabledFindings: 2,
    disabledFiles: 2,
    disabledWithoutReason: 1,
  });
});

test("the inventory prints one line per file with copy and a summary", async () => {
  const root = project(INVENTORY);

  const report = formatReport(
    await findHardcodedCopy(["app", "src"], root),
    false,
  );

  assert.equal(
    report,
    [
      "findings   words  kind       string set  file",
      "       3      11  route      yes         app/pricing/page.tsx",
      "       1       3  component  no          src/components/Hero.tsx",
      "",
      "2 files with hard-coded copy (1 route, 1 component) of 5 files: 4 findings, 14 words.",
      "1 converted file (with a string set), 1 of them with findings.",
      "2 findings in 2 files disabled as illustration or code sample, 1 of them without a reason.",
    ].join("\n"),
  );
});

test("the inventory prints the findings of the files it is given", async () => {
  const root = project(INVENTORY);

  const report = formatReport(
    await findHardcodedCopy(
      [
        "app/pricing",
        "src/components/Clean.tsx",
        "src/components/Unexplained.tsx",
        "src/components/Hero.stories.tsx",
        "src/data/authors.ts",
      ],
      root,
    ),
    true,
  );

  assert.equal(
    report,
    [
      "app/pricing/page.tsx (route, has a string set): 3 findings, 11 words",
      '  1:23  "Nitro Pricing"  (2 words)',
      '  1:53  "Start Nitro free on shared cloud."  (6 words)',
      "  3:15  `Plans for ${PAGE.title}`  (3 words)",
      "src/components/Clean.tsx (component, no string set): no finding",
      "src/components/Hero.stories.tsx: outside the rule (no .tsx file, or a story, a test or a share card)",
      "src/components/Unexplained.tsx (component, no string set): no finding",
      "  5:6  disabled WITHOUT A REASON",
      "src/data/authors.ts: outside the rule (no .tsx file, or a story, a test or a share card)",
      "",
      "1 file with hard-coded copy (1 route, 0 components) of 3 files: 3 findings, 11 words.",
      "1 converted file (with a string set), 1 of them with findings.",
      "1 finding in 1 file disabled as illustration or code sample, 1 of them without a reason.",
      "Not done: 3 findings.",
    ].join("\n"),
  );
});

test("the inventory says when the files it is given are done", async () => {
  const root = project(INVENTORY);

  const report = formatReport(
    await findHardcodedCopy(
      ["src/components/Clean.tsx", "src/components/Mock.tsx"],
      root,
    ),
    true,
  );

  assert.equal(
    report,
    [
      "src/components/Clean.tsx (component, no string set): no finding",
      "src/components/Mock.tsx (component, no string set): no finding",
      "  4:8  disabled: illustration of the Nitro UI, stays English",
      "",
      "0 files with hard-coded copy (0 routes, 0 components) of 2 files: 0 findings, 0 words.",
      "0 converted files (with a string set), 0 of them with findings.",
      "1 finding in 1 file disabled as illustration or code sample, 0 of them without a reason.",
      "Done: no finding.",
    ].join("\n"),
  );
});
