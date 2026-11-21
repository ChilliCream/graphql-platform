import {
  createSectionShareCardImage,
  shareCardContentType,
  shareCardSize,
} from "@/src/og/pageShareCardImage";

export const dynamic = "force-static";

export const alt = "ChilliCream contact request confirmation";
export const size = shareCardSize;
export const contentType = shareCardContentType;

// The title of the page comes from a string set and is Chinese in a Chinese
// build. The share-card fonts have no Chinese glyphs, so the card names the
// English title itself.
export default createSectionShareCardImage("Message Received");
