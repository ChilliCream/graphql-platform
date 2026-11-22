import {
  createSectionShareCardImage,
  shareCardContentType,
  shareCardSize,
} from "@/src/og/pageShareCardImage";
// The share-card fonts have no Chinese glyphs, so the card carries the
// English title in every build. An import with the extension names the
// English file itself, where `./page.strings` is the file of the locale.
import strings from "./page.strings.ts";

export const dynamic = "force-static";

export const alt = "Nitro pricing and deployment plans from ChilliCream";
export const size = shareCardSize;
export const contentType = shareCardContentType;

export default createSectionShareCardImage(strings.title);
