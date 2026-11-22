import type { MetadataRoute } from "next";
import { SITE } from "@/src/i18n/locale";
import strings from "./manifest.strings";

export const dynamic = "force-static";

export default function manifest(): MetadataRoute.Manifest {
  return {
    name: strings.name,
    short_name: "ChilliCream",
    description: strings.description,
    start_url: SITE.basePath || "/",
    // Without a scope it is the directory of the start URL, which for a site
    // under a prefix is the root of the origin and takes in the English site.
    ...(SITE.basePath ? { scope: SITE.basePath } : {}),
    display: "standalone",
    background_color: "#0b0f1a",
    theme_color: "#0b0f1a",
    icons: [
      {
        src: "/icon.png",
        sizes: "512x512",
        type: "image/png",
      },
      {
        src: "/apple-icon.png",
        sizes: "180x180",
        type: "image/png",
      },
    ],
  };
}
