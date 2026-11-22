const RULE_ID = "remark-extract-toc";
const MARKER = /^\/\*((?:\s*#[\w-]+)+)\s*\*\/$/;

/**
 * Assigns a unique `id` to every heading node and stores a TOC array (depth
 * 2 to 4) on `file.data.toc`. The recma companion plugin emits the TOC as a
 * named export so consumers can render it. Heading rendering picks the `id`
 * up via `node.data.hProperties.id`, keeping anchor links and TOC entries in
 * sync even when two headings share the same text.
 *
 * The id is the slug of the heading text. A heading that ends with
 * `{/* #id *\/}` takes that id instead, so a heading can change its text
 * and keep its anchor. More ids in the marker (`{/* #id #old-id *\/}`) are
 * aliases: anchors of the same heading that keep earlier links working. The
 * marker is not rendered. A translation carries the id of the English
 * heading on every heading this way (`file.data.translation`), because its
 * own text is not the source of the anchor. `file.data.headings` lists every
 * heading with its id, its aliases, its text, the offset where its content
 * ends and whether the id comes from a marker. The id is empty for a heading
 * that has no marker and no letter or digit to derive one from.
 *
 * `file.data.reservedHeadingIds` lists ids that no derived id may take: the
 * ids of sections the document had before, which pages may still link to.
 */
export default function remarkExtractToc() {
  return (tree, file) => {
    const found = [];
    walk(tree, (node) => {
      if (node.type === "heading") {
        const end = node.children.at(-1)?.position?.end.offset;
        found.push({ node, end, ids: takeIds(node) });
      }
    });

    // The ids of the markers are taken before any id is derived, so a
    // derived id never takes one that a heading further down carries.
    const taken = new Set();
    for (const { node, ids } of found) {
      for (const id of ids) {
        if (taken.has(id)) {
          file.fail(`The heading id "${id}" is used twice`, node, RULE_ID);
        }
        taken.add(id);
      }
    }
    for (const id of file.data?.reservedHeadingIds ?? []) {
      taken.add(id);
    }

    const seen = new Map();
    const toc = [];
    const headings = [];
    for (const { node, end, ids } of found) {
      const text = nodeText(node).trim();
      if (ids.length === 0) {
        if (file.data?.translation) {
          file.fail(
            `${text ? `The heading "${text}"` : "A heading without text"} has no id. A translated heading ends with the id of its English heading, e.g. {/* #getting-started */}`,
            node,
            RULE_ID,
          );
        }
        // A heading without text (an image alone) has nothing to derive an
        // id from and is rendered without one. It is listed, so the tools
        // ask for an id that is written by hand.
        if (!text) {
          headings.push({ id: "", aliases: [], text, end, explicit: false });
          continue;
        }
      }
      const [id = uniqueSlug(seen, taken, slugify(text)), ...aliases] = ids;
      node.data ??= {};
      node.data.hProperties ??= {};
      node.data.hProperties.id = id;
      for (const alias of aliases) {
        node.children.push({
          type: "headingAlias",
          children: [],
          data: {
            hName: "span",
            hProperties: { id: alias, "data-heading-alias": "" },
          },
        });
      }
      headings.push({ id, aliases, text, end, explicit: ids.length > 0 });
      if (text && node.depth >= 2 && node.depth <= 4) {
        toc.push({ id, text, depth: node.depth });
      }
    }
    file.data ??= {};
    file.data.toc = toc;
    file.data.headings = headings;
  };
}

/**
 * Removes the `{/* #id #alias *\/}` marker that ends a heading and returns
 * its ids, the id of the heading first. Empty when the heading has none.
 */
function takeIds(node) {
  const marker = node.children.at(-1);
  const match =
    marker?.type === "mdxTextExpression"
      ? MARKER.exec(marker.value.trim())
      : null;
  if (!match) {
    return [];
  }
  node.children.pop();
  const last = node.children.at(-1);
  if (last?.type === "text") {
    last.value = last.value.trimEnd();
  }
  return match[1]
    .trim()
    .split(/\s+/)
    .map((id) => id.slice(1));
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

/**
 * The slug of a heading, numbered when its text repeats, and numbered on
 * when the id is taken: by a marker, by a reserved id, or by a heading whose
 * own text ends in that number (`Setup`, `Setup`, `Setup 2`).
 */
function uniqueSlug(seen, taken, base) {
  let count = seen.get(base) ?? 0;
  let id;
  do {
    id = count === 0 ? base : `${base}-${count + 1}`;
    count += 1;
  } while (taken.has(id));
  seen.set(base, count);
  taken.add(id);
  return id;
}
