const RULE_ID = "remark-extract-toc";
const EXPLICIT_ID = /^\/\*\s*#([\w-]+)\s*\*\/$/;

/**
 * Assigns a unique `id` to every heading node and stores a TOC array (depth
 * 2 to 4) on `file.data.toc`. The recma companion plugin emits the TOC as a
 * named export so consumers can render it. Heading rendering picks the `id`
 * up via `node.data.hProperties.id`, keeping anchor links and TOC entries in
 * sync even when two headings share the same text.
 *
 * The id is the slug of the heading text. A heading that ends with
 * `{/* #id *\/}` takes that id instead, and the marker is not rendered. A
 * translation carries the id of the English heading on every heading this
 * way (`file.data.translation`), because its own text is not the source of
 * the anchor. `file.data.headings` lists every heading with its id, its text
 * and the offset where its content ends.
 */
export default function remarkExtractToc() {
  return (tree, file) => {
    const seen = new Map();
    const toc = [];
    const headings = [];
    walk(tree, (node) => {
      if (node.type !== "heading") {
        return;
      }
      const end = node.children.at(-1)?.position?.end.offset;
      const explicit = takeExplicitId(node);
      const text = nodeText(node).trim();
      if (!text) {
        return;
      }
      if (explicit === null && file.data?.translation) {
        file.fail(
          `The heading "${text}" has no id. A translated heading ends with the id of its English heading, e.g. {/* #getting-started */}`,
          node,
          RULE_ID,
        );
      }
      if (explicit !== null && seen.has(explicit)) {
        file.fail(`The heading id "${explicit}" is used twice`, node, RULE_ID);
      }
      const id = explicit ?? uniqueSlug(seen, slugify(text));
      if (explicit !== null) {
        seen.set(explicit, 1);
      }
      node.data ??= {};
      node.data.hProperties ??= {};
      node.data.hProperties.id = id;
      headings.push({ id, text, end });
      if (node.depth >= 2 && node.depth <= 4) {
        toc.push({ id, text, depth: node.depth });
      }
    });
    file.data ??= {};
    file.data.toc = toc;
    file.data.headings = headings;
  };
}

/**
 * Removes the `{/* #id *\/}` marker that ends a heading and returns its id,
 * or `null` when the heading has none.
 */
function takeExplicitId(node) {
  const marker = node.children.at(-1);
  const match =
    marker?.type === "mdxTextExpression"
      ? EXPLICIT_ID.exec(marker.value.trim())
      : null;
  if (!match) {
    return null;
  }
  node.children.pop();
  const last = node.children.at(-1);
  if (last?.type === "text") {
    last.value = last.value.trimEnd();
  }
  return match[1];
}

function walk(node, fn) {
  fn(node);
  if (Array.isArray(node.children)) {
    for (const child of node.children) {
      walk(child, fn);
    }
  }
}

function nodeText(node) {
  if (node.type === "text" || node.type === "inlineCode") {
    return node.value ?? "";
  }
  if (Array.isArray(node.children)) {
    return node.children.map(nodeText).join("");
  }
  return "";
}

function slugify(text) {
  return text
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "-")
    .replace(/^-+|-+$/g, "");
}

function uniqueSlug(seen, base) {
  const count = seen.get(base) ?? 0;
  seen.set(base, count + 1);
  return count === 0 ? base : `${base}-${count + 1}`;
}
