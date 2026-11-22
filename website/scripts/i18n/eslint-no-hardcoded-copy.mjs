// The ESLint plugin of the website's i18n work. Its one rule,
// `i18n/no-hardcoded-copy`, reports user-visible copy that is written in a
// `.tsx` file and belongs in the string set next to it. `eslint.config.mjs`
// runs it as the guard of converted files, and
// `scripts/i18n/list-hardcoded-copy.mjs` runs it over every file as the work
// list of the extraction. docs/website-i18n.md, "UI strings", defines where
// copy lives.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { readGlossary } from "./glossary.mjs";

export const RULE_ID = "i18n/no-hardcoded-copy";

/**
 * Names that stay in English in every locale: "Names that stay in English"
 * in `content-zh-cn/GLOSSARY.md`, which is their one source. A text that
 * consists of such names, digits and punctuation only is not copy.
 */
export const ENGLISH_NAMES = readGlossary(
  path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", ".."),
).names;

/**
 * Names of the JSX attributes and of the object properties whose string
 * value a reader sees or hears: the HTML and ARIA attributes that carry
 * text, the props of the shared components (`MarketingHero`, `PageHero`,
 * `SectionHeading`, `FaqSection`, `FeatureRow`, `NextStepsSection`,
 * `ContentSection`, `PerkCard`, `HighlightCard`, ...), the keys of the
 * records those components are rendered from, and the keys of page metadata
 * and structured data. A name that is not listed is not read, whatever its
 * value is, so a component that takes copy under a new name adds it here.
 * `name` and `value` are missing on purpose: they are form fields and
 * identifiers far more often than copy (see `isNamedNode` for the two
 * places where `name` is copy).
 */
const COPY_PROPS = new Set([
  // HTML and ARIA attributes
  "aria-label",
  "aria-description",
  "aria-placeholder",
  "aria-roledescription",
  "aria-valuetext",
  "title",
  "alt",
  "placeholder",
  "label",
  "playlabel",
  // Headings and the lines around them
  "eyebrow",
  "kicker",
  "heading",
  "headline",
  "subhead",
  "subtitle",
  "tagline",
  // Running text
  "lead",
  "teaser",
  "description",
  "summary",
  "intro",
  "body",
  "copy",
  "text",
  "caption",
  "hint",
  "note",
  "detail",
  "message",
  "question",
  "answer",
  "bestFor",
  "priceNote",
  // Lists of points
  "perks",
  "bullets",
  "covers",
  // Structured data
  "alternateName",
  "serviceType",
]);

/**
 * A prop that ends with one of these words carries copy as well
 * (`ariaLabel`, `badgeLabel`, `primaryLinkText`), so a component does not
 * have to register each label it takes.
 */
const COPY_PROP_SUFFIX = /(?:Label|Title|Heading|Text|Description)$/;

/** Elements whose content is a code sample, or is not rendered as text. */
const CODE_ELEMENTS = new Set([
  "CodeBlock",
  "InlineCode",
  "code",
  "pre",
  "kbd",
  "samp",
  "script",
  "style",
]);

/**
 * Elements of an SVG drawing. A part of a drawing that lives in a component
 * of its own has no `<svg>` ancestor in its file, so the grouping and text
 * elements stand for one.
 */
const SVG_ELEMENTS = new Set(["svg", "g", "text", "tspan", "textPath"]);

/** The elements of a drawing that describe it to a reader. */
const SVG_TEXT_ELEMENTS = new Set(["title", "desc"]);

/** Functions that build a structured data node from their arguments. */
const STRUCTURED_DATA_CALL = /^create\w*Node$/;

const WRAPPERS = new Set([
  "TSAsExpression",
  "TSSatisfiesExpression",
  "TSNonNullExpression",
]);

/**
 * Path of the string set of a `.tsx` module: `Name.strings.ts` next to
 * `Name.tsx`.
 *
 * @param {string} file
 */
export function stringSetPath(file) {
  return path.join(
    path.dirname(file),
    `${path.basename(file, ".tsx")}.strings.ts`,
  );
}

/**
 * Whether a `.tsx` module is converted: its string set exists, or, for a
 * `page.tsx`, the set of the frame it writes around a Markdown document
 * (`document.strings.ts`).
 *
 * @param {string} file
 */
export function hasStringSet(file) {
  return (
    fs.existsSync(stringSetPath(file)) ||
    (path.basename(file) === "page.tsx" &&
      fs.existsSync(path.join(path.dirname(file), "document.strings.ts")))
  );
}

/** @param {string} text */
function escapeRegExp(text) {
  return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

/**
 * A function that tells whether `text` is copy: it has a letter of any
 * script outside the names that stay in English.
 *
 * @param {readonly string[]} names
 * @returns {(text: string) => boolean}
 */
function copyTest(names) {
  if (names.length === 0) {
    return (text) => /\p{L}/u.test(text);
  }
  // The longest name first, so "Nitro CLI" is not read as "Nitro" and a
  // rest.
  const alternatives = [...names]
    .sort((a, b) => b.length - a.length)
    .map(escapeRegExp)
    .join("|");
  const pattern = new RegExp(
    `(?<![\\p{L}\\p{N}])(?:${alternatives})(?![\\p{L}\\p{N}])`,
    "gu",
  );
  return (text) => /\p{L}/u.test(text.replace(pattern, " "));
}

/**
 * The name of a JSX element: `div`, `CodeBlock`, and `span` for
 * `motion.span`.
 */
function elementName(element) {
  let name = element.openingElement.name;
  while (name.type === "JSXMemberExpression") {
    name = name.property;
  }
  return name.type === "JSXNamespacedName" ? name.name.name : name.name;
}

/** The name of a property with a key that is written out, else `null`. */
function propertyName(property) {
  if (property.computed) {
    return null;
  }
  return property.key.type === "Identifier"
    ? property.key.name
    : typeof property.key.value === "string"
      ? property.key.value
      : null;
}

/** @param {string | null} name */
function isCopyProp(name) {
  return name !== null && (COPY_PROPS.has(name) || COPY_PROP_SUFFIX.test(name));
}

/**
 * The expression the file itself gives an identifier: the initializer of a
 * `const`, or the default of a parameter or of a destructured property.
 * `null` for everything else, such as an import or a `let`.
 *
 * @param {import("eslint").SourceCode} sourceCode
 */
function initializer(identifier, sourceCode) {
  let variable = null;
  for (
    let scope = sourceCode.getScope(identifier);
    scope && !variable;
    scope = scope.upper
  ) {
    variable = scope.set.get(identifier.name) ?? null;
  }
  if (!variable || variable.defs.length !== 1) {
    return null;
  }
  const [definition] = variable.defs;
  const { name } = definition;
  if (name.parent.type === "AssignmentPattern" && name.parent.left === name) {
    return name.parent.right;
  }
  return definition.type === "Variable" &&
    definition.parent.kind === "const" &&
    definition.node.id === name
    ? definition.node.init
    : null;
}

/**
 * The string literals and template literals `node` evaluates to: the
 * expression itself, the branches of a condition, the parts of a
 * concatenation, the elements of an array, and what the file assigns to an
 * identifier (see {@link initializer}).
 *
 * @param {import("eslint").SourceCode} sourceCode
 * @param {Set<object>} resolved The identifiers followed so far.
 */
function* stringNodes(node, sourceCode, resolved = new Set()) {
  if (!node) {
    return;
  }
  if (WRAPPERS.has(node.type)) {
    yield* stringNodes(node.expression, sourceCode, resolved);
    return;
  }
  switch (node.type) {
    case "Literal":
      if (typeof node.value === "string") {
        yield node;
      }
      break;
    case "TemplateLiteral":
      yield node;
      break;
    case "Identifier": {
      const value = initializer(node, sourceCode);
      if (value && !resolved.has(value)) {
        resolved.add(value);
        yield* stringNodes(value, sourceCode, resolved);
      }
      break;
    }
    case "ConditionalExpression":
      yield* stringNodes(node.consequent, sourceCode, resolved);
      yield* stringNodes(node.alternate, sourceCode, resolved);
      break;
    case "LogicalExpression":
      // The left side of `&&` is a condition and is never rendered.
      if (node.operator !== "&&") {
        yield* stringNodes(node.left, sourceCode, resolved);
      }
      yield* stringNodes(node.right, sourceCode, resolved);
      break;
    case "BinaryExpression":
      if (node.operator === "+") {
        yield* stringNodes(node.left, sourceCode, resolved);
        yield* stringNodes(node.right, sourceCode, resolved);
      }
      break;
    case "ArrayExpression":
      for (const element of node.elements) {
        yield* stringNodes(element, sourceCode, resolved);
      }
      break;
  }
}

/**
 * The text a string literal, a template literal or a JSX text holds, with
 * `gap` in place of each expression of a template.
 *
 * @param {string} gap
 */
function textOf(node, gap) {
  return node.type === "TemplateLiteral"
    ? node.quasis.map((quasi) => quasi.value.cooked ?? "").join(gap)
    : String(node.value);
}

/**
 * Whether `node` is where copy cannot be: inside a code sample, or inside a
 * drawing, where only `<title>`, `<desc>` and the ARIA attributes are read
 * to anybody.
 *
 * @param {object} node A JSX child, a JSX attribute or an object property.
 * @param {boolean} isAria Whether `node` is an ARIA attribute.
 */
function isOutsideCopy(node, isAria) {
  // The attributes of a code element label it and are read.
  const owner = node.type === "JSXAttribute" ? node.parent.parent : null;
  const describesDrawing =
    isAria ||
    (node.parent.type === "JSXElement" &&
      SVG_TEXT_ELEMENTS.has(elementName(node.parent)));
  for (let parent = node.parent; parent; parent = parent.parent) {
    if (parent.type !== "JSXElement") {
      continue;
    }
    const name = elementName(parent);
    if (CODE_ELEMENTS.has(name) && parent !== owner) {
      return true;
    }
    if (SVG_ELEMENTS.has(name)) {
      return !describesDrawing;
    }
  }
  return false;
}

/**
 * Whether the property `name` of this object literal is copy: the object is
 * an item of a `breadcrumbs` list, or a structured data node (it has an
 * `@type`).
 */
function isNamedNode(object) {
  if (
    object.properties.some(
      (property) =>
        property.type === "Property" && propertyName(property) === "@type",
    )
  ) {
    return true;
  }
  const list = object.parent;
  if (list.type !== "ArrayExpression") {
    return false;
  }
  let holder = list.parent;
  while (WRAPPERS.has(holder.type)) {
    holder = holder.parent;
  }
  if (holder.type === "JSXExpressionContainer") {
    holder = holder.parent;
  }
  return (
    (holder.type === "JSXAttribute" && holder.name.name === "breadcrumbs") ||
    (holder.type === "Property" && propertyName(holder) === "breadcrumbs")
  );
}

/** @type {import("eslint").Rule.RuleModule} */
const noHardcodedCopy = {
  meta: {
    type: "problem",
    docs: {
      description:
        "Reports user-visible copy that is written in a TSX file and belongs in the string set next to it.",
    },
    schema: [
      {
        type: "object",
        properties: {
          // "converted" reports only in a file that has its string set,
          // "all" in every file.
          scope: { enum: ["converted", "all"] },
          names: { type: "array", items: { type: "string" } },
        },
        additionalProperties: false,
      },
    ],
    defaultOptions: [{ scope: "all", names: ENGLISH_NAMES }],
    messages: {
      copy: "Hard-coded copy {{excerpt}}: move it into the string set next to this file ({{stringSet}}), or disable the rule with a reason when it is an illustration or a code sample (docs/website-i18n.md, UI strings).",
    },
  },
  create(context) {
    const [{ scope, names }] = context.options;
    const stringSet = stringSetPath(context.filename);
    if (scope === "converted" && !hasStringSet(context.filename)) {
      return {};
    }
    const isCopy = copyTest(names);
    const { sourceCode } = context;
    // A constant that is rendered twice is one finding.
    const reported = new Set();

    function report(node) {
      if (reported.has(node) || !isCopy(textOf(node, " "))) {
        return;
      }
      reported.add(node);
      const line = textOf(node, "{…}").trim().replace(/\s+/g, " ");
      context.report({
        node,
        messageId: "copy",
        data: {
          excerpt: JSON.stringify(
            line.length > 60 ? `${line.slice(0, 59)}…` : line,
          ),
          stringSet: path.basename(stringSet),
        },
      });
    }

    function reportAll(expression) {
      for (const node of stringNodes(expression, sourceCode)) {
        report(node);
      }
    }

    return {
      JSXText(node) {
        if (!isOutsideCopy(node, false)) {
          report(node);
        }
      },
      JSXExpressionContainer(node) {
        const isChild =
          node.parent.type === "JSXElement" ||
          node.parent.type === "JSXFragment";
        if (isChild && !isOutsideCopy(node, false)) {
          reportAll(node.expression);
        }
      },
      JSXAttribute(node) {
        const name = node.name.type === "JSXIdentifier" ? node.name.name : null;
        if (
          !isCopyProp(name) ||
          isOutsideCopy(node, name.startsWith("aria-"))
        ) {
          return;
        }
        reportAll(
          node.value?.type === "JSXExpressionContainer"
            ? node.value.expression
            : node.value,
        );
      },
      Property(node) {
        const name = propertyName(node);
        if (node.parent.type === "ObjectPattern") {
          // The default of a prop: `{ label = "Close" }`.
          if (isCopyProp(name) && node.value.type === "AssignmentPattern") {
            reportAll(node.value.right);
          }
          return;
        }
        const isCopyKey =
          isCopyProp(name) || (name === "name" && isNamedNode(node.parent));
        if (isCopyKey && !isOutsideCopy(node, false)) {
          reportAll(node.value);
        }
      },
      CallExpression(node) {
        if (
          node.callee.type === "Identifier" &&
          STRUCTURED_DATA_CALL.test(node.callee.name)
        ) {
          for (const argument of node.arguments) {
            if (
              argument.type === "Literal" ||
              argument.type === "TemplateLiteral"
            ) {
              reportAll(argument);
            }
          }
        }
      },
    };
  },
};

const plugin = {
  meta: { name: "eslint-plugin-i18n" },
  rules: { "no-hardcoded-copy": noHardcodedCopy },
};

export default plugin;

/**
 * The `.tsx` files the rule is not for: stories, tests, and the share cards,
 * which carry English in every locale.
 */
const IGNORES = [
  "**/*.stories.tsx",
  "**/*.test.tsx",
  "tests/**",
  "src/og/**",
  "**/opengraph-image.tsx",
];

/**
 * The flat config that turns the rule on as an error.
 *
 * @param {"converted" | "all"} scope "converted" reports only in a file that
 *   has its string set next to it, "all" in every file.
 * @returns {import("eslint").Linter.Config}
 */
export function hardcodedCopyConfig(scope) {
  return {
    name: "i18n/no-hardcoded-copy",
    files: ["**/*.tsx"],
    ignores: IGNORES,
    plugins: { i18n: plugin },
    rules: { [RULE_ID]: ["error", { scope, names: ENGLISH_NAMES }] },
  };
}
