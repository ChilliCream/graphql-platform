// Turbopack loader for `*.strings.ts` in a build of another locale. It
// replaces a string set whose translation is live with a re-export of that
// translation, so the English strings of that set never reach the build's
// bundles. Every other string set passes through unchanged. next.config.ts
// supplies the live sets from `liveStringSets()`.
import path from "node:path";

export default function stringsLoader(source) {
  const { locale, live } = this.getOptions();
  const stringSet = path
    .relative(this.rootContext, this.resourcePath)
    .split(path.sep)
    .join("/");
  if (!live.includes(stringSet)) {
    return source;
  }
  const name = path.basename(this.resourcePath, ".ts");
  return `export { default } from "./${name}.${locale}";\n`;
}
