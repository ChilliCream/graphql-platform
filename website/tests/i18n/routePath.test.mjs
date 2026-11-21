import assert from "node:assert/strict";
import { test } from "node:test";
import { routePathFromSegments } from "../../src/i18n/routePath.ts";

test("the segments of a page give its path", () => {
  assert.equal(routePathFromSegments([]), "/");
  assert.equal(routePathFromSegments(["blog"]), "/blog");
  assert.equal(routePathFromSegments(["docs"]), "/docs");
});

test("a route group is not part of the path", () => {
  assert.equal(routePathFromSegments(["(content)", "pricing"]), "/pricing");
  assert.equal(
    routePathFromSegments(["(content)", "services", "support", "contact"]),
    "/services/support/contact",
  );
});

test("the value of a catch-all segment is the rest of the path", () => {
  assert.equal(
    routePathFromSegments(["docs", "fusion/v16/x"]),
    "/docs/fusion/v16/x",
  );
  assert.equal(routePathFromSegments(["blog", "tags", "x"]), "/blog/tags/x");
});

test("a 404 document gives the path of the section it stands for", () => {
  assert.equal(routePathFromSegments(["/_not-found"]), "/");
  assert.equal(routePathFromSegments(["docs", "404"]), "/docs");
  assert.equal(routePathFromSegments(["docs", "fusion/404"]), "/docs/fusion");
  assert.equal(routePathFromSegments(["blog", "404"]), "/blog");
  assert.equal(routePathFromSegments(["comparison", "404"]), "/comparison");
});
