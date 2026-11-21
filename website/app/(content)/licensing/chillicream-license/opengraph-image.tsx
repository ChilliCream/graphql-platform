import {
  createDocumentShareCardImage,
  shareCardContentType,
  shareCardSize,
} from "@/src/og/pageShareCardImage";

export const dynamic = "force-static";

export const alt = "ChilliCream GraphQL Platform";
export const size = shareCardSize;
export const contentType = shareCardContentType;

export default createDocumentShareCardImage("licensing/chillicream-license.md");
