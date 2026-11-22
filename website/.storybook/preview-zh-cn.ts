// Loaded by the Chinese Storybook only (see main.ts). It does for the preview
// what the root layout does for a page of the Chinese site. Storybook loads
// this file before `preview.ts`, so it imports `globals.css` itself to keep
// the Chinese stylesheet after it.
import "../app/globals.css";
import "../app/typography-zh-cn.css";
import { LANGUAGE_TAG } from "../src/i18n/locale";

document.documentElement.lang = LANGUAGE_TAG;

// Chinese is published in this Storybook, so the footer renders the language
// switcher. It reads the layout segments, which only the App Router mock of
// the framework provides.
export const parameters = {
  nextjs: { appDirectory: true },
};
