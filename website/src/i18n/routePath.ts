// Path of the page a route tree renders. No imports, so client components
// and the node tests can load this module as it is.

/** Last segment of a prerendered 404 document, e.g. `/docs/fusion/404`. */
const NOT_FOUND_SEGMENTS = ["404", "_not-found"];

/**
 * Path of the page without base path, from the segments
 * `useSelectedLayoutSegments()` returns in the root layout. Route groups are
 * dropped and the value of a catch-all segment is split. A 404 document
 * gives the path of the section it stands for, and the root one gives `/`.
 */
export function routePathFromSegments(segments: readonly string[]): string {
  const parts = segments
    .filter((segment) => !/^\(.*\)$/.test(segment))
    .flatMap((segment) => segment.split("/"))
    .filter((part) => part !== "");
  if (NOT_FOUND_SEGMENTS.includes(parts.at(-1) ?? "")) {
    parts.pop();
  }
  return `/${parts.join("/")}`;
}
